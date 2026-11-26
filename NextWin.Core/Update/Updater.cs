using System.Security.Cryptography;
using System.Text.Json;

namespace NextWin.Core.Update;

/// <summary>A newer release on GitHub: its version, the exe to download and the SHA-256 it must have.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl, string Sha256, long Size, string PageUrl);

/// <summary>Downloads text and files over HTTPS; swapped for a fake in tests.</summary>
public interface IUpdateHttp
{
    Task<string> GetStringAsync(string url, CancellationToken ct);
    /// <summary>Saves <paramref name="url"/> to <paramref name="path"/>; <paramref name="progress"/> gets 0..1 when the size is known.</summary>
    Task DownloadAsync(string url, string path, IProgress<double>? progress, CancellationToken ct);
}

/// <summary>
/// Update check against the GitHub "latest release" of AcarPlus/nextwin. The release must carry <see cref="AssetName"/>
/// with a SHA-256: GitHub's asset <c>digest</c> ("sha256:…") or a <c>NextWin.exe.sha256</c> asset next to it. Without one
/// the release is ignored (nothing unverified is ever run).
/// </summary>
public sealed class UpdateChecker
{
    public const string Repo = "AcarPlus/nextwin";
    public const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string AssetName = "NextWin.exe";
    public const string HashAssetName = AssetName + ".sha256";

    private readonly IUpdateHttp _http;

    public UpdateChecker(IUpdateHttp http) => _http = http;

    /// <summary>"v1.2.0" / "1.2" / "1.2.0+abc" → 1.2.0; null when it is not a version.</summary>
    public static Version? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>The newer release, or null when there is none (or it cannot be verified). Network errors propagate.</summary>
    public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken ct)
    {
        var json = await _http.GetStringAsync(LatestApi, ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
        var tag = Str(root, "tag_name");
        var version = ParseVersion(tag);
        var cur = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        if (version is null || version <= cur) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        string? url = null, sha = null, hashUrl = null;
        long size = 0;
        foreach (var a in assets.EnumerateArray())
        {
            var name = Str(a, "name");
            if (string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase))
            {
                url = Str(a, "browser_download_url");
                size = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : 0;
                var digest = Str(a, "digest");
                if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = digest[7..];
            }
            else if (string.Equals(name, HashAssetName, StringComparison.OrdinalIgnoreCase))
                hashUrl = Str(a, "browser_download_url");
        }
        if (!IsGitHubUrl(url)) return null;
        if (sha == null && IsGitHubUrl(hashUrl))
            sha = ReadHash(await _http.GetStringAsync(hashUrl!, ct));
        if (sha == null || !IsSha256(sha)) return null;
        return new UpdateInfo(version, tag!, url!, sha.ToLowerInvariant(), size,
            Str(root, "html_url") ?? $"https://github.com/{Repo}/releases/latest");
    }

    /// <summary>First 64-hex token of a "&lt;hash&gt;  NextWin.exe" line.</summary>
    public static string? ReadHash(string text)
    {
        var tok = text.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return tok != null && IsSha256(tok) ? tok.ToLowerInvariant() : null;
    }

    public static bool IsSha256(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);

    /// <summary>Only GitHub's own HTTPS hosts are ever downloaded from.</summary>
    public static bool IsGitHubUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         u.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
         u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Downloads the update next to nothing important (a temp folder) and checks its SHA-256; returns the file.</summary>
    public async Task<string> DownloadAsync(UpdateInfo info, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, AssetName);
        if (File.Exists(path)) File.Delete(path);
        await _http.DownloadAsync(info.DownloadUrl, path, progress, ct);
        var actual = await HashFileAsync(path, ct);
        if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(path); } catch { /* best effort */ }
            throw new InvalidDataException("sha256-mismatch");
        }
        return path;
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
    }
}

/// <summary>
/// Swaps the running single-file exe for the downloaded one: a running exe can be renamed but not overwritten, so the
/// current file becomes "*.old" and the new one takes its name. Leftover "*.old" files are removed on the next start.
/// </summary>
public static class ExeSwap
{
    public static string OldPath(string exe) => exe + ".old";

    public static void Replace(string currentExe, string newExe)
    {
        var old = OldPath(currentExe);
        if (File.Exists(old)) File.Delete(old);
        File.Move(currentExe, old);
        try { File.Move(newExe, currentExe); }
        catch
        {
            // Put the working exe back so nextwin still starts.
            File.Move(old, currentExe);
            throw;
        }
    }

    public static void CleanupOld(string currentExe)
    {
        try { var old = OldPath(currentExe); if (File.Exists(old)) File.Delete(old); }
        catch { /* the old process may still be exiting; next start tries again */ }
    }
}

/// <summary>Real HTTPS client (GitHub asks for a User-Agent).</summary>
public sealed class GitHubHttp : IUpdateHttp, IDisposable
{
    private readonly HttpClient _c;

    public GitHubHttp(string version)
    {
        _c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _c.DefaultRequestHeaders.UserAgent.ParseAdd($"nextwin/{version}");
        _c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        return await _c.GetStringAsync(url, cts.Token);
    }

    public async Task DownloadAsync(string url, string path, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await _c.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(path);
        var buf = new byte[81920];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total is > 0) progress?.Report((double)done / total.Value);
        }
    }

    public void Dispose() => _c.Dispose();
}
