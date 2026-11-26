using System.Globalization;
using NextWin.Core.Cleanup;
using NextWin.Core.Shell;

namespace NextWin.Tests;

/// <summary>Disk cleanup against an in-memory file system and fake services / DISM / Recycle Bin: nothing real is touched.</summary>
public class DiskCleanerTests
{
    internal const string UserTemp = @"C:\Profiles\Test\Local\Temp";
    internal const string WinTemp = @"C:\Windows\Temp";
    internal const string UpdateDl = @"C:\Windows\SoftwareDistribution\Download";
    internal static readonly DateTime Now = new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
    internal static readonly DateTime Old = Now.AddDays(-3);
    internal static readonly DateTime Fresh = Now.AddHours(-2);

    internal sealed class FakeBin : IRecycleBin
    {
        public long Bytes { get; set; }
        public long Items { get; set; }
        public int EmptyCalls { get; private set; }
        public (long Bytes, long Items) Query() => (Bytes, Items);
        public void Empty() { EmptyCalls++; Bytes = 0; Items = 0; }
    }

    internal sealed class FakeServices : IServiceControl
    {
        public HashSet<string> Running { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Log { get; } = new();
        public string? FailStop { get; set; }

        public Task<bool> IsRunningAsync(string name, CancellationToken ct) => Task.FromResult(Running.Contains(name));

        public Task StopAsync(string name, CancellationToken ct)
        {
            if (name == FailStop) throw new InvalidOperationException("cannot stop " + name);
            Log.Add("stop " + name);
            Running.Remove(name);
            return Task.CompletedTask;
        }

        public Task StartAsync(string name, CancellationToken ct)
        {
            Log.Add("start " + name);
            Running.Add(name);
            return Task.CompletedTask;
        }
    }

    internal sealed class Rig
    {
        public MemoryFileSystem Fs { get; } = new();
        public FakeBin Bin { get; } = new();
        public FakeServices Svc { get; } = new();
        public FakeProcessRunner Dism { get; }
        public Queue<long> Free { get; } = new();
        public int DismExit { get; set; }
        public DiskCleaner Cleaner { get; }

        public Rig(CleanupPaths? paths = null)
        {
            Dism = new FakeProcessRunner((_, _, onLine) => { onLine("[==== 50.0% ====]"); return DismExit; });
            Cleaner = new DiskCleaner(Fs, Bin, Svc, Dism, paths ?? new CleanupPaths(UserTemp, WinTemp, UpdateDl),
                () => Free.Count > 0 ? Free.Dequeue() : 0, () => Now);
        }
    }

    private static Task<CleanupReport> Run(Rig r, params CleanupKind[] kinds) =>
        r.Cleaner.RunAsync(kinds, new CleanupProgress(), CancellationToken.None);

    // ---- safe roots ----

    [Theory]
    [InlineData(CleanupKind.UserTemp, @"C:\Profiles\Test\Local\Temp", true)]
    [InlineData(CleanupKind.UserTemp, @"C:\Profiles\Test\Local\Temp\", true)]
    [InlineData(CleanupKind.UserTemp, @"C:\Profiles\Test\Local\Temp\2", true)]
    [InlineData(CleanupKind.WindowsTemp, @"C:\Windows\Temp", true)]
    [InlineData(CleanupKind.WindowsTemp, @"C:\Windows\TMP", true)]
    [InlineData(CleanupKind.UpdateCache, @"C:\Windows\SoftwareDistribution\Download", true)]
    [InlineData(CleanupKind.UserTemp, @"C:\Temp", false)]
    [InlineData(CleanupKind.UserTemp, @"C:\", false)]
    [InlineData(CleanupKind.UserTemp, @"C:\Profiles\Test\Desktop", false)]
    [InlineData(CleanupKind.UserTemp, @"C:\Profiles\Test\2", false)]
    [InlineData(CleanupKind.UserTemp, @"Temp", false)]
    [InlineData(CleanupKind.UserTemp, @"", false)]
    [InlineData(CleanupKind.UserTemp, null, false)]
    [InlineData(CleanupKind.UpdateCache, @"C:\Windows\Download", false)]
    [InlineData(CleanupKind.UpdateCache, @"C:\Windows\Temp", false)]
    [InlineData(CleanupKind.ComponentStore, @"C:\Windows\Temp", false)]
    [InlineData(CleanupKind.RecycleBin, @"C:\Windows\Temp", false)]
    public void Only_clearly_temporary_folders_are_safe(CleanupKind kind, string? root, bool safe) =>
        Assert.Equal(safe, FolderCleaner.IsSafeRoot(kind, root));

    // ---- folder cleaning ----

    [Fact]
    public void Clean_deletes_old_files_skips_fresh_and_locked_and_removes_empty_folders()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(UserTemp + @"\a.tmp", 100, Old);
        fs.AddFile(UserTemp + @"\sub\deep\b.tmp", 200, Old);
        fs.AddFile(UserTemp + @"\fresh.tmp", 50, Fresh);
        fs.AddFile(UserTemp + @"\inuse.log", 70, Old);
        fs.AddFile(UserTemp + @"\keep\fresh2.tmp", 5, Fresh);
        fs.Locked.Add(UserTemp + @"\inuse.log");

        var r = FolderCleaner.Clean(fs, UserTemp, Now.AddDays(-1), CancellationToken.None);

        Assert.Equal(300, r.FreedBytes);
        Assert.Equal(2, r.Deleted);
        Assert.Equal(1, r.Skipped);
        Assert.True(fs.Exists(UserTemp + @"\fresh.tmp"));
        Assert.True(fs.Exists(UserTemp + @"\inuse.log"));
        Assert.False(fs.DirectoryExists(UserTemp + @"\sub\deep"));
        Assert.False(fs.DirectoryExists(UserTemp + @"\sub"));
        Assert.True(fs.DirectoryExists(UserTemp + @"\keep"));
        Assert.True(fs.DirectoryExists(UserTemp)); // the root itself stays
    }

    [Fact]
    public void Measure_counts_only_files_before_the_cutoff()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(UserTemp + @"\a", 10, Old);
        fs.AddFile(UserTemp + @"\b", 20, Fresh);
        Assert.Equal(new FolderStats(10, 1), FolderCleaner.Measure(fs, UserTemp, Now.AddDays(-1)));
        Assert.Equal(new FolderStats(30, 2), FolderCleaner.Measure(fs, UserTemp, null));
    }

    [Fact]
    public void Clean_stops_on_cancel()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(UserTemp + @"\a", 10, Old);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => FolderCleaner.Clean(fs, UserTemp, null, cts.Token));
        Assert.True(fs.Exists(UserTemp + @"\a"));
    }

    // ---- estimate ----

    [Fact]
    public async Task Estimate_measures_folders_and_bin_and_leaves_dism_unknown()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 1000, Old);
        r.Fs.AddFile(UserTemp + @"\b", 500, Fresh); // younger than a day: not counted
        r.Fs.AddFile(WinTemp + @"\c", 300, Old);
        r.Fs.AddFile(UpdateDl + @"\x\y.cab", 4000, Fresh); // update cache has no age limit
        r.Bin.Bytes = 77; r.Bin.Items = 2;

        var e = await r.Cleaner.EstimateAsync(CancellationToken.None);

        Assert.Equal(1000, e[CleanupKind.UserTemp]);
        Assert.Equal(300, e[CleanupKind.WindowsTemp]);
        Assert.Equal(4000, e[CleanupKind.UpdateCache]);
        Assert.Equal(77, e[CleanupKind.RecycleBin]);
        Assert.Null(e[CleanupKind.ComponentStore]);
        Assert.Empty(r.Fs.Deleted); // estimating never deletes
        Assert.Empty(r.Dism.Calls);
        Assert.Equal(0, r.Bin.EmptyCalls);
    }

    [Fact]
    public async Task Estimate_of_unsafe_or_missing_folder_is_zero()
    {
        var r = new Rig(new CleanupPaths(@"C:\Profiles\Test\Desktop", WinTemp, UpdateDl));
        r.Fs.AddFile(@"C:\Profiles\Test\Desktop\doc.txt", 999, Old);
        var e = await r.Cleaner.EstimateAsync(CancellationToken.None);
        Assert.Equal(0, e[CleanupKind.UserTemp]);
        Assert.Equal(0, e[CleanupKind.WindowsTemp]);
    }

    // ---- run ----

    [Fact]
    public async Task Unsafe_temp_path_is_refused_and_nothing_deleted()
    {
        var r = new Rig(new CleanupPaths(@"C:\Profiles\Test\Desktop", WinTemp, UpdateDl));
        r.Fs.AddFile(@"C:\Profiles\Test\Desktop\doc.txt", 999, Old);

        var rep = await Run(r, CleanupKind.UserTemp);

        var item = Assert.Single(rep.Items);
        Assert.False(item.Ok);
        Assert.Equal("unsafe-path", item.Error);
        Assert.Empty(r.Fs.Deleted);
    }

    [Fact]
    public async Task Missing_folder_is_ok_with_nothing_freed()
    {
        var r = new Rig();
        var rep = await Run(r, CleanupKind.WindowsTemp);
        Assert.True(rep.AllOk);
        Assert.Equal(0, rep.TotalFreed);
    }

    [Fact]
    public async Task Update_cache_stops_running_services_and_starts_them_again_in_reverse()
    {
        var r = new Rig();
        r.Fs.AddFile(UpdateDl + @"\a.cab", 4000, Fresh);
        r.Svc.Running.Add("wuauserv");
        r.Svc.Running.Add("bits");

        var rep = await Run(r, CleanupKind.UpdateCache);

        Assert.True(rep.AllOk);
        Assert.Equal(4000, rep.TotalFreed);
        Assert.Equal(new[] { "stop wuauserv", "stop bits", "start bits", "start wuauserv" }, r.Svc.Log);
    }

    [Fact]
    public async Task Update_cache_does_not_start_services_that_were_stopped()
    {
        var r = new Rig();
        r.Fs.AddFile(UpdateDl + @"\a.cab", 10, Fresh);
        r.Svc.Running.Add("bits");

        await Run(r, CleanupKind.UpdateCache);

        Assert.Equal(new[] { "stop bits", "start bits" }, r.Svc.Log);
        Assert.DoesNotContain("wuauserv", r.Svc.Running);
    }

    [Fact]
    public async Task Update_cache_restarts_what_it_stopped_even_when_a_later_stop_fails()
    {
        var r = new Rig();
        r.Fs.AddFile(UpdateDl + @"\a.cab", 10, Fresh);
        r.Svc.Running.Add("wuauserv");
        r.Svc.Running.Add("bits");
        r.Svc.FailStop = "bits";

        var rep = await Run(r, CleanupKind.UpdateCache);

        Assert.False(rep.AllOk);
        Assert.Equal(new[] { "stop wuauserv", "start wuauserv" }, r.Svc.Log);
        Assert.Empty(r.Fs.Deleted); // nothing deleted while Windows Update might still be using the folder
    }

    [Fact]
    public async Task Dism_runs_component_cleanup_and_reports_freed_space()
    {
        var r = new Rig();
        r.Free.Enqueue(1_000);
        r.Free.Enqueue(5_000);
        var lines = new List<string>();

        var rep = await r.Cleaner.RunAsync(new[] { CleanupKind.ComponentStore }, new CleanupProgress { Line = lines.Add },
            CancellationToken.None);

        Assert.Equal("DISM /Online /Cleanup-Image /StartComponentCleanup", Assert.Single(r.Dism.Calls));
        Assert.DoesNotContain("/ResetBase", r.Dism.Calls[0]); // keeps updates uninstallable where Windows allows it
        Assert.True(rep.AllOk);
        Assert.Equal(4_000, rep.TotalFreed);
        Assert.Contains("[==== 50.0% ====]", lines);
    }

    [Fact]
    public async Task Dism_failure_is_reported()
    {
        var r = new Rig { DismExit = 5 };
        var rep = await Run(r, CleanupKind.ComponentStore);
        Assert.False(rep.AllOk);
        Assert.Contains("5", rep.Items[0].Error);
    }

    [Fact]
    public async Task Recycle_bin_is_emptied_only_when_it_has_something()
    {
        var r = new Rig();
        var rep = await Run(r, CleanupKind.RecycleBin);
        Assert.Equal(0, r.Bin.EmptyCalls);
        Assert.True(rep.AllOk);

        r.Bin.Bytes = 123; r.Bin.Items = 3;
        rep = await Run(r, CleanupKind.RecycleBin);
        Assert.Equal(1, r.Bin.EmptyCalls);
        Assert.Equal(123, rep.TotalFreed);
        Assert.Equal(3, rep.Items[0].Deleted);
    }

    [Fact]
    public async Task Items_run_in_fixed_order_and_a_failure_does_not_stop_the_rest()
    {
        var r = new Rig { DismExit = 1 };
        r.Fs.AddFile(UserTemp + @"\a", 10, Old);
        r.Bin.Bytes = 5; r.Bin.Items = 1;
        var started = new List<CleanupKind>();

        var rep = await r.Cleaner.RunAsync(
            new[] { CleanupKind.RecycleBin, CleanupKind.ComponentStore, CleanupKind.UserTemp },
            new CleanupProgress { Started = started.Add }, CancellationToken.None);

        Assert.Equal(new[] { CleanupKind.UserTemp, CleanupKind.ComponentStore, CleanupKind.RecycleBin }, started);
        Assert.Equal(new[] { true, false, true }, rep.Items.Select(i => i.Ok));
        Assert.Equal(15, rep.TotalFreed);
    }

    [Fact]
    public async Task Cancel_before_start_runs_nothing()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a", 10, Old);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            r.Cleaner.RunAsync(new[] { CleanupKind.UserTemp }, new CleanupProgress(), cts.Token));
        Assert.Empty(r.Fs.Deleted);
    }

    [Theory]
    [InlineData(CleanupKind.UserTemp, false)]
    [InlineData(CleanupKind.RecycleBin, false)]
    [InlineData(CleanupKind.WindowsTemp, true)]
    [InlineData(CleanupKind.UpdateCache, true)]
    [InlineData(CleanupKind.ComponentStore, true)]
    public void Admin_items_are_marked(CleanupKind k, bool admin) => Assert.Equal(admin, DiskCleaner.NeedsAdmin(k));

    // ---- helpers ----

    [Theory]
    [InlineData(0, "en", "0 B")]
    [InlineData(1023, "en", "1023 B")]
    [InlineData(1536, "en", "1.5 KB")]
    [InlineData(1536, "tr", "1,5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "en", "5 GB")]
    [InlineData(150L * 1024 * 1024, "en", "150 MB")]
    [InlineData(-5, "en", "0 B")]
    public void Sizes_are_short_and_localized(long bytes, string culture, string expected) =>
        Assert.Equal(expected, SizeText.Format(bytes, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public async Task Service_control_scripts_are_encoded_and_names_checked()
    {
        var runner = new FakeProcessRunner((_, args, onLine) =>
        {
            var script = PowerShell.Decode(args)!;
            onLine(script.Contains("Get-Service") ? "NEXTWIN:STATUS Running" : "NEXTWIN:OK");
            return 0;
        });
        var svc = new PowerShellServiceControl(runner);

        Assert.True(await svc.IsRunningAsync("wuauserv", CancellationToken.None));
        await svc.StopAsync("bits", CancellationToken.None);
        Assert.Contains("Stop-Service -Name 'bits' -Force", PowerShell.Decode(runner.Calls[1].Substring("powershell ".Length)));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.StopAsync("bits'; rm -r C:\\", CancellationToken.None));
    }

    [Fact]
    public async Task Service_control_failure_throws_with_the_message()
    {
        var runner = new FakeProcessRunner((_, _, onLine) => { onLine("NEXTWIN:ERR access denied"); return 1; });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PowerShellServiceControl(runner).StartAsync("wuauserv", CancellationToken.None));
        Assert.Equal("access denied", ex.Message);
    }

    // ---- preview (read-only) ----

    [Fact]
    public async Task Preview_lists_what_clean_would_delete_largest_first_and_deletes_nothing()
    {
        var r = new Rig();
        r.Fs.AddFile(UserTemp + @"\a.tmp", 100, Old);
        r.Fs.AddFile(UserTemp + @"\sub\big.bin", 900, Old);
        r.Fs.AddFile(UserTemp + @"\mid.log", 300, Old);
        r.Fs.AddFile(UserTemp + @"\fresh.tmp", 5000, Fresh); // younger than a day: never shown, never deleted
        r.Fs.AddFile(WinTemp + @"\w.tmp", 40, Old);
        r.Bin.Bytes = 1234; r.Bin.Items = 3;

        var groups = await r.Cleaner.PreviewAsync(
            new[] { CleanupKind.RecycleBin, CleanupKind.UserTemp, CleanupKind.WindowsTemp, CleanupKind.ComponentStore }, 2,
            CancellationToken.None);

        Assert.Equal(new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp, CleanupKind.ComponentStore, CleanupKind.RecycleBin },
            groups.Select(g => g.Kind));
        var user = groups[0];
        Assert.Equal(UserTemp, user.Root);
        Assert.Equal(1300, user.Bytes);
        Assert.Equal(3, user.Files);
        Assert.Equal(new[] { 900L, 300L }, user.Largest.Select(f => f.Length));
        Assert.DoesNotContain(user.Largest, f => f.Path.EndsWith("fresh.tmp"));
        Assert.Equal(40, groups[1].Bytes);
        Assert.True(groups[2].Unknown);
        Assert.Equal((1234L, 3), (groups[3].Bytes, groups[3].Files));
        Assert.Empty(r.Fs.Deleted);
        Assert.Equal(0, r.Bin.EmptyCalls);
    }

    [Fact]
    public async Task Preview_matches_the_estimate()
    {
        var r = new Rig();
        for (int i = 0; i < 50; i++) r.Fs.AddFile(UserTemp + $@"\f{i}.tmp", 10 + i, Old);
        var est = await r.Cleaner.EstimateAsync(CancellationToken.None);
        var g = (await r.Cleaner.PreviewAsync(new[] { CleanupKind.UserTemp }, 10, CancellationToken.None)).Single();
        Assert.Equal(est[CleanupKind.UserTemp], g.Bytes);
        Assert.Equal(10, g.Largest.Count);
        Assert.Equal(59, g.Largest[0].Length);
    }

    [Fact]
    public async Task Preview_of_an_unsafe_temp_root_shows_nothing()
    {
        var r = new Rig(new CleanupPaths(@"C:\Users", WinTemp, UpdateDl));
        r.Fs.AddFile(@"C:\Users\doc.txt", 10, Old);
        var g = (await r.Cleaner.PreviewAsync(new[] { CleanupKind.UserTemp }, 10, CancellationToken.None)).Single();
        Assert.Equal(0, g.Files);
        Assert.Empty(g.Largest);
    }
}
