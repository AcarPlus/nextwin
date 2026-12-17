using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NextWin.Core.Phone;
using NextWin.ViewModels;

namespace NextWin.Tests;

public class PhoneTests
{
    // ---- QR ----

    [Theory]
    [InlineData("a", 1)]
    [InlineData("nextwin://pair?v=1&h=192.168.1.20&p=47653&k=AAAAAAAAAAAAAAAAAAAAAA&f=BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB&n=MASA", 7)]
    public void Qr_picks_the_smallest_version_and_draws_the_fixed_patterns(string text, int version)
    {
        var qr = QrCode.Encode(text);
        Assert.Equal(version, qr.Version);
        Assert.Equal(version * 4 + 17, qr.Size);
        foreach (var (x, y) in new[] { (0, 0), (qr.Size - 7, 0), (0, qr.Size - 7) })
            for (int i = 0; i < 7; i++)
            {
                Assert.True(qr[x + i, y]); Assert.True(qr[x + i, y + 6]); Assert.True(qr[x, y + i]); Assert.True(qr[x + 6, y + i]);
            }
        for (int i = 8; i < qr.Size - 8; i++) Assert.Equal(i % 2 == 0, qr[i, 6]);
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 5000)));
        // Read back by another program (manual check): one file per code, '1' = dark.
        if (Environment.GetEnvironmentVariable("NEXTWIN_SHOTS") is { Length: > 0 } dir)
            for (int n = 5; n <= 600; n += 35)
            {
                var t = string.Concat(Enumerable.Range(0, n).Select(i => (char)('!' + (i * 7 + n) % 90)));
                var q = QrCode.Encode(t);
                File.WriteAllLines(Path.Combine(dir, $"qr-{n}.txt"), Enumerable.Range(0, q.Size)
                    .Select(y => string.Concat(Enumerable.Range(0, q.Size).Select(x => q[x, y] ? '1' : '0'))).Prepend(t));
            }
    }

    // ---- names ----

    [Theory]
    [InlineData("VID_1.mp4", "VID_1.mp4")]
    [InlineData("..", "_")]
    [InlineData(@"..\..\Windows\x.dll", ".._.._Windows_x.dll")]
    [InlineData("C:", "C_")]
    [InlineData("CON.mp4", "_CON.mp4")]
    [InlineData("12:30?.mp4 ", "12_30_.mp4")]
    [InlineData(".nextwin-telefon", "_.nextwin-telefon")]
    [InlineData("", "_")]
    public void Phone_names_stay_inside_the_folder(string phone, string expected) => Assert.Equal(expected, PhoneStore.SafeName(phone));

    private static long Ms(string local) => new DateTimeOffset(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture)).ToUnixTimeMilliseconds();

    [Theory]
    [InlineData("IMG_20240812_185647.jpg", "2020-01-01 10:00:00", "2024-08-12_18-56-47")]
    [InlineData("Screenshot_2024-08-12-18-56-47-123_com.app.jpg", null, "2024-08-12_18-56-47")]
    [InlineData("P10621-162226.jpg", null, "2021-06-21_16-22-26")]
    [InlineData("CamScanner 12.08.2024 18.56.jpg", null, "2024-08-12_18-56-00")]
    [InlineData("foto.heic", "2023-05-06 07:08:09", "2023-05-06_07-08-09")]
    [InlineData("IMG-20250304-WA0006.jpg", null, "2025-03-04_11-12-13")] // the file is from that day
    [InlineData("IMG-20240503-WA0006.jpg", null, "2024-05-03")]          // it is not: only the day is known
    [InlineData("IMG-20240503-WA0006.jpg", "2024-05-02 09:00:00", "2024-05-02_09-00-00")]
    [InlineData("12345678.jpg", null, "2025-03-04_11-12-13")]
    [InlineData("IMG_20249999_996699.jpg", null, "2025-03-04_11-12-13")]
    public void Photos_are_named_by_the_moment_they_were_taken(string name, string? taken, string expected)
    {
        var item = new PhoneItem("i1", "DCIM/Camera/" + name, 1, Ms("2025-03-04 11:12:13"), taken == null ? 0 : Ms(taken));
        Assert.Equal((expected, expected.Length == 10), PhoneNames.Stem(item));
        Assert.Equal((expected, expected.Length == 10), PhoneNames.Stem(item with { Taken = taken == null ? item.Time : item.Taken })); // some phones repeat the file's time
    }

    [Fact]
    public void Photos_lie_side_by_side_and_videos_in_their_folder()
    {
        using var t = new TempDir();
        var target = t.File("Telefon");
        Directory.CreateDirectory(Path.Combine(target, "Videolar")); // there already, in another language than asked for
        File.WriteAllBytes(Path.Combine(target, "2024-08-12_18-56-47.png"), new byte[3]);
        var store = new PhoneStore(target, null, "Videos");
        store.Open();
        string Put(string id, string path)
        {
            var part = t.File(Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(part, new byte[10]);
            return Path.GetRelativePath(target, store.Commit(part, new PhoneItem(id, path, 10, Ms("2025-03-04 11:12:13"), 0)));
        }
        Assert.Equal("2024-08-12_18-56-47_2.jpg", Put("i1", "DCIM/Camera/IMG_20240812_185647.JPG")); // another format has that moment
        Assert.Equal("2024-08-12_18-56-47_3.heic", Put("i2", "Pictures/20240812_185647.HEIC"));
        Assert.Equal("2024-05-03_001.jpg", Put("i3", "WhatsApp Images/IMG-20240503-WA0006.jpg"));
        Assert.Equal("2024-05-03_002.jpg", Put("i4", "WhatsApp Images/IMG-20240503-WA0007.jpg"));
        Assert.Equal(@"Videolar\VID_20240812_185647.mp4", Put("v5", "DCIM/Camera/VID_20240812_185647.mp4"));
        Assert.Equal(@"Videolar\VID_20240812_185647 (2).mp4", Put("v6", "Movies/VID_20240812_185647.mp4"));
    }

    [Fact]
    public void Photos_renamed_to_their_date_are_not_sent_again()
    {
        using var t = new TempDir();
        var target = t.File("Telefon");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "2024-08-12_18-56-47_2.jpg"), new byte[10]);
        File.WriteAllBytes(Path.Combine(target, "2024-05-03_014.jpg"), new byte[20]);
        File.WriteAllBytes(Path.Combine(target, "2025-03-04_11-12-13.heic"), new byte[30]);
        var store = new PhoneStore(target);
        store.Open();
        long time = Ms("2025-03-04 11:12:13");
        var missing = store.Missing(new[]
        {
            new PhoneItem("i1", "DCIM/IMG_20240812_185647.jpg", 10, time, 0),
            new PhoneItem("i2", "WhatsApp/IMG-20240503-WA0006.jpg", 20, time, 0),
            new PhoneItem("i3", "Pictures/foto.HEIC", 30, time, Ms("2025-03-04 08:00:00")),
            new PhoneItem("i4", "DCIM/IMG_20240812_185647.jpg", 11, time, 0), // another size: another picture
            new PhoneItem("i5", "DCIM/IMG_20240812_185648.jpg", 10, time, 0), // another moment
        });
        Assert.Equal(new[] { "i4", "i5" }, missing.Select(m => m.Id));
    }

    // ---- a phone ----

    private sealed class Phone : IAsyncDisposable
    {
        private readonly TcpClient _tcp = new();
        private SslStream _ssl = null!;
        public JsonObject Hello { get; private set; } = null!;

        public static async Task<Phone> ConnectAsync(string link, string role, string device = "dev-1", string? key = null, int v = 1)
        {
            var q = System.Web.HttpUtility.ParseQueryString(new Uri(link).Query);
            var p = new Phone();
            await p._tcp.ConnectAsync(q["h"]!.Split(',')[0], int.Parse(q["p"]!));
            p._ssl = new SslStream(p._tcp.GetStream(), false, (_, cert, _, _) =>
                Convert.ToBase64String(SHA256.HashData(cert!.GetRawCertData())).TrimEnd('=').Replace('+', '-').Replace('/', '_') == q["f"]);
            await p._ssl.AuthenticateAsClientAsync("nextwin");
            p.Hello = await p.AskAsync(new { t = "hello", v, key = key ?? q["k"], device, name = "Test phone", role });
            return p;
        }

        public async Task SendAsync(object m)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(m);
            var head = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(head, json.Length);
            await _ssl.WriteAsync(head.Concat(json).ToArray());
        }

        public async Task<JsonObject> ReadAsync()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var head = new byte[4];
            await _ssl.ReadExactlyAsync(head, limit.Token);
            var body = new byte[BinaryPrimitives.ReadInt32BigEndian(head)];
            await _ssl.ReadExactlyAsync(body, limit.Token);
            return JsonNode.Parse(body)!.AsObject();
        }

        public async Task<JsonObject> AskAsync(object m) { await SendAsync(m); return await ReadAsync(); }
        public ValueTask RawAsync(ReadOnlyMemory<byte> bytes) => _ssl.WriteAsync(bytes);

        public async Task<JsonObject> PlanAsync(params Photo[] photos)
        {
            foreach (var part in photos.Chunk(2)) await SendAsync(new { t = "list", items = part.Select(p => p.Listed) });
            return await AskAsync(new { t = "listEnd" });
        }

        public async Task<string> SendFileAsync(Photo p, string? hash = null)
        {
            var go = await AskAsync(p.Message);
            if ((string)go["t"]! != "go") return (string?)go["code"] ?? (string)go["t"]!;
            await RawAsync(p.Data.AsMemory((int)go["offset"]!));
            return (string)(await AskAsync(new { t = "done", sha256 = hash ?? Convert.ToHexStringLower(SHA256.HashData(p.Data)) }))["t"]!;
        }

        public ValueTask DisposeAsync() { _ssl.Dispose(); _tcp.Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed record Photo(string Id, string Path, byte[] Data, long Time, long Taken = 0)
    {
        public object Listed => new { id = Id, path = Path, size = Data.Length, time = Time, taken = Taken };
        public object Message => new { t = "file", id = Id, path = Path, size = Data.Length, time = Time, taken = Taken };
    }

    private static string Dated(Photo p) =>
        DateTimeOffset.FromUnixTimeMilliseconds(p.Taken > 0 ? p.Taken : p.Time).LocalDateTime.ToString("yyyy-MM-dd_HH-mm-ss") + Path.GetExtension(p.Path);

    private static Photo Make(string id, string path, int size, long time = 1765000000000, long taken = 0)
    {
        var data = new byte[size];
        new Random(id.GetHashCode()).NextBytes(data);
        return new Photo(id, path, data, time, taken);
    }

    private static async Task WaitAsync(Func<bool> ready)
    {
        for (int i = 0; i < 400 && !ready(); i++) await Task.Delay(25);
        Assert.True(ready());
    }

    private static (PhoneServer Server, string Link) Start(string target, long free = 1L << 40, params string[] alsoIn)
    {
        var s = new PhoneServer(new PhoneStore(target, alsoIn), "MASA ÜSTÜ") { FreeSpace = _ => free };
        s.Start(IPAddress.Loopback);
        return (s, s.Link(new[] { "127.0.0.1" }));
    }

    [Fact]
    public async Task New_photos_arrive_whole_with_their_dates_and_are_not_asked_for_again()
    {
        using var dir = new TempDir();
        var target = dir.File("Photos");
        var a = Make("i1", "DCIM/Camera/IMG_1.jpg", 70_000, 1765000000000, 1764000000000);
        var b = Make("v2", "DCIM/Camera/VID_2.mp4", 3_500_000);
        var empty = Make("i3", "Pictures/Tr ğüşİ/boş.png", 0);
        var sorted = Make("i4", "DCIM/Camera/IMG_4.jpg", 5000);
        Directory.CreateDirectory(Path.Combine(target, "Kalsın", "2026-01"));
        File.WriteAllBytes(Path.Combine(target, "Kalsın", "2026-01", "IMG_4.jpg"), sorted.Data); // came by cable, sorted by hand
        var (server, link) = Start(target);
        await using (server)
        {
            Assert.Contains("n=MASA%20%C3%9CST%C3%9C", link);
            await using var main = await Phone.ConnectAsync(link, "main");
            Assert.Equal("welcome", (string)main.Hello["t"]!);
            Assert.Equal("state", await (await Phone.ConnectAsync(link, "worker")).SendFileAsync(a)); // nothing before the user agreed
            var plan = await main.PlanAsync(a, b, empty, sorted);
            Assert.Equal(new[] { "i1", "v2", "i3" }, plan["need"]!.AsArray().Select(n => (string)n!));
            Assert.Equal((a.Data.Length + b.Data.Length, 1), ((int)plan["needBytes"]!, (int)plan["have"]!));
            Assert.Equal("ok", (string)(await main.AskAsync(new { t = "start" }))["t"]!);

            await using var w1 = await Phone.ConnectAsync(link, "worker");
            await using var w2 = await Phone.ConnectAsync(link, "worker");
            var r = await Task.WhenAll(w1.SendFileAsync(a), w2.SendFileAsync(b));
            Assert.Equal(new[] { "saved", "saved" }, r);
            Assert.Equal("saved", await w1.SendFileAsync(empty));
            Assert.Equal("skip", await w1.SendFileAsync(a));
            Assert.Equal("pong", (string)(await main.AskAsync(new { t = "ping" }))["t"]!);
            Assert.Equal("bye", (string)(await main.AskAsync(new { t = "finish", sent = 3, failed = 0, cancelled = false }))["t"]!);
            var st = server.Status;
            Assert.Equal((PhonePhase.Done, 3, 0, "Test phone"), (st.Phase, st.Saved, st.Failed, st.Device));
            Assert.Equal(st.NeedBytes, st.Bytes);
        }
        var photo = new FileInfo(Path.Combine(target, Dated(a)));
        Assert.Equal(a.Data, File.ReadAllBytes(photo.FullName));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(a.Time).UtcDateTime, photo.LastWriteTimeUtc);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(a.Taken).UtcDateTime, photo.CreationTimeUtc);
        Assert.Equal(b.Data, File.ReadAllBytes(Path.Combine(target, @"Videos\VID_2.mp4")));
        Assert.True(File.Exists(Path.Combine(target, Dated(empty))));
        Assert.Empty(Directory.GetFiles(Path.Combine(target, PhoneStore.DataName, "yarim")));

        // the user deletes pictures on the PC (a new one and one that was there before): they do not come back
        photo.Delete();
        File.Delete(Path.Combine(target, "Kalsın", "2026-01", "IMG_4.jpg"));
        var fresh = Make("i9", "DCIM/Camera/IMG_1.jpg", 999, 1766000000000); // same name, another picture
        var (again, link2) = Start(target);
        await using (again)
        {
            await using var main = await Phone.ConnectAsync(link2, "main");
            var plan = await main.PlanAsync(a, b, empty, sorted, fresh);
            Assert.Equal("i9", (string)plan["need"]!.AsArray().Single()!);
        }
    }

    [Fact]
    public async Task A_broken_connection_resumes_and_a_wrong_hash_is_thrown_away()
    {
        using var dir = new TempDir();
        var target = dir.File("Photos");
        var video = Make("v1", "Movies/long.mp4", 12_000_000);
        var (server, link) = Start(target);
        await using var _ = server;
        await using var main = await Phone.ConnectAsync(link, "main");
        await main.PlanAsync(video);
        await main.AskAsync(new { t = "start" });

        var broken = await Phone.ConnectAsync(link, "worker");
        Assert.Equal(0, (long)(await broken.AskAsync(video.Message))["offset"]!);
        await broken.RawAsync(video.Data.AsMemory(0, 9_000_000));
        await WaitAsync(() => server.Status.Bytes >= 8_000_000);
        // still hanging when the phone is back: the new connection takes over
        await using var w = await Phone.ConnectAsync(link, "worker");
        var go = await w.AskAsync(video.Message);
        long offset = (long)go["offset"]!;
        Assert.InRange(offset, 8_000_000, 9_000_000);
        await broken.DisposeAsync();
        await w.RawAsync(video.Data.AsMemory((int)offset));
        Assert.Equal("bad", (string)(await w.AskAsync(new { t = "done", sha256 = new string('0', 64) }))["t"]!);
        Assert.Equal(0, server.Status.Bytes);
        Assert.False(File.Exists(Path.Combine(target, @"Videos\long.mp4")));
        Assert.Equal("saved", await w.SendFileAsync(video));
        Assert.Equal(video.Data, File.ReadAllBytes(Path.Combine(target, @"Videos\long.mp4")));
        Assert.Equal(video.Data.Length, server.Status.Bytes);
    }

    [Fact]
    public async Task A_new_list_after_a_lost_connection_keeps_the_totals()
    {
        using var dir = new TempDir();
        var photo = Make("i1", "DCIM/a.jpg", 50_000);
        var video = Make("v1", "Movies/long.mp4", 12_000_000);
        var (server, link) = Start(dir.File("Photos"));
        await using var _ = server;
        await using (var main = await Phone.ConnectAsync(link, "main"))
        {
            await main.PlanAsync(photo, video);
            await main.AskAsync(new { t = "start" });
            await using var w = await Phone.ConnectAsync(link, "worker");
            Assert.Equal("saved", await w.SendFileAsync(photo));
            await w.AskAsync(video.Message);
            await w.RawAsync(video.Data.AsMemory(0, 9_000_000));
            await WaitAsync(() => server.Status.Bytes >= 8_000_000);
        }
        await WaitAsync(() => !server.Status.Connected);
        await Task.Delay(200);
        Assert.InRange(server.Status.Bytes, 8_000_000, 9_050_000); // what is kept stays counted

        await using var back = await Phone.ConnectAsync(link, "main");
        Assert.Equal("v1", (string)(await back.PlanAsync(video))["need"]!.AsArray().Single()!);
        Assert.Equal(1, server.Status.Need);
        await back.AskAsync(new { t = "start" });
        Assert.Equal((2, 1, 12_050_000L), (server.Status.Need, server.Status.Saved, server.Status.NeedBytes));
        await using var again = await Phone.ConnectAsync(link, "worker");
        Assert.Equal("saved", await again.SendFileAsync(video));
        await back.AskAsync(new { t = "finish", sent = 2, failed = 0, cancelled = false });
        Assert.Equal((PhonePhase.Done, 2, 12_050_000L), (server.Status.Phase, server.Status.Saved, server.Status.Bytes));

        // a finished backup is over: the next list starts from zero
        await back.PlanAsync(photo, video);
        Assert.Equal((0, 0, 0L), (server.Status.Need, server.Status.Saved, server.Status.Bytes));
    }

    [Fact]
    public async Task Only_the_first_phone_with_the_right_key_gets_in()
    {
        using var dir = new TempDir();
        var (server, link) = Start(dir.File("Photos"));
        await using var _ = server;
        async Task<string> Code(string role, string device, string? key = null, int v = 1)
        {
            await using var p = await Phone.ConnectAsync(link, role, device, key, v);
            return (string?)p.Hello["code"] ?? (string)p.Hello["t"]!;
        }
        Assert.Equal("key", await Code("main", "dev-1", "AAAAAAAAAAAAAAAAAAAAAA"));
        Assert.Equal("key", await Code("main", "dev-1", "?"));
        Assert.Equal("version", await Code("main", "dev-1", v: 2));
        Assert.Equal("welcome", await Code("main", "dev-1"));
        Assert.Equal("device", await Code("main", "dev-2"));
        Assert.Equal("welcome", await Code("worker", "dev-1"));
        await WaitAsync(() => !server.Status.Connected);
        // another certificate than the one in the code: the phone side refuses
        await Assert.ThrowsAnyAsync<Exception>(() => Phone.ConnectAsync(link.Replace("&f=", "&f=x"), "main"));
        // rubbish on the port does not hurt the session
        using (var tcp = new TcpClient()) { await tcp.ConnectAsync("127.0.0.1", server.Port); await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n\r\n")); }
        Assert.Equal("welcome", await Code("main", "dev-1"));
    }

    [Fact]
    public async Task A_full_disk_is_reported_and_stopping_tells_the_phone()
    {
        using var dir = new TempDir();
        var photo = Make("i1", "DCIM/a.jpg", 1000);
        var (server, link) = Start(dir.File("Photos"), free: 1000);
        await using var _ = server;
        await using var main = await Phone.ConnectAsync(link, "main");
        await main.PlanAsync(photo);
        await main.AskAsync(new { t = "start" });
        await using var w = await Phone.ConnectAsync(link, "worker");
        Assert.Equal("space", await w.SendFileAsync(photo));
        Assert.True(server.Status.DiskFull);
        var stop = main.ReadAsync();
        await server.StopAsync();
        Assert.Equal("stop", (string)(await stop)["t"]!);
        await Assert.ThrowsAnyAsync<Exception>(() => Phone.ConnectAsync(link, "main"));
    }

    [Fact]
    public async Task Extra_folders_count_as_backed_up()
    {
        using var dir = new TempDir();
        var photo = Make("i1", "DCIM/a.jpg", 1000);
        var old = dir.File("Old");
        Directory.CreateDirectory(old);
        File.WriteAllBytes(Path.Combine(old, "a.jpg"), photo.Data);
        var (server, link) = Start(dir.File("Photos"), alsoIn: new[] { old, dir.File("nowhere") });
        await using var _ = server;
        await using var main = await Phone.ConnectAsync(link, "main");
        Assert.Empty((await main.PlanAsync(photo))["need"]!.AsArray());
    }

    [Fact]
    public async Task The_tab_asks_for_a_folder_shows_the_code_and_follows_the_phone()
    {
        using var dir = new TempDir();
        string? pick = null;
        var dialogs = new PickDialogs(() => pick);
        var calls = new List<string>();
        var runner = new NetshRunner(calls);
        PhoneOptions? saved = null;
        var vm = new ViewModels.PhoneViewModel(new PhoneOptions(), runner, true, o => saved = o, dialogs)
        { ListenOn = IPAddress.Loopback, Addresses = () => new[] { "127.0.0.1" }, FlushDisk = _ => true };
        await vm.StartAsync(); // the user cancelled the folder picker
        Assert.False(vm.IsOpen);
        Assert.Empty(calls);

        pick = dir.File("Photos");
        await vm.StartAsync();
        Assert.Equal(pick, saved!.Target);
        Assert.True(vm.ShowCode);
        Assert.False(vm.CanChange);
        Assert.Contains(calls, c => c.Contains("add rule") && c.Contains("remoteip=localsubnet") && c.Contains("localport=" + new Uri(vm.Link).Query.Split("p=")[1].Split('&')[0]));

        var a = Make("i1", "DCIM/a.jpg", 50_000);
        await using (var main = await Phone.ConnectAsync(vm.Link, "main"))
        {
            await main.PlanAsync(a);
            vm.Refresh();
            Assert.True(vm.ShowPhone);
            Assert.Contains("Test phone", vm.Detail);
            await main.AskAsync(new { t = "start" });
            vm.Refresh();
            Assert.True(vm.IsCopying);
            await using var w = await Phone.ConnectAsync(vm.Link, "worker");
            Assert.Equal("saved", await w.SendFileAsync(a));
            vm.Refresh();
            Assert.Equal(100, vm.Percent);
            await main.AskAsync(new { t = "finish", sent = 1, failed = 0, cancelled = false });
            vm.Refresh();
            Assert.True(vm.IsDone);
        }
        calls.Clear();
        await vm.StopAsync();
        Assert.True(vm.CanChange);
        Assert.Equal("", vm.Link);
        Assert.Contains("1", vm.Message);
        Assert.Single(calls, c => c.Contains("delete rule"));
        Assert.True(File.Exists(Path.Combine(pick, Dated(a))));
    }

    private sealed class PickDialogs(Func<string?> pick) : ViewModels.IUiDialogs
    {
        public bool Confirm(string message, bool warning = true) => true;
        public string? PickFolder(string initialDir) => pick();
    }

    private sealed class NetshRunner(List<string> calls) : Core.Apps.IProcessRunner
    {
        public Task<int> RunAsync(string file, string args, Action<string> onLine, CancellationToken ct) { calls.Add(file + " " + args); return Task.FromResult(0); }
    }
}
