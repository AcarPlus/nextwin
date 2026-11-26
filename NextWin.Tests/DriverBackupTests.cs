using NextWin.Core.Drivers;

namespace NextWin.Tests;

/// <summary>Driver backup / restore with a fake pnputil and an in-memory folder: pnputil never runs.</summary>
public class DriverBackupTests
{
    private const string Folder = @"D:\Backup\nextwin-drivers";

    private static FakeProcessRunner Pnp(Func<string, Action<string>, int> handler) => new((_, args, on) => handler(args, on));

    [Fact]
    public async Task Export_counts_then_exports_into_the_folder_with_progress()
    {
        var runner = Pnp((args, on) =>
        {
            if (args == "/enum-drivers")
            {
                on("Published Name:     oem3.inf"); on("Original Name:      netcard.inf");
                on("Yayımlanan Ad:      oem7.inf"); on("Özgün Ad:           audio.inf");
                on("Published Name:     oem12.inf");
                return 0;
            }
            on("Exporting driver package:   oem3.inf (netcard.inf)");
            on("Driver package exported successfully.");
            on("Sürücü paketi dışarı aktarılıyor:   oem7.inf (audio.inf)");
            on("Exporting driver package:   oem12.inf (gpu.inf)");
            return 0;
        });
        var fs = new MemoryFileSystem();
        var steps = new List<(int, int)>();
        var lines = new List<string>();
        var r = await new DriverBackup(runner, fs).ExportAsync(Folder, (d, t) => steps.Add((d, t)), lines.Add, CancellationToken.None);

        Assert.True(r.Ok);
        Assert.Equal(3, r.Processed);
        Assert.Equal(3, r.Total);
        Assert.True(fs.DirectoryExists(Folder));
        Assert.Equal(new[] { "pnputil /enum-drivers", $"pnputil /export-driver * \"{Folder}\"" }, runner.Calls);
        Assert.Equal((3, 3), steps[^1]);
        Assert.Equal((0, 3), steps[0]);
        Assert.Equal(4, lines.Count);
    }

    [Fact]
    public async Task Export_failure_reports_the_exit_code()
    {
        var runner = Pnp((args, on) => args == "/enum-drivers" ? 0 : 5);
        var r = await new DriverBackup(runner, new MemoryFileSystem()).ExportAsync(Folder, (_, _) => { }, _ => { }, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal(5, r.ExitCode);
    }

    [Fact]
    public async Task Restore_installs_every_inf_under_the_folder_recursively()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(Folder + @"\oem3.inf_amd64_1\netcard.inf", 10);
        fs.AddFile(Folder + @"\oem3.inf_amd64_1\netcard.sys", 1000);
        fs.AddFile(Folder + @"\oem7.inf_amd64_2\audio.inf", 10);
        var runner = Pnp((args, on) =>
        {
            on("Adding driver package:  netcard.inf");
            on("Driver package added successfully. (Published Name: oem20.inf)");
            on("Sürücü paketi ekleniyor:  audio.inf");
            return 0;
        });
        var steps = new List<(int, int)>();
        var r = await new DriverBackup(runner, fs).RestoreAsync(Folder, (d, t) => steps.Add((d, t)), _ => { }, CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal(2, r.Total);
        Assert.Equal((2, 2), steps[^1]);
        Assert.Equal($"pnputil /add-driver \"{Folder}\\*.inf\" /subdirs /install", Assert.Single(runner.Calls));
    }

    [Theory]
    [InlineData(3010, true, true, false)]
    [InlineData(259, true, false, true)]
    [InlineData(0, true, false, false)]
    [InlineData(87, false, false, false)]
    public async Task Restore_exit_codes(int code, bool ok, bool reboot, bool nothing)
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(Folder + @"\a\x.inf", 1);
        var r = await new DriverBackup(Pnp((_, _) => code), fs).RestoreAsync(Folder, (_, _) => { }, _ => { }, CancellationToken.None);
        Assert.Equal(ok, r.Ok);
        Assert.Equal(reboot, r.RebootRequired);
        Assert.Equal(nothing, r.NothingToDo);
    }

    [Fact]
    public async Task Restore_from_a_folder_without_drivers_does_not_run_pnputil()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile(Folder + @"\readme.txt", 1);
        var runner = Pnp((_, _) => 0);
        var r = await new DriverBackup(runner, fs).RestoreAsync(Folder, (_, _) => { }, _ => { }, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.True(r.NothingToDo);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData(@"D:\Backup\drivers", FolderProblem.None)]
    [InlineData(@"\\nas\share\drivers", FolderProblem.None)]
    [InlineData("", FolderProblem.Empty)]
    [InlineData("   ", FolderProblem.Empty)]
    [InlineData(@"drivers", FolderProblem.NotAbsolute)]
    [InlineData(@"D:\", FolderProblem.DriveRoot)]
    [InlineData(@"D:", FolderProblem.NotAbsolute)]
    [InlineData("D:\\a\" & del *", FolderProblem.BadCharacters)]
    [InlineData(@"D:\a|b", FolderProblem.BadCharacters)]
    public void Folder_checks(string folder, FolderProblem expected) => Assert.Equal(expected, DriverBackup.Check(folder));

    [Fact]
    public async Task Invalid_folder_is_refused_before_any_process()
    {
        var runner = Pnp((_, _) => 0);
        var b = new DriverBackup(runner, new MemoryFileSystem());
        await Assert.ThrowsAsync<ArgumentException>(() => b.ExportAsync(@"D:\", (_, _) => { }, _ => { }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => b.RestoreAsync("rel", (_, _) => { }, _ => { }, CancellationToken.None));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Oem_names_are_found_in_any_language()
    {
        Assert.Equal(new[] { "oem3.inf" }, DriverBackup.OemNames("Yayımlanan Ad: OEM3.INF"));
        Assert.Empty(DriverBackup.OemNames("Original Name: netcard.inf"));
        Assert.Equal(new[] { "netcard.inf" }, DriverBackup.InfNames(@"Adding: C:\x\netcard.inf"));
    }
}
