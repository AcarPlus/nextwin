using System.Text;
using NextWin.Core.Apps;
using NextWin.Core.Registry;

namespace NextWin.Tests;

public class WingetParserTests
{
    /// <summary>Builds a fixed-width table the way winget prints it.</summary>
    internal static string Table(string[] headers, int[] widths, params string[][] rows)
    {
        string Line(string[] cells) => string.Concat(cells.Select((c, i) => i < cells.Length - 1 ? c.PadRight(widths[i]) : c)).TrimEnd();
        var sb = new StringBuilder();
        sb.Append("   - \r   \\ \r"); // spinner noise before the table
        sb.AppendLine(Line(headers));
        sb.AppendLine(new string('-', widths.Sum() + 6));
        foreach (var r in rows) sb.AppendLine(Line(r));
        return sb.ToString();
    }

    [Fact]
    public void ParseList_reads_columns_from_the_header()
    {
        var text = Table(new[] { "Name", "Id", "Version", "Available", "Source" }, new[] { 22, 24, 12, 10, 8 },
            new[] { "7-Zip 24.08 (x64)", "7zip.7zip", "24.08", "26.00", "winget" },
            new[] { "Some Tool", @"ARP\Machine\X64\Tool", "1.0" },
            new[] { "Weird", "Weird.App", "< 2.0", "", "winget" });

        var rows = WingetParsers.ParseList(text);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new WingetListRow("7-Zip 24.08 (x64)", "7zip.7zip", "24.08", "winget"), rows[0]);
        Assert.Equal(new WingetListRow("Some Tool", @"ARP\Machine\X64\Tool", "1.0", null), rows[1]);
        Assert.Equal("2.0", rows[2].Version);
    }

    [Fact]
    public void ParseList_works_with_turkish_headers_and_no_available_column()
    {
        var text = Table(new[] { "Ad", "Kimlik", "Sürüm", "Kaynak" }, new[] { 20, 24, 12, 8 },
            new[] { "Firefox", "Mozilla.Firefox", "130.0", "winget" },
            new[] { "Old App", "OldApp.OldApp", "Bilinmiyor", "" });

        var rows = WingetParsers.ParseList(text);

        Assert.Equal("winget", rows[0].Source);
        Assert.Null(rows[1].Version);
        Assert.Null(rows[1].Source);
    }

    [Fact]
    public void ParseList_returns_nothing_for_non_table_output() =>
        Assert.Empty(WingetParsers.ParseList("No installed package found matching input criteria."));

    [Fact]
    public void ParseExport_reads_ids_and_sources()
    {
        const string json = """
        {
          "Sources": [
            { "SourceDetails": { "Name": "winget" }, "Packages": [ { "PackageIdentifier": "7zip.7zip" }, { "PackageIdentifier": "" } ] },
            { "SourceDetails": { "Name": "msstore" }, "Packages": [ { "PackageIdentifier": "9NBLGGH4NNS1" } ] },
          ]
        }
        """;

        var list = WingetParsers.ParseExport(json);

        Assert.Equal(new[] { new ExportPackage("7zip.7zip", "winget"), new ExportPackage("9NBLGGH4NNS1", "msstore") }, list);
    }
}

public class UninstallScannerTests
{
    private const string Root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    [Fact]
    public void Scan_skips_system_components_updates_and_runtimes()
    {
        var reg = new MemoryRegistryStore();
        void Add(string key, params (string, RegValue)[] vals)
        {
            foreach (var (n, v) in vals) reg.Set(RegHive.LocalMachine, Root + "\\" + key, n, v);
        }
        Add("good", ("DisplayName", RegValue.Str("Good App")), ("Publisher", RegValue.Str("Good Inc")),
            ("DisplayVersion", RegValue.Str("1.2")), ("HelpLink", RegValue.Str("mailto:x@y")), ("URLInfoAbout", RegValue.Str("https://good.example")));
        Add("sys", ("DisplayName", RegValue.Str("Hidden Part")), ("SystemComponent", RegValue.DWord(1)));
        Add("child", ("DisplayName", RegValue.Str("Child")), ("ParentKeyName", RegValue.Str("good")));
        Add("upd", ("DisplayName", RegValue.Str("Some Patch")), ("ReleaseType", RegValue.Str("Security Update")));
        Add("vc", ("DisplayName", RegValue.Str("Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.40")));
        Add("noname", ("Publisher", RegValue.Str("Nobody")));
        reg.Set(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\user", "DisplayName", RegValue.Str("User App"));

        var list = UninstallScanner.Scan(reg);

        Assert.Equal(new[] { "Good App", "User App" }, list.Select(r => r.Name).OrderBy(n => n));
        var good = list.Single(r => r.Name == "Good App");
        Assert.Equal(new UninstallRecord("Good App", "Good Inc", "1.2", "https://good.example"), good);
    }
}

public class AppMergerTests
{
    [Fact]
    public void Merge_prefers_one_click_and_completes_truncated_ids()
    {
        var list = new List<WingetListRow>
        {
            new("Notepad++ (64-bit…", "Notepad++.Notepad++", "8.6", "winget"),
            new("Very Long Name App", "VeryLongPublisher.VeryLong…", "1.0", "winget"),
            new("Spotify", "9NCBCSZSJRSB", "1.2", "msstore"),
            new("Legacy Tool", @"ARP\Machine\X64\Legacy", "3.0", null),
            new("Sideloaded", @"MSIX\Some.Package_1.0_x64__abc", "1.0", null),
            new("Microsoft Edge", "Microsoft.Edge", "130", "winget"),
        };
        var export = new List<ExportPackage> { new("VeryLongPublisher.VeryLongName", "winget"), new("Mozilla.Firefox", "winget") };
        var uninstall = new List<UninstallRecord>
        {
            new("Notepad++ (64-bit x64)", "Don Ho", "8.6", "https://notepad-plus-plus.org"),
            new("Legacy Tool", "Old Corp", "3.0", "https://old.example"),
            new("Spotify", "Spotify AB", "1.2", null),
        };

        var apps = AppMerger.Merge(list, export, uninstall);

        Assert.Equal(new[] { "Firefox", "Legacy Tool", "Notepad++ (64-bit x64)", "Spotify", "Very Long Name App" }, apps.Select(a => a.Name));
        var npp = apps.Single(a => a.PackageId == "Notepad++.Notepad++");
        Assert.Equal("Don Ho", npp.Publisher);
        Assert.Equal(AppSource.Winget, npp.Source);
        Assert.Equal("VeryLongPublisher.VeryLongName", apps.Single(a => a.Name == "Very Long Name App").PackageId);
        Assert.Equal(AppSource.Store, apps.Single(a => a.Name == "Spotify").Source);
        var legacy = apps.Single(a => a.Name == "Legacy Tool");
        Assert.Equal(AppSource.Manual, legacy.Source);
        Assert.Equal("https://old.example", legacy.Link);
        Assert.False(legacy.OneClick);
    }

    [Fact]
    public void Merge_without_winget_uses_the_registry_only()
    {
        var apps = AppMerger.Merge(null, null, new[] { new UninstallRecord("B", null, null, null), new UninstallRecord("A", null, "1", null) });
        Assert.Equal(new[] { "A", "B" }, apps.Select(a => a.Name));
        Assert.All(apps, a => Assert.Equal(AppSource.Manual, a.Source));
    }

    [Theory]
    [InlineData("7-Zip 26.06 (x64)", "7-Zip 24.08 (x64 edition)")]
    [InlineData("VLC media player 3.0.21", "VLC Media Player")]
    public void Normalize_ignores_versions_and_architecture(string a, string b) =>
        Assert.Equal(AppRules.Normalize(a), AppRules.Normalize(b));

    [Theory]
    [InlineData("7zip.7zip", true)]
    [InlineData("Notepad++.Notepad++", true)]
    [InlineData("9NBLGGH4NNS1", true)]
    [InlineData("foo & calc", false)]
    [InlineData("a\" --override \"x", false)]
    [InlineData("-x", false)]
    public void IsSafePackageId_rejects_command_line_tricks(string id, bool safe) =>
        Assert.Equal(safe, AppRules.IsSafePackageId(id));
}

public class AppSnapshotTests
{
    [Fact]
    public void Snapshot_round_trips()
    {
        var s = new AppSnapshot { Windows = "Windows 11 26100" };
        s.Apps.Add(new AppEntry { Name = "7-Zip", PackageId = "7zip.7zip", Source = AppSource.Winget });
        s.Apps.Add(new AppEntry { Name = "Tool", Link = "https://tool.example", Source = AppSource.Manual, Selected = false });

        var back = AppSnapshot.FromJson(s.ToJson());

        Assert.Equal(2, back.Apps.Count);
        Assert.True(back.Apps[0].OneClick);
        Assert.False(back.Apps[1].Selected);
        Assert.Contains("\"Winget\"", s.ToJson());
    }

    [Fact]
    public void Hand_edited_file_cannot_smuggle_commands_or_links()
    {
        const string json = """
        { "Format": "nextwin-apps", "Version": 1, "Apps": [
          { "Name": "Evil", "PackageId": "x & del /q c:\\*", "Source": "Winget" },
          { "Name": "Link", "Link": "javascript:alert(1)", "Source": "Manual" },
          { "Name": "", "Source": "Manual" },
          { "Name": "NoId", "Source": "Store" }
        ] }
        """;

        var s = AppSnapshot.FromJson(json);

        Assert.Equal(3, s.Apps.Count);
        Assert.All(s.Apps, a => Assert.False(a.OneClick));
        Assert.Null(s.Apps[0].PackageId);
        Assert.Null(s.Apps[1].Link);
        Assert.Equal(AppSource.Manual, s.Apps[2].Source);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "Format": "something-else", "Version": 1 }""")]
    [InlineData("""{ "Format": "nextwin-apps", "Version": 99 }""")]
    public void Foreign_or_newer_files_are_rejected(string json) =>
        Assert.Throws<InvalidDataException>(() => AppSnapshot.FromJson(json));
}

public class AppRestoreTests
{
    [Fact]
    public void Plan_installs_only_selected_one_click_apps()
    {
        var apps = new[]
        {
            new AppEntry { Name = "7-Zip", PackageId = "7zip.7zip", Source = AppSource.Winget },
            new AppEntry { Name = "Spotify", PackageId = "9NCBCSZSJRSB", Source = AppSource.Store },
            new AppEntry { Name = "Off", PackageId = "Off.Off", Source = AppSource.Winget, Selected = false },
            new AppEntry { Name = "Manual", Link = "https://x.example", Source = AppSource.Manual },
        };

        var steps = RestorePlanner.Plan(apps);

        Assert.Equal(2, steps.Count);
        Assert.StartsWith("install --id 7zip.7zip --exact --source winget --silent", steps[0].Args);
        Assert.Contains("--source msstore", steps[1].Args);
        Assert.All(steps, s => Assert.Equal("winget", s.File));
    }

    [Theory]
    [InlineData(0, RestoreStatus.Installed)]
    [InlineData(RestorePlanner.RebootRequired, RestoreStatus.Installed)]
    [InlineData(RestorePlanner.AlreadyInstalled, RestoreStatus.AlreadyInstalled)]
    [InlineData(RestorePlanner.NoApplicableUpgrade, RestoreStatus.AlreadyInstalled)]
    [InlineData(1, RestoreStatus.Failed)]
    public void Interpret_maps_winget_exit_codes(int code, RestoreStatus expected) =>
        Assert.Equal(expected, RestorePlanner.Interpret(code));

    [Fact]
    public async Task Restorer_continues_after_a_failure()
    {
        var runner = new FakeProcessRunner((_, args, line) =>
        {
            line("working");
            if (args.Contains("Bad.App")) throw new InvalidOperationException("boom");
            return args.Contains("Have.App") ? RestorePlanner.AlreadyInstalled : 0;
        });
        var steps = RestorePlanner.Plan(new[]
        {
            new AppEntry { Name = "Bad", PackageId = "Bad.App", Source = AppSource.Winget },
            new AppEntry { Name = "Have", PackageId = "Have.App", Source = AppSource.Winget },
            new AppEntry { Name = "New", PackageId = "New.App", Source = AppSource.Winget },
        });
        var final = new Dictionary<string, RestoreStatus>();

        await new AppRestorer(runner).RunAsync(steps, (s, st, _) => final[s.App.Name] = st, _ => { }, CancellationToken.None);

        Assert.Equal(RestoreStatus.Failed, final["Bad"]);
        Assert.Equal(RestoreStatus.AlreadyInstalled, final["Have"]);
        Assert.Equal(RestoreStatus.Installed, final["New"]);
        Assert.Equal(3, runner.Calls.Count);
    }

    [Fact]
    public async Task Restorer_marks_everything_cancelled_after_cancel()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var runner = new FakeProcessRunner((_, _, _) => 0);
        var steps = RestorePlanner.Plan(new[] { new AppEntry { Name = "A", PackageId = "A.A", Source = AppSource.Winget } });
        RestoreStatus last = RestoreStatus.Pending;

        await new AppRestorer(runner).RunAsync(steps, (_, st, _) => last = st, _ => { }, cts.Token);

        Assert.Equal(RestoreStatus.Cancelled, last);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Scanner_without_winget_reads_the_registry_only()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\x", "DisplayName", RegValue.Str("X App"));
        var runner = new FakeProcessRunner((_, _, _) => throw new Xunit.Sdk.XunitException("must not run winget"));
        using var tmp = new TempDir();

        var r = await new AppScanner(runner, reg).ScanAsync(false, tmp.Path, CancellationToken.None);

        Assert.False(r.UsedWinget);
        Assert.Equal("winget-missing", r.Warning);
        Assert.Equal("X App", Assert.Single(r.Apps).Name);
    }

    [Fact]
    public async Task Scanner_combines_winget_list_and_export()
    {
        var reg = new MemoryRegistryStore();
        using var tmp = new TempDir();
        var table = WingetParserTests.Table(new[] { "Name", "Id", "Version", "Source" }, new[] { 20, 30, 10, 8 },
            new[] { "7-Zip", "7zip.7zip", "24.08", "winget" });
        var runner = new FakeProcessRunner((_, args, line) =>
        {
            if (args.StartsWith("list"))
            {
                foreach (var l in table.Split('\n')) line(l.TrimEnd('\r'));
                return 0;
            }
            var file = args.Split('"')[1];
            File.WriteAllText(file, """{ "Sources": [ { "SourceDetails": { "Name": "winget" }, "Packages": [ { "PackageIdentifier": "7zip.7zip" }, { "PackageIdentifier": "Git.Git" } ] } ] }""");
            return 0;
        });

        var r = await new AppScanner(runner, reg).ScanAsync(true, tmp.Path, CancellationToken.None);

        Assert.True(r.UsedWinget);
        Assert.Null(r.Warning);
        Assert.Equal(new[] { "7-Zip", "Git" }, r.Apps.Select(a => a.Name));
        Assert.All(r.Apps, a => Assert.True(a.OneClick));
        Assert.Empty(Directory.GetFiles(tmp.Path)); // export temp file removed
    }
}
