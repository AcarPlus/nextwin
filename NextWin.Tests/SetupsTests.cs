using System.IO.Compression;
using NextWin.Core.Apps;
using NextWin.Core.IO;
using NextWin.Core.Registry;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>App search, grouped lists, setup finder / collector / library and the Setup files tab.</summary>
public class SetupsTests
{
    // ---- search ----
    [Theory]
    [InlineData("intel", "INTEL Graphics Command Center")]
    [InlineData("istanbul", "İSTANBUL")]
    [InlineData("ışık", "ISIK Yazılım")]
    [InlineData("gorev cubugu", "Görev Çubuğu")]
    [InlineData("studio obs", "OBS Studio")]
    [InlineData("", "anything")]
    public void Search_is_case_and_Turkish_letter_insensitive(string q, string field) => Assert.True(AppSearch.Matches(q, field));

    [Fact]
    public void Search_needs_every_word()
    {
        Assert.False(AppSearch.Matches("obs zoom", "OBS Studio"));
        Assert.True(AppSearch.Matches("zoom", "OBS Studio", "Zoom Video"));
    }

    // ---- finder ----
    private sealed class FakeDetails : IFileDetails
    {
        public readonly Dictionary<string, (string?, string?, string?, string?)> Map = new(StringComparer.OrdinalIgnoreCase);
        public (string? Product, string? Company, string? Description, string? Version) Read(string path) =>
            Map.TryGetValue(Path.GetFileName(path), out var d) ? d : default;
    }

    private static SetupFile F(string path, string? product = null, string? company = null, string? version = null, string? desc = null) =>
        new(path, 1000, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), SetupOrigin.Downloads, product, company, desc, version);

    private static AppEntry App(string name, string? publisher = null, string? version = null) =>
        new() { Name = name, Publisher = publisher, Version = version, Source = AppSource.Manual };

    [Fact]
    public void Score_prefers_product_name_then_description_then_file_name()
    {
        var obs = App("OBS Studio", "OBS Project", "30.1");
        Assert.Equal(100 + 10 + 15 + 5, SetupFinder.Score(obs, F(@"D:\x\OBS-Studio-30.1-Windows-Installer.exe", "OBS Studio", "OBS Project", "30.1.0")));
        Assert.Equal(65 + 5, SetupFinder.Score(obs, F(@"D:\x\obs-studio-30.1-full-installer.exe")));
        Assert.Equal(80, SetupFinder.Score(App("Mozilla Firefox (x64 en-US)"), F(@"D:\x\ff.exe", "Firefox")));
        Assert.Equal(75 + 5, SetupFinder.Score(App("Everything"), F(@"D:\x\e.exe", "voidtools", desc: "Everything Setup")));
        Assert.Equal(0, SetupFinder.Score(App("Git"), F(@"D:\x\digital-photo.exe")));
        Assert.Equal(0, SetupFinder.Score(App("Setup"), F(@"D:\x\setup.exe", "Setup")));
        // A vendor's other installer is not this app's (seen on a real PC: drivers matched to the vendor's app setup).
        Assert.Equal(0, SetupFinder.Score(App("NVIDIA HD Ses Sürücüsü 1.4.6.6", "NVIDIA Corporation"), F(@"D:\x\NVIDIA_app_v11.exe", "NVIDIA App", "NVIDIA Corporation")));
        Assert.Equal(0, SetupFinder.Score(App("Microsoft ODBC Driver 17 for SQL Server", "Microsoft Corporation"),
            F(@"D:\x\SQL2025-SSEI-Expr.exe", "Microsoft SQL Server", "Microsoft Corporation")));
    }

    [Fact]
    public void Best_picks_the_highest_score_then_the_newest()
    {
        var app = App("7-Zip", "Igor Pavlov", "24.08");
        var old = F(@"D:\a\7z2301-x64.exe", "7-Zip", "Igor Pavlov", "23.01") with { LastWriteUtc = new DateTime(2023, 1, 1) };
        var cur = F(@"D:\a\7z2408-x64.exe", "7-Zip", "Igor Pavlov", "24.08");
        var other = F(@"D:\a\winrar.exe", "WinRAR");
        Assert.Same(cur, SetupFinder.Best(app, new[] { old, other, cur }));
        Assert.Null(SetupFinder.Best(App("Blender"), new[] { old, other, cur }));
    }

    [Fact]
    public void Collect_finds_installers_once_and_honours_non_recursive_roots()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(@"C:\U\Downloads\a.exe", 10);
        fs.AddFile(@"C:\U\Downloads\sub\b.msi", 20);
        fs.AddFile(@"C:\U\Downloads\notes.txt", 5);
        fs.AddFile(@"C:\Src\c.exe", 30);
        fs.AddFile(@"C:\Src\deep\d.exe", 40);
        var det = new FakeDetails();
        det.Map["a.exe"] = ("Alpha", "A Corp", null, "1.0");
        var found = new SetupFinder(fs, det).Collect(new[]
        {
            new SetupRoot(@"C:\U\Downloads", SetupOrigin.Downloads),
            new SetupRoot(@"C:\U\Downloads", SetupOrigin.UserFolder),
            new SetupRoot(@"C:\Src", SetupOrigin.Registry, Recurse: false),
            new SetupRoot(@"C:\Missing", SetupOrigin.UserFolder),
        }, CancellationToken.None);
        Assert.Equal(new[] { "a.exe", "b.msi", "c.exe" }, found.Select(f => f.FileName).OrderBy(x => x));
        Assert.Equal("Alpha", found.Single(f => f.FileName == "a.exe").Product);
        Assert.Equal(SetupOrigin.Downloads, found.Single(f => f.FileName == "b.msi").Origin);
    }

    [Fact]
    public void Registry_install_sources_skip_drive_roots_network_and_Windows()
    {
        using var dir = new TempDir();
        var reg = new MemoryRegistryStore();
        const string U = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        reg.Set(RegHive.LocalMachine, U + @"\A", "InstallSource", RegValue.Str(dir.Path + "\\"));
        reg.Set(RegHive.LocalMachine, U + @"\B", "InstallSource", RegValue.Str(@"C:\"));
        reg.Set(RegHive.LocalMachine, U + @"\C", "InstallSource", RegValue.Str(@"\\server\share"));
        reg.Set(RegHive.LocalMachine, U + @"\D", "InstallSource", RegValue.Str(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\Installer"));
        reg.Set(RegHive.LocalMachine, U + @"\E", "InstallSource", RegValue.Str(dir.Path));
        var roots = SetupFinder.RegistryRoots(reg);
        var r = Assert.Single(roots);
        Assert.Equal(dir.Path, r.Path, ignoreCase: true);
        Assert.False(r.Recurse);
    }

    // ---- collector + library ----
    private static string MakeFile(string dir, string name, int size = 2048)
    {
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, Enumerable.Range(0, size).Select(i => (byte)(i % 251)).ToArray());
        return p;
    }

    [Fact]
    public async Task Collected_folder_has_files_manifest_and_app_list_and_opens_on_the_new_PC()
    {
        using var t = new TempDir();
        var src1 = MakeFile(t.File("src1"), "setup.exe");
        var src2 = MakeFile(t.File("src2"), "setup.exe", 4096);
        var apps = new[] { App("Alpha", "A"), App("Beta", "B") };
        var folder = t.File(SetupCollector.FolderName(new DateTime(2026, 11, 29)));
        var logs = new List<string>();
        var r = await SetupCollector.CollectAsync(new[] { new SetupPick(apps[0], src1, 2048), new SetupPick(apps[1], src2, 4096) },
            folder, false, "{\"Format\":\"nextwin-apps\"}", (_, _, _) => { }, logs.Add, CancellationToken.None);

        Assert.Equal(2, r.Copied);
        Assert.Equal(0, r.Failed);
        Assert.True(File.Exists(Path.Combine(folder, "setup.exe")));
        Assert.True(File.Exists(Path.Combine(folder, "setup (2).exe")));
        Assert.True(File.Exists(Path.Combine(folder, SetupCollector.AppListName)));

        var lib = SetupLibrary.FindNear(t.File("nextwin-apps.json"));
        Assert.NotNull(lib);
        var item = lib!.Find(App("beta", "B"));
        Assert.Equal("setup (2).exe", item!.File);
        Assert.Equal(4096, new FileInfo(lib.Prepare(item, t.File("tmp"))).Length);
        Assert.Null(lib.Find(App("Gamma")));
    }

    [Fact]
    public async Task Zip_option_leaves_one_zip_that_installs_from_a_temp_copy()
    {
        using var t = new TempDir();
        var src = MakeFile(t.File("src"), "AlphaSetup.exe", 10000);
        var folder = t.File("nextwin-kurulumlar-2026-11-29");
        var r = await SetupCollector.CollectAsync(new[] { new SetupPick(App("Alpha"), src, 10000) }, folder, true, null,
            (_, _, _) => { }, _ => { }, CancellationToken.None);
        Assert.True(r.Zipped);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(folder + ".zip", r.Output);

        var lib = SetupLibrary.TryOpen(r.Output)!;
        Assert.True(lib.IsZip);
        var run = lib.Prepare(lib.Find(App("Alpha"))!, t.File("run"));
        Assert.Equal(t.File(@"run\AlphaSetup.exe"), run);
        Assert.Equal(10000, new FileInfo(run).Length);
        // FindNear also finds the zip next to a list.
        Assert.NotNull(SetupLibrary.FindNear(t.File("list.json")));
    }

    [Fact]
    public async Task Winget_installers_and_profile_go_into_the_folder_too()
    {
        using var t = new TempDir();
        var calls = new List<string>();
        var runner = new FakeProcessRunner((file, args, _) =>
        {
            calls.Add(file + " " + args);
            var dir = args.Split("--download-directory \"")[1].Split('"')[0];
            if (args.Contains("Bad.App")) return 1;
            MakeFile(dir, "Discord_1.0.9_Machine_X64_exe_en-US.exe", 3000);
            File.WriteAllText(Path.Combine(dir, "Discord_1.0.9.yaml"), "manifest");
            return 0;
        });
        var winget = new List<AppEntry>
        {
            new() { Name = "Discord", Source = AppSource.Winget, PackageId = "Discord.Discord" },
            new() { Name = "Bad", Source = AppSource.Winget, PackageId = "Bad.App" },
            new() { Name = "Evil", Source = AppSource.Winget, PackageId = "x\" & calc" },
            new() { Name = "WhatsApp", Source = AppSource.Store, PackageId = "9NKSQGP7F2NH" },
        };
        var folder = t.File("out");
        var r = await SetupCollector.CollectAsync(Array.Empty<SetupPick>(), folder, false, null, (_, _, _) => { }, _ => { },
            CancellationToken.None, new CollectExtras(winget, runner, "{\"Format\":\"nextwin-profile\"}"));

        Assert.Equal(2, calls.Count); // the unsafe id and the Store app never reach winget
        Assert.Contains("--id \"Discord.Discord\" --exact --source winget", calls[0]);
        Assert.Equal(1, r.Copied);
        Assert.Equal(1, r.Failed);
        Assert.True(File.Exists(Path.Combine(folder, "Discord_1.0.9_Machine_X64_exe_en-US.exe")));
        Assert.False(Directory.EnumerateDirectories(folder).Any()); // scratch folders removed
        Assert.True(File.Exists(Path.Combine(folder, SetupCollector.ProfileName)));
        var lib = SetupLibrary.TryOpen(folder)!;
        Assert.NotNull(lib.Find(winget[0]));
    }

    [Fact]
    public async Task Profile_replaces_the_app_list_and_winget_installers_are_optional()
    {
        using var r = new Rig();
        var runner = new FakeProcessRunner((_, args, _) =>
        {
            MakeFile(args.Split("--download-directory \"")[1].Split('"')[0], "app.msi");
            return 0;
        });
        r.Vm.WingetApps = () => Task.FromResult<IReadOnlyList<AppEntry>>(new[]
        {
            new AppEntry { Name = "Git", Source = AppSource.Winget, PackageId = "Git.Git" },
            new AppEntry { Name = "WhatsApp", Source = AppSource.Store, PackageId = "9NKSQGP7F2NH" },
        });
        r.Vm.Runner = runner;
        IReadOnlyList<AppEntry>? inProfile = null;
        r.Vm.ProfileJson = apps => { inProfile = apps; return "{}"; };
        await r.Vm.ScanAsync();
        foreach (var i in r.Vm.Items) i.Selected = false;
        Assert.True(r.Vm.CanIncludeWinget && r.Vm.CanIncludeProfile && r.Vm.UseAppList);
        r.Vm.UseProfile = true;
        Assert.False(r.Vm.UseAppList);
        r.Vm.IncludeWinget = true;
        Assert.Contains("1", r.Vm.IncludeWingetText); // the Store app cannot be downloaded
        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        Assert.True(File.Exists(Path.Combine(r.Vm.TargetFolder, "app.msi")));
        Assert.True(File.Exists(Path.Combine(r.Vm.TargetFolder, SetupCollector.ProfileName)));
        Assert.False(File.Exists(Path.Combine(r.Vm.TargetFolder, SetupCollector.AppListName)));
        Assert.Equal(new[] { "Git", "WhatsApp" }, inProfile!.Select(a => a.Name));
        Assert.Single(runner.Calls);
    }

    [Fact]
    public void Manifest_never_carries_a_path()
    {
        var m = SetupManifest.Parse("""
            {"Format":"nextwin-setups","Version":1,"Items":[
              {"Name":"A","File":"..\\evil.exe"},{"Name":"B","File":"sub/b.exe"},{"Name":"C","File":"c.txt"},
              {"Name":"D","File":"C:\\x\\d.exe"},{"Name":"E","File":"ok.msi"},{"Name":"","File":"x.exe"}]}
            """);
        Assert.Equal(new[] { "E" }, m.Items.Select(i => i.Name));
        Assert.Throws<InvalidDataException>(() => SetupManifest.Parse("{\"Format\":\"other\"}"));
        Assert.Null(SetupLibrary.TryOpen(Path.GetTempPath()));
    }

    [Fact]
    public async Task Cancel_removes_the_half_copied_file()
    {
        using var t = new TempDir();
        var src = MakeFile(t.File("src"), "a.exe");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SetupCollector.CollectAsync(
            new[] { new SetupPick(App("A"), src, 2048) }, t.File("out"), false, null, (_, _, _) => { }, _ => { }, cts.Token));
        Assert.False(File.Exists(t.File(@"out\a.exe")));
    }

    // ---- Setup files tab ----
    private sealed class Rig : IDisposable
    {
        public readonly TempDir T = new();
        public readonly FakeDetails Details = new();
        public readonly FakeDialogs Dialogs = new();
        public readonly List<IReadOnlyList<string>> SavedFolders = new();
        public string? PickAnswer;
        public IReadOnlyList<AppEntry>? Listed;
        public SetupsViewModel Vm { get; }
        public string Downloads => T.File("Downloads");

        public Rig(IEnumerable<string>? folders = null)
        {
            MakeFile(Downloads, "AlphaSetup-2.0.exe");
            MakeFile(Downloads, "random.exe");
            Details.Map["AlphaSetup-2.0.exe"] = ("Alpha", "A Corp", null, "2.0");
            var apps = new[] { App("Alpha", "A Corp", "2.0"), App("Beta Tool"), App("Gamma") };
            Vm = new SetupsViewModel(() => Task.FromResult<IReadOnlyList<AppEntry>>(apps),
                new SetupFinder(new RealFileSystem(), Details), () => new[] { new SetupRoot(Downloads, SetupOrigin.Downloads) },
                folders ?? Array.Empty<string>(), f => SavedFolders.Add(f), Dialogs, _ => PickAnswer,
                list => { Listed = list; return "{\"Format\":\"nextwin-apps\"}"; },
                () => T.File("Docs"), now: () => new DateTime(2026, 11, 29)) { Zip = false };
        }

        public void Dispose() => T.Dispose();
    }

    [Fact]
    public async Task Tab_groups_winget_found_missing_ticks_all_and_filters()
    {
        using var r = new Rig();
        r.Vm.WingetApps = () => Task.FromResult<IReadOnlyList<AppEntry>>(new[] { new AppEntry { Name = "Git", Source = AppSource.Winget, PackageId = "Git.Git" } });
        await r.Vm.ScanAsync();
        Assert.Equal(new[] { "Git" }, r.Vm.WingetItems.Select(i => i.Name));
        Assert.Equal(new[] { "Alpha" }, r.Vm.FoundItems.Select(i => i.Name));
        Assert.Equal(new[] { "Beta Tool", "Gamma" }, r.Vm.MissingItems.Select(i => i.Name));
        Assert.True(r.Vm.ShowWingetGroup && r.Vm.ShowFoundGroup && r.Vm.ShowMissingGroup);
        Assert.All(r.Vm.Items, i => Assert.True(i.Selected));
        Assert.Equal(4, r.Vm.SelectedCount);
        Assert.Equal(SetupOrigin.Downloads, r.Vm.FoundItems[0].File!.Origin);
        Assert.Equal(r.T.File(@"Docs\nextwin-kurulumlar-2026-11-29"), r.Vm.TargetFolder);

        r.Vm.FilterWinget = true;
        Assert.True(r.Vm.ShowWingetGroup);
        Assert.False(r.Vm.ShowFoundGroup || r.Vm.ShowMissingGroup);
        r.Vm.FilterMissing = true;
        Assert.False(r.Vm.ShowWingetGroup || r.Vm.ShowFoundGroup);
        Assert.Equal(new[] { "Beta Tool", "Gamma" }, r.Vm.Items.Where(i => i.IsVisible).Select(i => i.Name));
        r.Vm.SearchText = "gam";
        Assert.Equal(new[] { "Gamma" }, r.Vm.Items.Where(i => i.IsVisible).Select(i => i.Name));
        r.Vm.SelectNoneCommand.Execute(null); // only what is shown
        Assert.Equal(3, r.Vm.SelectedCount);
        r.Vm.FilterFound = true;
        Assert.True(r.Vm.ShowNoMatches);
    }

    [Fact]
    public async Task Ticked_apps_without_a_file_go_into_the_list_only()
    {
        using var r = new Rig();
        await r.Vm.ScanAsync();
        r.Vm.Items.Single(i => i.Name == "Beta Tool").Selected = false;
        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        Assert.Equal(new[] { "Alpha", "Gamma" }, r.Listed!.Select(a => a.Name).Order());
        Assert.Equal(new[] { "Alpha" }, SetupLibrary.TryOpen(r.Vm.TargetFolder)!.Manifest.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task User_folder_is_remembered_and_searched()
    {
        using var r = new Rig();
        var mine = r.T.File("MySetups");
        MakeFile(Path.Combine(mine, "tools"), "Beta-Tool-1.4-setup.exe");
        r.Dialogs.Folder = mine;
        await r.Vm.ScanAsync();
        r.Vm.AddFolderCommand.Execute(null);
        await Task.Delay(50);
        for (int i = 0; i < 100 && r.Vm.IsBusy; i++) await Task.Delay(20);
        Assert.Equal(new[] { mine }, r.SavedFolders.Last());
        var beta = r.Vm.Items.Single(i => i.Name == "Beta Tool");
        Assert.Equal(SetupOrigin.UserFolder, beta.File!.Origin);

        using var again = new Rig(new[] { mine });
        Assert.Equal(new[] { mine }, again.Vm.Folders.Select(f => f.Path));
    }

    [Fact]
    public async Task Pick_by_hand_and_collect()
    {
        using var r = new Rig();
        await r.Vm.ScanAsync();
        r.PickAnswer = MakeFile(r.T.File("Elsewhere"), "gamma_installer.msi", 5000);
        var gamma = r.Vm.Items.Single(i => i.Name == "Gamma");
        gamma.PickCommand.Execute(null);
        Assert.Equal(SetupOrigin.Picked, gamma.File!.Origin);
        Assert.True(gamma.Selected);
        Assert.Contains(gamma, r.Vm.FoundItems);
        Assert.DoesNotContain(gamma, r.Vm.MissingItems);

        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        var lib = SetupLibrary.TryOpen(r.Vm.TargetFolder)!;
        Assert.Equal(new[] { "Alpha", "Gamma" }, lib.Manifest.Items.Select(i => i.Name).OrderBy(x => x));
        Assert.True(File.Exists(Path.Combine(r.Vm.TargetFolder, SetupCollector.AppListName)));

        // A picked file survives a rescan; clearing it moves the row back under "no setup file".
        await r.Vm.ScanAsync();
        gamma = r.Vm.Items.Single(i => i.Name == "Gamma");
        Assert.Equal(SetupOrigin.Picked, gamma.File!.Origin);
        gamma.ClearCommand.Execute(null);
        Assert.False(gamma.HasFile);
        Assert.Contains(gamma, r.Vm.MissingItems);
    }

    // ---- My apps lists: groups, search, filter, install from the saved setups ----
    private static AppsViewModel AppsWith(IEnumerable<AppEntry> apps) =>
        new(_ => Task.FromResult(new ScanResult(apps.ToList(), true, null)), new FakeProcessRunner((_, _, _) => 0),
            new NoDialogs(), () => true, () => @"D:\Docs");

    private sealed class NoDialogs : IAppsDialogs
    {
        public string? PickSavePath(string suggestedName, string initialDir) => null;
        public string? PickOpenPath(string initialDir) => null;
        public void OpenUrl(string url) { }
    }

    private static List<AppEntry> Mixed() => new()
    {
        new() { Name = "Visual Studio Code", Publisher = "Microsoft", Source = AppSource.Winget, PackageId = "Microsoft.VisualStudioCode" },
        new() { Name = "Discord", Publisher = "Discord Inc.", Source = AppSource.Winget, PackageId = "Discord.Discord" },
        new() { Name = "WhatsApp", Publisher = "WhatsApp Inc.", Source = AppSource.Store, PackageId = "9NKSQGP7F2NH" },
        new() { Name = "İnternet İndirme Yöneticisi", Publisher = "Tonec", Source = AppSource.Manual },
    };

    [Fact]
    public async Task Restore_list_is_grouped_searchable_and_filterable()
    {
        using var t = new TempDir();
        var path = t.File("list.json");
        File.WriteAllText(path, SnapshotBuilder.Create(Mixed(), null).ToJson());
        var vm = AppsWith(Array.Empty<AppEntry>());
        vm.LoadFrom(path);
        vm.ShowRestore = true;
        Assert.Equal(new[] { 2, 1, 1 }, vm.RestoreGroups.Select(g => g.Items.Count));
        Assert.Contains("4", vm.ChipAllText);

        vm.SearchText = "internet";
        Assert.Equal(new[] { false, false, true }, vm.RestoreGroups.Select(g => g.IsVisible));
        Assert.Contains("1", vm.ChipManualText);
        vm.SearchText = "";
        vm.FilterWinget = true;
        Assert.Equal(new[] { true, false, false }, vm.RestoreGroups.Select(g => g.IsVisible));
        vm.FilterWinget = false;
        Assert.True(vm.FilterAll);

        vm.SearchText = "nothing like this";
        Assert.True(vm.ShowNoMatches);
    }

    [Fact]
    public async Task Restore_offers_Install_for_apps_with_a_saved_setup()
    {
        using var t = new TempDir();
        var src = MakeFile(t.File("src"), "idman.exe");
        var apps = Mixed();
        var folder = t.File("nextwin-kurulumlar-2026-11-29");
        await SetupCollector.CollectAsync(new[] { new SetupPick(apps[3], src, 2048) }, folder, false,
            NextWin.Core.Apps.SnapshotBuilder.Create(apps, null).ToJson(), (_, _, _) => { }, _ => { }, CancellationToken.None);

        var vm = AppsWith(Array.Empty<AppEntry>());
        var launched = new List<string>();
        vm.SetupLauncher = launched.Add;
        vm.LoadFrom(Path.Combine(folder, SetupCollector.AppListName));
        Assert.True(vm.HasLibrary);
        var idm = vm.ManualItems.Single();
        Assert.True(idm.HasSetup);
        Assert.Equal(new[] { 2, 1, 1 }, vm.RestoreGroups.Select(g => g.Items.Count));
        Assert.True(vm.RestoreGroups[2].UsesManualRows);
        idm.RunSetupCommand.Execute(null);
        Assert.Equal(new[] { Path.Combine(folder, "idman.exe") }, launched);
        Assert.Equal(RestoreStatus.Running, idm.Status);
    }

    [Fact]
    public async Task Tab_tells_sizes_while_downloading_and_shows_what_is_kept()
    {
        using var d = new SetupDownloadTests.Rig();
        using var r = new Rig();
        var app = d.App("Git.Git", new byte[2_000_000]);
        r.Vm.WingetApps = () => Task.FromResult<IReadOnlyList<AppEntry>>(new[] { app });
        r.Vm.Runner = d.Runner;
        r.Vm.Downloads = d.Downloads;
        await r.Vm.ScanAsync();
        Assert.False(r.Vm.HasKept);
        r.Vm.IncludeWinget = true;
        var texts = new List<string>();
        r.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(r.Vm.ProgressText)) lock (texts) texts.Add(r.Vm.ProgressText); };
        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        const string size = " MB";
        Assert.Contains(texts, t => t.Contains("Git.Git") && t.Contains(size));
        Assert.Equal("", r.Vm.ProgressText);
        Assert.True(r.Vm.HasKept);
        Assert.Contains(size, r.Vm.KeptText);
        r.Vm.ClearKeptCommand.Execute(null);
        for (int i = 0; i < 100 && r.Vm.HasKept; i++) await Task.Delay(20);
        Assert.False(r.Vm.HasKept);
    }

    [Fact]
    public async Task Tab_downloads_only_the_ticked_winget_apps()
    {
        using var r = new Rig();
        var runner = new FakeProcessRunner((_, args, _) =>
        {
            MakeFile(args.Split("--download-directory \"")[1].Split('"')[0], args.Split("--id \"")[1].Split('"')[0] + ".msi");
            return 0;
        });
        r.Vm.WingetApps = () => Task.FromResult<IReadOnlyList<AppEntry>>(new[]
        {
            new AppEntry { Name = "Git", Source = AppSource.Winget, PackageId = "Git.Git" },
            new AppEntry { Name = "7-Zip", Source = AppSource.Winget, PackageId = "7zip.7zip" },
            new AppEntry { Name = "VLC", Source = AppSource.Winget, PackageId = "VideoLAN.VLC" },
        });
        r.Vm.Runner = runner;
        await r.Vm.ScanAsync();
        Assert.Equal(new[] { "7-Zip", "Git", "VLC" }, r.Vm.WingetItems.Select(w => w.Name));
        Assert.All(r.Vm.WingetItems, w => Assert.True(w.Selected));

        r.Vm.SelectNoneCommand.Execute(null);
        Assert.False(r.Vm.CollectCommand.CanExecute(null));
        r.Vm.WingetItems.Single(w => w.Name == "VLC").Selected = true;
        Assert.Equal(1, r.Vm.WingetSelectedCount);
        await r.Vm.ScanAsync(); // ticks survive a rescan
        Assert.Equal(1, r.Vm.WingetSelectedCount);
        Assert.Equal(0, r.Vm.Items.Count(i => i.Selected));

        r.Vm.SearchText = "git";
        Assert.Equal(new[] { "Git" }, r.Vm.WingetItems.Where(w => w.IsVisible).Select(w => w.Name));
        r.Vm.SearchText = "";

        await r.Vm.CollectAsync(); // download off: list only
        Assert.Empty(runner.Calls);
        Assert.Equal(new[] { "VLC" }, r.Listed!.Select(a => a.Name));
        Directory.Delete(r.Vm.TargetFolder, true);

        r.Vm.IncludeWinget = true;
        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        Assert.Single(runner.Calls);
        Assert.True(File.Exists(Path.Combine(r.Vm.TargetFolder, "VideoLAN.VLC.msi")));
        Assert.False(File.Exists(Path.Combine(r.Vm.TargetFolder, "Git.Git.msi")));
    }

    [Fact]
    public async Task Package_carries_nextwin_and_opens_its_list_on_start()
    {
        using var r = new Rig();
        var exe = MakeFile(r.T.File("app"), "NextWin.exe", 4096);
        Assert.Equal(exe, SetupPackage.CopyableExe(exe));
        r.Vm.SelfExe = () => exe;
        Assert.True(r.Vm.CanIncludeSelf && r.Vm.IncludeSelf);
        await r.Vm.ScanAsync();
        await r.Vm.CollectAsync();
        Assert.False(r.Vm.MessageIsError, r.Vm.Message);
        var copy = Path.Combine(r.Vm.TargetFolder, SetupCollector.SelfName);
        Assert.Equal(4096, new FileInfo(copy).Length);
        var setups = SetupManifest.Parse(File.ReadAllText(Path.Combine(r.Vm.TargetFolder, SetupManifest.FileName)));
        Assert.DoesNotContain(setups.Items, i => i.File == SetupCollector.SelfName);

        // started from the package: the app list opens (the profile wins when it is there)
        Assert.Equal(Path.Combine(r.Vm.TargetFolder, SetupCollector.AppListName), SetupPackage.StartList(r.Vm.TargetFolder));
        Assert.False(File.Exists(Path.Combine(r.Vm.TargetFolder, SetupCollector.ProfileName)));
        File.WriteAllText(Path.Combine(r.Vm.TargetFolder, SetupCollector.ProfileName), "{}");
        Assert.Equal(Path.Combine(r.Vm.TargetFolder, SetupCollector.ProfileName), SetupPackage.StartList(r.Vm.TargetFolder));
        // a folder without the installers manifest is no package
        Assert.Null(SetupPackage.StartList(r.T.File("app")));
        Assert.Null(SetupPackage.StartList(null));
    }

    [Fact]
    public void A_framework_dependent_build_is_not_copied()
    {
        using var t = new TempDir();
        var exe = MakeFile(t.File("bin"), "NextWin.exe");
        MakeFile(t.File("bin"), "NextWin.dll");
        Assert.Null(SetupPackage.CopyableExe(exe));
        Assert.Null(SetupPackage.CopyableExe(t.File("missing.exe")));
    }

    [Fact]
    public void Defaults_zip_on_profile_choice_hidden_without_a_profile_source()
    {
        using var t = new TempDir();
        var vm = new SetupsViewModel(() => Task.FromResult<IReadOnlyList<AppEntry>>(Array.Empty<AppEntry>()),
            new SetupFinder(new RealFileSystem(), new FakeDetails()), () => Array.Empty<SetupRoot>(), Array.Empty<string>(), _ => { },
            new FakeDialogs(), _ => null, _ => "{}", () => t.Path);
        Assert.True(vm.Zip);
        Assert.True(vm.IncludeSelf);
        Assert.False(vm.CanIncludeProfile);
        vm.UseProfile = true;
        Assert.True(vm.UseAppList);
        Assert.StartsWith(t.Path, vm.TargetFolder);
    }

    [Fact]
    public void Self_option_is_hidden_without_a_copyable_exe()
    {
        using var r = new Rig();
        Assert.False(r.Vm.CanIncludeSelf);
        r.Vm.SelfExe = () => null;
        Assert.False(r.Vm.CanIncludeSelf);
    }
}
