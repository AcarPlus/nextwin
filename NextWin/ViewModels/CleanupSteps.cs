using System.Globalization;
using NextWin.Core.Apps;
using NextWin.Core.Cleanup;
using NextWin.Core.IO;
using NextWin.Infrastructure;
using NextWin.Models;
using NextWin.Services;

namespace NextWin.ViewModels;

/// <summary>
/// Connects the disk cleanup steps of the Maintenance page to <see cref="DiskCleaner"/>: each step cleans its items,
/// writes what it freed to the log, and the cards show how much can be freed before the run.
/// </summary>
public sealed class CleanupSteps
{
    private static Loc L => Loc.Instance;

    /// <summary>Maintenance task id → the cleanup items it runs.</summary>
    public static readonly IReadOnlyDictionary<string, CleanupKind[]> TaskKinds = new Dictionary<string, CleanupKind[]>
    {
        ["cleantemp"] = new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp },
        ["cleanupdates"] = new[] { CleanupKind.UpdateCache },
        ["cleanwinsxs"] = new[] { CleanupKind.ComponentStore },
        ["recyclebin"] = new[] { CleanupKind.RecycleBin }
    };

    private readonly DiskCleaner _cleaner;
    private readonly bool _elevated;

    public CleanupSteps(DiskCleaner cleaner, bool elevated)
    {
        _cleaner = cleaner;
        _elevated = elevated;
    }

    /// <summary>The cleaner for this PC (real file system, Recycle Bin, services, DISM).</summary>
    public static DiskCleaner ForThisPc() => new(
        new RealFileSystem(), new ShellRecycleBin(), new PowerShellServiceControl(new ProcessRunner()),
        new ProcessRunner(TaskRunner.Resolve(OutputEncodingKind.Oem)), CleanupPaths.ForThisPc(), SystemDriveFree);

    private static long SystemDriveFree() =>
        new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").AvailableFreeSpace;

    private static CultureInfo Culture => CultureInfo.GetCultureInfo(L.CurrentCode);

    /// <summary>Gives every cleanup task in the list its in-process action.</summary>
    public void Attach(IEnumerable<MaintenanceTask> tasks)
    {
        foreach (var t in tasks)
            if (TaskKinds.TryGetValue(t.Id, out var kinds))
                t.Action = (sink, ct) => RunAsync(kinds, sink, ct);
    }

    /// <summary>Runs the items; ones that need administrator rights are left out (with a log line) when not elevated.</summary>
    public async Task<StepOutcome> RunAsync(IReadOnlyCollection<CleanupKind> kinds, OutputSink sink, CancellationToken ct)
    {
        var run = new List<CleanupKind>();
        foreach (var k in kinds)
        {
            if (!_elevated && DiskCleaner.NeedsAdmin(k)) sink.Write(L.Format("ClLogNeedsAdmin", L["ClKind_" + k]));
            else run.Add(k);
        }
        if (run.Count == 0) return StepOutcome.Skipped;

        var progress = new CleanupProgress
        {
            Started = k => sink.Write(L.Format("ClLogStart", L["ClKind_" + k])),
            Line = sink.Write,
            Finished = r => sink.Write(ResultLine(r))
        };
        var report = await _cleaner.RunAsync(run, progress, ct);
        if (report.Items.Count > 1) sink.Write(L.Format("ClLogTotal", SizeText.Format(report.TotalFreed, Culture)));
        return report.AllOk ? StepOutcome.Succeeded : StepOutcome.Failed;
    }

    public static string ResultLine(CleanupItemResult r)
    {
        var what = L["ClKind_" + r.Kind];
        if (!r.Ok)
            return "! " + L.Format("ClLogFailed", what, r.Error == "unsafe-path" ? L["ClUnsafePath"] : r.Error ?? "");
        var size = SizeText.Format(r.FreedBytes, Culture);
        return r.Skipped > 0
            ? L.Format("ClLogFreedSkipped", what, size, r.Deleted, r.Skipped)
            : L.Format("ClLogFreed", what, size);
    }

    /// <summary>Shows on each cleanup card how much it can free (read-only measuring; nothing is deleted).</summary>
    public async Task RefreshEstimatesAsync(IEnumerable<MaintenanceTask> tasks, CancellationToken ct = default)
    {
        Dictionary<CleanupKind, long?> est;
        try { est = await _cleaner.EstimateAsync(ct); }
        catch { return; }
        foreach (var t in tasks)
        {
            if (!TaskKinds.TryGetValue(t.Id, out var kinds)) continue;
            var known = kinds.Where(k => _elevated || !DiskCleaner.NeedsAdmin(k))
                .Select(k => est.TryGetValue(k, out var v) ? v : null).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            t.Note = known.Count == 0 ? "" : L.Format("ClEstimate", SizeText.Format(known.Sum(), Culture));
        }
    }
}
