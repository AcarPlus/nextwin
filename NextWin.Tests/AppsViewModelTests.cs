using NextWin.Core.Apps;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>
/// "My apps" page logic. A fake process runner records winget calls and fake dialogs answer the file pickers,
/// so nothing is installed, opened or shown. All data is made up.
/// </summary>
public class AppsViewModelTests
{
    private sealed class FakeDialogs : IAppsDialogs
    {
        public string? SavePath, OpenPath;
        public List<string> Opened { get; } = new();
        public string? LastSuggestedName, LastInitialDir;
        public string? PickSavePath(string suggestedName, string initialDir) { LastSuggestedName = suggestedName; LastInitialDir = initialDir; return SavePath; }
        public string? PickOpenPath(string initialDir) { LastInitialDir = initialDir; return OpenPath; }
        public void OpenUrl(string url) => Opened.Add(url);
    }

    private static List<AppEntry> SampleApps() => new()
    {
        new AppEntry { Name = "Alpha Editor", Publisher = "Alpha Inc", Version = "1.2", Source = AppSource.Winget, PackageId = "Alpha.Editor" },
        new AppEntry { Name = "Beta Player", Source = AppSource.Store, PackageId = "9NBETAPLAYER" },
        new AppEntry { Name = "Gamma Tool", Publisher = "Gamma Ltd", Source = AppSource.Manual, Link = "https://gamma.example/download" },
        new AppEntry { Name = "Delta Suite", Source = AppSource.Manual }
    };

    private sealed record Env(AppsViewModel Vm, FakeDialogs Dialogs, FakeProcessRunner Runner, TempDir Dir);

    private static Env New(Func<string, string, Action<string>, int>? handler = null, bool winget = true,
        List<AppEntry>? scanned = null, string? warning = null)
    {
        var dir = new TempDir();
        var dialogs = new FakeDialogs();
        var runner = new FakeProcessRunner(handler ?? ((_, _, _) => 0));
        var apps = scanned ?? SampleApps();
        var vm = new AppsViewModel(_ => Task.FromResult(new ScanResult(apps, winget, warning)), runner, dialogs,
            () => winget, () => dir.Path, windowsInfo: () => "Windows test");
        return new Env(vm, dialogs, runner, dir);
    }

    private static string WriteList(TempDir dir, IEnumerable<AppEntry> apps, string name = "list.json")
    {
        var path = dir.File(name);
        File.WriteAllText(path, SnapshotBuilder.Create(apps, null).ToJson());
        return path;
    }

    // ---- save ----

    [Fact]
    public async Task Scan_lists_every_app_ticked()
    {
        var env = New();
        await env.Vm.ScanAsync();
        Assert.Equal(4, env.Vm.SaveItems.Count);
        Assert.All(env.Vm.SaveItems, i => Assert.True(i.Selected));
        Assert.Equal(4, env.Vm.SelectedSaveCount);
        Assert.False(env.Vm.IsScanning);
        Assert.Empty(env.Runner.Calls);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task EnsureScanned_scans_only_once()
    {
        using var env = New().Dir;
        int scans = 0;
        var vm = new AppsViewModel(_ => { scans++; return Task.FromResult(new ScanResult(SampleApps(), true, null)); },
            new FakeProcessRunner((_, _, _) => 0), new FakeDialogs(), () => true, () => env.Path);
        await vm.EnsureScannedAsync();
        await vm.EnsureScannedAsync();
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task Scan_failure_is_reported_not_thrown()
    {
        using var dir = new TempDir();
        var vm = new AppsViewModel(_ => throw new InvalidOperationException("boom"), new FakeProcessRunner((_, _, _) => 0),
            new FakeDialogs(), () => true, () => dir.Path);
        await vm.ScanAsync();
        Assert.True(vm.HasSaveMessage);
        Assert.True(vm.SaveMessageIsError);
        Assert.Contains("boom", vm.SaveMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Scan_warning_is_shown()
    {
        var env = New(winget: false, warning: "winget-missing");
        await env.Vm.ScanAsync();
        Assert.True(env.Vm.HasSaveMessage);
        Assert.True(env.Vm.SaveMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Unticking_changes_the_count_and_the_saved_file()
    {
        var env = New();
        await env.Vm.ScanAsync();
        env.Vm.SaveItems.Single(i => i.Name == "Delta Suite").Selected = false;
        env.Vm.SaveItems.Single(i => i.Name == "Beta Player").Selected = false;
        Assert.Equal(2, env.Vm.SelectedSaveCount);

        env.Dialogs.SavePath = env.Dir.File("out.json");
        env.Vm.Save();

        var saved = AppSnapshot.FromJson(File.ReadAllText(env.Dialogs.SavePath));
        Assert.Equal(new[] { "Alpha Editor", "Gamma Tool" }, saved.Apps.Select(a => a.Name).Order());
        Assert.Equal("Windows test", saved.Windows);
        Assert.False(env.Vm.SaveMessageIsError);
        Assert.Empty(env.Runner.Calls);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Select_none_and_all()
    {
        var env = New();
        await env.Vm.ScanAsync();
        env.Vm.SelectNoneCommand.Execute(null);
        Assert.Equal(0, env.Vm.SelectedSaveCount);
        Assert.False(env.Vm.SaveCommand.CanExecute(null));
        env.Vm.SelectAllCommand.Execute(null);
        Assert.Equal(4, env.Vm.SelectedSaveCount);
        Assert.True(env.Vm.SaveCommand.CanExecute(null));
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Save_asks_for_a_json_file_name_in_documents_by_default()
    {
        var env = New();
        await env.Vm.ScanAsync();
        env.Vm.Save(); // dialog answers "cancelled"
        Assert.Equal(env.Dir.Path, env.Dialogs.LastInitialDir);
        Assert.EndsWith(".json", env.Dialogs.LastSuggestedName);
        Assert.False(env.Vm.HasSaveMessage);
        Assert.Empty(Directory.GetFiles(env.Dir.Path));
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Save_to_an_unwritable_path_reports_an_error()
    {
        var env = New();
        await env.Vm.ScanAsync();
        // A file used as a directory: cannot be created.
        File.WriteAllText(env.Dir.File("blocker"), "x");
        env.Dialogs.SavePath = Path.Combine(env.Dir.File("blocker"), "out.json");
        env.Vm.Save();
        Assert.True(env.Vm.SaveMessageIsError);
        env.Dir.Dispose();
    }

    // ---- restore: loading ----

    [Fact]
    public void Load_splits_one_click_and_manual()
    {
        var env = New();
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        Assert.True(env.Vm.HasLoaded);
        Assert.Equal(new[] { "Alpha Editor", "Beta Player" }, env.Vm.OneClickItems.Select(i => i.Name));
        Assert.Equal(new[] { "Delta Suite", "Gamma Tool" }, env.Vm.ManualItems.Select(i => i.Name).Order());
        Assert.Equal(2, env.Vm.SelectedInstallCount);
        Assert.False(env.Vm.HasRestoreMessage);
        Assert.Empty(env.Runner.Calls);
        env.Dir.Dispose();
    }

    [Fact]
    public void Load_through_the_dialog_and_cancelled_dialog()
    {
        var env = New();
        env.Vm.Load();
        Assert.False(env.Vm.HasLoaded);
        env.Dialogs.OpenPath = WriteList(env.Dir, SampleApps());
        env.Vm.Load();
        Assert.True(env.Vm.HasLoaded);
        env.Dir.Dispose();
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"Format\":\"something-else\",\"Apps\":[]}")]
    public void Load_rejects_foreign_files(string content)
    {
        var env = New();
        var path = env.Dir.File("bad.json");
        File.WriteAllText(path, content);
        env.Vm.LoadFrom(path);
        Assert.False(env.Vm.HasLoaded);
        Assert.True(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public void Load_missing_file_reports_an_error()
    {
        var env = New();
        env.Vm.LoadFrom(env.Dir.File("nope.json"));
        Assert.False(env.Vm.HasLoaded);
        Assert.True(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public void Hand_edited_package_id_is_never_installed()
    {
        var env = New();
        var path = env.Dir.File("evil.json");
        File.WriteAllText(path, """
            {"Format":"nextwin-apps","Version":1,"Apps":[{"Name":"Evil","Source":"Winget","PackageId":"x --source evil & calc"}]}
            """);
        env.Vm.LoadFrom(path);
        Assert.Empty(env.Vm.OneClickItems);
        Assert.Single(env.Vm.ManualItems);
        env.Dir.Dispose();
    }

    // ---- restore: installing ----

    [Fact]
    public async Task Install_runs_one_winget_install_per_ticked_app()
    {
        var env = New();
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        env.Vm.OneClickItems.Single(i => i.Name == "Beta Player").Selected = false;

        await env.Vm.InstallAsync();

        var call = Assert.Single(env.Runner.Calls);
        Assert.StartsWith("winget install --id Alpha.Editor --exact --source winget --silent", call);
        Assert.DoesNotContain(env.Runner.Calls, c => c.Contains("uninstall") || c.Contains("import"));
        Assert.Equal(RestoreStatus.Installed, env.Vm.OneClickItems[0].Status);
        Assert.Equal(1, env.Vm.Done);
        Assert.Equal(1, env.Vm.Total);
        Assert.False(env.Vm.IsInstalling);
        Assert.False(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Install_uses_the_store_source_for_store_apps_and_never_touches_manual_ones()
    {
        var env = New();
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await env.Vm.InstallAsync();
        Assert.Equal(2, env.Runner.Calls.Count);
        Assert.Contains(env.Runner.Calls, c => c.Contains("--id 9NBETAPLAYER") && c.Contains("--source msstore"));
        Assert.DoesNotContain(env.Runner.Calls, c => c.Contains("Gamma") || c.Contains("Delta"));
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Failure_does_not_stop_the_rest_and_is_reported()
    {
        var env = New((_, args, _) => args.Contains("Alpha.Editor") ? 1 : 0);
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await env.Vm.InstallAsync();
        Assert.Equal(RestoreStatus.Failed, env.Vm.OneClickItems[0].Status);
        Assert.Equal(RestoreStatus.Installed, env.Vm.OneClickItems[1].Status);
        Assert.Equal(2, env.Vm.Done);
        Assert.True(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Already_installed_is_not_an_error()
    {
        var env = New((_, _, _) => unchecked((int)0x8A150061));
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await env.Vm.InstallAsync();
        Assert.All(env.Vm.OneClickItems, i => Assert.Equal(RestoreStatus.AlreadyInstalled, i.Status));
        Assert.False(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Output_lines_reach_the_log()
    {
        var env = New((_, _, onLine) => { onLine("Successfully installed"); return 0; });
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await env.Vm.InstallAsync();
        Assert.True(env.Vm.HasLog);
        Assert.Contains("Successfully installed", env.Vm.LogText);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Cancel_stops_after_the_running_app_and_marks_the_rest()
    {
        AppsViewModel? vm = null;
        var env = New((_, args, _) => { if (args.Contains("Alpha.Editor")) vm!.Cancel(); return 0; });
        vm = env.Vm;
        vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await vm.InstallAsync();
        Assert.Single(env.Runner.Calls);
        Assert.Equal(RestoreStatus.Installed, vm.OneClickItems[0].Status);
        Assert.Equal(RestoreStatus.Cancelled, vm.OneClickItems[1].Status);
        Assert.Equal(2, vm.Done);
        Assert.False(vm.IsInstalling);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Without_winget_nothing_is_run()
    {
        var env = New(winget: false);
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        Assert.True(env.Vm.WingetMissing);
        await env.Vm.InstallAsync();
        Assert.Empty(env.Runner.Calls);
        Assert.True(env.Vm.RestoreMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Nothing_ticked_runs_nothing()
    {
        var env = New();
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        env.Vm.RestoreSelectNoneCommand.Execute(null);
        Assert.False(env.Vm.InstallCommand.CanExecute(null));
        await env.Vm.InstallAsync();
        Assert.Empty(env.Runner.Calls);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Progress_reports_while_running()
    {
        var seen = new List<string>();
        AppsViewModel? vm = null;
        var env = New((_, _, _) => { seen.Add(vm!.ProgressText); return 0; });
        vm = env.Vm;
        vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        await vm.InstallAsync();
        Assert.Contains("Alpha Editor", seen[0]);
        Assert.Contains("0 of 2", seen[0]);
        Assert.Contains("1 of 2", seen[1]);
        env.Dir.Dispose();
    }

    // ---- manual apps ----

    [Fact]
    public void Manual_row_opens_vendor_link_or_a_web_search()
    {
        var env = New();
        env.Vm.LoadFrom(WriteList(env.Dir, SampleApps()));
        var gamma = env.Vm.ManualItems.Single(i => i.Name == "Gamma Tool");
        var delta = env.Vm.ManualItems.Single(i => i.Name == "Delta Suite");
        Assert.True(gamma.HasVendorLink);
        Assert.False(delta.HasVendorLink);

        gamma.OpenLinkCommand.Execute(null);
        delta.OpenLinkCommand.Execute(null);

        Assert.Equal("https://gamma.example/download", env.Dialogs.Opened[0]);
        Assert.StartsWith("https://www.google.com/search?q=Delta%20Suite", env.Dialogs.Opened[1]);
        Assert.Empty(env.Runner.Calls);
        env.Dir.Dispose();
    }

    // ---- misc ----

    [Fact]
    public void Mode_pills_are_exclusive()
    {
        var env = New();
        Assert.True(env.Vm.ShowSave);
        env.Vm.ShowRestore = true;
        Assert.False(env.Vm.ShowSave);
        env.Vm.ShowRestore = false; // unticking one selects the other
        Assert.True(env.Vm.ShowSave);
        env.Dir.Dispose();
    }

    [Fact]
    public void Every_apps_string_exists_in_both_languages()
    {
        var keys = new[] { "NavApps", "AppsPageTitle", "AppsPageSub", "AppsModeSave", "AppsModeRestore", "AppsSaveButton", "AppsInstall",
            "AppsCancel", "AppsOpenDownload", "AppsSearchWeb", "AppsSt_Installed", "AppsSt_Failed", "AppsRestoreDone", "AppsSaved" };
        var l = Loc.Instance;
        string before = l.CurrentCode;
        try
        {
            foreach (var code in new[] { "en", "tr" })
            {
                l.SetCulture(code);
                foreach (var k in keys) Assert.NotEqual(k, l[k]);
            }
            l.SetCulture("en");
            var en = l["AppsModeSave"];
            l.SetCulture("tr");
            Assert.NotEqual(en, l["AppsModeSave"]);
        }
        finally { l.SetCulture(before); }
    }
}
