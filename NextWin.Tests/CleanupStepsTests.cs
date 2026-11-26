using System.Resources;
using NextWin.Core.Cleanup;
using NextWin.Infrastructure;
using NextWin.Models;
using NextWin.Services;
using NextWin.ViewModels;
using static NextWin.Tests.DiskCleanerTests;

namespace NextWin.Tests;

/// <summary>The disk cleanup steps of the Maintenance page (fakes only; nothing on this PC is cleaned).</summary>
public class CleanupStepsTests
{
    private static List<string> Lines(OutputSink sink) => sink.Drain().Select(o => o.Text).ToList();

    private static MaintenanceTask Task(string id) => new(id, TaskCategory.Disk, true);

    [Fact]
    public void Every_cleanup_task_maps_to_items()
    {
        Assert.Equal(new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp }, CleanupSteps.TaskKinds["cleantemp"]);
        Assert.Equal(new[] { CleanupKind.UpdateCache }, CleanupSteps.TaskKinds["cleanupdates"]);
        Assert.Equal(new[] { CleanupKind.ComponentStore }, CleanupSteps.TaskKinds["cleanwinsxs"]);
        Assert.Equal(new[] { CleanupKind.RecycleBin }, CleanupSteps.TaskKinds["recyclebin"]);
        // Every item is reachable from some step.
        Assert.Equal(Enum.GetValues<CleanupKind>().OrderBy(k => k),
            CleanupSteps.TaskKinds.Values.SelectMany(k => k).OrderBy(k => k));
    }

    [Fact]
    public void Attach_sets_actions_only_on_cleanup_tasks()
    {
        var tasks = new[] { Task("cleantemp"), Task("recyclebin"), Task("sfc") };
        new CleanupSteps(new Rig().Cleaner, true).Attach(tasks);
        Assert.NotNull(tasks[0].Action);
        Assert.NotNull(tasks[1].Action);
        Assert.Null(tasks[2].Action);
        Assert.True(tasks[0].CanPreview);
        Assert.True(tasks[1].CanPreview);
        Assert.False(tasks[2].CanPreview);
    }

    [Fact]
    public async Task Preview_opens_with_the_files_and_closes_on_the_second_click_without_deleting()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\sub\big.bin", 5000, Old);
        r.Fs.AddFile(UserTemp + @"\a.tmp", 100, Old);
        r.Fs.AddFile(WinTemp + @"\w.tmp", 40, Old);
        var t = Task("cleantemp");
        t.Note = "x";
        var steps = new CleanupSteps(r.Cleaner, elevated: true);
        steps.Attach(new[] { t });
        Assert.True(t.ShowPreviewNote);
        Assert.False(t.ShowPlainNote);

        await steps.TogglePreviewAsync(t);
        Assert.True(t.PreviewOpen);
        Assert.False(t.PreviewBusy);
        Assert.Equal(2, t.Preview.Count);
        var user = t.Preview[0];
        Assert.Equal(UserTemp, user.Root);
        Assert.Equal(new[] { "big.bin", "a.tmp" }, user.Files.Select(f => f.Name));
        Assert.Equal("sub", user.Files[0].Folder);
        Assert.Equal("", user.Files[1].Folder);
        Assert.Equal(UserTemp + @"\sub\big.bin", user.Files[0].FullPath);
        Assert.Empty(r.Fs.Deleted);

        await steps.TogglePreviewAsync(t);
        Assert.False(t.PreviewOpen);
    }

    [Fact]
    public async Task Preview_leaves_out_admin_folders_when_not_elevated()
    {
        var r = new Rig();
        r.Fs.AddFile(WinTemp + @"\w.tmp", 40, Old);
        var t = Task("cleantemp");
        var steps = new CleanupSteps(r.Cleaner, elevated: false);
        steps.Attach(new[] { t });
        await steps.TogglePreviewAsync(t);
        Assert.Equal(new[] { UserTemp }, t.Preview.Select(s => s.Root));
    }

    [Fact]
    public void Component_store_preview_explains_instead_of_listing()
    {
        var s = CleanupSteps.Section(new CleanupPreviewGroup(CleanupKind.ComponentStore, null, 0, 0,
            Array.Empty<NextWin.Core.IO.FileItem>(), Unknown: true));
        Assert.False(s.HasRoot);
        Assert.False(s.HasFiles);
        Assert.False(string.IsNullOrWhiteSpace(s.Rule));
        Assert.False(string.IsNullOrWhiteSpace(s.Summary));
    }

    [Fact]
    public async Task Temp_step_cleans_both_folders_when_elevated()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 100, Old);
        r.Fs.AddFile(WinTemp + @"\b", 200, Old);
        var t = Task("cleantemp");
        new CleanupSteps(r.Cleaner, elevated: true).Attach(new[] { t });
        var sink = new OutputSink();

        var outcome = await t.Action!(sink, CancellationToken.None);

        Assert.Equal(StepOutcome.Succeeded, outcome);
        Assert.Equal(2, r.Fs.Deleted.Count);
        var lines = Lines(sink);
        Assert.Contains(lines, l => l.Contains("100 B"));
        Assert.Contains(lines, l => l.Contains("200 B"));
        Assert.Contains(lines, l => l.Contains("300 B")); // total line
    }

    [Fact]
    public async Task Without_admin_the_windows_temp_is_left_alone()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 100, Old);
        r.Fs.AddFile(WinTemp + @"\b", 200, Old);
        var sink = new OutputSink();

        var outcome = await new CleanupSteps(r.Cleaner, elevated: false)
            .RunAsync(CleanupSteps.TaskKinds["cleantemp"], sink, CancellationToken.None);

        Assert.Equal(StepOutcome.Succeeded, outcome);
        Assert.Equal(new[] { UserTemp + @"\a" }, r.Fs.Deleted);
        Assert.True(r.Fs.Exists(WinTemp + @"\b"));
    }

    [Fact]
    public async Task Admin_only_step_is_skipped_without_admin()
    {
        var r = new Rig();
        r.Svc.Running.Add("wuauserv");
        var outcome = await new CleanupSteps(r.Cleaner, elevated: false)
            .RunAsync(CleanupSteps.TaskKinds["cleanwinsxs"], new OutputSink(), CancellationToken.None);
        Assert.Equal(StepOutcome.Skipped, outcome);
        Assert.Empty(r.Dism.Calls);

        outcome = await new CleanupSteps(r.Cleaner, elevated: false)
            .RunAsync(CleanupSteps.TaskKinds["cleanupdates"], new OutputSink(), CancellationToken.None);
        Assert.Equal(StepOutcome.Skipped, outcome);
        Assert.Empty(r.Svc.Log);
    }

    [Fact]
    public async Task Failed_item_fails_the_step_and_is_logged()
    {
        var r = new Rig { DismExit = 2 };
        var sink = new OutputSink();
        var outcome = await new CleanupSteps(r.Cleaner, true)
            .RunAsync(CleanupSteps.TaskKinds["cleanwinsxs"], sink, CancellationToken.None);
        Assert.Equal(StepOutcome.Failed, outcome);
        Assert.Contains(Lines(sink), l => l.StartsWith("! "));
    }

    [Fact]
    public async Task Locked_files_are_reported_as_skipped()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 100, Old);
        r.Fs.AddFile(UserTemp + @"\b", 100, Old);
        r.Fs.Locked.Add(UserTemp + @"\b");
        var sink = new OutputSink();
        var outcome = await new CleanupSteps(r.Cleaner, false)
            .RunAsync(new[] { CleanupKind.UserTemp }, sink, CancellationToken.None);
        Assert.Equal(StepOutcome.Succeeded, outcome); // a file in use is normal, not a failure
        var line = Assert.Single(Lines(sink), l => l.Contains("100 B"));
        Assert.Contains("1", line);
    }

    [Fact]
    public async Task Estimates_go_to_the_cards_and_skip_what_cannot_be_known()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 100, Old);
        r.Fs.AddFile(WinTemp + @"\b", 200, Old);
        r.Bin.Bytes = 0;
        var temp = Task("cleantemp");
        var sxs = Task("cleanwinsxs");
        var bin = Task("recyclebin");
        var other = Task("sfc");

        await new CleanupSteps(r.Cleaner, elevated: true).RefreshEstimatesAsync(new[] { temp, sxs, bin, other });

        Assert.Contains("300 B", temp.Note);
        Assert.True(temp.HasNote);
        Assert.False(sxs.HasNote); // DISM cannot say beforehand
        Assert.Contains("0 B", bin.Note);
        Assert.False(other.HasNote);
        Assert.Empty(r.Fs.Deleted);

        await new CleanupSteps(r.Cleaner, elevated: false).RefreshEstimatesAsync(new[] { temp });
        Assert.Contains("100 B", temp.Note); // Windows\Temp is not counted when it cannot be cleaned
    }

    [Fact]
    public void Catalog_has_the_cleanup_steps_with_admin_marks()
    {
        var tasks = TaskCatalog.Build().ToDictionary(t => t.Id);
        foreach (var id in CleanupSteps.TaskKinds.Keys)
        {
            Assert.True(tasks.ContainsKey(id), id);
            Assert.Equal(TaskCategory.Disk, tasks[id].Category);
            Assert.Empty(tasks[id].Steps); // runs in-process, never a raw command line
        }
        Assert.True(tasks["cleanupdates"].RequiresAdmin);
        Assert.True(tasks["cleanwinsxs"].RequiresAdmin);
        Assert.True(tasks["cleanwinsxs"].ChangesSystem);
        Assert.False(tasks["cleantemp"].RequiresAdmin);
        Assert.False(tasks["recyclebin"].RequiresAdmin);
        // Only the harmless temp cleanup is on by default.
        Assert.True(tasks["cleantemp"].DefaultEnabled);
        Assert.False(tasks["cleanupdates"].DefaultEnabled);
        Assert.False(tasks["cleanwinsxs"].DefaultEnabled);
        Assert.False(tasks["recyclebin"].DefaultEnabled);
        // Disk category stays one block (section labels).
        var cats = TaskCatalog.Build().Select(t => t.Category).ToList();
        Assert.Equal(cats.Distinct().Count(), cats.Where((c, i) => i == 0 || cats[i - 1] != c).Count());
    }

    [Fact]
    public void Cleanup_texts_exist_in_both_languages()
    {
        var rm = new ResourceManager("NextWin.Resources.Features", typeof(Loc).Assembly);
        var keys = new List<string> { "Unavail_admin", "ClLogStart", "ClLogNeedsAdmin", "ClLogFreed", "ClLogFreedSkipped",
            "ClLogFailed", "ClUnsafePath", "ClLogTotal", "ClEstimate" };
        keys.AddRange(CleanupSteps.TaskKinds.Keys.SelectMany(id => new[] { $"Task_{id}_Title", $"Task_{id}_Desc" }));
        keys.AddRange(Enum.GetValues<CleanupKind>().Select(k => "ClKind_" + k));
        foreach (var k in keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(rm.GetString(k, System.Globalization.CultureInfo.InvariantCulture)), k);
            Assert.False(string.IsNullOrWhiteSpace(rm.GetString(k, System.Globalization.CultureInfo.GetCultureInfo("tr"))), k);
        }
    }
}
