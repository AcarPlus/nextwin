using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NextWin.Core.Apps;

namespace NextWin.Core.Backup;

// The record keeps the earlier stand-alone tool's JSON names, so either one reads the other's file.

public sealed class DevTools
{
    [JsonPropertyName("git")] public string? Git { get; set; }
    [JsonPropertyName("node")] public string? Node { get; set; }
    [JsonPropertyName("dotnet")] public List<string>? DotNet { get; set; }
    [JsonPropertyName("java")] public string? Java { get; set; }
}

/// <summary>A Python installed on the PC and the packages installed into it globally.</summary>
public sealed class GlobalPython
{
    [JsonPropertyName("surum")] public string Version { get; set; } = "";
    [JsonPropertyName("surum_tam")] public string FullVersion { get; set; } = "";
    [JsonPropertyName("magaza")] public bool Store { get; set; }
    [JsonPropertyName("paketler")] public List<string> Packages { get; set; } = new();
}

/// <summary>A project's virtual environment: its Python version and requirements lines.</summary>
public sealed class VenvInfo
{
    [JsonPropertyName("python")] public string Python { get; set; } = "";
    [JsonPropertyName("python_tam")] public string FullVersion { get; set; } = "";
    [JsonPropertyName("paketler")] public List<string> Packages { get; set; } = new();
}

/// <summary>
/// How to rebuild what the backup skips: tool versions, global Python packages, each .venv's Python + packages, the
/// folders that need npm install. Written next to the backup on every run, read on the new PC.
/// </summary>
public sealed class DevEnvRecord
{
    [JsonPropertyName("kaynak")] public string Source { get; set; } = "";
    [JsonPropertyName("araclar")] public DevTools Tools { get; set; } = new();
    [JsonPropertyName("pythonlar")] public List<GlobalPython> Pythons { get; set; } = new();
    [JsonPropertyName("venvler")] public Dictionary<string, VenvInfo> Venvs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("node_projeleri")] public List<string> NodeProjects { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static DevEnvRecord? TryParse(string json)
    {
        try
        {
            var r = JsonSerializer.Deserialize<DevEnvRecord>(json);
            if (r == null) return null;
            r.Venvs = new Dictionary<string, VenvInfo>(r.Venvs ?? new(), StringComparer.OrdinalIgnoreCase);
            r.Pythons ??= new(); r.NodeProjects ??= new(); r.Tools ??= new();
            return r;
        }
        catch (JsonException) { return null; }
    }

    public static DevEnvRecord? TryLoad(string path)
    {
        try { return File.Exists(path) ? TryParse(File.ReadAllText(path)) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>Writes only when the content changed.</summary>
    public void Save(string path)
    {
        var json = ToJson();
        try { if (File.Exists(path) && File.ReadAllText(path) == json) return; }
        catch (IOException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }
}

/// <summary>Builds the record on the PC being backed up (reads files; runs version queries only).</summary>
public sealed class DevEnvCollector
{
    private readonly IProcessRunner _runner;
    public DevEnvCollector(IProcessRunner runner) => _runner = runner;

    public async Task<DevEnvRecord> CollectAsync(string sourceRoot, SourceScan scan, CancellationToken ct)
    {
        var rec = new DevEnvRecord { Source = sourceRoot, NodeProjects = scan.NodeProjects.ToList() };
        foreach (var rel in scan.Venvs)
            if (ReadVenv(Path.Combine(sourceRoot, rel)) is { } v) rec.Venvs[rel] = v;
        rec.Tools = await ToolsAsync(_runner, ct);
        rec.Pythons = await GlobalPythonsAsync(ct);
        return rec;
    }

    /// <summary>Requirements lines for the packages in a site-packages folder (from *.dist-info; pip is not needed).</summary>
    public static List<string> ReadPackages(string sitePackages)
    {
        var lines = new List<string>();
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(sitePackages, "*.dist-info").OrderBy(d => d, StringComparer.Ordinal).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return lines; }
        foreach (var d in dirs)
        {
            string? name = null, version = null;
            try
            {
                foreach (var line in File.ReadLines(Path.Combine(d, "METADATA")))
                {
                    if (line.Length == 0) break;
                    if (line.StartsWith("Name:")) name = line[5..].Trim();
                    else if (line.StartsWith("Version:")) version = line[8..].Trim();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version)) continue;
            var entry = $"{name}=={version}";
            var direct = Path.Combine(d, "direct_url.json");
            if (File.Exists(direct))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(direct));
                    var root = doc.RootElement;
                    var url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                    if (root.TryGetProperty("dir_info", out var di) && di.TryGetProperty("editable", out var ed) && ed.ValueKind == JsonValueKind.True)
                        entry = "-e " + (url.StartsWith("file:///") ? url[8..] : url).Replace('/', '\\');
                    else if (root.TryGetProperty("vcs_info", out var vcs))
                    {
                        var kind = vcs.TryGetProperty("vcs", out var k) ? k.GetString() : "git";
                        var commit = vcs.TryGetProperty("commit_id", out var c) ? c.GetString() : "";
                        entry = $"{name} @ {kind}+{url}@{commit}";
                    }
                }
                catch (Exception e) when (e is IOException or JsonException) { }
            }
            lines.Add(entry);
        }
        return lines;
    }

    private static readonly Regex LocalBuild = new(@"\+(cu\d+|cpu|rocm[\d.]+)$", RegexOptions.IgnoreCase);

    /// <summary>"--extra-index-url" lines for PyTorch builds such as torch==2.7.0+cu128.</summary>
    public static List<string> ExtraIndexLines(IEnumerable<string> packages) =>
        packages.Select(p => LocalBuild.Match(p)).Where(m => m.Success)
            .Select(m => "--extra-index-url https://download.pytorch.org/whl/" + m.Groups[1].Value.ToLowerInvariant())
            .Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();

    public static VenvInfo? ReadVenv(string venvDir)
    {
        string version = "";
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(venvDir, "pyvenv.cfg")))
            {
                var i = line.IndexOf('=');
                if (i < 0) continue;
                var key = line[..i].Trim();
                if (key is "version" or "version_info") version = line[(i + 1)..].Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var packages = ReadPackages(Path.Combine(venvDir, "Lib", "site-packages"))
            .Where(p => !p.StartsWith("pip==", StringComparison.OrdinalIgnoreCase)).ToList();
        return new VenvInfo { Python = MajorMinor(version), FullVersion = version, Packages = ExtraIndexLines(packages).Concat(packages).ToList() };
    }

    public static string MajorMinor(string version) => string.Join('.', version.Split('.').Take(2));

    /// <summary>Output lines of a command, or null when it does not run or fails.</summary>
    public static async Task<List<string>?> OutputAsync(IProcessRunner runner, string file, string args, CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            int code = await runner.RunAsync(file, args, l => { lock (lines) lines.Add(l); }, timeout.Token);
            return code == 0 ? lines : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    public static async Task<DevTools> ToolsAsync(IProcessRunner runner, CancellationToken ct)
    {
        static string? First(List<string>? l) => l?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
        var sdks = await OutputAsync(runner, "dotnet", "--list-sdks", ct);
        return new DevTools
        {
            Git = First(await OutputAsync(runner, "git", "--version", ct)),
            Node = First(await OutputAsync(runner, "node", "--version", ct)),
            DotNet = sdks?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().Split(' ')[0]).Distinct().OrderBy(s => s).ToList() is { Count: > 0 } d ? d : null,
            Java = First(await OutputAsync(runner, "java", "-version", ct)),
        };
    }

    private static readonly Regex PyPath = new(@"([A-Za-z]:\\.*python\.exe)\s*$", RegexOptions.IgnoreCase);
    private const string SiteScript =
        "\"import sys,site,json;print(json.dumps([sys.version.split()[0],sys.executable,site.getsitepackages(),site.getusersitepackages()]))\"";

    /// <summary>The Pythons the py launcher knows and their global packages.</summary>
    public async Task<List<GlobalPython>> GlobalPythonsAsync(CancellationToken ct)
    {
        var list = new List<GlobalPython>();
        var listed = await OutputAsync(_runner, "py", "-0p", ct) ?? new();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in listed)
        {
            var m = PyPath.Match(line.Trim());
            if (!m.Success) continue;
            var exe = m.Groups[1].Value;
            var info = await SiteInfoAsync(_runner, exe, ct);
            if (info == null || !seen.Add(info.Value.Exe)) continue;
            var packages = info.Value.Sites.Where(s => s.EndsWith("site-packages", StringComparison.OrdinalIgnoreCase))
                .SelectMany(ReadPackages)
                .Where(p => !p.StartsWith("pip==", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("setuptools==", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            list.Add(new GlobalPython
            {
                Version = MajorMinor(info.Value.Version), FullVersion = info.Value.Version,
                Store = exe.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase),
                Packages = ExtraIndexLines(packages).Concat(packages).ToList()
            });
        }
        return list;
    }

    /// <summary>Version, interpreter path and site-packages folders of a Python.</summary>
    public static async Task<(string Version, string Exe, List<string> Sites)?> SiteInfoAsync(IProcessRunner runner, string python, CancellationToken ct)
    {
        var lines = await OutputAsync(runner, python, "-c " + SiteScript, ct);
        var last = lines?.LastOrDefault(l => l.TrimStart().StartsWith('['));
        if (last == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(last);
            var a = doc.RootElement;
            var sites = a[2].EnumerateArray().Select(e => e.GetString() ?? "").ToList();
            sites.Add(a[3].GetString() ?? "");
            return (a[0].GetString() ?? "", a[1].GetString() ?? python, sites);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IndexOutOfRangeException) { return null; }
    }
}
