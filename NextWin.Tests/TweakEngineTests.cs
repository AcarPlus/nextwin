using NextWin.Core.Registry;
using NextWin.Core.Tweaks;

namespace NextWin.Tests;

/// <summary>All tests run against an in-memory registry: nothing here touches the real machine.</summary>
public class TweakEngineTests
{
    private const int Win11 = 26100;
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private static Tweak T(string id) => TweakCatalog.All.Single(t => t.Id == id);

    private static (MemoryRegistryStore reg, TweakEngine engine) New(int build = Win11)
    {
        var reg = new MemoryRegistryStore();
        return (reg, new TweakEngine(reg, new TweakBackupStore(null), build));
    }

    [Fact]
    public void Apply_then_revert_restores_an_existing_value()
    {
        var (reg, engine) = New();
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(1));
        var fileExt = T("fileExt");

        Assert.Equal(TweakState.Off, engine.GetState(fileExt));
        Assert.True(engine.Apply(fileExt).Ok);
        Assert.Equal(TweakState.On, engine.GetState(fileExt));
        Assert.Equal("0", reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);

        Assert.True(engine.Revert(fileExt).Ok);
        Assert.Equal("1", reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
        Assert.True(reg.KeyExists(RegHive.CurrentUser, Adv));
        Assert.False(engine.HasBackup(fileExt));
    }

    [Fact]
    public void Revert_removes_values_and_keys_that_nextwin_created()
    {
        var (reg, engine) = New();
        var fileExt = T("fileExt");

        engine.Apply(fileExt);
        Assert.True(reg.KeyExists(RegHive.CurrentUser, Adv));

        engine.Revert(fileExt);
        Assert.Null(reg.Get(RegHive.CurrentUser, Adv, "HideFileExt"));
        Assert.False(reg.KeyExists(RegHive.CurrentUser, "Software"));
    }

    [Fact]
    public void Revert_does_not_remove_keys_that_existed_before()
    {
        var (reg, engine) = New();
        const string clsid = @"Software\Classes\CLSID";
        reg.CreateKey(RegHive.CurrentUser, clsid + @"\{00000000-0000-0000-0000-000000000001}");
        var menu = T("classicMenu");

        engine.Apply(menu);
        Assert.Equal(TweakState.On, engine.GetState(menu));
        Assert.Contains("{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", reg.SubKeyNames(RegHive.CurrentUser, clsid));

        engine.Revert(menu);
        Assert.Equal(new[] { "{00000000-0000-0000-0000-000000000001}" }, reg.SubKeyNames(RegHive.CurrentUser, clsid));
    }

    [Fact]
    public void Repeated_apply_keeps_the_true_original()
    {
        var (reg, engine) = New();
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(1));
        var fileExt = T("fileExt");

        engine.Apply(fileExt);
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(7)); // something else changed it meanwhile
        engine.Apply(fileExt);
        engine.Revert(fileExt);

        Assert.Equal("1", reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
    }

    [Fact]
    public void Apply_on_already_applied_tweak_writes_nothing()
    {
        var (reg, engine) = New();
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(0));
        int before = reg.WriteCount;

        var r = engine.Apply(T("fileExt"));

        Assert.True(r.Ok);
        Assert.Empty(r.Ops);
        Assert.Equal(before, reg.WriteCount);
        Assert.False(engine.HasBackup(T("fileExt")));
    }

    [Fact]
    public void Dry_run_plans_but_never_writes()
    {
        var (reg, engine) = New();
        var ads = T("startAds");

        var apply = engine.Apply(ads, dryRun: true);
        Assert.Equal(ads.Settings.Count, apply.Ops.Count);
        Assert.All(apply.Ops, o => Assert.Equal(RegOpKind.SetValue, o.Kind));

        reg.Set(RegHive.CurrentUser, Adv, "Start_IrisRecommendations", RegValue.DWord(0));
        int before = reg.WriteCount;
        var revert = engine.Revert(ads, dryRun: true);
        Assert.Single(revert.Ops); // only the value that is present needs deleting

        Assert.Equal(before, reg.WriteCount);
        Assert.False(engine.HasBackup(ads));
    }

    [Fact]
    public void Partial_state_is_reported()
    {
        var (reg, engine) = New();
        reg.Set(RegHive.CurrentUser, Adv, "Start_IrisRecommendations", RegValue.DWord(0));
        Assert.Equal(TweakState.Partial, engine.GetState(T("startAds")));
    }

    [Fact]
    public void Revert_without_backup_falls_back_to_windows_defaults()
    {
        var (reg, engine) = New();
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(0)); // set by some other tool

        engine.Revert(T("fileExt"));

        Assert.Equal("1", reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
    }

    [Fact]
    public void Revert_without_backup_removes_presence_keys()
    {
        var (reg, engine) = New();
        var menu = T("classicMenu");
        foreach (var s in menu.Settings) reg.Set(s.Hive, s.Path, s.Name, s.Desired); // applied by another tool

        engine.Revert(menu);

        Assert.Equal(TweakState.Off, engine.GetState(menu));
        Assert.False(reg.KeyExists(RegHive.CurrentUser, menu.CleanupKeys[^1]));
    }

    [Fact]
    public void Unsupported_tweak_is_never_written()
    {
        var (reg, engine) = New(build: 19045);
        var menu = T("classicMenu");

        Assert.Equal(TweakState.Unsupported, engine.GetState(menu));
        var r = engine.Apply(menu);
        Assert.False(r.Ok);
        Assert.Equal(0, reg.WriteCount);
    }

    [Fact]
    public void Failed_apply_keeps_backup_so_it_can_be_reverted()
    {
        var mem = new MemoryRegistryStore();
        var failing = new FailingRegistryStore(mem, writesBeforeFailure: 2);
        var engine = new TweakEngine(failing, new TweakBackupStore(null), Win11);
        var ads = T("startAds");

        var r = engine.Apply(ads);
        Assert.False(r.Ok);
        Assert.NotNull(r.Error);
        Assert.Equal(TweakState.Partial, engine.GetState(ads));
        Assert.True(engine.HasBackup(ads));

        failing.Armed = false;
        Assert.True(engine.Revert(ads).Ok);
        Assert.False(mem.KeyExists(RegHive.CurrentUser, "Software"));
    }

    [Fact]
    public void Backup_survives_an_app_restart()
    {
        using var tmp = new TempDir();
        var file = tmp.File(@"state\tweak-backups.json");
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, Adv, "HideFileExt", RegValue.DWord(1));
        reg.Set(RegHive.CurrentUser, Adv, "Hidden", RegValue.DWord(2));

        var first = new TweakEngine(reg, new TweakBackupStore(file), Win11);
        first.Apply(T("fileExt"));
        first.Apply(T("hiddenFiles"));
        Assert.True(File.Exists(file));

        var second = new TweakEngine(reg, new TweakBackupStore(file), Win11);
        Assert.True(second.HasBackup(T("fileExt")));
        second.Revert(T("fileExt"));

        Assert.Equal("1", reg.Get(RegHive.CurrentUser, Adv, "HideFileExt")!.Text);
        var third = new TweakBackupStore(file);
        Assert.False(third.Has("fileExt"));
        Assert.True(third.Has("hiddenFiles"));
        Assert.Equal("2", third.Get("hiddenFiles")!.Values.Single().Original!.Text);
    }

    [Fact]
    public void Corrupt_backup_file_is_ignored()
    {
        using var tmp = new TempDir();
        var file = tmp.File("tweak-backups.json");
        File.WriteAllText(file, "{ not json");

        var store = new TweakBackupStore(file);

        Assert.False(store.Has("fileExt"));
    }
}
