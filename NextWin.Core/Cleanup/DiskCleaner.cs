using System.Globalization;
using System.Runtime.InteropServices;
using NextWin.Core.Apps;
using NextWin.Core.IO;
using NextWin.Core.Shell;

namespace NextWin.Core.Cleanup;

public enum CleanupKind
{
    /// <summary>%TEMP% of the user running nextwin.</summary>
    UserTemp,
    /// <summary>%windir%\Temp.</summary>
    WindowsTemp,
    /// <summary>%windir%\SoftwareDistribution\Download (Windows Update stopped while cleaning).</summary>
    UpdateCache,
    /// <summary>DISM /StartComponentCleanup (superseded component versions).</summary>
    ComponentStore,
    RecycleBin
}

public sealed record CleanupPaths(string UserTemp, string WindowsTemp, string UpdateDownload)
{
    public static CleanupPaths ForThisPc()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new CleanupPaths(Path.GetTempPath(), Path.Combine(win, "Temp"), Path.Combine(win, "SoftwareDistribution", "Download"));
    }
}

public sealed record FolderStats(long Bytes, int Files);
public sealed record CleanResult(long FreedBytes, int Deleted, int Skipped);
public sealed record CleanupItemResult(CleanupKind Kind, bool Ok, long FreedBytes, int Deleted = 0, int Skipped = 0, string? Error = null);

/// <summary>What one cleanup item would delete: its folder (null for the Recycle Bin / component store), totals and the largest files.</summary>
public sealed record CleanupPreviewGroup(CleanupKind Kind, string? Root, long Bytes, int Files, IReadOnlyList<FileItem> Largest,
    bool Unknown = false);

public sealed record CleanupReport(IReadOnlyList<CleanupItemResult> Items)
{
    public long TotalFreed => Items.Sum(i => Math.Max(0, i.FreedBytes));
    public bool AllOk => Items.All(i => i.Ok);
}

/// <summary>The Recycle Bin of the current user (all drives); swapped for a fake in tests.</summary>
public interface IRecycleBin
{
    (long Bytes, long Items) Query();
    void Empty();
}

/// <summary>Stops / starts Windows services; swapped for a fake in tests.</summary>
public interface IServiceControl
{
    Task<bool> IsRunningAsync(string name, CancellationToken ct);
    Task StopAsync(string name, CancellationToken ct);
    Task StartAsync(string name, CancellationToken ct);
}

/// <summary>Callbacks of a cleanup run (log lines and the DISM percentage).</summary>
public sealed class CleanupProgress
{
    public Action<CleanupKind>? Started { get; init; }
    public Action<CleanupItemResult>? Finished { get; init; }
    public Action<string>? Line { get; init; }
}

/// <summary>Measuring and deleting inside one folder. Locked files are skipped, links are never followed.</summary>
public static class FolderCleaner
{
    /// <summary>
    /// Only folders that are clearly temporary are ever emptied: a full path at least two levels deep whose last part is
    /// "Temp"/"Tmp" (or SoftwareDistribution\Download). A strange %TEMP% (a drive root, the Desktop...) is refused.
    /// </summary>
    public static bool IsSafeRoot(CleanupKind kind, string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return false;
        var full = root.TrimEnd('\\', '/');
        var parts = full.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false; // "C:" + at least two folders
        var last = parts[^1];
        return kind switch
        {
            CleanupKind.UserTemp or CleanupKind.WindowsTemp =>
                IsTempName(last) ||
                // Remote Desktop sessions get a numbered %TEMP% ("...\Temp\2").
                (last.All(char.IsAsciiDigit) && last.Length <= 4 && parts.Length >= 4 && IsTempName(parts[^2])),
            CleanupKind.UpdateCache =>
                last.Equals("Download", StringComparison.OrdinalIgnoreCase) &&
                parts[^2].Equals("SoftwareDistribution", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static bool IsTempName(string s) =>
        s.Equals("Temp", StringComparison.OrdinalIgnoreCase) || s.Equals("Tmp", StringComparison.OrdinalIgnoreCase);

    /// <param name="cutoffUtc">Only files last written before this count (null = all).</param>
    public static FolderStats Measure(IFileSystem fs, string root, DateTime? cutoffUtc)
    {
        long bytes = 0;
        int files = 0;
        foreach (var f in fs.EnumerateFiles(root))
        {
            if (cutoffUtc is DateTime c && f.LastWriteUtc >= c) continue;
            bytes += f.Length;
            files++;
        }
        return new FolderStats(bytes, files);
    }

    /// <summary>
    /// Read-only preview: the same files <see cref="Clean"/> would try to delete (same age rule), totals and the
    /// <paramref name="max"/> largest of them.
    /// </summary>
    public static (FolderStats Stats, List<FileItem> Largest) Preview(IFileSystem fs, string root, DateTime? cutoffUtc, int max)
    {
        long bytes = 0;
        int files = 0;
        var top = new List<FileItem>();
        foreach (var f in fs.EnumerateFiles(root))
        {
            if (cutoffUtc is DateTime c && f.LastWriteUtc >= c) continue;
            bytes += f.Length;
            files++;
            if (max <= 0) continue;
            if (top.Count < max) top.Add(f);
            else
            {
                int min = 0;
                for (int i = 1; i < top.Count; i++) if (top[i].Length < top[min].Length) min = i;
                if (f.Length > top[min].Length) top[min] = f;
            }
        }
        top.Sort((a, b) => b.Length.CompareTo(a.Length));
        return (new FolderStats(bytes, files), top);
    }

    public static CleanResult Clean(IFileSystem fs, string root, DateTime? cutoffUtc, CancellationToken ct)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;
        foreach (var f in fs.EnumerateFiles(root).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (cutoffUtc is DateTime c && f.LastWriteUtc >= c) continue;
            try
            {
                fs.DeleteFile(f.Path);
                freed += f.Length;
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        // Empty folders left behind, deepest first; the root itself stays.
        foreach (var d in fs.EnumerateDirectories(root).OrderByDescending(d => d.Length).ToList())
        {
            ct.ThrowIfCancellationRequested();
            fs.TryDeleteEmptyDirectory(d);
        }
        return new CleanResult(freed, deleted, skipped);
    }
}

/// <summary>
/// Disk cleanup for the Maintenance page: temp folders (files older than a day, locked ones skipped), the Windows
/// Update download cache (wuauserv/BITS stopped and restarted only if they were running), DISM component cleanup and
/// optionally the Recycle Bin. Estimates before, reports freed bytes after.
/// </summary>
public sealed class DiskCleaner
{
    public static readonly TimeSpan TempMinAge = TimeSpan.FromDays(1);
    public static readonly string[] UpdateServices = { "wuauserv", "bits" };
    public const string DismArgs = "/Online /Cleanup-Image /StartComponentCleanup";

    private readonly IFileSystem _fs;
    private readonly IRecycleBin _bin;
    private readonly IServiceControl _svc;
    private readonly IProcessRunner _dism;
    private readonly CleanupPaths _paths;
    private readonly Func<long> _freeSpace;
    private readonly Func<DateTime> _utcNow;

    /// <param name="dism">Runs DISM (OEM code page output).</param>
    /// <param name="freeSpace">Free bytes on the system drive (to measure what DISM freed).</param>
    public DiskCleaner(IFileSystem fs, IRecycleBin bin, IServiceControl svc, IProcessRunner dism, CleanupPaths paths,
        Func<long> freeSpace, Func<DateTime>? utcNow = null)
    {
        _fs = fs; _bin = bin; _svc = svc; _dism = dism; _paths = paths;
        _freeSpace = freeSpace;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public CleanupPaths Paths => _paths;

    public static bool NeedsAdmin(CleanupKind k) => k is CleanupKind.WindowsTemp or CleanupKind.UpdateCache or CleanupKind.ComponentStore;

    private DateTime? Cutoff(CleanupKind k) => k is CleanupKind.UserTemp or CleanupKind.WindowsTemp ? _utcNow() - TempMinAge : null;

    private string? Root(CleanupKind k) => k switch
    {
        CleanupKind.UserTemp => _paths.UserTemp,
        CleanupKind.WindowsTemp => _paths.WindowsTemp,
        CleanupKind.UpdateCache => _paths.UpdateDownload,
        _ => null
    };

    /// <summary>Reclaimable bytes per item; null where it cannot be known beforehand (component store) or read.</summary>
    public Task<Dictionary<CleanupKind, long?>> EstimateAsync(CancellationToken ct) => Task.Run(() =>
    {
        var result = new Dictionary<CleanupKind, long?>();
        foreach (var k in Enum.GetValues<CleanupKind>())
        {
            ct.ThrowIfCancellationRequested();
            result[k] = Estimate(k);
        }
        return result;
    }, ct);

    private long? Estimate(CleanupKind k)
    {
        try
        {
            switch (k)
            {
                case CleanupKind.ComponentStore: return null;
                case CleanupKind.RecycleBin: return _bin.Query().Bytes;
                default:
                    var root = Root(k)!;
                    if (!FolderCleaner.IsSafeRoot(k, root) || !_fs.DirectoryExists(root)) return 0;
                    return FolderCleaner.Measure(_fs, root, Cutoff(k)).Bytes;
            }
        }
        catch { return null; }
    }

    /// <summary>
    /// What the given items would delete, without deleting anything: per folder the totals and the largest files; the
    /// Recycle Bin only as totals; the component store is <see cref="CleanupPreviewGroup.Unknown"/> (DISM decides).
    /// </summary>
    public Task<IReadOnlyList<CleanupPreviewGroup>> PreviewAsync(IReadOnlyCollection<CleanupKind> kinds, int maxFiles, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupPreviewGroup>>(() =>
        {
            var groups = new List<CleanupPreviewGroup>();
            foreach (var k in Enum.GetValues<CleanupKind>().Where(kinds.Contains))
            {
                ct.ThrowIfCancellationRequested();
                groups.Add(PreviewOne(k, maxFiles));
            }
            return groups;
        }, ct);

    private CleanupPreviewGroup PreviewOne(CleanupKind k, int maxFiles)
    {
        try
        {
            switch (k)
            {
                case CleanupKind.ComponentStore:
                    return new CleanupPreviewGroup(k, null, 0, 0, Array.Empty<FileItem>(), Unknown: true);
                case CleanupKind.RecycleBin:
                    var (bytes, items) = _bin.Query();
                    return new CleanupPreviewGroup(k, null, bytes, (int)Math.Min(int.MaxValue, items), Array.Empty<FileItem>());
                default:
                    var root = Root(k)!;
                    if (!FolderCleaner.IsSafeRoot(k, root) || !_fs.DirectoryExists(root))
                        return new CleanupPreviewGroup(k, root, 0, 0, Array.Empty<FileItem>());
                    var (stats, largest) = FolderCleaner.Preview(_fs, root, Cutoff(k), maxFiles);
                    return new CleanupPreviewGroup(k, root, stats.Bytes, stats.Files, largest);
            }
        }
        catch
        {
            return new CleanupPreviewGroup(k, Root(k), 0, 0, Array.Empty<FileItem>(), Unknown: true);
        }
    }

    /// <summary>Runs the chosen items in a fixed order. A failing item does not stop the others; cancel stops between files.</summary>
    public async Task<CleanupReport> RunAsync(IReadOnlyCollection<CleanupKind> kinds, CleanupProgress progress, CancellationToken ct)
    {
        var results = new List<CleanupItemResult>();
        foreach (var k in Enum.GetValues<CleanupKind>().Where(kinds.Contains))
        {
            ct.ThrowIfCancellationRequested();
            progress.Started?.Invoke(k);
            CleanupItemResult r;
            try
            {
                r = k switch
                {
                    CleanupKind.UpdateCache => await CleanUpdateCacheAsync(progress, ct),
                    CleanupKind.ComponentStore => await RunDismAsync(progress, ct),
                    CleanupKind.RecycleBin => await Task.Run(EmptyBin, ct),
                    _ => await Task.Run(() => CleanFolder(k, ct), ct)
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { r = new CleanupItemResult(k, false, 0, Error: ex.Message); }
            results.Add(r);
            progress.Finished?.Invoke(r);
        }
        return new CleanupReport(results);
    }

    private CleanupItemResult CleanFolder(CleanupKind k, CancellationToken ct)
    {
        var root = Root(k)!;
        if (!FolderCleaner.IsSafeRoot(k, root)) return new CleanupItemResult(k, false, 0, Error: "unsafe-path");
        if (!_fs.DirectoryExists(root)) return new CleanupItemResult(k, true, 0);
        var c = FolderCleaner.Clean(_fs, root, Cutoff(k), ct);
        return new CleanupItemResult(k, true, c.FreedBytes, c.Deleted, c.Skipped);
    }

    private async Task<CleanupItemResult> CleanUpdateCacheAsync(CleanupProgress progress, CancellationToken ct)
    {
        const CleanupKind k = CleanupKind.UpdateCache;
        var root = _paths.UpdateDownload;
        if (!FolderCleaner.IsSafeRoot(k, root)) return new CleanupItemResult(k, false, 0, Error: "unsafe-path");
        if (!_fs.DirectoryExists(root)) return new CleanupItemResult(k, true, 0);

        var stopped = new List<string>();
        try
        {
            foreach (var s in UpdateServices)
            {
                if (!await _svc.IsRunningAsync(s, ct)) continue;
                progress.Line?.Invoke($"> Stop-Service {s}");
                await _svc.StopAsync(s, ct);
                stopped.Add(s);
            }
            var c = await Task.Run(() => FolderCleaner.Clean(_fs, root, null, ct), ct);
            return new CleanupItemResult(k, true, c.FreedBytes, c.Deleted, c.Skipped);
        }
        finally
        {
            // Always put Windows Update back the way it was, even after a failure or cancel.
            for (int i = stopped.Count - 1; i >= 0; i--)
            {
                try
                {
                    progress.Line?.Invoke($"> Start-Service {stopped[i]}");
                    await _svc.StartAsync(stopped[i], CancellationToken.None);
                }
                catch (Exception ex) { progress.Line?.Invoke($"! {stopped[i]}: {ex.Message}"); }
            }
        }
    }

    private async Task<CleanupItemResult> RunDismAsync(CleanupProgress progress, CancellationToken ct)
    {
        long before = SafeFree();
        progress.Line?.Invoke("> DISM " + DismArgs);
        int code = await _dism.RunAsync("DISM", DismArgs, l => progress.Line?.Invoke(l), ct);
        long after = SafeFree();
        long freed = before > 0 && after > before ? after - before : 0;
        return code == 0
            ? new CleanupItemResult(CleanupKind.ComponentStore, true, freed)
            : new CleanupItemResult(CleanupKind.ComponentStore, false, freed, Error: $"DISM exit code {code}");
    }

    private CleanupItemResult EmptyBin()
    {
        var (bytes, items) = _bin.Query();
        if (items == 0 && bytes == 0) return new CleanupItemResult(CleanupKind.RecycleBin, true, 0);
        _bin.Empty();
        return new CleanupItemResult(CleanupKind.RecycleBin, true, bytes, (int)Math.Min(int.MaxValue, items));
    }

    private long SafeFree()
    {
        try { return _freeSpace(); } catch { return 0; }
    }
}

/// <summary>"1,4 GB" style sizes in the user's language.</summary>
public static class SizeText
{
    public static string Format(long bytes, CultureInfo culture)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = Math.Max(0, bytes);
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var fmt = u == 0 || v >= 100 ? "0" : "0.#";
        return v.ToString(fmt, culture) + " " + units[u];
    }
}

/// <summary>Service control through Windows PowerShell (Get/Stop/Start-Service wait for the state change).</summary>
public sealed class PowerShellServiceControl : IServiceControl
{
    private readonly IProcessRunner _runner;
    public PowerShellServiceControl(IProcessRunner runner) => _runner = runner;

    private static string Name(string n) =>
        n.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && n.Length is > 0 and < 64 ? n : throw new ArgumentException("Bad service name.");

    internal static string StatusScript(string n) => $"'NEXTWIN:STATUS ' + (Get-Service -Name {PowerShell.Quote(Name(n))}).Status";
    internal static string StopScript(string n) =>
        $"try {{ Stop-Service -Name {PowerShell.Quote(Name(n))} -Force; 'NEXTWIN:OK' }} catch {{ 'NEXTWIN:ERR ' + $_.Exception.Message; exit 1 }}";
    internal static string StartScript(string n) =>
        $"try {{ Start-Service -Name {PowerShell.Quote(Name(n))}; 'NEXTWIN:OK' }} catch {{ 'NEXTWIN:ERR ' + $_.Exception.Message; exit 1 }}";

    public async Task<bool> IsRunningAsync(string name, CancellationToken ct)
    {
        var lines = await Run(StatusScript(name), ct);
        return string.Equals(PowerShell.FindMarker(lines.Lines, "STATUS"), "Running", StringComparison.OrdinalIgnoreCase);
    }

    public async Task StopAsync(string name, CancellationToken ct) => Check(await Run(StopScript(name), ct));
    public async Task StartAsync(string name, CancellationToken ct) => Check(await Run(StartScript(name), ct));

    private static void Check((List<string> Lines, int Code) r)
    {
        if (r.Code == 0 && PowerShell.FindMarker(r.Lines, "OK") != null) return;
        throw new InvalidOperationException(PowerShell.FindMarker(r.Lines, "ERR") ?? $"exit code {r.Code}");
    }

    private async Task<(List<string> Lines, int Code)> Run(string script, CancellationToken ct)
    {
        var lines = new List<string>();
        int code = await _runner.RunAsync(PowerShell.Exe, PowerShell.Args(script), l => { lock (lines) lines.Add(l); }, ct);
        return (lines, code);
    }
}

/// <summary>The current user's Recycle Bin through the shell API.</summary>
public sealed class ShellRecycleBin : IRecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct SHQUERYRBINFO64 { public int cbSize; public long i64Size; public long i64NumItems; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SHQUERYRBINFO32 { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int Query64(string? root, ref SHQUERYRBINFO64 info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int Query32(string? root, ref SHQUERYRBINFO32 info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHEmptyRecycleBinW")]
    private static extern int EmptyBin(IntPtr hwnd, string? root, uint flags);

    private const uint NoConfirmation = 0x1, NoProgressUi = 0x2, NoSound = 0x4;
    private const int EUnexpected = unchecked((int)0x8000FFFF); // returned when the bin is already empty

    public (long Bytes, long Items) Query()
    {
        if (IntPtr.Size == 8)
        {
            var i = new SHQUERYRBINFO64 { cbSize = Marshal.SizeOf<SHQUERYRBINFO64>() };
            Marshal.ThrowExceptionForHR(Query64(null, ref i));
            return (i.i64Size, i.i64NumItems);
        }
        var j = new SHQUERYRBINFO32 { cbSize = Marshal.SizeOf<SHQUERYRBINFO32>() };
        Marshal.ThrowExceptionForHR(Query32(null, ref j));
        return (j.i64Size, j.i64NumItems);
    }

    public void Empty()
    {
        int hr = EmptyBin(IntPtr.Zero, null, NoConfirmation | NoProgressUi | NoSound);
        if (hr != 0 && hr != EUnexpected) Marshal.ThrowExceptionForHR(hr);
    }
}
