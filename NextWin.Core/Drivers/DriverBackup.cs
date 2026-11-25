using System.Text.RegularExpressions;
using NextWin.Core.Apps;
using NextWin.Core.IO;

namespace NextWin.Core.Drivers;

public sealed record DriverResult(bool Ok, int ExitCode, int Processed, int Total, bool RebootRequired = false, bool NothingToDo = false);

public enum FolderProblem { None, Empty, NotAbsolute, BadCharacters, DriveRoot }

/// <summary>
/// Backs up third-party drivers with "pnputil /export-driver *" and installs them again with
/// "pnputil /add-driver &lt;folder&gt;\*.inf /subdirs /install". Progress is counted from the .inf names pnputil prints,
/// which is the same in every Windows language.
/// </summary>
public sealed partial class DriverBackup
{
    public const string Exe = "pnputil";
    public const int RebootRequired = 3010;
    /// <summary>ERROR_NO_MORE_ITEMS: nothing newer to install / no matching device.</summary>
    public const int NoMoreItems = 259;

    private readonly IProcessRunner _runner;
    private readonly IFileSystem _fs;

    public DriverBackup(IProcessRunner runner, IFileSystem fs)
    {
        _runner = runner;
        _fs = fs;
    }

    public static string EnumArgs => "/enum-drivers";
    public static string ExportArgs(string folder) => $"/export-driver * \"{folder.TrimEnd('\\')}\"";
    public static string AddArgs(string folder) => $"/add-driver \"{Path.Combine(folder.TrimEnd('\\'), "*.inf")}\" /subdirs /install";

    /// <summary>A folder pnputil can use safely: absolute, not a drive root, nothing that breaks the quoted argument.</summary>
    public static FolderProblem Check(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return FolderProblem.Empty;
        var f = folder.Trim();
        if (f.IndexOfAny(new[] { '"', '*', '?', '<', '>', '|' }) >= 0 || f.Any(char.IsControl)) return FolderProblem.BadCharacters;
        if (!Path.IsPathFullyQualified(f)) return FolderProblem.NotAbsolute;
        var root = Path.GetPathRoot(f);
        if (root != null && string.Equals(root.TrimEnd('\\'), f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return FolderProblem.DriveRoot;
        return FolderProblem.None;
    }

    /// <summary>Distinct "oemNN.inf" names in pnputil output (the published names of third-party drivers).</summary>
    public static IEnumerable<string> OemNames(string line) =>
        OemInf().Matches(line).Select(m => m.Value.ToLowerInvariant());

    /// <summary>Distinct "*.inf" file names mentioned in a line.</summary>
    public static IEnumerable<string> InfNames(string line) =>
        AnyInf().Matches(line).Select(m => m.Value.ToLowerInvariant());

    /// <summary>Third-party driver packages installed (read-only "pnputil /enum-drivers").</summary>
    public async Task<int> CountInstalledAsync(CancellationToken ct)
    {
        var seen = new HashSet<string>();
        await _runner.RunAsync(Exe, EnumArgs, l => { lock (seen) foreach (var n in OemNames(l)) seen.Add(n); }, ct);
        return seen.Count;
    }

    public async Task<DriverResult> ExportAsync(string folder, Action<int, int> progress, Action<string> onLine, CancellationToken ct)
    {
        if (Check(folder) != FolderProblem.None) throw new ArgumentException("Invalid folder.", nameof(folder));
        _fs.CreateDirectory(folder);
        int total = 0;
        try { total = await CountInstalledAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch { /* progress just stays indeterminate */ }
        progress(0, total);

        var seen = new HashSet<string>();
        int code = await _runner.RunAsync(Exe, ExportArgs(folder), l =>
        {
            onLine(l);
            int n;
            lock (seen)
            {
                foreach (var name in OemNames(l)) seen.Add(name);
                n = seen.Count;
            }
            progress(Math.Min(n, Math.Max(total, n)), Math.Max(total, n));
        }, ct);
        int done = seen.Count;
        return new DriverResult(code == 0, code, done, Math.Max(total, done), NothingToDo: code == 0 && done == 0);
    }

    /// <summary>The .inf files in a backup folder (recursive), as pnputil /subdirs will see them.</summary>
    public IReadOnlyList<string> FindInfs(string folder) =>
        _fs.EnumerateFiles(folder, "*.inf").Select(f => f.Path).ToList();

    public async Task<DriverResult> RestoreAsync(string folder, Action<int, int> progress, Action<string> onLine, CancellationToken ct)
    {
        if (Check(folder) != FolderProblem.None) throw new ArgumentException("Invalid folder.", nameof(folder));
        var infs = FindInfs(folder);
        if (infs.Count == 0) return new DriverResult(false, 0, 0, 0, NothingToDo: true);
        var names = infs.Select(p => Path.GetFileName(p).ToLowerInvariant()).ToHashSet();
        int total = infs.Count;
        progress(0, total);

        var seen = new HashSet<string>();
        int code = await _runner.RunAsync(Exe, AddArgs(folder), l =>
        {
            onLine(l);
            int n;
            lock (seen)
            {
                foreach (var name in InfNames(l)) if (names.Contains(name)) seen.Add(name);
                n = seen.Count;
            }
            progress(Math.Min(n, total), total);
        }, ct);
        bool ok = code is 0 or RebootRequired or NoMoreItems;
        return new DriverResult(ok, code, ok ? total : seen.Count, total, code == RebootRequired, code == NoMoreItems);
    }

    [GeneratedRegex(@"\boem\d+\.inf\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInf();

    [GeneratedRegex(@"[\w.\-]+\.inf\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyInf();
}
