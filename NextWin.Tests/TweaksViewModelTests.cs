using System.Globalization;
using System.Resources;
using NextWin.Core.Registry;
using NextWin.Core.Tweaks;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>
/// Settings page logic. Every test uses an in-memory registry (never the real one) and a temp backup folder, so
/// nothing here can change the machine it runs on.
/// </summary>
public class TweaksViewModelTests
{
    private const int Win11 = 26100;
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private static Tweak T(string id) => TweakCatalog.All.Single(t => t.Id == id);

    private sealed record Env(MemoryRegistryStore Reg, TweakEngine Engine, TweaksViewModel Vm, List<TweakEffect> Notified);

    private static Env New(bool elevated = true, int build = Win11, IEnumerable<Tweak>? tweaks = null,
        IRegistryStore? wrap = null, string? backupFile = null)
    {
        var reg = new MemoryRegistryStore();
        var engine = new TweakEngine(wrap ?? reg, new TweakBackupStore(backupFile), build);
        var notified = new List<TweakEffect>();
        var vm = new TweaksViewModel(engine, elevated, tweaks ?? TweakCatalog.Visible, notified.Add);
        return new Env(reg, engine, vm, notified);
    }

    private static TweakItemViewModel Item(Env e, string id) => e.Vm.Items.Single(i => i.Id == id);

    [Fact]
    public void Every_visible_tweak_is_listed_once()
    {
        var e = New();
        Assert.Equal(TweakCatalog.Visible.Select(t => t.Id).Order(), e.Vm.Items.Select(i => i.Id).Order());
        Assert.Equal(e.Vm.Items.Count, e.Vm.Sections.SelectMany(s => s.Items).Count());
    }

    [Fact]
    public void Sections_follow_the_categories_and_admin_tweaks_stay_in_theirs_after_the_others()
    {
        var e = New();
        var expected = Enum.GetValues<TweakCategory>()
            .Where(c => TweakCatalog.Visible.Any(t => t.Category == c)).Select(c => "TwCat_" + c);
        Assert.Equal(expected, e.Vm.Sections.Select(s => s.TitleKey));
        foreach (var s in e.Vm.Sections)
        {
            var cat = s.TitleKey["TwCat_".Length..];
            Assert.All(s.Items, i => Assert.Equal(cat, i.Tweak.Category.ToString()));
            // Per-user tweaks first, administrator-only ones at the end of the same section.
            Assert.Equal(s.Items.OrderBy(i => i.RequiresAdmin).Select(i => i.Id), s.Items.Select(i => i.Id));
        }
        var storage = e.Vm.Sections.Single(s => s.TitleKey == "TwCat_Storage");
        Assert.Contains(storage.Items, i => i.Id == "fastStartup");
    }

    [Fact]
    public void A_tweak_left_out_of_the_list_is_not_shown_and_empty_sections_disappear()
    {
        var e = New(tweaks: TweakCatalog.All.Where(t => t.Id != "fastStartup" && t.Category != TweakCategory.Explorer));
        Assert.DoesNotContain(e.Vm.Items, i => i.Id == "fastStartup");
        Assert.DoesNotContain(e.Vm.Sections.SelectMany(s => s.Items), i => i.Id == "fastStartup");
        Assert.DoesNotContain(e.Vm.Sections, s => s.TitleKey == "TwCat_Explorer");
        Assert.Contains(e.Vm.Sections, s => s.TitleKey == "TwCat_Privacy");
    }

    [Fact]
    public void Visible_catalog_is_a_subset_of_the_full_catalog()
    {
        var all = TweakCatalog.All.Select(t => t.Id).ToHashSet();
        Assert.All(TweakCatalog.Visible, t => Assert.Contains(t.Id, all));
    }

    [Fact]
    public void Initial_state_is_read_from_the_registry()
    {
        var e = New();
        e.Reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(0));
        e.Vm.Refresh();

        var item = Item(e, "fileExt");
        Assert.Equal(TweakState.On, item.State);
        Assert.False(item.CanApply);
        Assert.True(item.CanRevert);
        Assert.Equal(TweakState.Off, Item(e, "hiddenFiles").State);
        Assert.False(Item(e, "hiddenFiles").CanRevert);
    }

    [Fact]
    public void Apply_writes_through_the_engine_notifies_and_enables_undo()
    {
        var e = New();
        var item = Item(e, "fileExt");
        Assert.True(item.CanApply);
        Assert.False(item.CanRevert);

        item.ApplyCommand.Execute(null);

        Assert.Equal("0", e.Reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
        Assert.Equal(TweakState.On, item.State);
        Assert.True(item.HasMessage);
        Assert.False(item.MessageIsError);
        Assert.False(item.CanApply);
        Assert.True(item.CanRevert);
        Assert.Equal(new[] { TweakEffect.Broadcast }, e.Notified);
    }

    [Fact]
    public void Undo_restores_the_original_value()
    {
        var e = New();
        e.Reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(1));
        var item = Item(e, "fileExt");

        item.ApplyCommand.Execute(null);
        item.RevertCommand.Execute(null);

        Assert.Equal("1", e.Reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
        Assert.Equal(TweakState.Off, item.State);
        Assert.True(item.CanApply);
        Assert.False(item.CanRevert);
        Assert.False(e.Engine.HasBackup(item.Tweak));
    }

    [Fact]
    public void Apply_saves_the_json_backup_with_the_original_value_first()
    {
        using var dir = new TempDir();
        var file = dir.File("tweak-backups.json");
        var e = New(backupFile: file);
        e.Reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(1));

        Item(e, "fileExt").ApplyCommand.Execute(null);

        Assert.True(File.Exists(file));
        var json = File.ReadAllText(file);
        Assert.Contains("fileExt", json);
        Assert.Contains("HideFileExt", json);
        // A fresh engine on the same file can still revert after a "restart of the app".
        var again = new TweakEngine(e.Reg, new TweakBackupStore(file), Win11);
        Assert.True(again.HasBackup(T("fileExt")));
        Assert.True(again.Revert(T("fileExt")).Ok);
        Assert.Equal("1", e.Reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
    }

    [Fact]
    public void Admin_tweak_without_elevation_changes_nothing()
    {
        var e = New(elevated: false);
        var item = Item(e, "fastStartup");
        Assert.True(item.AdminBlocked);
        Assert.True(item.HasHint);
        Assert.False(item.CanApply);
        Assert.False(item.CanRevert);

        e.Vm.Apply(item);   // even if the button were somehow triggered
        e.Vm.Revert(item);

        Assert.Equal(0, e.Reg.WriteCount);
        Assert.True(item.MessageIsError);
        Assert.Empty(e.Notified);
    }

    [Fact]
    public void Admin_tweak_with_elevation_can_be_applied()
    {
        var e = New(elevated: true);
        var item = Item(e, "fastStartup");
        Assert.False(item.AdminBlocked);
        Assert.True(item.CanApply);

        item.ApplyCommand.Execute(null);

        Assert.Equal(TweakState.On, item.State);
        Assert.Equal(1, e.Reg.WriteCount);
    }

    [Fact]
    public void Unsupported_tweak_is_shown_but_cannot_be_changed()
    {
        var e = New(build: 19045);   // Windows 10: no new right-click menu to restore
        var item = Item(e, "classicMenu");
        Assert.Equal(TweakState.Unsupported, item.State);
        Assert.False(item.CanApply);
        Assert.False(item.CanRevert);
        Assert.True(item.HasHint);

        e.Vm.Apply(item);

        Assert.Equal(0, e.Reg.WriteCount);
        Assert.True(item.MessageIsError);
    }

    [Fact]
    public void A_failed_write_is_reported_and_does_not_notify()
    {
        var mem = new MemoryRegistryStore();
        var failing = new FailingRegistryStore(mem, writesBeforeFailure: 0);
        var e = New(wrap: failing);
        var item = Item(e, "fileExt");

        item.ApplyCommand.Execute(null);

        Assert.True(item.HasMessage);
        Assert.True(item.MessageIsError);
        Assert.Empty(e.Notified);
        Assert.Equal(TweakState.Off, item.State);
    }

    [Fact]
    public void Widgets_refused_by_Windows_opens_the_taskbar_settings_and_leaves_nothing_to_undo()
    {
        var e = New(wrap: new FailingRegistryStore(new MemoryRegistryStore(), writesBeforeFailure: 0));
        var opened = new List<string>();
        e.Vm.OpenSettingsPage = opened.Add;
        var item = Item(e, "widgets");

        item.ApplyCommand.Execute(null);

        Assert.Equal(new[] { "ms-settings:taskbar" }, opened);
        Assert.True(item.HasMessage);
        Assert.False(item.MessageIsError);
        Assert.Empty(e.Notified);
        Assert.Equal(TweakState.Off, item.State);
        Assert.False(item.CanRevert);
    }

    [Fact]
    public void Widgets_refused_while_applying_a_profile_does_not_open_settings()
    {
        var e = New(wrap: new FailingRegistryStore(new MemoryRegistryStore(), writesBeforeFailure: 0));
        var opened = new List<string>();
        e.Vm.OpenSettingsPage = opened.Add;
        var item = Item(e, "widgets");

        Assert.False(e.Vm.ApplyWithoutGate(item));

        Assert.Empty(opened);
        Assert.True(item.MessageIsError);
    }

    [Fact]
    public void Widgets_switched_off_in_Windows_Settings_counts_as_applied_and_undo_opens_settings()
    {
        var e = New();
        var opened = new List<string>();
        e.Vm.OpenSettingsPage = opened.Add;
        e.Reg.Set(RegHive.CurrentUser, Adv, "TaskbarDa", RegValue.DWord(0));
        e.Vm.Refresh();
        var item = Item(e, "widgets");
        Assert.True(item.IsOn);
        Assert.False(item.CanApply);

        item.RevertCommand.Execute(null);

        Assert.Equal(new[] { "ms-settings:taskbar" }, opened);
        Assert.True(item.IsOn);
        Assert.Empty(e.Notified);
    }

    [Fact]
    public void Effects_that_need_a_restart_are_passed_on()
    {
        var e = New();
        Item(e, "classicMenu").ApplyCommand.Execute(null);
        Item(e, "stickyKeys").ApplyCommand.Execute(null);
        Assert.Equal(new[] { TweakEffect.RestartExplorer, TweakEffect.SignOut }, e.Notified);
    }

    [Fact]
    public void Refresh_picks_up_changes_made_outside_the_page()
    {
        var e = New();
        var item = Item(e, "clipboard");
        Assert.Equal(TweakState.Off, item.State);

        e.Reg.Set(RegHive.CurrentUser, @"Software\Microsoft\Clipboard", "EnableClipboardHistory", RegValue.DWord(1));
        e.Vm.Refresh();

        Assert.Equal(TweakState.On, item.State);
    }

    [Fact]
    public void Property_changes_are_raised_so_the_buttons_update()
    {
        var e = New();
        var item = Item(e, "fileExt");
        var raised = new List<string?>();
        item.PropertyChanged += (_, a) => raised.Add(a.PropertyName);

        item.ApplyCommand.Execute(null);

        Assert.Contains(nameof(TweakItemViewModel.State), raised);
        Assert.Contains(nameof(TweakItemViewModel.CanApply), raised);
        Assert.Contains(nameof(TweakItemViewModel.CanRevert), raised);
        Assert.Contains(nameof(TweakItemViewModel.Message), raised);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("tr")]
    public void Every_text_the_page_needs_exists_in_both_languages(string code)
    {
        var rm = new ResourceManager("NextWin.Resources.Strings", typeof(Loc).Assembly);
        var culture = CultureInfo.GetCultureInfo(code);
        string? Get(string key) => rm.GetString(key, culture);

        var keys = new List<string>
        {
            "NavSettings", "TwPageTitle", "TwPageSub", "TwApply", "TwRevert", "TwStateOn", "TwStateOff", "TwStatePartial",
            "TwStateUnsupported", "TwUnsupported", "TwNeedsAdmin", "TwAdminBadge", "TwApplied", "TwReverted",
            "TwFailed", "TwUseSettings", "TwUseSettingsOpened", "TwEff_RestartExplorer", "TwEff_SignOut", "TwEff_Reboot"
        };
        keys.AddRange(Enum.GetNames<TweakCategory>().Select(c => "TwCat_" + c));
        keys.AddRange(TweakCatalog.All.SelectMany(t => new[] { $"Tw.{t.Id}.T", $"Tw.{t.Id}.D", $"Tw.{t.Id}.W" }));

        Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(Get(k)), $"{code}: missing text '{k}'"));
    }

    [Fact]
    public void Machine_policy_texts_warn_that_settings_may_say_managed()
    {
        var rm = new ResourceManager("NextWin.Resources.Strings", typeof(Loc).Assembly);
        var en = CultureInfo.GetCultureInfo("en");
        var tr = CultureInfo.GetCultureInfo("tr");
        Assert.All(TweakCatalog.All.Where(t => t.IsMachinePolicy), t =>
        {
            Assert.Contains("organization", rm.GetString($"Tw.{t.Id}.D", en));
            Assert.Contains("kuruluş", rm.GetString($"Tw.{t.Id}.D", tr));
        });
    }

    [Fact]
    public void Turkish_texts_differ_from_english_ones()
    {
        var rm = new ResourceManager("NextWin.Resources.Strings", typeof(Loc).Assembly);
        var en = CultureInfo.GetCultureInfo("en");
        var tr = CultureInfo.GetCultureInfo("tr");
        Assert.All(TweakCatalog.All, t => Assert.NotEqual(rm.GetString($"Tw.{t.Id}.T", en), rm.GetString($"Tw.{t.Id}.T", tr)));
    }
}
