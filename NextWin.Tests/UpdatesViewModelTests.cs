using NextWin.Core.Apps;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>My apps › Updates with a fake winget: listing, selecting, upgrading, cancelling.</summary>
public class UpdatesViewModelTests
{
    private const string Listing =
        "Name          Id              Version  Available  Source\n" +
        "--------------------------------------------------------\n" +
        "Alpha         Alpha.App       1.0      1.1        winget\n" +
        "Beta          Beta.App        2.0      2.5        winget\n" +
        "Long          Publisher.Lo…   3.0      3.1        winget\n" +
        "3 upgrades available.\n";

    private sealed class Confirmer : IUiDialogs
    {
        public bool Answer = true;
        public int Asked;
        public bool Confirm(string message, bool warning = true) { Asked++; return Answer; }
        public string? PickFolder(string initialDir) => null;
    }

    private static (UpdatesViewModel Vm, FakeProcessRunner Runner, Confirmer Dlg) New(Func<string, int>? upgrade = null, bool winget = true)
    {
        var runner = new FakeProcessRunner((_, args, on) =>
        {
            if (args == WingetUpgrades.ListArgs) { foreach (var l in Listing.Split('\n')) on(l); return 0; }
            return upgrade?.Invoke(args) ?? 0;
        });
        var dlg = new Confirmer();
        return (new UpdatesViewModel(runner, () => winget, dlg), runner, dlg);
    }

    [Fact]
    public async Task Scan_lists_and_preselects_usable_rows()
    {
        var (vm, _, _) = New();
        await vm.EnsureScannedAsync();
        Assert.Equal(3, vm.Items.Count);
        Assert.Equal(new[] { true, true, false }, vm.Items.Select(i => i.Selected));
        Assert.True(vm.Items[2].HasNote);
        vm.Items[2].Selected = true; // truncated id cannot be ticked
        Assert.False(vm.Items[2].Selected);
        Assert.Equal(2, vm.SelectedCount);
    }

    [Fact]
    public async Task Upgrade_selected_runs_one_exact_upgrade_each()
    {
        var (vm, runner, dlg) = New(args => args.Contains("Beta.App") ? RestorePlanner.NoApplicableUpgrade : 0);
        await vm.ScanAsync();
        vm.Items[0].Selected = true;
        await vm.UpgradeAsync(vm.Items.Where(i => i.Selected).ToList());
        Assert.Equal(1, dlg.Asked);
        var upgrades = runner.Calls.Where(c => c.StartsWith("winget upgrade --id")).ToList();
        Assert.Equal(2, upgrades.Count);
        Assert.All(upgrades, c => Assert.Contains("--exact", c));
        Assert.Equal(RestoreStatus.Installed, vm.Items[0].Status);
        Assert.Equal(RestoreStatus.AlreadyInstalled, vm.Items[1].Status);
        Assert.Equal(2, vm.Done);
        Assert.False(vm.MessageIsError);
        Assert.DoesNotContain(runner.Calls, c => c.Contains("--all"));
    }

    [Fact]
    public async Task Declined_confirmation_runs_nothing()
    {
        var (vm, runner, dlg) = New();
        await vm.ScanAsync();
        dlg.Answer = false;
        vm.UpgradeAllCommand.Execute(null);
        await Task.Delay(50);
        Assert.DoesNotContain(runner.Calls, c => c.StartsWith("winget upgrade --id"));
    }

    [Fact]
    public async Task Failure_is_reported_and_does_not_stop_the_rest()
    {
        var (vm, runner, _) = New(args => args.Contains("Alpha.App") ? 1 : 0);
        await vm.ScanAsync();
        await vm.UpgradeAsync(vm.Items.Where(i => i.CanUpgrade).ToList());
        Assert.Equal(RestoreStatus.Failed, vm.Items[0].Status);
        Assert.Equal(RestoreStatus.Installed, vm.Items[1].Status);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public async Task Cancel_skips_the_remaining_packages()
    {
        UpdatesViewModel? vmRef = null;
        var (vm, runner, _) = New(args => { vmRef!.CancelCommand.Execute(null); return 0; });
        vmRef = vm;
        await vm.ScanAsync();
        await vm.UpgradeAsync(vm.Items.Where(i => i.CanUpgrade).ToList());
        Assert.Equal(RestoreStatus.Installed, vm.Items[0].Status);
        Assert.Equal(RestoreStatus.Cancelled, vm.Items[1].Status);
        Assert.Single(runner.Calls, c => c.StartsWith("winget upgrade --id"));
    }

    [Fact]
    public async Task Without_winget_nothing_runs()
    {
        var (vm, runner, _) = New(winget: false);
        await vm.ScanAsync();
        Assert.Empty(runner.Calls);
        Assert.True(vm.MessageIsError);
        Assert.True(vm.WingetMissing);
    }

    [Fact]
    public async Task Empty_listing_shows_all_up_to_date()
    {
        var runner = new FakeProcessRunner((_, _, on) => { on("No installed package found matching input criteria."); return 0; });
        var vm = new UpdatesViewModel(runner, () => true);
        Assert.False(vm.ShowEmpty);
        await vm.ScanAsync();
        Assert.True(vm.ShowEmpty);
    }
}
