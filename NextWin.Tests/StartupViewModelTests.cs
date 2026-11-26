using NextWin.Core.Registry;
using NextWin.Core.Startup;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>Settings › Startup apps tab on an in-memory registry.</summary>
public class StartupViewModelTests
{
    private sealed class NoFolders : IStartupFolders
    {
        public IReadOnlyList<string> Files(bool common) => Array.Empty<string>();
        public string FolderPath(bool common) => "";
    }

    private static (StartupViewModel Vm, MemoryRegistryStore Reg) New(bool elevated)
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("chat.exe"));
        reg.Set(RegHive.LocalMachine, StartupManager.RunPath, "Audio", RegValue.Str("audio.exe"));
        return (new StartupViewModel(new StartupManager(reg, new NoFolders()), elevated), reg);
    }

    [Fact]
    public async Task Switching_off_and_on_updates_row_and_registry()
    {
        var (vm, reg) = New(elevated: false);
        await vm.LoadAsync();
        var chat = vm.Items.Single(i => i.Name == "Chat");
        chat.Enabled = false;
        Assert.False(chat.Enabled);
        Assert.False(StartupManager.IsEnabled(reg.Get(RegHive.CurrentUser, StartupManager.ApprovedRoot + @"\Run", "Chat")));
        Assert.False(vm.MessageIsError);
        chat.Enabled = true;
        Assert.True(chat.Enabled);
    }

    [Fact]
    public async Task All_users_entry_is_locked_without_admin()
    {
        var (vm, reg) = New(elevated: false);
        await vm.LoadAsync();
        var audio = vm.Items.Single(i => i.Name == "Audio");
        Assert.False(audio.CanToggle);
        Assert.True(audio.HasHint);
        audio.Enabled = false;
        Assert.True(audio.Enabled);
        Assert.True(vm.MessageIsError);
        Assert.Null(reg.Get(RegHive.LocalMachine, StartupManager.ApprovedRoot + @"\Run", "Audio"));
    }

    [Fact]
    public async Task Admin_can_switch_all_users_entries()
    {
        var (vm, _) = New(elevated: true);
        await vm.LoadAsync();
        var audio = vm.Items.Single(i => i.Name == "Audio");
        Assert.True(audio.CanToggle);
        audio.Enabled = false;
        Assert.False(audio.Enabled);
    }

    [Fact]
    public async Task Write_failure_snaps_the_switch_back()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("chat.exe"));
        var failing = new FailingRegistryStore(reg, 0);
        var vm = new StartupViewModel(new StartupManager(failing, new NoFolders()), true);
        await vm.LoadAsync();
        var chat = Assert.Single(vm.Items);
        chat.Enabled = false;
        Assert.True(chat.Enabled);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public async Task Settings_page_switches_to_startup_tab_and_loads_it()
    {
        var (startup, _) = New(elevated: true);
        var tweaks = new TweaksViewModel(new NextWin.Core.Tweaks.TweakEngine(new MemoryRegistryStore(),
            new NextWin.Core.Tweaks.TweakBackupStore(null), 26100), true, NextWin.Core.Tweaks.TweakCatalog.Visible)
        { Startup = startup };
        Assert.True(tweaks.ShowTweaks);
        tweaks.ShowStartup = true;
        Assert.False(tweaks.ShowTweaks);
        for (int i = 0; i < 50 && startup.Items.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(2, startup.Items.Count);
        tweaks.ShowStartup = false;
        Assert.True(tweaks.ShowTweaks);
    }
}
