using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using NextWin.Core.Apps;

namespace NextWin.Tests;

/// <summary>Downloading winget installers with progress, keeping them for the next package, and the uncompressed zip.</summary>
public class SetupDownloadTests
{
    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    private static byte[] Data(int size, int seed = 1)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static string Show(string id, string url, string sha, string version = "1.2.3") =>
        $"\r   - \r\\\r{id} adlı paket bulundu [{id}]\r\nSürüm: {version}\r\nYayımcı: X\r\nNotlar:\r\n  other-file.zip: {new string('b', 64)}\r\nAna sayfa: https://example.com/\r\nYükleyici:\r\n" +
        $"  Yükleyici Türü: exe\r\n  Yükleyici URL'si: {url}\r\n  Yükleyici SHA256: {sha.ToUpperInvariant()}\r\n  Yayın Tarihi: 2026-11-07\r\n";

    /// <summary>A server with files; it can break a download after some bytes.</summary>
    internal sealed class Server : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = new();
        public List<string> Asked { get; } = new();
        public int BreakAfter { get; set; } = -1;
        public bool Html { get; set; }
        public string? FileName { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage ask, CancellationToken ct)
        {
            long from = ask.Headers.Range?.Ranges.First().From ?? 0;
            if (ask.Method == HttpMethod.Get) Asked.Add(ask.RequestUri + "@" + from);
            var r = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = ask };
            if (!Files.TryGetValue(ask.RequestUri!.ToString(), out var all)) { r.StatusCode = HttpStatusCode.NotFound; return Task.FromResult(r); }
            if (from >= all.Length && from > 0) { r.StatusCode = HttpStatusCode.RequestedRangeNotSatisfiable; return Task.FromResult(r); }
            var rest = all[(int)from..];
            if (ask.Method == HttpMethod.Head) r.Content = new ByteArrayContent(Array.Empty<byte>());
            else if (BreakAfter >= 0) { r.Content = new StreamContent(new Breaking(rest, BreakAfter)); BreakAfter = -1; }
            else r.Content = new ByteArrayContent(rest);
            r.Content.Headers.ContentLength = rest.Length;
            if (FileName != null) r.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = FileName };
            if (Html) r.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            if (from > 0) { r.StatusCode = HttpStatusCode.PartialContent; r.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, all.Length - 1, all.Length); }
            return Task.FromResult(r);
        }

        private sealed class Breaking(byte[] data, int after) : MemoryStream(data)
        {
            public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default)
            {
                if (Position >= after) throw new HttpIOException(HttpRequestError.ResponseEnded);
                return base.ReadAsync(b[..Math.Min(b.Length, after - (int)Position)], ct);
            }
        }
    }

    internal sealed class Rig : IDisposable
    {
        public TempDir T { get; } = new();
        public Server Server { get; } = new();
        public FakeProcessRunner Runner { get; }
        public SetupCache Cache { get; }
        public SetupDownloader Downloads { get; }
        public Dictionary<string, string> Shows { get; } = new();
        public Func<string, int> Winget { get; set; } = _ => 1;
        public List<CollectStatus> Told { get; } = new();
        public List<string> Log { get; } = new();

        public Rig()
        {
            Runner = new FakeProcessRunner((_, args, line) =>
            {
                if (!args.StartsWith("show ")) return Winget(args.Split("--download-directory \"")[1].Split('"')[0]);
                if (!Shows.TryGetValue(args.Split("--id \"")[1].Split('"')[0], out var text)) return 1;
                foreach (var l in text.Split("\r\n")) line(l);
                return 0;
            });
            Cache = new SetupCache(T.File("cache"));
            Downloads = new SetupDownloader(Runner, Cache, Server);
        }

        public AppEntry App(string id, byte[] data, string version = "1.2.3", string ext = ".exe")
        {
            var url = $"https://example.com/{id}-{version}{ext}";
            Server.Files[url] = data;
            Shows[id] = Show(id, url, Sha(data), version);
            return new AppEntry { Name = id, Source = AppSource.Winget, PackageId = id };
        }

        public Task<CollectResult> Collect(string folder, params AppEntry[] apps) =>
            SetupCollector.CollectAsync(Array.Empty<SetupPick>(), T.File(folder), false, null, (_, _, _) => { }, Log.Add, CancellationToken.None,
                new CollectExtras(apps, Runner, null, null, Downloads, s => { lock (Told) Told.Add(s); }));

        public int WingetDownloads => Runner.Calls.ToArray().Count(c => c.Contains(" download "));
        public void Dispose() => T.Dispose();
    }

    [Fact]
    public void Show_is_read_in_any_language()
    {
        var sha = new string('a', 64);
        var i = SetupDownloader.ParseShow(Show("Git.Git", "https://example.com/Git-2.exe", sha, "2.56.1"))!;
        Assert.Equal(("https://example.com/Git-2.exe", sha, "2.56.1", ".exe"), (i.Url, i.Sha256, i.Version, i.Extension));
        Assert.Null(SetupDownloader.ParseShow("No package found matching input criteria."));
    }

    [Theory]
    [InlineData("https://x.com/a/setup.msi?x=1.exe", ".msi")]
    [InlineData("https://x.com/download/win32-x64", "")]
    [InlineData("https://x.com/releases/v1.26", "")]
    public void Extension_comes_from_the_path(string url, string ext) => Assert.Equal(ext, new InstallerInfo(url, "", null).Extension);

    [Fact]
    public async Task Second_package_downloads_nothing_again()
    {
        using var r = new Rig();
        var data = Data(700_000);
        var app = r.App("Git.Git", data);
        Assert.Equal(1, (await r.Collect("one", app)).Copied);
        Assert.Equal(data.Length, r.Cache.Size());
        var second = await r.Collect("two", app);
        Assert.Equal(1, second.Copied);
        Assert.Single(r.Server.Asked);
        Assert.Equal(0, r.WingetDownloads);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(r.T.File("two"), "Git.Git_1.2.3.exe")));
        Assert.NotNull(SetupLibrary.TryOpen(r.T.File("two"))!.Find(app));
        Assert.Contains(r.Told, s => s.Stage == CollectStage.Downloading && s.FileSize == data.Length && s.TotalBytes == data.Length);

        // A new version is downloaded; the old file goes.
        var newer = Data(500_000, 2);
        await r.Collect("three", r.App("Git.Git", newer, "1.3.0"));
        Assert.Equal(2, r.Server.Asked.Count);
        Assert.Equal(newer.Length, r.Cache.Size());
    }

    [Fact]
    public async Task Broken_download_goes_on_where_it_stopped()
    {
        using var r = new Rig();
        var data = Data(900_000);
        r.Server.BreakAfter = 600_000;
        var app = r.App("Big.App", data);
        Assert.Equal(1, (await r.Collect("out", app)).Copied);
        Assert.Equal(2, r.Server.Asked.Count);
        Assert.EndsWith("@600000", r.Server.Asked[1]);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(r.T.File("out"), "Big.App_1.2.3.exe")));
    }

    [Fact]
    public async Task Damaged_kept_file_is_downloaded_again()
    {
        using var r = new Rig();
        var data = Data(300_000);
        var app = r.App("Git.Git", data);
        await r.Collect("one", app);
        File.WriteAllBytes(r.Cache.Find("Git.Git", Sha(data))!, Data(300_000, 9));
        Assert.Equal(1, (await r.Collect("two", app)).Copied);
        Assert.Equal(2, r.Server.Asked.Count);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(r.T.File("two"), "Git.Git_1.2.3.exe")));
    }

    [Fact]
    public async Task Wrong_checksum_never_gets_into_the_package()
    {
        using var r = new Rig();
        var app = r.App("Git.Git", Data(1000));
        r.Server.Files["https://example.com/Git.Git-1.2.3.exe"] = Data(1000, 5);
        var result = await r.Collect("out", app);
        Assert.Equal((0, 1), (result.Copied, result.Failed));
        Assert.Equal(0, r.Cache.Size());
        Assert.Empty(Directory.GetFiles(r.T.File("out"), "*.exe"));
    }

    [Theory]
    [InlineData(true)]   // a web page instead of the file
    [InlineData(false)]  // not there
    public async Task Winget_steps_in_and_the_dependency_is_not_taken_for_the_app(bool html)
    {
        using var r = new Rig();
        var app = r.App("Odbc.App", Data(1000), ext: ".msi");
        r.Server.Html = html;
        if (!html) r.Server.Files.Clear();
        r.Winget = dir =>
        {
            Directory.CreateDirectory(Path.Combine(dir, "Dependencies"));
            File.WriteAllBytes(Path.Combine(dir, "Dependencies", "VCRedist.exe"), Data(9000));
            File.WriteAllBytes(Path.Combine(dir, "odbc.msi"), Data(1000));
            return 0;
        };
        Assert.Equal(1, (await r.Collect("out", app)).Copied);
        Assert.Contains("--skip-dependencies", r.Runner.Calls.Single(c => c.Contains(" download ")));
        Assert.True(File.Exists(Path.Combine(r.T.File("out"), "odbc.msi")));
        Assert.False(File.Exists(Path.Combine(r.T.File("out"), "VCRedist.exe")));
    }

    [Fact]
    public async Task File_type_comes_from_the_server_when_the_address_does_not_say()
    {
        using var r = new Rig();
        r.Server.FileName = "Warp_2026.msi";
        Assert.Equal(1, (await r.Collect("out", r.App("Cloudflare.Warp", Data(1000), ext: ""))).Copied);
        Assert.True(File.Exists(Path.Combine(r.T.File("out"), "Cloudflare.Warp_1.2.3.msi")));
    }

    [Theory]
    [InlineData(".zip", null)]
    [InlineData("", "sdk.zip")] // only the server says it
    public async Task Archives_are_not_downloaded_for_nothing(string ext, string? served)
    {
        using var r = new Rig();
        r.Server.FileName = served;
        var result = await r.Collect("out", r.App("Gyan.FFmpeg", Data(1000), ext: ext));
        Assert.Equal(1, result.Failed);
        Assert.Empty(r.Server.Asked);
        Assert.Equal(0, r.WingetDownloads);
    }

    [Fact]
    public async Task Cancelled_download_keeps_its_part_for_the_next_time()
    {
        using var r = new Rig();
        var data = Data(2_000_000);
        r.App("Big.App", data);
        var info = new InstallerInfo("https://example.com/Big.App-1.2.3.exe", Sha(data), "1.2.3");
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            r.Downloads.DownloadAsync("Big.App", info, (at, _) => { if (at >= 1_000_000) stop.Cancel(); }, stop.Token));
        long had = r.Cache.Size();
        Assert.InRange(had, 1, data.Length - 1);
        var file = await r.Downloads.DownloadAsync("Big.App", info, (_, _) => { }, CancellationToken.None);
        Assert.EndsWith("@" + had, r.Server.Asked[^1]);
        Assert.Equal(data, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Zip_is_stored_without_compressing_and_complete()
    {
        using var t = new TempDir();
        var src = t.File("setup.exe");
        var data = new byte[300_000]; // would shrink to nothing if it were compressed
        File.WriteAllBytes(src, data);
        var r = await SetupCollector.CollectAsync(new[] { new SetupPick(new AppEntry { Name = "A" }, src, data.Length) }, t.File("out"), true, "{}",
            (_, _, _) => { }, _ => { }, CancellationToken.None);
        using var zip = ZipFile.OpenRead(r.Output);
        var e = zip.GetEntry("setup.exe")!;
        Assert.True(e.CompressedLength >= data.Length);
        using var body = e.Open();
        using var copy = new MemoryStream();
        body.CopyTo(copy);
        Assert.Equal(data, copy.ToArray());
        Assert.NotNull(zip.GetEntry(SetupManifest.FileName));
    }

    [Fact]
    public void Old_files_are_pruned_and_clear_empties()
    {
        using var t = new TempDir();
        var cache = new SetupCache(t.File("cache"));
        Directory.CreateDirectory(Path.Combine(cache.Root, "A.B"));
        string old = Path.Combine(cache.Root, "A.B", "1.exe"), recent = Path.Combine(cache.Root, "A.B", "2.exe");
        File.WriteAllText(old, "x"); File.WriteAllText(recent, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-100));
        File.SetLastAccessTimeUtc(old, DateTime.UtcNow.AddDays(-100));
        cache.Prune();
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        cache.Clear();
        Assert.Equal(0, cache.Size());
    }
}
