using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NextWin.Core.Phone;

public enum PhonePhase { Waiting, Listing, Planned, Copying, Done, Cancelled }

/// <summary>What the PC shows about the session right now.</summary>
public sealed record PhoneStatus(PhonePhase Phase, string Device, bool Connected, int Listed, int Need, long NeedBytes, int Have,
    int Saved, int Failed, long Bytes, string Current, TimeSpan Elapsed, bool DiskFull);

/// <summary>
/// The PC side of the phone backup (mobile/PROTOCOL.md): a TLS listener for one session with its own certificate and key,
/// both made on start and gone with it. It only ever adds files to the store's folder.
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    private const int MaxFrame = 4 * 1024 * 1024, MaxConnections = 12, MaxItems = 500_000, MaxBadHellos = 50;
    private const long SpareBytes = 200_000_000;
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(15);

    private readonly PhoneStore _store;
    private readonly string _pcName;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(16);
    private readonly X509Certificate2 _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Dictionary<string, (CancellationTokenSource Cts, Task Done)> _receiving = new();
    private readonly HashSet<Task> _connections = new();
    private TcpListener? _listener;
    private Task _accept = Task.CompletedTask;
    private Connection? _main;

    private PhonePhase _phase = PhonePhase.Waiting;
    private string? _device;
    private string _deviceName = "", _current = "";
    private int _listed, _need, _have, _saved, _failed, _badHellos;
    private long _needBytes, _bytes, _savedBytes;
    /// <summary>What was saved before a lost connection: the phone then lists only the rest, the totals stay those of the whole backup.</summary>
    private int _earlier;
    private long _earlierBytes;
    /// <summary>Bytes kept of files whose connection broke, by part file; they stay counted until the file goes on.</summary>
    private readonly Dictionary<string, long> _half = new();
    private bool _diskFull, _unfinished;
    /// <summary>Counts the plans: a file still hanging from before a new plan no longer changes the numbers.</summary>
    private int _round;
    private DateTime _copyStart;
    private TimeSpan _elapsed;

    public PhoneServer(PhoneStore store, string pcName)
    {
        _store = store;
        _pcName = pcName;
        _certificate = MakeCertificate();
    }

    /// <summary>Free bytes where the files go.</summary>
    public Func<string, long> FreeSpace { get; init; } = path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    /// <summary>A phone may stay silent this long before its connection counts as dead.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public int Port { get; private set; }
    /// <summary>The phase or the connection changed (any thread). Progress is read from <see cref="Status"/>.</summary>
    public event Action? Changed;

    public PhoneStatus Status
    {
        get
        {
            lock (_lock)
                return new PhoneStatus(_phase, _deviceName, _main != null, _listed, _need, _needBytes, _have, _saved, _failed, _bytes, _current,
                    _phase == PhonePhase.Copying ? DateTime.UtcNow - _copyStart : _elapsed, _diskFull);
        }
    }

    public void Start(IPAddress? address = null, int port = 0)
    {
        _store.Open();
        _listener = new TcpListener(address ?? IPAddress.Any, port);
        _listener.Start(16);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accept = Task.Run(AcceptAsync);
    }

    /// <summary>The text of the QR code.</summary>
    public string Link(IEnumerable<string> addresses) =>
        $"nextwin://pair?v=1&h={string.Join(',', addresses.Take(3))}&p={Port}&k={Base64Url(_key)}" +
        $"&f={Base64Url(SHA256.HashData(_certificate.RawData))}&n={Uri.EscapeDataString(_pcName.Length > 24 ? _pcName[..24] : _pcName)}";

    /// <summary>IPv4 addresses a phone can reach this PC at, those with a gateway first (virtual adapters have none).</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        var list = new List<(int Rank, string Ip)>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up
                || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
            var p = n.GetIPProperties();
            bool gateway = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var a in p.UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = a.Address.ToString();
                if (!ip.StartsWith("169.254.", StringComparison.Ordinal)) list.Add((gateway ? 0 : 1, ip));
            }
        }
        return list.OrderBy(x => x.Rank).Select(x => x.Ip).Distinct().Take(3).ToList();
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static X509Certificate2 MakeCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=nextwin", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        // Windows' TLS cannot use a key that lives only in memory; importing puts it in a temporary key file that goes with Dispose.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (_stop.IsCancellationRequested) return; continue; }
            lock (_lock)
            {
                // Somebody guessing keys does not get endless tries.
                if (_connections.Count >= MaxConnections || _badHellos >= MaxBadHellos) { client.Dispose(); continue; }
                var task = Task.Run(() => ServeAsync(client));
                _connections.Add(task);
                _ = task.ContinueWith(t => { lock (_lock) _connections.Remove(t); }, TaskScheduler.Default);
            }
        }
    }

    private sealed class Connection
    {
        public required SslStream Stream { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        private readonly SemaphoreSlim _write = new(1, 1);

        public async Task SendAsync(object message)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(message);
            var frame = new byte[json.Length + 4];
            BinaryPrimitives.WriteInt32BigEndian(frame, json.Length);
            json.CopyTo(frame, 4);
            await _write.WaitAsync(Cts.Token);
            try { await Stream.WriteAsync(frame, Cts.Token); await Stream.FlushAsync(Cts.Token); }
            finally { _write.Release(); }
        }

        public Task ErrorAsync(string code) => SendAsync(new { t = "error", code });

        /// <summary>The next message; null when the phone closed the connection.</summary>
        public async Task<JsonObject?> ReadAsync(TimeSpan timeout)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token);
            limit.CancelAfter(timeout);
            var head = new byte[4];
            if (await Stream.ReadAtLeastAsync(head, 4, false, limit.Token) < 4) return null;
            int length = BinaryPrimitives.ReadInt32BigEndian(head);
            if (length is <= 0 or > MaxFrame) throw new InvalidDataException("frame length");
            var body = new byte[length];
            await Stream.ReadExactlyAsync(body, limit.Token);
            return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("not an object");
        }
    }

    private static string Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static long Num(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
    private static PhoneItem Item(JsonObject o)
    {
        var i = new PhoneItem(Str(o, "id"), Str(o, "path"), Num(o, "size"), Num(o, "time"), Num(o, "taken"));
        if (i.Id.Length is 0 or > 200 || i.Path.Length is 0 or > 2000 || i.Size < 0) throw new InvalidDataException("item");
        return i;
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var owned = client;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        Connection? connection = null;
        try
        {
            client.NoDelay = true;
            client.ReceiveBufferSize = 1 << 20;
            await using var ssl = new SslStream(client.GetStream(), false);
            using (var hello = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                hello.CancelAfter(HelloTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, hello.Token);
            }
            connection = new Connection { Stream = ssl, Cts = cts };
            if (await connection.ReadAsync(HelloTimeout) is not { } first || Str(first, "t") != "hello") return;
            if (Refuse(first) is { } code) { await connection.ErrorAsync(code); return; }
            bool main = Str(first, "role") == "main";
            if (main)
            {
                Connection? replaced;
                lock (_lock) { replaced = _main; _main = connection; }
                Cancel(replaced?.Cts);
            }
            await connection.SendAsync(new { t = "welcome", pc = _pcName, target = _store.Target, free = Free() });
            if (main) { Changed?.Invoke(); await MainAsync(connection); }
            else await WorkerAsync(connection);
        }
        // A phone that goes away, a scan of the port, a broken message: this connection ends, the session goes on.
        catch (Exception e) when (e is IOException or OperationCanceledException or AuthenticationException or InvalidDataException
            or JsonException or ObjectDisposedException or SocketException or UnauthorizedAccessException or InvalidOperationException) { }
        finally
        {
            bool was;
            lock (_lock) { was = _main != null && _main == connection; if (was) _main = null; }
            if (was) Changed?.Invoke();
        }
    }

    /// <summary>The other connection may have just ended and disposed its token.</summary>
    private static void Cancel(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private string? Refuse(JsonObject hello)
    {
        if (Num(hello, "v") != 1) return "version";
        var given = new byte[16];
        try
        {
            var k = Str(hello, "key").Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(k.PadRight((k.Length + 3) / 4 * 4, '='));
            if (bytes.Length == 16) given = bytes;
        }
        catch (FormatException) { }
        var device = Str(hello, "device");
        if (!CryptographicOperations.FixedTimeEquals(given, _key) || device.Length is 0 or > 100)
        {
            lock (_lock) _badHellos++;
            return "key";
        }
        lock (_lock)
        {
            if (_device != null && _device != device) return "device";
            _device = device;
            var name = new string(Str(hello, "name").Where(c => !char.IsControl(c)).Take(60).ToArray()).Trim();
            if (name.Length > 0) _deviceName = name;
        }
        return null;
    }

    private long Free()
    {
        try { return FreeSpace(_store.Target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    private void SetPhase(PhonePhase phase)
    {
        lock (_lock)
        {
            if (_phase == PhonePhase.Copying && phase != PhonePhase.Copying) _elapsed = DateTime.UtcNow - _copyStart;
            if (phase == PhonePhase.Copying && _phase != PhonePhase.Copying) _copyStart = DateTime.UtcNow - _elapsed;
            _phase = phase;
        }
        Changed?.Invoke();
    }

    private async Task MainAsync(Connection c)
    {
        var items = new List<PhoneItem>();
        // Before and after the copy the phone waits for its user; during it there is a ping every few seconds.
        while (await c.ReadAsync(Status.Phase == PhonePhase.Copying ? IdleTimeout : TimeSpan.FromMinutes(10)) is { } m)
        {
            switch (Str(m, "t"))
            {
                case "list":
                    if (Status.Phase != PhonePhase.Listing) SetPhase(PhonePhase.Listing);
                    foreach (var n in m["items"] as JsonArray ?? new JsonArray())
                        items.Add(Item(n as JsonObject ?? throw new InvalidDataException("item")));
                    if (items.Count > MaxItems) throw new InvalidDataException("too many items");
                    lock (_lock) _listed = items.Count;
                    break;
                case "listEnd":
                    var missing = _store.Missing(items, c.Cts.Token);
                    long bytes = missing.Sum(i => i.Size);
                    int have = items.Count - missing.Count;
                    lock (_lock)
                    {
                        if (_unfinished) { _earlier += _saved; _earlierBytes += _savedBytes; }
                        else { _earlier = 0; _earlierBytes = 0; _elapsed = default; }
                        _listed = items.Count; _need = missing.Count; _needBytes = bytes; _have = have;
                        _saved = 0; _failed = 0; _bytes = 0; _savedBytes = 0; _half.Clear(); _round++; _current = ""; _diskFull = false;
                    }
                    items = new List<PhoneItem>();
                    SetPhase(PhonePhase.Planned);
                    await c.SendAsync(new { t = "plan", need = missing.Select(i => i.Id), needBytes = bytes, have, free = Free() });
                    break;
                case "start":
                    lock (_lock)
                    {
                        _need += _earlier; _saved += _earlier; _earlier = 0;
                        _needBytes += _earlierBytes; _bytes += _earlierBytes; _savedBytes += _earlierBytes; _earlierBytes = 0;
                        _unfinished = true;
                    }
                    SetPhase(PhonePhase.Copying);
                    await c.SendAsync(new { t = "ok" });
                    break;
                case "ping":
                    await c.SendAsync(new { t = "pong" });
                    break;
                case "finish":
                    lock (_lock) { _failed = (int)Math.Clamp(Num(m, "failed"), 0, int.MaxValue); _unfinished = false; _bytes -= _half.Values.Sum(); _half.Clear(); }
                    SetPhase(m["cancelled"] is JsonValue v && v.TryGetValue<bool>(out var off) && off ? PhonePhase.Cancelled : PhonePhase.Done);
                    await c.SendAsync(new { t = "bye" });
                    break;
            }
        }
    }

    private async Task WorkerAsync(Connection c)
    {
        var buffer = new byte[1 << 20];
        while (await c.ReadAsync(TimeSpan.FromMinutes(10)) is { } m)
        {
            if (Str(m, "t") != "file") continue;
            var item = Item(m);
            if (Status.Phase != PhonePhase.Copying) await c.ErrorAsync("state");
            else if (_store.IsRecorded(item)) await c.SendAsync(new { t = "skip" });
            else if (Free() < item.Size + SpareBytes)
            {
                lock (_lock) _diskFull = true;
                Changed?.Invoke();
                await c.ErrorAsync("space");
            }
            else await ReceiveAsync(c, item, buffer);
        }
    }

    private async Task ReceiveAsync(Connection c, PhoneItem item, byte[] buffer)
    {
        var part = _store.PartFile(item);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The phone came back on a new connection while the old one still hangs on this file: the old one gives way.
        while (true)
        {
            (CancellationTokenSource Cts, Task Done) old;
            lock (_lock)
                if (!_receiving.TryGetValue(part, out old)) { _receiving[part] = (c.Cts, done.Task); break; }
            Cancel(old.Cts);
            await old.Done.WaitAsync(c.Cts.Token);
        }
        long counted = 0;
        int round = 0;
        bool saved = false, kept = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            FileStream file;
            long at = 0;
            try
            {
                file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 0, FileOptions.SequentialScan);
                if (file.Length < PhoneStore.ResumeFrom || file.Length > item.Size) file.SetLength(0);
                int n;
                while ((n = file.Read(buffer)) > 0) { hash.AppendData(buffer, 0, n); at += n; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await c.ErrorAsync("io"); return; }
            string sum;
            using (file)
            {
                lock (_lock) { round = _round; _current = item.Path; if (_half.Remove(part, out var half)) _bytes -= half; _bytes += at; counted = at; }
                kept = true;
                await c.SendAsync(new { t = "go", offset = at });
                while (at < item.Size)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.Cts.Token);
                    limit.CancelAfter(IdleTimeout);
                    // Fill the buffer before writing: TLS hands out 16 KB at a time.
                    int want = (int)Math.Min(buffer.Length, item.Size - at), n = 0;
                    try
                    {
                        while (n < want)
                        {
                            int r = await c.Stream.ReadAsync(buffer.AsMemory(n, want - n), limit.Token);
                            if (r == 0) break;
                            n += r;
                        }
                    }
                    finally
                    {
                        // What did arrive is kept, also when the connection just broke: the next try goes on from there.
                        if (n > 0)
                        {
                            hash.AppendData(buffer, 0, n);
                            file.Write(buffer, 0, n);
                            at += n;
                            lock (_lock) { if (round == _round) _bytes += n; counted += n; }
                        }
                    }
                    if (n < want) return;
                }
                sum = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            if (await c.ReadAsync(IdleTimeout) is not { } end || Str(end, "t") != "done") return;
            if (!string.Equals(Str(end, "sha256"), sum, StringComparison.OrdinalIgnoreCase))
            {
                kept = false;
                File.Delete(part);
                await c.SendAsync(new { t = "bad" });
                return;
            }
            try { _store.Commit(part, item); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await c.ErrorAsync("io"); return; }
            saved = true;
            lock (_lock) if (round == _round) { _saved++; _savedBytes += item.Size; }
            await c.SendAsync(new { t = "saved" });
        }
        finally
        {
            lock (_lock)
            {
                if (!saved && round == _round)
                {
                    if (kept && _unfinished && counted >= PhoneStore.ResumeFrom) _half[part] = counted;
                    else _bytes -= counted;
                }
                _receiving.Remove(part);
            }
            done.TrySetResult();
        }
    }

    /// <summary>Tells the phone, closes every connection and the port. Finished files stay, half ones wait for the next time.</summary>
    public async Task StopAsync()
    {
        if (_stop.IsCancellationRequested) return;
        Connection? main;
        lock (_lock) main = _main;
        if (main != null)
            try { await main.SendAsync(new { t = "stop" }).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { } // it is going away anyway
        _stop.Cancel();
        _listener?.Stop();
        Task[] open;
        lock (_lock) open = _connections.ToArray();
        try { await Task.WhenAll(open.Append(_accept)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _certificate.Dispose();
    }
}
