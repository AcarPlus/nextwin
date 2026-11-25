using NextWin.Core.Registry;
using NextWin.Core.Tweaks;

namespace NextWin.Tests;

/// <summary>
/// One spec per tweak: where it writes, what it needs (administrator, restart...) and that detecting, applying and
/// reverting work through the in-memory registry. The real registry is never touched.
/// </summary>
public class TweakSpecTests
{
    private const int Win11 = 26100;
    private const RegHive HKCU = RegHive.CurrentUser;
    private const RegHive HKLM = RegHive.LocalMachine;
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private sealed record Spec(TweakCategory Category, bool Admin, TweakEffect Effect, int MinBuild, bool Recommended,
        params (RegHive Hive, string Path, string Name, RegValue Value)[] Values);

    private static (RegHive, string, string, RegValue) D(RegHive hive, string path, string name, uint value) =>
        (hive, path, name, RegValue.DWord(value));

    private static (RegHive, string, string, RegValue) S(RegHive hive, string path, string name, string value) =>
        (hive, path, name, RegValue.Str(value));

    private static readonly Dictionary<string, Spec> Specs = new()
    {
        // ---- Privacy ----
        ["copilot"] = new(TweakCategory.Privacy, false, TweakEffect.RestartExplorer, 22621, true,
            D(HKCU, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
            D(HKCU, Adv, "ShowCopilotButton", 0)),
        ["recall"] = new(TweakCategory.Privacy, false, TweakEffect.SignOut, 26100, true,
            D(HKCU, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1)),
        ["widgets"] = new(TweakCategory.Privacy, true, TweakEffect.RestartExplorer, 22000, false,
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0)),
        ["activityHistory"] = new(TweakCategory.Privacy, true, TweakEffect.None, 0, false,
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0),
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0)),
        ["telemetry"] = new(TweakCategory.Privacy, true, TweakEffect.Reboot, 0, false,
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0)),

        // ---- File Explorer ----
        ["thisPc"] = new(TweakCategory.Explorer, false, TweakEffect.None, 0, false,
            D(HKCU, Adv, "LaunchTo", 1)),
        ["fullPath"] = new(TweakCategory.Explorer, false, TweakEffect.Broadcast, 0, false,
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState", "FullPath", 1)),
        ["hideGallery"] = new(TweakCategory.Explorer, false, TweakEffect.RestartExplorer, 22621, false,
            D(HKCU, @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", "System.IsPinnedToNameSpaceTree", 0)),
        ["hideHome"] = new(TweakCategory.Explorer, false, TweakEffect.RestartExplorer, 22621, false,
            D(HKCU, @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", "System.IsPinnedToNameSpaceTree", 0)),

        // ---- Gaming and performance ----
        ["gameMode"] = new(TweakCategory.Performance, false, TweakEffect.None, 0, false,
            D(HKCU, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1)),
        ["gameDvr"] = new(TweakCategory.Performance, false, TweakEffect.None, 0, false,
            D(HKCU, @"System\GameConfigStore", "GameDVR_Enabled", 0),
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0),
            D(HKCU, @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0)),
        ["visualFx"] = new(TweakCategory.Performance, false, TweakEffect.SignOut, 0, false,
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 3),
            S(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0"),
            D(HKCU, Adv, "TaskbarAnimations", 0),
            D(HKCU, Adv, "ListviewAlphaSelect", 0),
            D(HKCU, Adv, "ListviewShadow", 0),
            D(HKCU, @"Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0)),
        ["startupDelay"] = new(TweakCategory.Performance, false, TweakEffect.SignOut, 0, true,
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0)),
        ["hags"] = new(TweakCategory.Performance, true, TweakEffect.Reboot, 19041, false,
            D(HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2)),

        // ---- Windows Update ----
        ["deliveryP2p"] = new(TweakCategory.Updates, true, TweakEffect.None, 0, false,
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0)),
        ["wuDrivers"] = new(TweakCategory.Updates, true, TweakEffect.None, 0, false,
            D(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1)),

        // ---- Everyday comfort ----
        ["darkMode"] = new(TweakCategory.Comfort, false, TweakEffect.Broadcast, 0, false,
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0),
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0)),
        ["numLock"] = new(TweakCategory.Comfort, false, TweakEffect.SignOut, 0, false,
            S(HKCU, @"Control Panel\Keyboard", "InitialKeyboardIndicators", "2")),
        ["snapFlyout"] = new(TweakCategory.Comfort, false, TweakEffect.Broadcast, 22000, false,
            D(HKCU, Adv, "EnableSnapAssistFlyout", 0),
            D(HKCU, Adv, "EnableSnapBar", 0),
            D(HKCU, Adv, "SnapAssist", 0)),

        // ---- Taskbar ----
        ["taskbarLeft"] = new(TweakCategory.Taskbar, false, TweakEffect.Broadcast, 22000, false,
            D(HKCU, Adv, "TaskbarAl", 0)),
        ["taskbarSearch"] = new(TweakCategory.Taskbar, false, TweakEffect.Broadcast, 0, false,
            D(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 0)),
        ["taskView"] = new(TweakCategory.Taskbar, false, TweakEffect.Broadcast, 0, false,
            D(HKCU, Adv, "ShowTaskViewButton", 0)),
        ["clockSeconds"] = new(TweakCategory.Taskbar, false, TweakEffect.RestartExplorer, 22621, false,
            D(HKCU, Adv, "ShowSecondsInSystemClock", 1)),
        ["endTask"] = new(TweakCategory.Taskbar, false, TweakEffect.None, 22631, false,
            D(HKCU, Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1)),
    };

    public static TheoryData<string> Ids()
    {
        var d = new TheoryData<string>();
        foreach (var id in Specs.Keys) d.Add(id);
        return d;
    }

    private static Tweak T(string id) => TweakCatalog.All.Single(t => t.Id == id);

    private static (MemoryRegistryStore reg, TweakEngine engine) New(int build = Win11)
    {
        var reg = new MemoryRegistryStore();
        return (reg, new TweakEngine(reg, new TweakBackupStore(null), build));
    }

    /// <summary>A value of the same kind that differs from what the tweak writes (what the user had before).</summary>
    private static RegValue Other(RegValue v) =>
        v.Kind == RegKind.DWord ? RegValue.DWord(v.Text == "7" ? 8u : 7u) : RegValue.Str(v.Text + "-old");

    [Theory]
    [MemberData(nameof(Ids))]
    public void Catalog_entry_matches_the_spec(string id)
    {
        var spec = Specs[id];
        var t = T(id);
        Assert.Equal(spec.Category, t.Category);
        Assert.Equal(spec.Admin, t.RequiresAdmin);
        Assert.Equal(spec.Effect, t.Effect);
        Assert.Equal(spec.MinBuild, t.MinBuild);
        Assert.Equal(spec.Recommended, t.Recommended);
        Assert.False(string.IsNullOrEmpty(t.Icon));
        Assert.Contains(t, TweakCatalog.Visible);

        var expected = spec.Values.Select(v => RegPath.Display(v.Hive, v.Path, v.Name) + " = " + v.Value).Order();
        var actual = t.Settings.Select(s => RegPath.Display(s.Hive, s.Path, s.Name) + " = " + s.Desired).Order();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Detects_the_state_from_the_registry(string id)
    {
        var (reg, engine) = New();
        var spec = Specs[id];
        var t = T(id);
        Assert.Equal(TweakState.Off, engine.GetState(t));

        var first = spec.Values[0];
        reg.Set(first.Hive, first.Path, first.Name, first.Value);
        Assert.Equal(spec.Values.Length == 1 ? TweakState.On : TweakState.Partial, engine.GetState(t));

        foreach (var v in spec.Values) reg.Set(v.Hive, v.Path, v.Name, v.Value);
        Assert.Equal(TweakState.On, engine.GetState(t));

        reg.Set(first.Hive, first.Path, first.Name, Other(first.Value));
        Assert.NotEqual(TweakState.On, engine.GetState(t));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Apply_writes_the_values_and_revert_removes_them_again(string id)
    {
        var (reg, engine) = New();
        var spec = Specs[id];
        var t = T(id);

        Assert.True(engine.Apply(t).Ok);
        Assert.Equal(TweakState.On, engine.GetState(t));
        foreach (var v in spec.Values) Assert.True(v.Value.SameAs(reg.Get(v.Hive, v.Path, v.Name)), v.Name);
        Assert.True(engine.HasBackup(t));

        Assert.True(engine.Revert(t).Ok);
        Assert.Equal(TweakState.Off, engine.GetState(t));
        foreach (var v in spec.Values)
        {
            Assert.Null(reg.Get(v.Hive, v.Path, v.Name));
            Assert.False(reg.KeyExists(v.Hive, v.Path.Split('\\')[0]), $"{id} left {RegPath.Display(v.Hive, v.Path)}");
        }
        Assert.False(engine.HasBackup(t));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Revert_restores_the_exact_previous_values(string id)
    {
        var (reg, engine) = New();
        var spec = Specs[id];
        var t = T(id);
        foreach (var v in spec.Values) reg.Set(v.Hive, v.Path, v.Name, Other(v.Value));
        reg.Set(spec.Values[0].Hive, spec.Values[0].Path, "SomethingElse", RegValue.DWord(3));

        Assert.True(engine.Apply(t).Ok);
        Assert.Equal(TweakState.On, engine.GetState(t));
        Assert.True(engine.Revert(t).Ok);

        foreach (var v in spec.Values) Assert.True(Other(v.Value).SameAs(reg.Get(v.Hive, v.Path, v.Name)), v.Name);
        Assert.Equal("3", reg.Get(spec.Values[0].Hive, spec.Values[0].Path, "SomethingElse")!.Text);
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Revert_without_a_backup_falls_back_to_the_windows_default(string id)
    {
        var (reg, engine) = New();
        var spec = Specs[id];
        var t = T(id);
        foreach (var v in spec.Values) reg.Set(v.Hive, v.Path, v.Name, v.Value); // applied by another tool

        Assert.True(engine.Revert(t).Ok);

        Assert.Equal(TweakState.Off, engine.GetState(t));
        foreach (var s in t.Settings)
        {
            var now = reg.Get(s.Hive, s.Path, s.Name);
            if (s.Default is null) Assert.Null(now);
            else Assert.True(s.Default.SameAs(now), s.Name);
        }
        Assert.All(t.CleanupKeys, k => Assert.False(reg.KeyExists(t.Settings[0].Hive, k), k));
    }

    [Fact]
    public void Fewer_visual_effects_keeps_font_smoothing_and_thumbnails()
    {
        var names = T("visualFx").Settings.Select(s => s.Name).ToList();
        Assert.DoesNotContain("FontSmoothing", names);
        Assert.DoesNotContain("IconsOnly", names);
        Assert.DoesNotContain("UserPreferencesMask", names);   // a shared bit mask: never overwritten wholesale
    }

    [Fact]
    public void Hiding_home_and_opening_on_this_pc_are_independent()
    {
        // "Open on This PC" already exists (LaunchTo); hiding Home must not write it too, or reverting one would undo the other.
        var (reg, engine) = New();
        engine.Apply(T("thisPc"));
        engine.Apply(T("hideHome"));
        engine.Revert(T("hideHome"));

        Assert.Equal(TweakState.On, engine.GetState(T("thisPc")));
        Assert.Equal(TweakState.Off, engine.GetState(T("hideHome")));
        Assert.Equal("1", reg.Get(HKCU, Adv, "LaunchTo")!.Text);
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Is_not_offered_below_its_minimum_build(string id)
    {
        var spec = Specs[id];
        if (spec.MinBuild == 0) return;
        var (reg, engine) = New(build: spec.MinBuild - 1);
        var t = T(id);

        Assert.Equal(TweakState.Unsupported, engine.GetState(t));
        Assert.False(engine.Apply(t).Ok);
        Assert.Equal(0, reg.WriteCount);
        Assert.NotEqual(TweakState.Unsupported, New(build: spec.MinBuild).engine.GetState(t));
    }
}
