using NextWin.Core.Registry;

namespace NextWin.Core.Tweaks;

/// <summary>
/// Settings everyone benefits from but Windows hides, defaults badly or keeps resetting.
/// Rules: per-user (HKCU) wherever possible, nothing that cannot be undone, no services/tasks/files deleted.
/// Machine-wide policies (HKLM\...\Policies) only where Windows offers no per-user switch (telemetry, activity
/// history, Delivery Optimization...): they need administrator rights, are never "recommended" and their text
/// warns that Settings may then say "managed by your organization". Every tweak writes to a single hive
/// (the backup records the keys it creates in that hive).
/// </summary>
public static class TweakCatalog
{
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ClassicMenuClsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string SearchPolicy = @"Software\Policies\Microsoft\Windows\Explorer";
    private const string EndTaskKey = Adv + @"\TaskbarDeveloperSettings";
    private const string CabinetState = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GameBarKey = @"Software\Microsoft\GameBar";
    private const string SerializeKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string UserPolicy = @"Software\Policies\Microsoft\Windows";
    private const string CopilotPolicy = UserPolicy + @"\WindowsCopilot";
    private const string AiPolicy = UserPolicy + @"\WindowsAI";
    private const string MachinePolicy = @"SOFTWARE\Policies\Microsoft";
    private const string WidgetsPolicy = MachinePolicy + @"\Dsh";
    private const string SystemPolicy = MachinePolicy + @"\Windows\System";
    private const string DataCollectionPolicy = MachinePolicy + @"\Windows\DataCollection";
    private const string DeliveryPolicy = MachinePolicy + @"\Windows\DeliveryOptimization";
    private const string UpdatePolicy = MachinePolicy + @"\Windows\WindowsUpdate";

    private static RegSetting U(string path, string name, uint desired, uint? def = null) =>
        new(RegHive.CurrentUser, path, name, RegValue.DWord(desired), def is uint d ? RegValue.DWord(d) : null);

    private static RegSetting M(string path, string name, uint desired, uint? def = null) =>
        new(RegHive.LocalMachine, path, name, RegValue.DWord(desired), def is uint d ? RegValue.DWord(d) : null);

    private static RegSetting US(string path, string name, string desired, string? def) =>
        new(RegHive.CurrentUser, path, name, RegValue.Str(desired), def is null ? null : RegValue.Str(def));

    /// <summary>
    /// To hide a tweak from the Settings page add its Id here (one line, e.g. "mouseAccel",). Nothing else changes:
    /// the tweak stays in <see cref="All"/> (and its tests), it is just not offered to the user.
    /// </summary>
    private static readonly HashSet<string> HiddenIds = new(StringComparer.OrdinalIgnoreCase)
    {
        // "mouseAccel",   <- add an id here (one line) to hide that tweak
    };

    public static IReadOnlyList<Tweak> All { get; } = Build();

    /// <summary>The tweaks the Settings page shows: <see cref="All"/> minus the ids in <see cref="HiddenIds"/>.</summary>
    public static IReadOnlyList<Tweak> Visible => All.Where(t => !HiddenIds.Contains(t.Id)).ToList();

    private static List<Tweak> Build() => new()
    {
        // ---- Privacy and ads ----
        new Tweak
        {
            Id = "startAds", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[]
            {
                U(Cdm, "SystemPaneSuggestionsEnabled", 0),
                U(Cdm, "SubscribedContent-338388Enabled", 0),
                U(Cdm, "SubscribedContent-353694Enabled", 0),
                U(Cdm, "SubscribedContent-353696Enabled", 0),
                U(Cdm, "SilentInstalledAppsEnabled", 0),
                U(Adv, "Start_IrisRecommendations", 0),
            }
        },
        new Tweak
        {
            Id = "lockScreenTips", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[]
            {
                U(Cdm, "RotatingLockScreenOverlayEnabled", 0),
                U(Cdm, "SubscribedContent-338387Enabled", 0),
            }
        },
        new Tweak
        {
            Id = "nagScreens", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[]
            {
                U(Cdm, "SubscribedContent-338389Enabled", 0),
                U(Cdm, "SoftLandingEnabled", 0),
                U(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
            }
        },
        new Tweak
        {
            Id = "adId", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[] { U(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1) }
        },
        new Tweak
        {
            Id = "tailored", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[] { U(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1) }
        },
        new Tweak
        {
            Id = "feedback", Category = TweakCategory.Privacy, Icon = "", Recommended = true,
            Settings = new[] { U(@"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0) }
        },
        new Tweak
        {
            Id = "webSearch", Category = TweakCategory.Privacy, Icon = "", Effect = TweakEffect.RestartExplorer,
            Settings = new[] { U(SearchPolicy, "DisableSearchBoxSuggestions", 1) },
            CleanupKeys = new[] { SearchPolicy }
        },
        new Tweak
        {
            // User policy (Windows 11 23H2+) plus the taskbar button for builds where Copilot is still a sidebar.
            Id = "copilot", Category = TweakCategory.Privacy, Icon = "", Recommended = true, MinBuild = 22621,
            Effect = TweakEffect.RestartExplorer,
            Settings = new[]
            {
                U(CopilotPolicy, "TurnOffWindowsCopilot", 1),
                U(Adv, "ShowCopilotButton", 0),
            },
            CleanupKeys = new[] { CopilotPolicy }
        },
        new Tweak
        {
            // Recall / "AI snapshots" exists from Windows 11 24H2 (26100) on Copilot+ PCs; elsewhere the value is ignored.
            Id = "recall", Category = TweakCategory.Privacy, Icon = "", Recommended = true, MinBuild = 26100,
            Effect = TweakEffect.SignOut,
            Settings = new[] { U(AiPolicy, "DisableAIDataAnalysis", 1) },
            CleanupKeys = new[] { AiPolicy }
        },
        new Tweak
        {
            // Windows' UCPD driver refuses writes to both the taskbar's own TaskbarDa value and (on current builds) this policy,
            // even for administrators. The policy is still tried for builds that allow it; otherwise Settings opens instead.
            Id = "widgets", Category = TweakCategory.Privacy, Icon = "", MinBuild = 22000, Effect = TweakEffect.RestartExplorer,
            Settings = new[] { M(WidgetsPolicy, "AllowNewsAndInterests", 0) },
            CleanupKeys = new[] { WidgetsPolicy },
            UserEquivalent = U(Adv, "TaskbarDa", 0),
            SettingsUri = "ms-settings:taskbar"
        },
        new Tweak
        {
            Id = "activityHistory", Category = TweakCategory.Privacy, Icon = "",
            Settings = new[]
            {
                M(SystemPolicy, "EnableActivityFeed", 0),
                M(SystemPolicy, "PublishUserActivities", 0),
                M(SystemPolicy, "UploadUserActivities", 0),
            },
            CleanupKeys = new[] { SystemPolicy }
        },
        new Tweak
        {
            // 0 = the lowest level the edition allows (Security on Enterprise/Education, Required on Home/Pro).
            Id = "telemetry", Category = TweakCategory.Privacy, Icon = "", Effect = TweakEffect.Reboot,
            Settings = new[] { M(DataCollectionPolicy, "AllowTelemetry", 0) },
            CleanupKeys = new[] { DataCollectionPolicy }
        },

        // ---- Taskbar ----
        new Tweak
        {
            Id = "taskbarLeft", Category = TweakCategory.Taskbar, Icon = "", MinBuild = 22000, Effect = TweakEffect.Broadcast,
            Settings = new[] { U(Adv, "TaskbarAl", 0) }
        },
        new Tweak
        {
            // 0 = hidden (1 = icon, 2 = box, 3 = icon and label); the Windows default depends on the build, so revert deletes.
            Id = "taskbarSearch", Category = TweakCategory.Taskbar, Icon = "", Effect = TweakEffect.Broadcast,
            Settings = new[] { U(SearchKey, "SearchboxTaskbarMode", 0) }
        },
        new Tweak
        {
            Id = "taskView", Category = TweakCategory.Taskbar, Icon = "", Effect = TweakEffect.Broadcast,
            Settings = new[] { U(Adv, "ShowTaskViewButton", 0) }
        },
        new Tweak
        {
            // Windows 11 dropped the clock seconds and brought them back in 22H2 (22621) updates.
            Id = "clockSeconds", Category = TweakCategory.Taskbar, Icon = "", MinBuild = 22621, Effect = TweakEffect.RestartExplorer,
            Settings = new[] { U(Adv, "ShowSecondsInSystemClock", 1) }
        },
        new Tweak
        {
            Id = "endTask", Category = TweakCategory.Taskbar, Icon = "", MinBuild = 22631,
            Settings = new[] { U(EndTaskKey, "TaskbarEndTask", 1) },
            CleanupKeys = new[] { EndTaskKey }
        },

        // ---- File Explorer ----
        new Tweak
        {
            Id = "fileExt", Category = TweakCategory.Explorer, Icon = "", Recommended = true, Effect = TweakEffect.Broadcast,
            Settings = new[] { U(Adv, "HideFileExt", 0, 1) }
        },
        new Tweak
        {
            Id = "hiddenFiles", Category = TweakCategory.Explorer, Icon = "", Effect = TweakEffect.Broadcast,
            Settings = new[] { U(Adv, "Hidden", 1, 2) }
        },
        new Tweak
        {
            Id = "thisPc", Category = TweakCategory.Explorer, Icon = "",
            Settings = new[] { U(Adv, "LaunchTo", 1) }
        },
        new Tweak
        {
            Id = "fullPath", Category = TweakCategory.Explorer, Icon = "", Effect = TweakEffect.Broadcast,
            Settings = new[] { U(CabinetState, "FullPath", 1) }
        },
        new Tweak
        {
            // A per-user override of the shell folder's "pinned to the navigation pane" flag; the key itself is ours.
            Id = "hideGallery", Category = TweakCategory.Explorer, Icon = "", MinBuild = 22621, Effect = TweakEffect.RestartExplorer,
            Settings = new[] { U(GalleryClsid, "System.IsPinnedToNameSpaceTree", 0) },
            CleanupKeys = new[] { GalleryClsid }
        },
        new Tweak
        {
            // Hiding Home does not change where Explorer opens: that is "thisPc" (LaunchTo), kept as a separate tweak.
            Id = "hideHome", Category = TweakCategory.Explorer, Icon = "", MinBuild = 22621, Effect = TweakEffect.RestartExplorer,
            Settings = new[] { U(HomeClsid, "System.IsPinnedToNameSpaceTree", 0) },
            CleanupKeys = new[] { HomeClsid }
        },
        new Tweak
        {
            Id = "classicMenu", Category = TweakCategory.Explorer, Icon = "", MinBuild = 22000, Effect = TweakEffect.RestartExplorer,
            Settings = new[] { US(ClassicMenuClsid + @"\InprocServer32", "", "", null) },
            CleanupKeys = new[] { ClassicMenuClsid + @"\InprocServer32", ClassicMenuClsid }
        },

        // ---- Gaming and performance ----
        new Tweak
        {
            Id = "gameMode", Category = TweakCategory.Performance, Icon = "",
            Settings = new[] { U(GameBarKey, "AutoGameModeEnabled", 1) }
        },
        new Tweak
        {
            Id = "gameDvr", Category = TweakCategory.Performance, Icon = "",
            Settings = new[]
            {
                U(@"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
                U(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
                U(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0),
                U(GameBarKey, "UseNexusForGameBarEnabled", 0),
            }
        },
        new Tweak
        {
            // "Adjust for best performance" minus the parts people miss: font smoothing (FontSmoothing) and thumbnails
            // (IconsOnly) are deliberately not touched. VisualFXSetting 3 = "Custom" in System Properties.
            Id = "visualFx", Category = TweakCategory.Performance, Icon = "", Effect = TweakEffect.SignOut,
            Settings = new[]
            {
                U(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 3),
                US(@"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0", "1"),
                U(Adv, "TaskbarAnimations", 0),
                U(Adv, "ListviewAlphaSelect", 0),
                U(Adv, "ListviewShadow", 0),
                U(@"Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0),
            }
        },
        new Tweak
        {
            Id = "startupDelay", Category = TweakCategory.Performance, Icon = "", Recommended = true, Effect = TweakEffect.SignOut,
            Settings = new[] { U(SerializeKey, "StartupDelayInMSec", 0) },
            CleanupKeys = new[] { SerializeKey }
        },
        new Tweak
        {
            // 2 = on, 1 = off; absent = the driver's default. Only GPUs/drivers that support it (WDDM 2.7+) use it.
            Id = "hags", Category = TweakCategory.Performance, Icon = "", MinBuild = 19041, Effect = TweakEffect.Reboot,
            Settings = new[] { M(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2) }
        },

        // ---- Storage and startup ----
        new Tweak
        {
            Id = "storageSense", Category = TweakCategory.Storage, Icon = "", Recommended = true,
            Settings = new[] { U(@"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01", 1, 0) }
        },
        new Tweak
        {
            Id = "fastStartup", Category = TweakCategory.Storage, Icon = "",
            Settings = new[]
            {
                new RegSetting(RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power",
                    "HiberbootEnabled", RegValue.DWord(0), RegValue.DWord(1))
            }
        },
        new Tweak
        {
            Id = "restartApps", Category = TweakCategory.Storage, Icon = "",
            Settings = new[] { U(@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon", "RestartApps", 1, 0) }
        },

        // ---- Windows Update ----
        new Tweak
        {
            // 0 = HTTP only: updates come from Microsoft, no peers on the local network or the internet.
            Id = "deliveryP2p", Category = TweakCategory.Updates, Icon = "",
            Settings = new[] { M(DeliveryPolicy, "DODownloadMode", 0) },
            CleanupKeys = new[] { DeliveryPolicy }
        },
        new Tweak
        {
            Id = "wuDrivers", Category = TweakCategory.Updates, Icon = "",
            Settings = new[] { M(UpdatePolicy, "ExcludeWUDriversInQualityUpdate", 1) },
            CleanupKeys = new[] { UpdatePolicy }
        },

        // ---- Everyday comfort ----
        new Tweak
        {
            Id = "clipboard", Category = TweakCategory.Comfort, Icon = "", Recommended = true,
            Settings = new[] { U(@"Software\Microsoft\Clipboard", "EnableClipboardHistory", 1) }
        },
        new Tweak
        {
            Id = "stickyKeys", Category = TweakCategory.Comfort, Icon = "", Recommended = true, Effect = TweakEffect.SignOut,
            Settings = new[] { US(@"Control Panel\Accessibility\StickyKeys", "Flags", "506", "510") }
        },
        new Tweak
        {
            Id = "mouseAccel", Category = TweakCategory.Comfort, Icon = "", Effect = TweakEffect.SignOut,
            Settings = new[]
            {
                US(@"Control Panel\Mouse", "MouseSpeed", "0", "1"),
                US(@"Control Panel\Mouse", "MouseThreshold1", "0", "6"),
                US(@"Control Panel\Mouse", "MouseThreshold2", "0", "10"),
            }
        },
        new Tweak
        {
            Id = "darkMode", Category = TweakCategory.Comfort, Icon = "", Effect = TweakEffect.Broadcast,
            Settings = new[]
            {
                U(PersonalizeKey, "AppsUseLightTheme", 0, 1),
                U(PersonalizeKey, "SystemUsesLightTheme", 0, 1),
            }
        },
        new Tweak
        {
            // "2" = Num Lock on after sign-in. The sign-in screen itself uses the .DEFAULT profile, which is left alone.
            Id = "numLock", Category = TweakCategory.Comfort, Icon = "", Effect = TweakEffect.SignOut,
            Settings = new[] { US(@"Control Panel\Keyboard", "InitialKeyboardIndicators", "2", "2147483648") }
        },
        new Tweak
        {
            // Snapping by dragging to an edge or Win+arrows keeps working; only the suggestion pop-ups go.
            Id = "snapFlyout", Category = TweakCategory.Comfort, Icon = "", MinBuild = 22000, Effect = TweakEffect.Broadcast,
            Settings = new[]
            {
                U(Adv, "EnableSnapAssistFlyout", 0),
                U(Adv, "EnableSnapBar", 0),
                U(Adv, "SnapAssist", 0),
            }
        },
    };
}
