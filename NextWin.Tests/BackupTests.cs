using NextWin.Core.Apps;
using NextWin.Core.Backup;
using NextWin.ViewModels;

namespace NextWin.Tests;

public class BackupTests
{
    internal static void Write(string root, string rel, string text, DateTime? time = null)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        if (time != null) File.SetLastWriteTimeUtc(p, time.Value);
    }

    internal static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>A small projects folder: a Python project with .venv, a node project, a .NET project with bin, a JDK whose bin stays.</summary>
    internal static void Projects(string src)
    {
        Write(src, @"app\main.py", "print('hi')", T0);
        Write(src, @"app\.venv\pyvenv.cfg", "home = C:\\Python311\nversion = 3.11.9\n");
        Write(src, @"app\.venv\Lib\site-packages\six-1.16.0.dist-info\METADATA", "Metadata-Version: 2.1\nName: six\nVersion: 1.16.0\n\nbody");
        Write(src, @"app\__pycache__\main.cpython-311.pyc", "x");
        Write(src, @"web\package.json", "{}", T0);
        Write(src, @"web\node_modules\left-pad\index.js", "x");
        Write(src, @"tool\Tool.csproj", "<Project/>", T0);
        Write(src, @"tool\bin\Debug\Tool.dll", "x");
        Write(src, @"jdk\bin\java.exe", "jdk", T0);
        Write(src, @"notes.txt", "hello", T0);
        Write(src, @"app\~$draft.docx", "lock");
    }

    [Fact]
    public void Glob_matches_like_the_skip_list_expects()
    {
        Assert.True(BackupExcludes.Glob("*.pyc", "a.pyc"));
        Assert.True(BackupExcludes.Glob("build_*", "build_release"));
        Assert.True(BackupExcludes.Glob("~$*", "~$x.docx"));
        Assert.True(BackupExcludes.Glob("rel-?", "rel-1"));
        Assert.False(BackupExcludes.Glob("rel-?", "rel-12"));
        Assert.False(BackupExcludes.Glob("*.pyc", "a.py"));
        Assert.True(BackupExcludes.Glob("*", ""));
    }

    [Fact]
    public void Parse_reads_folders_files_paths_and_comments()
    {
        var ex = BackupExcludes.Parse("# Group\nrenders/\n*.log  # logs\npath:a/b\nyol:c\\d\n\n");
        Assert.Equal(new[] { "renders" }, ex.DirPatterns);
        Assert.Equal(new[] { "*.log" }, ex.FilePatterns);
        Assert.Contains(@"a\b", ex.Paths);
        Assert.Contains(@"c\d", ex.Paths);
        Assert.True(ex.SkipDir("Renders", "x\\Renders", Array.Empty<string>()));
        Assert.True(ex.SkipDir("b", @"a\b", Array.Empty<string>()));
        Assert.False(ex.SkipDir("b", @"z\b", Array.Empty<string>()));
        Assert.True(ex.SkipFile("x.LOG"));
        Assert.True(ex.SkipFile("y.txt" + BackupScanner.TempSuffix));
    }

    [Fact]
    public void Scan_skips_rebuildables_and_records_them()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var scan = BackupScanner.ScanSource(src, BackupExcludes.Default);

        Assert.Equal(new[] { @"app\main.py", @"jdk\bin\java.exe", "notes.txt", @"tool\Tool.csproj", @"web\package.json" },
            scan.Files.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(new[] { @"app\.venv" }, scan.Venvs);
        Assert.Equal(new[] { "web" }, scan.NodeProjects);
        Assert.Equal(4, scan.SkippedDirs); // .venv, __pycache__, node_modules, tool\bin
    }

    [Fact]
    public void Same_size_and_time_within_two_seconds_or_one_hour_is_unchanged()
    {
        var s = new FileStamp(10, T0.Ticks);
        Assert.False(BackupScanner.IsChanged(s, new FileStamp(10, T0.AddSeconds(2).Ticks)));
        Assert.False(BackupScanner.IsChanged(s, new FileStamp(10, T0.AddHours(1).AddSeconds(-1).Ticks)));
        Assert.True(BackupScanner.IsChanged(s, new FileStamp(10, T0.AddSeconds(3).Ticks)));
        Assert.True(BackupScanner.IsChanged(s, new FileStamp(11, T0.Ticks)));
        Assert.True(BackupScanner.IsChanged(s, null));
    }

    [Fact]
    public void Backup_copies_changes_moves_deleted_files_and_purges_old_ones()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        var disk = dir.File("disk");
        var root = BackupDisks.BackupRootOf(disk);
        Projects(src);
        Write(src, @"big\data.bin", new string('x', 9_000_000), T0);
        BackupDisks.Mark(root, DateTime.Now);
        var now = new DateTime(2026, 12, 8, 15, 40, 0);

        var folders = new[] { new BackupFolder(src, "Projects") };
        var scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        var diff = BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders));
        Assert.Equal(6, diff.New.Count);
        var reports = new List<long>();
        var r = BackupCopier.Run(folders, root, scan, diff, 30, now, p => reports.Add(p.Bytes));
        Assert.Equal(6, r.Copied);
        Assert.Equal(0, r.Failed);
        Assert.Equal(diff.CopyBytes, r.Bytes);
        Assert.Equal(File.ReadAllText(Path.Combine(src, @"big\data.bin")), File.ReadAllText(Path.Combine(root, @"Projects\big\data.bin")));
        Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(root, @"Projects\notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(root, @"Projects\app\.venv")));
        Assert.Contains(diff.CopyBytes, reports);

        // second run: nothing to do
        scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        Assert.True(BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders)).IsEmpty);

        // change one, delete one, add one; an old deleted-files folder waits to be purged
        Write(src, "notes.txt", "hello again", T0.AddMinutes(5));
        File.Delete(Path.Combine(src, @"jdk\bin\java.exe"));
        Write(src, @"app\new.py", "new", T0);
        Directory.CreateDirectory(Path.Combine(root, BackupDisks.DeletedName, "2026-10-01_0900"));
        File.WriteAllText(Path.Combine(root, @"Projects\half.txt" + BackupScanner.TempSuffix), "x");
        scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        diff = BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders));
        Assert.Equal(new[] { @"Projects\app\new.py" }, diff.New);
        Assert.Equal(new[] { @"Projects\notes.txt" }, diff.Changed);
        Assert.Equal(new[] { @"Projects\jdk\bin\java.exe" }, diff.Deleted);
        Assert.Single(diff.Leftovers);
        r = BackupCopier.Run(folders, root, scan, diff, 30, now);
        Assert.Equal(2, r.Copied);
        Assert.Equal(1, r.Moved);
        Assert.Equal("hello again", File.ReadAllText(Path.Combine(root, @"Projects\notes.txt")));
        Assert.True(File.Exists(Path.Combine(root, @"_Silinenler\2026-12-08_1540\Projects\jdk\bin\java.exe")));
        Assert.False(Directory.Exists(Path.Combine(root, @"Projects\jdk")));
        Assert.False(Directory.Exists(Path.Combine(root, @"_Silinenler\2026-10-01_0900")));
        Assert.False(File.Exists(Path.Combine(root, @"Projects\half.txt" + BackupScanner.TempSuffix)));
    }

    [Fact]
    public void Stopping_keeps_finished_files_and_leaves_no_half_file()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        var root = BackupDisks.BackupRootOf(dir.File("disk"));
        Write(src, "a.txt", "a", T0);
        Write(src, "b.bin", new string('b', 9_000_000), T0);
        BackupDisks.Mark(root, DateTime.Now);
        var folders = new[] { new BackupFolder(src, "Projects") };
        var scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        var diff = BackupScanner.Diff(scan, new Dictionary<string, FileStamp>());
        using var cts = new CancellationTokenSource();
        var r = BackupCopier.Run(folders, root, scan, diff, 30, DateTime.Now, p => { if (p.FileIndex == 2) cts.Cancel(); }, null, cts.Token, reportEveryMs: 0);
        Assert.True(r.Stopped);
        Assert.Equal(1, r.Copied);
        Assert.True(File.Exists(Path.Combine(root, @"Projects\a.txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "Projects"), "*" + BackupScanner.TempSuffix));
        Assert.False(File.Exists(Path.Combine(root, @"Projects\b.bin")));
    }

    [Fact]
    public void Disk_marker_keeps_its_id_and_the_preferred_disk_wins()
    {
        using var dir = new TempDir();
        var a = dir.File("a") + "\\";
        var b = dir.File("b") + "\\";
        var idA = BackupDisks.Mark(BackupDisks.BackupRootOf(a), DateTime.Now);
        var idB = BackupDisks.Mark(BackupDisks.BackupRootOf(b), DateTime.Now);
        Assert.Equal(idA, BackupDisks.Mark(BackupDisks.BackupRootOf(a), DateTime.Now));
        Assert.NotEqual(idA, idB);
        var disks = new[]
        {
            new BackupDisk(dir.File("c") + "\\", "", 1, 1, true, false),
            new BackupDisk(a, "A", 1, 1, true, true), new BackupDisk(b, "B", 1, 1, true, true)
        };
        Assert.Equal("B", BackupDisks.Preferred(disks, idB)!.Label);
        Assert.Equal("A", BackupDisks.Preferred(disks, null)!.Label);
        Assert.Null(BackupDisks.Preferred(disks.Take(1).ToList(), idA));

        // a marker from the earlier tool without an id gets one, its other fields stay
        var old = BackupDisks.BackupRootOf(dir.File("old"));
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, BackupDisks.MarkerName), "{\"olusturma\": \"2026-01-01T00:00:00\"}");
        BackupDisks.Mark(old, DateTime.Now);
        Assert.Contains("2026-01-01T00:00:00", File.ReadAllText(Path.Combine(old, BackupDisks.MarkerName)));
        Assert.NotNull(BackupDisks.ReadId(old));

        File.WriteAllText(Path.Combine(old, BackupDisks.LastBackupName), "Son yedek: 2026-12-08 15:40\nKopyalanan: 3\n");
        Assert.Equal(new DateTime(2026, 12, 8, 15, 40, 0), BackupDisks.LastBackup(old));
    }

    [Fact]
    public void Packages_are_read_from_dist_info_with_editable_git_and_torch_index()
    {
        using var dir = new TempDir();
        var sp = dir.File("site");
        Write(sp, @"six-1.16.0.dist-info\METADATA", "Name: six\nVersion: 1.16.0\n\nName: ignored");
        Write(sp, @"mylib-0.1.dist-info\METADATA", "Name: mylib\nVersion: 0.1\n");
        Write(sp, @"mylib-0.1.dist-info\direct_url.json", "{\"url\": \"file:///C:/Projects/mylib\", \"dir_info\": {\"editable\": true}}");
        Write(sp, @"tool-2.0.dist-info\METADATA", "Name: tool\nVersion: 2.0\n");
        Write(sp, @"tool-2.0.dist-info\direct_url.json", "{\"url\": \"https://github.com/x/tool\", \"vcs_info\": {\"vcs\": \"git\", \"commit_id\": \"abc\"}}");
        Write(sp, @"torch-2.7.0+cu128.dist-info\METADATA", "Name: torch\nVersion: 2.7.0+cu128\n");
        var lines = DevEnvCollector.ReadPackages(sp);
        Assert.Equal(new[] { @"-e C:\Projects\mylib", "six==1.16.0", "tool @ git+https://github.com/x/tool@abc", "torch==2.7.0+cu128" }, lines);
        Assert.Equal(new[] { "--extra-index-url https://download.pytorch.org/whl/cu128" }, DevEnvCollector.ExtraIndexLines(lines));
        Assert.Equal(new[] { "six", "tool", "torch" }, DevEnvSetup.PackageNames(lines));
        Assert.Equal("my-lib", DevEnvSetup.NameOf("My_Lib==1"));
        Assert.Equal(new[] { "torch" }, DevEnvSetup.MissingPackages(lines, new[] { "SIX==1.0", "tool==2" }));
    }

    [Fact]
    public void Record_reads_the_earlier_tools_file()
    {
        var json = """
            {"kaynak": "C:\\Projects", "araclar": {"git": "git version 2.47", "dotnet": ["8.0.100", "10.0.100"], "java": "java 21"},
             "pythonlar": [{"surum": "3.13", "surum_tam": "3.13.1", "magaza": true, "paketler": ["requests==2.32"]}],
             "venvler": {"dublaj\\.venv": {"python": "3.11", "python_tam": "3.11.9", "paketler": ["six==1.16.0"]}},
             "node_projeleri": ["site"]}
            """;
        var r = DevEnvRecord.TryParse(json)!;
        Assert.Equal(@"C:\Projects", r.Source);
        Assert.Equal(new[] { "8.0.100", "10.0.100" }, r.Tools.DotNet);
        Assert.True(r.Pythons[0].Store);
        Assert.Equal("3.11", r.Venvs[@"DUBLAJ\.venv"].Python);
        var again = DevEnvRecord.TryParse(r.ToJson())!;
        Assert.Equal("git version 2.47", again.Tools.Git);
        Assert.Contains("\"venvler\"", r.ToJson());
        Assert.Null(DevEnvRecord.TryParse("not json"));
    }

    /// <summary>A PC where only Git and Python 3.13 are installed.</summary>
    internal static FakeProcessRunner NewPc(List<string> installed) => new((file, args, on) =>
    {
        if (file == "git" && args == "--version") { on("git version 2.47.1"); return 0; }
        if (file == "py" && args.StartsWith("-3.13 ")) { on(@"C:\Py313\python.exe"); return 0; }
        if (file == "py" && args.StartsWith("-3.11 ") && installed.Contains("Python.Python.3.11")) { on(@"C:\Py311\python.exe"); return 0; }
        if (file.EndsWith("python.exe") && args.StartsWith("-c ")) { on("[\"3.13.1\", \"C:\\\\Py313\\\\python.exe\", [], \"\"]"); return 0; }
        if (file == "winget") { installed.Add(args.Split(' ')[2]); return 0; }
        if (file.EndsWith("python.exe") || file == "cmd.exe") return 0;
        throw new System.ComponentModel.Win32Exception("not found");
    });

    private static DevEnvSetup NewSetup(FakeProcessRunner runner, TempDir dir) =>
        new(runner, dir.File("tmp")) { PythonCandidates = _ => Array.Empty<string>() };

    internal static DevEnvRecord SampleRecord() => new()
    {
        Source = @"C:\Projects",
        Tools = new DevTools { Git = "git version 2.47", Node = "v22.1.0", DotNet = new() { "10.0.100" }, Java = "java 21" },
        Pythons = new() { new GlobalPython { Version = "3.13", Packages = new() { "requests==2.32" } } },
        Venvs = new(StringComparer.OrdinalIgnoreCase) { [@"dublaj\.venv"] = new VenvInfo { Python = "3.11", Packages = new() { "six==1.16.0", @"-e C:\nowhere\lib" } } },
        NodeProjects = new() { "site" },
    };

    [Fact]
    public async Task Plan_lists_what_this_pc_misses()
    {
        using var dir = new TempDir();
        var runner = NewPc(new List<string>());
        var items = await NewSetup(runner, dir).PlanAsync(SampleRecord(), dir.Path, CancellationToken.None);
        string State(string name) => items.First(i => i.Name == name) is var i && !i.CanInstall ? "manual" : i.Installed ? "ok" : "missing";
        Assert.Equal("ok", State("Git"));
        Assert.Equal("missing", State("Node.js"));
        Assert.Equal("missing", State(".NET 10 SDK"));
        Assert.Equal("manual", State("Java"));
        Assert.Equal("missing", State("Python 3.11"));
        Assert.Equal("ok", items.First(i => i.Kind == EnvItemKind.Tool && i.Name == "Python 3.13").Installed ? "ok" : "missing");
        var global = items.Single(i => i.Kind == EnvItemKind.GlobalPackages);
        Assert.Equal(1, global.Missing);
        Assert.Equal("missing", State(@"dublaj\.venv"));
        Assert.Equal("missing", State("site"));
    }

    [Fact]
    public async Task Install_runs_tools_first_then_pip_and_npm()
    {
        using var dir = new TempDir();
        var installed = new List<string>();
        var runner = NewPc(installed);
        var setup = NewSetup(runner, dir);
        var rec = SampleRecord();
        var items = (await setup.PlanAsync(rec, dir.Path, CancellationToken.None)).Where(i => !i.Installed && i.CanInstall).ToList();
        runner.Calls.Clear();
        var statuses = new Dictionary<string, RestoreStatus>();
        var log = new List<string>();
        await setup.RunAsync(items.AsEnumerable().Reverse().ToList(), rec, dir.Path, (i, s) => statuses[i.Name] = s, log.Add, CancellationToken.None);

        Assert.All(statuses.Values, s => Assert.Equal(RestoreStatus.Installed, s));
        Assert.Equal(new[] { "Microsoft.DotNet.SDK.10", "OpenJS.NodeJS.LTS", "Python.Python.3.11" }, installed.OrderBy(x => x));
        var calls = runner.Calls;
        int lastWinget = calls.FindLastIndex(c => c.StartsWith("winget"));
        Assert.True(calls.FindIndex(c => c.Contains("-m venv")) > lastWinget);
        Assert.Contains(calls, c => c.StartsWith(@"C:\Py311\python.exe -m venv") && c.Contains(@"dublaj\.venv"));
        Assert.Contains(calls, c => c.StartsWith(@"C:\Py313\python.exe -m pip install"));
        Assert.Contains(calls, c => c.StartsWith("cmd.exe /d /c npm install --prefix"));
        Assert.Contains(log, l => l.Contains(@"skip -e C:\nowhere\lib"));
        Assert.False(Directory.Exists(dir.File("tmp")));
    }

    // ---- the tab ----

    private sealed class YesDialogs : IUiDialogs
    {
        public List<string> Asked { get; } = new();
        public bool Confirm(string message, bool warning = true) { Asked.Add(message); return Answer?.Invoke(message) ?? true; }
        public string? PickFolder(string initialDir) { Picks++; return Pick == null ? initialDir : Pick(initialDir); }
        public int Picks { get; private set; }
        public Func<string, string?>? Pick { get; init; }
        public Func<string, bool>? Answer { get; init; }
    }

    [Fact]
    public async Task The_first_backup_asks_for_the_folder_and_a_later_change_moves_the_backup()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var disks = () => (IReadOnlyList<BackupDisk>)new[] { new BackupDisk(diskRoot, "", 1L << 40, 1L << 40, true, BackupDisks.HasMarker(BackupDisks.BackupRootOf(diskRoot))) };
        string? pick = null;
        bool answer = true;
        var dialogs = new YesDialogs { Pick = _ => pick, Answer = _ => answer };
        var options = new BackupOptions { Source = src };
        var vm = new BackupViewModel(disks, NewPc(new List<string>()), options, null, dialogs) { FlushDisk = _ => true };
        await vm.EnsureStartedAsync();

        // cancelled: nothing is scanned, nothing is written
        await vm.ScanAsync();
        Assert.Equal(1, dialogs.Picks);
        Assert.False(vm.HasScanned);
        Assert.False(Directory.Exists(BackupDisks.BackupRootOf(diskRoot)));

        // chosen: the backup goes right there and it is not asked again
        pick = Path.Combine(diskRoot, @"Backups\PC");
        Directory.CreateDirectory(pick);
        await vm.ScanAsync();
        Assert.Equal(pick, vm.TargetText);
        await vm.BackupAsync();
        Assert.True(File.Exists(Path.Combine(pick, @"Projects\app\main.py")));
        Assert.False(Directory.Exists(BackupDisks.BackupRootOf(diskRoot)));
        Assert.EndsWith(Infrastructure.Loc.Instance["BkDoneFlushed"], vm.Message);
        await vm.ScanAsync();
        Assert.Equal(2, dialogs.Picks);
        Assert.True(vm.ShowUpToDate);

        // a fresh start finds it again
        var vm2 = new BackupViewModel(disks, NewPc(new List<string>()), options, null, dialogs);
        await vm2.EnsureStartedAsync();
        Assert.True(vm2.ShowUpToDate);

        // another folder on the same disk: the backup moves along, nothing is left to copy
        var old = pick;
        pick = Path.Combine(diskRoot, "Yeni");
        vm2.ChangeTargetCommand.Execute(null);
        Assert.Single(dialogs.Asked);
        Assert.Equal(pick, vm2.TargetText);
        Assert.True(BackupDisks.HasMarker(pick));
        Assert.False(Directory.Exists(old));
        await vm2.ScanAsync();
        Assert.True(vm2.ShowUpToDate);

        // somebody else's "Projects" in the picked folder and "no": a folder of our own inside it
        answer = false;
        pick = Path.Combine(diskRoot, "Baska");
        Write(pick, @"Projects\mine.txt", "x");
        vm2.ChangeTargetCommand.Execute(null);
        Assert.Equal(Path.Combine(pick, BackupDisks.FolderName), vm2.TargetText);
        Assert.True(File.Exists(Path.Combine(pick, @"Projects\mine.txt")));

        // a whole drive: the usual folder name, not the bare root
        pick = diskRoot;
        vm2.ChangeTargetCommand.Execute(null);
        Assert.Equal(BackupDisks.BackupRootOf(diskRoot), vm2.TargetText);

        // a folder inside the source is refused
        var before = vm2.TargetText;
        pick = Path.Combine(src, "app");
        vm2.ChangeTargetCommand.Execute(null);
        Assert.True(vm2.MessageIsError);
        Assert.Equal(before, vm2.TargetText);
    }

    [Fact]
    public async Task A_backup_moved_in_explorer_is_found_again_and_a_folder_chosen_on_purpose_stays()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var diskRoot = dir.File("usb") + "\\";
        var otherRoot = dir.File("usb2") + "\\";
        Directory.CreateDirectory(diskRoot);
        BackupDisk Disk(string r) => new(r, "", 1L << 40, 1L << 40, true, BackupDisks.HasMarker(BackupDisks.BackupRootOf(r)));
        var disks = () => (IReadOnlyList<BackupDisk>)new[] { otherRoot, diskRoot }.Where(Directory.Exists).Select(Disk).ToList();
        string? pick = BackupDisks.BackupRootOf(diskRoot);
        bool answer = true;
        var dialogs = new YesDialogs { Pick = _ => pick, Answer = _ => answer };
        var options = new BackupOptions { Source = src };
        BackupViewModel Start() => new(disks, NewPc(new List<string>()), options, null, dialogs) { FlushDisk = _ => true };

        Directory.CreateDirectory(pick);
        var vm = Start();
        await vm.EnsureStartedAsync();
        await vm.ScanAsync();
        await vm.BackupAsync();
        options.TargetRoot = options.TargetFolder = null; // as 1.3.1 left it: it knew no chosen folder

        // moved by hand: found by its id, nothing counts as new
        var moved = Path.Combine(diskRoot, @"Arsiv\PC\Yedek");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(pick, moved);
        var id = options.DiskId;
        vm = Start();
        await vm.EnsureStartedAsync();
        Assert.Equal(moved, vm.TargetText);
        Assert.True(vm.ShowUpToDate);
        Assert.Contains(moved, vm.Message);
        Assert.Equal(id, options.DiskId);
        Assert.Empty(dialogs.Asked);

        // a folder inside the backup means the backup itself
        pick = Path.Combine(moved, "Projects");
        vm.ChangeTargetCommand.Execute(null);
        Assert.Equal(moved, vm.TargetText);
        Assert.Empty(dialogs.Asked);

        // a folder around a backup the list does not know: asks, "yes" goes on with that backup
        options.TargetFolder = "Baska";
        vm = Start();
        vm.RefreshDisks();
        Assert.Equal(Path.Combine(diskRoot, "Baska"), vm.TargetText);
        pick = Path.Combine(diskRoot, "Arsiv");
        vm.ChangeTargetCommand.Execute(null);
        Assert.Equal(moved, vm.TargetText);
        Assert.Single(dialogs.Asked);

        // a new folder chosen on purpose ("no" to moving) is kept after a restart, also next to a disk with an old backup
        answer = false;
        pick = Path.Combine(diskRoot, "Yeni");
        Directory.CreateDirectory(pick);
        vm.ChangeTargetCommand.Execute(null);
        Assert.Null(options.DiskId);
        BackupDisks.Mark(BackupDisks.BackupRootOf(otherRoot), DateTime.Now);
        vm = Start();
        await vm.EnsureStartedAsync();
        Assert.Equal(pick, vm.TargetText);
        Assert.False(vm.HasScanned);
    }

    [Fact]
    public void Copy_keeps_times_and_attributes_of_small_and_large_files_and_empty_ones()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        var root = BackupDisks.BackupRootOf(dir.File("disk"));
        for (int i = 0; i < 300; i++) Write(src, $@"d{i % 7}\f{i}.txt", new string('a', i), T0.AddMinutes(i));
        Write(src, "large.bin", new string('b', 5_000_000), T0);
        var ro = Path.Combine(src, @"d0\f0.txt");
        File.SetCreationTimeUtc(ro, T0.AddDays(-9));
        File.SetAttributes(ro, FileAttributes.ReadOnly | FileAttributes.Hidden);
        BackupDisks.Mark(root, DateTime.Now);
        var folders = new[] { new BackupFolder(src, "Projects") };
        var scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        BackupResult Go(BackupDiff d) => BackupCopier.Run(folders, root, scan, d, 30, DateTime.Now);
        var r = Go(BackupScanner.Diff(scan, new Dictionary<string, FileStamp>()));
        Assert.Equal((301, 0, scan.TotalBytes), (r.Copied, r.Failed, r.Bytes));
        Assert.True(BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders)).IsEmpty);
        foreach (var rel in scan.Files.Keys)
            Assert.Equal(File.ReadAllBytes(Path.Combine(src, rel["Projects\\".Length..])), File.ReadAllBytes(Path.Combine(root, rel)));
        var copy = new FileInfo(Path.Combine(root, @"Projects\d0\f0.txt"));
        Assert.Equal(T0.AddDays(-9), copy.CreationTimeUtc);
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden, copy.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden));

        // a read-only copy is replaced by the newer file
        File.SetAttributes(ro, FileAttributes.Normal);
        Write(src, @"d0\f0.txt", "new", T0.AddDays(1));
        scan = BackupScanner.ScanFolders(folders, BackupExcludes.Default);
        r = Go(BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders)));
        Assert.Equal((1, 0), (r.Copied, r.Failed));
        Assert.Equal("new", File.ReadAllText(copy.FullName));

        // a half-written new file (pulled disk) has the wrong time: the next backup takes it again
        File.WriteAllText(Path.Combine(root, @"Projects\d1\f1.txt"), "?");
        Assert.Single(BackupScanner.Diff(scan, BackupScanner.ScanTargets(root, folders)).Changed);
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    }

    [Fact]
    public void Time_left_counts_small_files_by_number_and_large_ones_by_size()
    {
        var eta = new BackupEta(1000, 800_000_000);
        Assert.Null(eta.Remaining(TimeSpan.FromSeconds(1)));
        for (int i = 0; i < 500; i++) eta.SmallDone();
        Assert.Equal(20, eta.Remaining(TimeSpan.FromSeconds(10))!.Value.TotalSeconds, 1); // 10 s of small files + 10 s at 80 MB/s
        for (int i = 0; i < 500; i++) eta.SmallDone();
        eta.LargePhase(TimeSpan.FromSeconds(20));
        eta.LargeBytes(400_000_000);
        Assert.Equal(10, eta.Remaining(TimeSpan.FromSeconds(30))!.Value.TotalSeconds, 1); // measured: 40 MB/s
    }

    [Fact]
    public async Task Tab_finds_the_disk_shows_changes_and_backs_up()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var other = dir.File("other") + "\\";
        Directory.CreateDirectory(other);
        var disks = () => (IReadOnlyList<BackupDisk>)new[]
        {
            new BackupDisk(other, "Data", 1L << 40, 1L << 40, false, BackupDisks.HasMarker(BackupDisks.BackupRootOf(other))),
            new BackupDisk(diskRoot, "Backup USB", 1L << 40, 1L << 40, true, BackupDisks.HasMarker(BackupDisks.BackupRootOf(diskRoot)))
        };
        var saved = new List<BackupOptions>();
        var options = new BackupOptions { Source = src };
        var vm = new BackupViewModel(disks, NewPc(new List<string>()), options, o => saved.Add(o), new YesDialogs(),
            now: () => new DateTime(2026, 12, 8, 15, 40, 0));
        vm.SelfExe = () => typeof(BackupTests).Assembly.Location;

        await vm.EnsureStartedAsync();
        Assert.Null(vm.SelectedDisk); // two disks, none has a backup: the user picks
        Assert.False(vm.HasScanned);
        vm.SelectedDisk = vm.Disks[1];
        await vm.ScanAsync();
        Assert.Equal(5, vm.NewCount);
        Assert.Equal(5, vm.VisibleChanges.Count);
        vm.FilterDeleted = true;
        Assert.Empty(vm.VisibleChanges);
        Assert.True(vm.ShowNoMatches);
        vm.FilterAll = true;
        vm.SearchText = "main";
        Assert.Single(vm.VisibleChanges);
        vm.SearchText = "";

        await vm.BackupAsync();
        var root = BackupDisks.BackupRootOf(diskRoot);
        Assert.True(File.Exists(Path.Combine(root, @"Projects\app\main.py")));
        Assert.True(File.Exists(Path.Combine(root, BackupDisks.LastBackupName)));
        Assert.True(File.Exists(Path.Combine(root, BackupDisks.EnvName)));
        Assert.True(File.Exists(Path.Combine(root, "NextWin.exe")));
        var rec = DevEnvRecord.TryLoad(Path.Combine(root, BackupDisks.EnvName))!;
        Assert.Equal("3.11", rec.Venvs[@"app\.venv"].Python);
        Assert.Equal(new[] { "six==1.16.0" }, rec.Venvs[@"app\.venv"].Packages);
        Assert.Equal(BackupDisks.ReadId(root), options.DiskId);
        Assert.NotEmpty(saved);
        Assert.False(vm.MessageIsError);
        Assert.False(vm.HasScanned);

        // a fresh start (next day): the marked disk is picked and scanned by itself; nothing changed
        var vm2 = new BackupViewModel(disks, NewPc(new List<string>()), options);
        await vm2.EnsureStartedAsync();
        Assert.Equal("Backup USB", vm2.SelectedDisk!.Disk.Label);
        Assert.True(vm2.ShowUpToDate);
        Assert.Contains("15:40", vm2.LastBackupText);

        // the environment view reads the record from the disk; this PC misses the venv (deleted)
        Directory.Delete(Path.Combine(src, @"app\.venv"), true);
        vm2.ShowEnv = true;
        await vm2.CheckEnvAsync();
        Assert.True(vm2.HasEnvRecord);
        var venvRow = vm2.VenvRows.Single();
        Assert.True(venvRow.Selected);
        Assert.True(vm2.SelectedEnvCount >= 1);
    }

    [Fact]
    public async Task Skip_list_is_saved_and_used_by_the_next_scan()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var options = new BackupOptions { Source = src };
        var vm = new BackupViewModel(() => new[] { new BackupDisk(diskRoot, "", 1L << 40, 1L << 40, true, false) }, NewPc(new List<string>()), options);
        await vm.EnsureStartedAsync();
        Assert.NotNull(vm.SelectedDisk); // the only disk is picked
        vm.ShowExcludes = true;
        vm.ExcludesText += "\n# Mine\njdk/\n";
        Assert.True(vm.ExcludesDirty);
        vm.SaveExcludesCommand.Execute(null);
        Assert.NotNull(options.Excludes);
        await vm.ScanAsync();
        Assert.DoesNotContain(vm.VisibleChanges, r => r.Path.Contains("jdk"));
        Assert.True(vm.ShowChanges);
        vm.ResetExcludesCommand.Execute(null);
        vm.SaveExcludesCommand.Execute(null);
        Assert.Null(options.Excludes);
    }

    [Fact]
    public void Folder_list_refuses_overlaps_and_gives_every_folder_its_own_name()
    {
        var list = new List<BackupFolder>();
        Assert.Equal(AddFolderResult.Added, BackupFolders.Add(list, @"C:\Projects\", out _));
        Assert.Equal(AddFolderResult.AlreadyListed, BackupFolders.Add(list, @"c:/projects", out _));
        Assert.Equal(AddFolderResult.Nested, BackupFolders.Add(list, @"C:\Projects\app", out var other));
        Assert.Equal(@"C:\Projects", other!.Path);
        Assert.Equal(AddFolderResult.Nested, BackupFolders.Add(list, @"C:\", out _));
        Assert.Equal(AddFolderResult.Added, BackupFolders.Add(list, @"C:\Projects2", out _)); // only looks like a subfolder
        Assert.Equal(AddFolderResult.Added, BackupFolders.Add(list, @"D:\Work\Projects", out _));
        Assert.Equal(AddFolderResult.Added, BackupFolders.Add(list, @"D:\_silinenler", out _)); // the disk's own folder for deleted files
        Assert.Equal(AddFolderResult.Added, BackupFolders.Add(list, @"E:\", out _));
        Assert.Equal(new[] { "Projects", "Projects2", "Projects (2)", "_silinenler (2)", "Backup" }, list.Select(f => f.Target));
        Assert.Equal(@"E:\", list[^1].Path);
    }

    [Fact]
    public async Task Several_folders_go_to_the_same_disk_side_by_side()
    {
        using var dir = new TempDir();
        var a = dir.File(@"one\Projects");
        var b = dir.File(@"two\Projects");
        var c = dir.File("Photos");
        Projects(a);
        Projects(b);
        Write(b, "notes.txt", "the other one", T0);
        Write(c, @"2026\a.jpg", "jpg", T0);
        Write(c, @"raw\b.raw", "raw", T0);
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var root = BackupDisks.BackupRootOf(diskRoot);
        var options = new BackupOptions { Source = a, Excludes = BackupExcludes.DefaultText + "\npath:Photos\\raw\n" };
        BackupOptions? saved = null;
        var clock = new DateTime(2026, 12, 15, 12, 0, 0);
        BackupViewModel New() => new(() => new[] { new BackupDisk(diskRoot, "", 1L << 40, 1L << 40, true, BackupDisks.HasMarker(root)) },
            NewPc(new List<string>()), options, o => saved = o, now: () => clock);
        var vm = New();
        vm.AddFolders(new[] { b, c, Path.Combine(c, "2026") });
        Assert.True(vm.MessageIsError); // the last one is inside Photos
        Assert.Equal(new[] { a, b, c }, vm.Folders.Select(f => f.Path));
        Assert.Equal(3, saved!.Folders.Count);
        Assert.Equal(a, saved.Source);

        await vm.EnsureStartedAsync();
        await vm.ScanAsync();
        Assert.Equal(11, vm.NewCount); // 5 + 5 + 1 (Photos\raw is on the skip list)
        await vm.BackupAsync();
        Assert.Equal("hello", File.ReadAllText(Path.Combine(root, @"Projects\notes.txt")));
        Assert.Equal("the other one", File.ReadAllText(Path.Combine(root, @"Projects (2)\notes.txt")));
        Assert.True(File.Exists(Path.Combine(root, @"Photos\2026\a.jpg")));
        Assert.False(Directory.Exists(Path.Combine(root, @"Photos\raw")));
        var note = File.ReadAllText(Directory.GetFiles(root, "*.txt").Single(f => !f.EndsWith(BackupDisks.LastBackupName)));
        Assert.Contains(b, note);
        Assert.Contains("Projects (2)", note);

        // the record: the first folder relative as before, the others by full path; both are found on this PC
        var rec = DevEnvRecord.TryLoad(Path.Combine(root, BackupDisks.EnvName))!;
        Assert.Equal(new[] { @"app\.venv", Path.Combine(b, @"app\.venv") }, rec.Venvs.Keys);
        await vm.CheckEnvAsync();
        Assert.Equal(2, vm.VenvRows.Count());
        Assert.All(vm.VenvRows, r => Assert.True(r.Item.Installed));

        // the same file deleted in both: neither overwrites the other among the deleted files
        File.Delete(Path.Combine(a, "notes.txt"));
        File.Delete(Path.Combine(b, "notes.txt"));
        // and a folder that is gone (unplugged drive) is left out instead of looking deleted
        Directory.Move(c, c + "-away");
        clock = clock.AddDays(1);
        vm = New();
        await vm.EnsureStartedAsync();
        Assert.Equal(2, vm.DeletedCount);
        Assert.True(vm.MessageIsError);
        Assert.Contains(c, vm.Message);
        await vm.BackupAsync();
        Assert.Equal("hello", File.ReadAllText(Path.Combine(root, @"_Silinenler\2026-12-16_1200\Projects\notes.txt")));
        Assert.Equal("the other one", File.ReadAllText(Path.Combine(root, @"_Silinenler\2026-12-16_1200\Projects (2)\notes.txt")));
        Assert.True(File.Exists(Path.Combine(root, @"Photos\2026\a.jpg")));

        // taking a folder off the list leaves its copy alone
        vm.Folders[1].RemoveCommand.Execute(null);
        await vm.ScanAsync();
        Assert.True(vm.ShowUpToDate);
        Assert.True(File.Exists(Path.Combine(root, @"Projects (2)\tool\Tool.csproj")));
    }

    [Fact]
    public async Task A_folder_around_the_backup_itself_is_refused()
    {
        using var dir = new TempDir();
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var vm = new BackupViewModel(() => new[] { new BackupDisk(diskRoot, "", 1L << 40, 1L << 40, true, false) },
            NewPc(new List<string>()), new BackupOptions { Source = diskRoot });
        await vm.EnsureStartedAsync();
        await vm.ScanAsync();
        Assert.False(vm.HasScanned);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public async Task No_space_means_nothing_is_written()
    {
        using var dir = new TempDir();
        var src = dir.File("Projects");
        Projects(src);
        var diskRoot = dir.File("usb") + "\\";
        Directory.CreateDirectory(diskRoot);
        var vm = new BackupViewModel(() => new[] { new BackupDisk(diskRoot, "", 100, 5, true, false) }, NewPc(new List<string>()),
            new BackupOptions { Source = src }) { FreeSpace = _ => 5 };
        await vm.EnsureStartedAsync();
        await vm.ScanAsync();
        Assert.True(vm.HasChanges);
        await vm.BackupAsync();
        Assert.True(vm.MessageIsError);
        Assert.False(Directory.Exists(BackupDisks.BackupRootOf(diskRoot)));
        Assert.True(vm.HasChanges); // the list stays for another try
    }
}
