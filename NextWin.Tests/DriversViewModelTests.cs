using NextWin.Core.Drivers;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>My apps › Drivers with a fake pnputil, fake dialogs and an in-memory folder.</summary>
public class DriversViewModelTests
{
    internal sealed class FakeDialogs : IUiDialogs
    {
        public bool Answer = true;
        public string? Folder;
        public List<string> Asked { get; } = new();
        public bool Confirm(string message, bool warning = true) { Asked.Add(message); return Answer; }
        public string? PickFolder(string initialDir) => Folder;
    }

    private static (DriversViewModel Vm, FakeProcessRunner Runner, MemoryFileSystem Fs, FakeDialogs Dlg) New(
        bool elevated = true, Func<Task<bool>>? before = null)
    {
        var fs = new MemoryFileSystem();
        var runner = new FakeProcessRunner((_, args, on) =>
        {
            if (args.StartsWith("/enum")) { on("Published Name: oem1.inf"); return 0; }
            if (args.StartsWith("/export")) { on("Exporting driver package: oem1.inf (x.inf)"); return 0; }
            on("Adding driver package: x.inf");
            return 3010;
        });
        var dlg = new FakeDialogs();
        var vm = new DriversViewModel(new DriverBackup(runner, fs), fs, dlg, elevated, () => @"D:\Docs", before,
            now: () => new DateTime(2026, 11, 26));
        return (vm, runner, fs, dlg);
    }

    [Fact]
    public void Default_backup_folder_is_dated_in_documents()
    {
        var (vm, _, _, _) = New();
        Assert.Equal(@"D:\Docs\nextwin-suruculer-2026-11-26", vm.ExportFolder);
    }

    [Fact]
    public async Task Export_runs_pnputil_and_reports()
    {
        var (vm, runner, fs, dlg) = New();
        await vm.ExportAsync();
        Assert.Contains(runner.Calls, c => c.StartsWith("pnputil /export-driver *"));
        Assert.False(vm.MessageIsError);
        Assert.Equal(1, vm.Done);
        Assert.True(vm.HasLog);
        Assert.Empty(dlg.Asked); // new folder: nothing to confirm
    }

    [Fact]
    public async Task Export_into_non_empty_folder_asks_first()
    {
        var (vm, runner, fs, dlg) = New();
        fs.AddFile(vm.ExportFolder + @"\old.txt", 1);
        dlg.Answer = false;
        await vm.ExportAsync();
        Assert.Single(dlg.Asked);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Restore_needs_confirmation_and_restore_point()
    {
        int before = 0;
        var (vm, runner, fs, dlg) = New(before: () => { before++; return Task.FromResult(true); });
        fs.AddFile(@"E:\Backup\a\x.inf", 1);
        dlg.Folder = @"E:\Backup";
        vm.ChooseRestoreCommand.Execute(null);
        Assert.Equal(@"E:\Backup", vm.RestoreFolder);
        Assert.Contains("1", vm.RestoreCountText);

        dlg.Answer = false;
        await vm.RestoreAsync();
        Assert.Empty(runner.Calls);
        Assert.Equal(0, before);

        dlg.Answer = true;
        await vm.RestoreAsync();
        Assert.Equal(1, before);
        Assert.Contains(runner.Calls, c => c.StartsWith("pnputil /add-driver"));
        Assert.False(vm.MessageIsError); // 3010 = done, restart needed
    }

    [Fact]
    public async Task Declined_restore_point_stops_the_install()
    {
        var (vm, runner, fs, _) = New(before: () => Task.FromResult(false));
        fs.AddFile(@"E:\Backup\x.inf", 1);
        vm.SetRestoreFolder(@"E:\Backup");
        await vm.RestoreAsync();
        Assert.Empty(runner.Calls);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public void Without_admin_the_buttons_are_off()
    {
        var (vm, _, fs, _) = New(elevated: false);
        fs.AddFile(@"E:\Backup\x.inf", 1);
        vm.SetRestoreFolder(@"E:\Backup");
        Assert.True(vm.ShowAdminWarning);
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.False(vm.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public void Folder_without_drivers_disables_install()
    {
        var (vm, _, fs, _) = New();
        fs.AddFile(@"E:\Empty\readme.txt", 1);
        vm.SetRestoreFolder(@"E:\Empty");
        Assert.True(vm.RestoreCountIsWarning);
        Assert.False(vm.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public void Picking_a_non_empty_parent_adds_the_dated_subfolder()
    {
        var (vm, _, fs, dlg) = New();
        fs.AddFile(@"F:\Stick\photo.jpg", 1);
        dlg.Folder = @"F:\Stick";
        vm.ChooseExportCommand.Execute(null);
        Assert.Equal(@"F:\Stick\nextwin-suruculer-2026-11-26", vm.ExportFolder);
    }
}
