using System.Security.Cryptography;
using System.Text;
using NextWin.Core.Update;

namespace NextWin.Tests;

/// <summary>Update check and exe swap with a fake HTTP client and temp files; nothing is fetched from the internet.</summary>
public class UpdaterTests
{
    private sealed class FakeHttp : IUpdateHttp
    {
        public Dictionary<string, string> Text { get; } = new();
        public Dictionary<string, byte[]> Files { get; } = new();
        public List<string> Requests { get; } = new();

        public Task<string> GetStringAsync(string url, CancellationToken ct)
        {
            Requests.Add(url);
            return Text.TryGetValue(url, out var t) ? Task.FromResult(t) : throw new HttpRequestException("404 " + url);
        }

        public Task DownloadAsync(string url, string path, IProgress<double>? progress, CancellationToken ct)
        {
            Requests.Add(url);
            File.WriteAllBytes(path, Files[url]);
            progress?.Report(1);
            return Task.CompletedTask;
        }
    }

    private const string ExeUrl = "https://github.com/AcarPlus/nextwin/releases/download/v1.2.0/NextWin.exe";
    private const string HashUrl = "https://github.com/AcarPlus/nextwin/releases/download/v1.2.0/NextWin.exe.sha256";
    private static readonly byte[] Payload = Encoding.ASCII.GetBytes("new nextwin build");
    private static readonly string PayloadSha = Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();

    private static string Release(string tag = "v1.2.0", string? digest = "default", bool hashAsset = false,
        string url = ExeUrl, bool prerelease = false)
    {
        var d = digest == "default" ? $"\"digest\": \"sha256:{PayloadSha}\"," : digest == null ? "" : $"\"digest\": \"{digest}\",";
        var extra = hashAsset ? $",{{ \"name\": \"NextWin.exe.sha256\", \"browser_download_url\": \"{HashUrl}\" }}" : "";
        return $$"""
        { "tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/AcarPlus/nextwin/releases/tag/{{tag}}",
          "assets": [ { "name": "NextWin.exe", "size": 17, {{d}} "browser_download_url": "{{url}}" }{{extra}} ] }
        """;
    }

    private static FakeHttp Http(string release)
    {
        var h = new FakeHttp();
        h.Text[UpdateChecker.LatestApi] = release;
        h.Files[ExeUrl] = Payload;
        return h;
    }

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1", "2.0.1")]
    [InlineData("1.0.0+cb0ed30", "1.0.0")]
    [InlineData("1.3.0-beta", "1.3.0")]
    public void Versions_parse(string text, string expected) => Assert.Equal(Version.Parse(expected), UpdateChecker.ParseVersion(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void Non_versions_are_null(string? text) => Assert.Null(UpdateChecker.ParseVersion(text));

    [Fact]
    public async Task Newer_release_with_digest_is_offered()
    {
        var info = await new UpdateChecker(Http(Release())).CheckAsync(new Version(1, 0, 0), CancellationToken.None);
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 2, 0), info!.Version);
        Assert.Equal(ExeUrl, info.DownloadUrl);
        Assert.Equal(PayloadSha, info.Sha256);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("v0.9.9")]
    public async Task Same_or_older_release_is_not_offered(string tag) =>
        Assert.Null(await new UpdateChecker(Http(Release(tag))).CheckAsync(new Version(1, 0, 0, 0), CancellationToken.None));

    [Fact]
    public async Task Prerelease_is_not_offered() =>
        Assert.Null(await new UpdateChecker(Http(Release(prerelease: true))).CheckAsync(new Version(1, 0, 0), CancellationToken.None));

    [Fact]
    public async Task Hash_asset_is_used_when_there_is_no_digest()
    {
        var h = Http(Release(digest: null, hashAsset: true));
        h.Text[HashUrl] = PayloadSha.ToUpperInvariant() + " *NextWin.exe\n";
        var info = await new UpdateChecker(h).CheckAsync(new Version(1, 0, 0), CancellationToken.None);
        Assert.Equal(PayloadSha, info!.Sha256);
    }

    [Fact]
    public async Task Release_without_any_hash_is_ignored() =>
        Assert.Null(await new UpdateChecker(Http(Release(digest: null))).CheckAsync(new Version(1, 0, 0), CancellationToken.None));

    [Fact]
    public async Task Download_from_outside_GitHub_is_ignored() =>
        Assert.Null(await new UpdateChecker(Http(Release(url: "https://example.com/NextWin.exe"))).CheckAsync(new Version(1, 0, 0), CancellationToken.None));

    [Fact]
    public async Task Download_checks_the_hash()
    {
        using var dir = new TempDir();
        var h = Http(Release());
        var checker = new UpdateChecker(h);
        var info = (await checker.CheckAsync(new Version(1, 0, 0), CancellationToken.None))!;
        var path = await checker.DownloadAsync(info, dir.Path, null, CancellationToken.None);
        Assert.Equal(Payload, File.ReadAllBytes(path));

        h.Files[ExeUrl] = Encoding.ASCII.GetBytes("tampered");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => checker.DownloadAsync(info, dir.Path, null, CancellationToken.None));
        Assert.Equal("sha256-mismatch", ex.Message);
        Assert.False(File.Exists(Path.Combine(dir.Path, UpdateChecker.AssetName)));
    }

    [Fact]
    public void Swap_renames_the_running_exe_and_cleans_up_later()
    {
        using var dir = new TempDir();
        var exe = dir.File("NextWin.exe");
        var fresh = dir.File("new.exe");
        File.WriteAllText(exe, "old");
        File.WriteAllText(fresh, "new");
        ExeSwap.Replace(exe, fresh);
        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(ExeSwap.OldPath(exe)));
        Assert.False(File.Exists(fresh));
        ExeSwap.CleanupOld(exe);
        Assert.False(File.Exists(ExeSwap.OldPath(exe)));
    }

    [Fact]
    public void Failed_swap_puts_the_old_exe_back()
    {
        using var dir = new TempDir();
        var exe = dir.File("NextWin.exe");
        File.WriteAllText(exe, "old");
        Assert.ThrowsAny<IOException>(() => ExeSwap.Replace(exe, dir.File("missing.exe")));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    // ---- the top-bar button ----

    [Fact]
    public async Task Button_says_up_to_date_after_a_manual_check_and_stays_quiet_on_start()
    {
        var vm = new NextWin.ViewModels.UpdateViewModel(new UpdateChecker(Http(Release("v1.0.0"))), new Version(1, 0, 0), () => null, _ => { });
        await vm.CheckOnStartAsync();
        Assert.Equal(NextWin.ViewModels.UpdateState.Idle, vm.State);
        await vm.CheckAsync(manual: true);
        Assert.Equal(NextWin.ViewModels.UpdateState.UpToDate, vm.State);
    }

    [Fact]
    public async Task Network_error_is_silent_on_start_and_shown_on_click()
    {
        var vm = new NextWin.ViewModels.UpdateViewModel(new UpdateChecker(new FakeHttp()), new Version(1, 0, 0), () => null, _ => { });
        await vm.CheckOnStartAsync();
        Assert.Equal(NextWin.ViewModels.UpdateState.Idle, vm.State);
        await vm.CheckAsync(manual: true);
        Assert.Equal(NextWin.ViewModels.UpdateState.Failed, vm.State);
    }

    [Fact]
    public async Task Apply_downloads_swaps_and_restarts()
    {
        using var dir = new TempDir();
        var exe = dir.File("NextWin.exe");
        File.WriteAllText(exe, "old");
        string? restarted = null;
        var vm = new NextWin.ViewModels.UpdateViewModel(new UpdateChecker(Http(Release())), new Version(1, 0, 0), () => exe, p => restarted = p);
        await vm.CheckOnStartAsync();
        Assert.True(vm.IsAvailable);
        Assert.Contains("1.2.0", vm.Label);
        await vm.ApplyAsync();
        Assert.Equal(exe, restarted);
        Assert.Equal(Payload, File.ReadAllBytes(exe));
        Assert.Equal("old", File.ReadAllText(ExeSwap.OldPath(exe)));
    }

    [Fact]
    public async Task Apply_refuses_when_not_running_as_the_exe()
    {
        bool restarted = false;
        var vm = new NextWin.ViewModels.UpdateViewModel(new UpdateChecker(Http(Release())), new Version(1, 0, 0),
            () => @"C:\Program Files\dotnet\dotnet.exe", _ => restarted = true);
        await vm.CheckOnStartAsync();
        await vm.ApplyAsync();
        Assert.Equal(NextWin.ViewModels.UpdateState.Failed, vm.State);
        Assert.False(restarted);
    }
}
