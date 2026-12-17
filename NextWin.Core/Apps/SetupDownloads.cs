using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NextWin.Core.Apps;

/// <summary>What winget knows about an installer: where it is, its checksum and version. Size 0 = not known yet.</summary>
public sealed record InstallerInfo(string Url, string Sha256, string? Version, long Size = 0)
{
    /// <summary>The file type the server told; the address does not always say it.</summary>
    public string Served { get; init; } = "";

    /// <summary>".exe", ".msi", ".zip"… or "" when neither the address nor the server says.</summary>
    public string Extension => ExtensionOf(Url) is var e && (SetupFinder.IsSetupFile(e) || IsArchive(e)) ? e : Served;

    /// <summary>A portable app or a kit in an archive: there is no setup file to put into a package.</summary>
    public bool Archive => IsArchive(Extension);

    private static bool IsArchive(string e) => e is ".zip" or ".7z" or ".nupkg" or ".rar" or ".gz";

    internal static string ExtensionOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var e = Path.GetExtension(Uri.UnescapeDataString(u.AbsolutePath)).ToLowerInvariant();
        return e.Length is > 1 and <= 11 && e.Skip(1).All(char.IsAsciiLetterOrDigit) && !e.Skip(1).All(char.IsAsciiDigit) ? e : "";
    }
}

/// <summary>The installers that were downloaded for earlier packages, kept by package id and checksum.</summary>
public sealed class SetupCache
{
    private const int KeepDays = 90;
    public SetupCache(string root) { Root = root; }
    public string Root { get; }

    private string IdDir(string id) => Path.Combine(Root, AppRules.IsSafePackageId(id) ? id : throw new ArgumentException("package id"));
    internal string PartFile(string id, string sha) => Path.Combine(IdDir(id), sha + ".part");

    /// <summary>The kept file, or null. Whether its content is still right shows when it is copied.</summary>
    public string? Find(string id, string sha)
    {
        try
        {
            return Directory.Exists(IdDir(id)) ? Directory.EnumerateFiles(IdDir(id), sha + ".*").FirstOrDefault(SetupFinder.IsSetupFile) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Moves a finished download in; older versions of the same package go.</summary>
    internal string Keep(string file, string id, string sha, string ext)
    {
        Directory.CreateDirectory(IdDir(id));
        var dest = Path.Combine(IdDir(id), sha + ext);
        File.Move(file, dest, true);
        foreach (var f in Directory.GetFiles(IdDir(id)))
            if (!f.Equals(dest, StringComparison.OrdinalIgnoreCase)) TryDelete(f);
        return dest;
    }

    internal static void Touch(string file)
    {
        try { File.SetLastAccessTimeUtc(file, DateTime.UtcNow); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public long Size()
    {
        try { return Directory.Exists(Root) ? new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    public void Clear()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Drops what no package has used for three months.</summary>
    public void Prune()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var f in new DirectoryInfo(Root).GetFiles("*", SearchOption.AllDirectories))
                if (new[] { f.LastAccessTimeUtc, f.LastWriteTimeUtc }.Max() < DateTime.UtcNow.AddDays(-KeepDays)) TryDelete(f.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Downloads the installers of winget packages itself: winget names the address and the checksum, so the size, the speed and
/// the time left are known, a broken download goes on where it stopped, and nothing is downloaded twice.
/// </summary>
public sealed partial class SetupDownloader
{
    private const int Tries = 3;
    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;

    public SetupDownloader(IProcessRunner runner, SetupCache cache, HttpMessageHandler? handler = null)
    {
        _runner = runner;
        Cache = cache;
        // Installers are big: no limit for the whole download, only for a connection that has gone silent.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("nextwin");
    }

    public SetupCache Cache { get; }
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(45);

    public static string ShowArgs(string id) => $"show --id \"{id}\" --exact --source winget --accept-source-agreements --disable-interactivity";

    [GeneratedRegex(@"^\s+[^:]+:\s*([0-9a-fA-F]{64})\s*$")]
    private static partial Regex ShaLine();
    [GeneratedRegex(@"^\s+[^:]+:\s*(https?://\S+)\s*$")]
    private static partial Regex UrlLine();
    [GeneratedRegex(@"^\S[^:]*:\s*(\S.*)$")]
    private static partial Regex FieldLine();

    /// <summary>
    /// Reads "winget show". Its labels are in the language of Windows, so only the shape counts: the installer's checksum is
    /// the last line that ends in 64 hex digits (release notes may list some too), its address a line just before it, the version the first field under the title.
    /// </summary>
    public static InstallerInfo? ParseShow(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        int sha = lines.FindLastIndex(l => ShaLine().IsMatch(l));
        if (sha < 0) return null;
        var url = lines.Take(sha).Reverse().Take(3).Select(l => UrlLine().Match(l)).FirstOrDefault(m => m.Success);
        if (url == null) return null;
        int title = lines.FindIndex(l => l.TrimEnd().EndsWith(']'));
        var version = title >= 0 && title + 1 < lines.Count && FieldLine().Match(lines[title + 1]) is { Success: true } v ? v.Groups[1].Value.Trim() : null;
        return new InstallerInfo(url.Groups[1].Value, ShaLine().Match(lines[sha]).Groups[1].Value.ToLowerInvariant(), version);
    }

    /// <summary>Asks winget for every package (a few at a time) and the servers for the sizes. Packages it knows nothing about are left out.</summary>
    public async Task<IReadOnlyDictionary<string, InstallerInfo>> ResolveAsync(IReadOnlyList<AppEntry> apps, Action<int> done, CancellationToken ct)
    {
        var found = new ConcurrentDictionary<string, InstallerInfo>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        await Parallel.ForEachAsync(apps, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (app, token) =>
        {
            try
            {
                var text = new StringBuilder();
                await _runner.RunAsync("winget", ShowArgs(app.PackageId!), l => { lock (text) text.AppendLine(l); }, token);
                if (ParseShow(text.ToString()) is { } info)
                {
                    found[app.PackageId!] = Cache.Find(app.PackageId!, info.Sha256) is { } kept
                        ? info with { Size = new FileInfo(kept).Length, Served = Path.GetExtension(kept) }
                        : await AskAsync(info, token);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { } // "winget download" gets its chance later
            done(Interlocked.Increment(ref count));
        });
        return found;
    }

    private static string ServedExtension(HttpResponseMessage r)
    {
        var named = Path.GetExtension(r.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "").ToLowerInvariant();
        return named.Length > 1 ? named : InstallerInfo.ExtensionOf(r.RequestMessage?.RequestUri?.ToString());
    }

    /// <summary>Size and file type from the server, without downloading. No answer = the info as it was.</summary>
    private async Task<InstallerInfo> AskAsync(InstallerInfo info, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var ask = new HttpRequestMessage(HttpMethod.Head, info.Url);
            using var r = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return r.IsSuccessStatusCode ? info with { Size = r.Content.Headers.ContentLength ?? 0, Served = ServedExtension(r) } : info;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { return info; }
    }

    /// <summary>
    /// Brings the installer into the cache and returns its path. <paramref name="progress"/> gets the bytes that are there and
    /// the size. InvalidDataException: the server has another file than winget expects (winget would refuse it as well).
    /// </summary>
    public async Task<string> DownloadAsync(string id, InstallerInfo info, Action<long, long> progress, CancellationToken ct)
    {
        var part = Cache.PartFile(id, info.Sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var (sum, ext, resumed) = await FetchAsync(info, part, progress, ct);
                if (sum == info.Sha256) return Cache.Keep(part, id, info.Sha256, ext);
                SetupCache.TryDelete(part);
                // A continued file may have been put together from two different ones: once more from the start.
                if (!resumed || attempt >= Tries) throw new InvalidDataException("checksum");
            }
            catch (Exception e) when (attempt < Tries && (e is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } or HttpIOException
                || (e is OperationCanceledException && !ct.IsCancellationRequested)))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    private async Task<(string Sum, string Ext, bool Resumed)> FetchAsync(InstallerInfo info, string part, Action<long, long> progress, CancellationToken ct)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(Silence);
        await using var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 0, true);
        using var ask = new HttpRequestMessage(HttpMethod.Get, info.Url);
        if (file.Length > 0) ask.Headers.Range = new RangeHeaderValue(file.Length, null);
        using var r = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, silence.Token);
        bool resumed = r.StatusCode == HttpStatusCode.PartialContent && r.Content.Headers.ContentRange?.From == file.Length;
        bool whole = r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && file.Length > 0; // only the last step was missing
        if (!whole) r.EnsureSuccessStatusCode();
        if (r.StatusCode == HttpStatusCode.PartialContent && !resumed) throw new NotSupportedException("range");
        if (!whole && r.Content.Headers.ContentType?.MediaType == "text/html") throw new NotSupportedException("web page");

        var ext = new[] { info.Extension, ServedExtension(r), InstallerInfo.ExtensionOf(r.RequestMessage?.RequestUri?.ToString()) }.FirstOrDefault(SetupFinder.IsSetupFile) ?? throw new NotSupportedException("file type");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 18];
        long at = 0;
        int n;
        if (resumed || whole)
            while ((n = await file.ReadAsync(buffer, ct)) > 0) { hash.AppendData(buffer, 0, n); at += n; }
        else file.SetLength(0);
        if (!whole)
        {
            long size = r.Content.Headers.ContentLength is { } rest ? at + rest : info.Size;
            progress(at, size);
            await using var body = await r.Content.ReadAsStreamAsync(ct);
            while (true)
            {
                silence.CancelAfter(Silence);
                n = await body.ReadAsync(buffer, silence.Token);
                if (n == 0) break;
                hash.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), ct);
                at += n;
                progress(at, size);
            }
        }
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), ext, resumed || whole);
    }

    /// <summary>Copies a kept installer and checks it on the way. False: the kept file was damaged and is gone.</summary>
    public static async Task<bool> CopyCheckedAsync(string source, string dest, string sha, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool same = false;
        try
        {
            await using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 0, true))
            await using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, true))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            same = Convert.ToHexStringLower(hash.GetHashAndReset()) == sha;
        }
        finally { if (!same) SetupCache.TryDelete(dest); }
        if (same) SetupCache.Touch(source);
        else SetupCache.TryDelete(source);
        return same;
    }
}

public enum CollectStage { Checking, Copying, Downloading, Zipping }

/// <summary>Where the package stands. Bytes count everything that goes into it; Speed (bytes per second) only what is downloaded.</summary>
public sealed record CollectStatus(CollectStage Stage, int Done, int Total, string Name, long FileBytes, long FileSize, long Bytes, long TotalBytes, double Speed)
{
    public TimeSpan? Left => Stage == CollectStage.Downloading && Speed > 1000 && TotalBytes > Bytes ? TimeSpan.FromSeconds((TotalBytes - Bytes) / Speed) : null;
}

/// <summary>Bytes per second over the last few seconds.</summary>
internal sealed class SpeedWindow
{
    private readonly Queue<(long Ms, long Bytes)> _points = new();

    public double Add(long ms, long bytes)
    {
        _points.Enqueue((ms, bytes));
        while (_points.Count > 2 && ms - _points.Peek().Ms > 8000) _points.Dequeue();
        var (from, had) = _points.Peek();
        return ms - from >= 500 ? (bytes - had) * 1000.0 / (ms - from) : 0;
    }
}
