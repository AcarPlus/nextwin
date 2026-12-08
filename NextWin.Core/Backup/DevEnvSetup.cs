using System.Text.RegularExpressions;
using NextWin.Core.Apps;

namespace NextWin.Core.Backup;

public enum EnvItemKind { Tool, GlobalPackages, Venv, Node }

/// <summary>One thing the record says the projects need, and whether this PC has it.</summary>
public sealed class EnvItem
{
    public EnvItemKind Kind { get; init; }
    /// <summary>winget id (tool), Python version (global packages) or the folder under the source (venv / node).</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Version / package count / folder: shown under the name.</summary>
    public string Detail { get; init; } = "";
    public bool Installed { get; init; }
    /// <summary>False for something nextwin cannot install (Java): shown as a note.</summary>
    public bool CanInstall { get; init; } = true;
    /// <summary>Global packages: how many of the recorded ones are missing (0 when not known yet).</summary>
    public int Missing { get; init; }
    /// <summary>Global packages / venv: how many packages the record lists.</summary>
    public int Count { get; init; }
}

/// <summary>
/// The new-PC side of the environment record: compares it with this PC and installs what is missing (tools with winget,
/// then global packages, virtual environments with pip, node_modules with npm). Nothing runs before the user starts it.
/// </summary>
public sealed class DevEnvSetup
{
    public static readonly IReadOnlyDictionary<string, string> WingetIds = new Dictionary<string, string>
    {
        ["git"] = "Git.Git", ["node"] = "OpenJS.NodeJS.LTS"
    };

    private readonly IProcessRunner _runner;
    private readonly string _tempDir;

    public DevEnvSetup(IProcessRunner runner, string? tempDir = null)
    {
        _runner = runner;
        _tempDir = tempDir ?? Path.Combine(Path.GetTempPath(), "nextwin-env");
    }

    /// <summary>Probe hooks for tests (file checks on the real disk otherwise).</summary>
    public Func<string, bool> FileExists { get; set; } = File.Exists;
    public Func<string, bool> DirExists { get; set; } = Directory.Exists;

    public async Task<List<EnvItem>> PlanAsync(DevEnvRecord rec, string sourceRoot, CancellationToken ct)
    {
        var items = new List<EnvItem>();
        var now = await DevEnvCollector.ToolsAsync(_runner, ct);

        if (rec.Tools.Git != null)
            items.Add(new EnvItem { Kind = EnvItemKind.Tool, Key = WingetIds["git"], Name = "Git", Detail = now.Git ?? rec.Tools.Git, Installed = now.Git != null });
        if (rec.Tools.Node != null)
            items.Add(new EnvItem { Kind = EnvItemKind.Tool, Key = WingetIds["node"], Name = "Node.js", Detail = now.Node ?? rec.Tools.Node, Installed = now.Node != null });
        foreach (var major in (rec.Tools.DotNet ?? new()).Select(s => s.Split('.')[0]).Distinct())
        {
            var have = now.DotNet?.FirstOrDefault(s => s.Split('.')[0] == major);
            items.Add(new EnvItem
            {
                Kind = EnvItemKind.Tool, Key = $"Microsoft.DotNet.SDK.{major}", Name = $".NET {major} SDK",
                Detail = have ?? rec.Tools.DotNet!.First(s => s.Split('.')[0] == major), Installed = have != null
            });
        }
        if (rec.Tools.Java != null && now.Java == null)
            items.Add(new EnvItem { Kind = EnvItemKind.Tool, Name = "Java", Detail = rec.Tools.Java, CanInstall = false });

        var pythons = new Dictionary<string, string?>();
        foreach (var v in rec.Pythons.Select(p => p.Version).Concat(rec.Venvs.Values.Select(v => v.Python))
                     .Where(v => v.Length > 0).Distinct().OrderBy(v => v, VersionOrder))
        {
            var exe = await FindPythonAsync(v, ct);
            pythons[v] = exe;
            items.Add(new EnvItem { Kind = EnvItemKind.Tool, Key = $"Python.Python.{v}", Name = $"Python {v}", Detail = exe ?? "", Installed = exe != null });
        }

        foreach (var g in rec.Pythons.Where(p => p.Packages.Count > 0))
        {
            int missing = PackageNames(g.Packages).Count;
            if (pythons.GetValueOrDefault(g.Version) is { } exe && await DevEnvCollector.SiteInfoAsync(_runner, exe, ct) is { } info)
            {
                var have = info.Sites.Where(s => s.Length > 0).SelectMany(DevEnvCollector.ReadPackages).ToList();
                missing = MissingPackages(g.Packages, have).Count;
            }
            items.Add(new EnvItem
            {
                Kind = EnvItemKind.GlobalPackages, Key = g.Version, Name = $"Python {g.Version}",
                Count = PackageNames(g.Packages).Count, Installed = missing == 0, Missing = missing
            });
        }

        foreach (var (rel, v) in rec.Venvs.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            items.Add(new EnvItem
            {
                Kind = EnvItemKind.Venv, Key = rel, Name = rel, Detail = v.Python, Count = PackageNames(v.Packages).Count,
                Installed = FileExists(Path.Combine(sourceRoot, rel, "pyvenv.cfg"))
            });

        foreach (var rel in rec.NodeProjects.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
            items.Add(new EnvItem
            {
                Kind = EnvItemKind.Node, Key = rel, Name = rel.Length == 0 ? "." : rel,
                Detail = FileExists(Path.Combine(sourceRoot, rel, "package-lock.json")) ? "npm ci" : "npm install",
                Installed = DirExists(Path.Combine(sourceRoot, rel, "node_modules"))
            });
        return items;
    }

    /// <summary>
    /// Installs the given items in a safe order (tools first, then the rest with the refreshed PATH); a failure does not
    /// stop the others.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<EnvItem> items, DevEnvRecord rec, string sourceRoot,
        Action<EnvItem, RestoreStatus> onStatus, Action<string> onLine, CancellationToken ct)
    {
        var ordered = items.Where(i => i.CanInstall).OrderBy(i => i.Kind).ToList();
        foreach (var i in ordered) onStatus(i, RestoreStatus.Pending);
        Environment.SetEnvironmentVariable("PYTHONUTF8", "1");
        bool toolsInstalled = false;
        try
        {
            foreach (var item in ordered)
            {
                if (ct.IsCancellationRequested) { onStatus(item, RestoreStatus.Cancelled); continue; }
                if (item.Kind != EnvItemKind.Tool && toolsInstalled) { RefreshPath(); toolsInstalled = false; }
                onStatus(item, RestoreStatus.Running);
                RestoreStatus status;
                try
                {
                    status = item.Kind switch
                    {
                        EnvItemKind.Tool => await InstallToolAsync(item, onLine, ct),
                        EnvItemKind.GlobalPackages => await GlobalAsync(item, rec, onLine, ct),
                        EnvItemKind.Venv => await VenvAsync(item, rec, sourceRoot, onLine, ct),
                        _ => await NodeAsync(item, sourceRoot, onLine, ct),
                    };
                }
                catch (OperationCanceledException) { status = RestoreStatus.Cancelled; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    onLine("! " + e.Message);
                    status = RestoreStatus.Failed;
                }
                if (item.Kind == EnvItemKind.Tool && status == RestoreStatus.Installed) toolsInstalled = true;
                onStatus(item, status);
            }
        }
        finally
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { /* best effort */ }
        }
    }

    private async Task<int> RunAsync(string file, string args, Action<string> onLine, CancellationToken ct)
    {
        onLine($"> {file} {args}");
        return await _runner.RunAsync(file, args, onLine, ct);
    }

    private async Task<RestoreStatus> InstallToolAsync(EnvItem item, Action<string> onLine, CancellationToken ct)
    {
        if (!AppRules.IsSafePackageId(item.Key)) return RestoreStatus.Failed;
        int code = await RunAsync("winget", $"install --id {item.Key} --exact --source winget --silent " +
            "--accept-package-agreements --accept-source-agreements --disable-interactivity", onLine, ct);
        return RestorePlanner.Interpret(code);
    }

    private async Task<RestoreStatus> GlobalAsync(EnvItem item, DevEnvRecord rec, Action<string> onLine, CancellationToken ct)
    {
        var g = rec.Pythons.First(p => p.Version == item.Key);
        var exe = await FindPythonAsync(g.Version, ct);
        if (exe == null) { onLine($"! Python {g.Version}?"); return RestoreStatus.Failed; }
        var req = Requirements("global-" + g.Version, g.Packages, onLine);
        return await RunAsync(exe, $"-m pip install --disable-pip-version-check -r \"{req}\"", onLine, ct) == 0
            ? RestoreStatus.Installed : RestoreStatus.Failed;
    }

    private async Task<RestoreStatus> VenvAsync(EnvItem item, DevEnvRecord rec, string root, Action<string> onLine, CancellationToken ct)
    {
        var v = rec.Venvs[item.Key];
        var exe = await FindPythonAsync(v.Python, ct);
        if (exe == null) { onLine($"! Python {v.Python}?"); return RestoreStatus.Failed; }
        var dir = Path.Combine(root, item.Key);
        if (await RunAsync(exe, $"-m venv \"{dir}\"", onLine, ct) != 0) return RestoreStatus.Failed;
        var vpy = Path.Combine(dir, "Scripts", "python.exe");
        await RunAsync(vpy, "-m pip install -q --disable-pip-version-check --upgrade pip", onLine, ct);
        var req = Requirements(item.Key, v.Packages, onLine);
        return await RunAsync(vpy, $"-m pip install --disable-pip-version-check -r \"{req}\"", onLine, ct) == 0
            ? RestoreStatus.Installed : RestoreStatus.Failed;
    }

    private async Task<RestoreStatus> NodeAsync(EnvItem item, string root, Action<string> onLine, CancellationToken ct)
    {
        var dir = Path.Combine(root, item.Key);
        var verb = FileExists(Path.Combine(dir, "package-lock.json")) ? "ci" : "install";
        // npm is a .cmd script: cmd finds it on the refreshed PATH.
        return await RunAsync("cmd.exe", $"/d /c npm {verb} --prefix \"{dir}\"", onLine, ct) == 0
            ? RestoreStatus.Installed : RestoreStatus.Failed;
    }

    /// <summary>Writes a requirements file; "-e" lines whose folder is not on this PC are left out (they would fail pip).</summary>
    private string Requirements(string name, IEnumerable<string> lines, Action<string> onLine)
    {
        Directory.CreateDirectory(_tempDir);
        var keep = new List<string>();
        foreach (var l in lines)
        {
            if (l.StartsWith("-e ") && !DirExists(l[3..].Trim())) { onLine("  skip " + l); continue; }
            keep.Add(l);
        }
        var path = Path.Combine(_tempDir, Regex.Replace(name, @"[^\w.-]+", "_") + ".txt");
        File.WriteAllText(path, string.Join("\n", keep) + "\n");
        return path;
    }

    /// <summary>The python.exe of a version: the py launcher first, then the usual install folders.</summary>
    public async Task<string?> FindPythonAsync(string version, CancellationToken ct)
    {
        var lines = await DevEnvCollector.OutputAsync(_runner, "py", $"-{version} -c \"import sys;print(sys.executable)\"", ct);
        if (lines?.LastOrDefault(l => l.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) is { } exe) return exe.Trim();
        foreach (var p in PythonCandidates(version))
            if (FileExists(p)) return p;
        return null;
    }

    /// <summary>Where the python.org installer puts a version (for when the py launcher does not know it yet).</summary>
    public Func<string, IEnumerable<string>> PythonCandidates { get; set; } = version =>
    {
        var digits = version.Replace(".", "");
        return new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Python" + digits, "python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Python" + digits, "python.exe"),
        };
    };

    /// <summary>Re-reads PATH from the registry so tools winget just installed are found.</summary>
    public static void RefreshPath()
    {
        var parts = new List<string>();
        foreach (var target in new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User })
            if (Environment.GetEnvironmentVariable("Path", target) is { } p) parts.AddRange(p.Split(';', StringSplitOptions.RemoveEmptyEntries));
        if (parts.Count == 0) return;
        var old = (Environment.GetEnvironmentVariable("Path") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var merged = parts.Select(Environment.ExpandEnvironmentVariables).Concat(old)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        Environment.SetEnvironmentVariable("Path", string.Join(';', merged));
    }

    private static readonly IComparer<string> VersionOrder = Comparer<string>.Create((a, b) =>
    {
        var x = a.Split('.'); var y = b.Split('.');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int m = i < x.Length && int.TryParse(x[i], out var p) ? p : 0, n = i < y.Length && int.TryParse(y[i], out var q) ? q : 0;
            if (m != n) return m.CompareTo(n);
        }
        return 0;
    });

    /// <summary>Package names of requirement lines (index options and editable folders are not packages).</summary>
    public static List<string> PackageNames(IEnumerable<string> lines) =>
        lines.Where(l => !l.StartsWith("--") && !l.StartsWith("-e "))
            .Select(NameOf).Where(n => n.Length > 0).ToList();

    public static List<string> MissingPackages(IEnumerable<string> wanted, IEnumerable<string> installed)
    {
        var have = new HashSet<string>(installed.Select(NameOf), StringComparer.OrdinalIgnoreCase);
        return PackageNames(wanted).Where(n => !have.Contains(n)).ToList();
    }

    /// <summary>"Foo_Bar==1.0" / "foo-bar @ git+..." → "foo-bar" (pip treats _ . - alike).</summary>
    public static string NameOf(string line)
    {
        var s = line.StartsWith("-e ") ? "" : line;
        var end = s.IndexOfAny(new[] { '=', '@', '<', '>', '!', '~', ' ', ';', '[' });
        var name = (end < 0 ? s : s[..end]).Trim();
        return Regex.Replace(name, @"[-_.]+", "-").ToLowerInvariant();
    }
}
