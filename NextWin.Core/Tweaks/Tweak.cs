using NextWin.Core.Registry;

namespace NextWin.Core.Tweaks;

/// <summary>Settings page sections, in this order.</summary>
public enum TweakCategory { Privacy, Taskbar, Explorer, Performance, Storage, Updates, Comfort }

/// <summary>What has to happen after a change before it is visible.</summary>
[Flags]
public enum TweakEffect
{
    None = 0,
    /// <summary>A settings-changed broadcast is enough (Explorer windows refresh).</summary>
    Broadcast = 1,
    /// <summary>Explorer must be restarted.</summary>
    RestartExplorer = 2,
    /// <summary>Takes effect after signing out and in again.</summary>
    SignOut = 4,
    /// <summary>Takes effect after a restart.</summary>
    Reboot = 8
}

public enum TweakState { Off, On, Partial, Unsupported }

/// <summary>
/// One registry value a tweak manages. <see cref="Default"/> is the Windows default used when there is no
/// backup to restore: null means "value absent" (Windows then uses its built-in default).
/// </summary>
public sealed record RegSetting(RegHive Hive, string Path, string Name, RegValue Desired, RegValue? Default);

/// <summary>
/// A reversible setting that Windows hides or defaults badly. Text lives in the app's resources under
/// "Tw.{Id}.T" (title), "Tw.{Id}.D" (description) and "Tw.{Id}.W" (why it matters).
/// </summary>
public sealed class Tweak
{
    public required string Id { get; init; }
    public required TweakCategory Category { get; init; }
    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Icon { get; init; } = "";
    /// <summary>Part of the "recommended for everyone" set.</summary>
    public bool Recommended { get; init; }
    public TweakEffect Effect { get; init; }
    /// <summary>Minimum Windows build (e.g. 22000 = Windows 11). 0 = any.</summary>
    public int MinBuild { get; init; }
    public required IReadOnlyList<RegSetting> Settings { get; init; }
    /// <summary>
    /// Keys to remove (deepest first, only when empty) when reverting to defaults without a backup,
    /// for tweaks whose effect is the mere presence of a key.
    /// </summary>
    public IReadOnlyList<string> CleanupKeys { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Another value with the same result for this user (e.g. the switch in Windows Settings). When it matches, the tweak
    /// counts as on. Only read, never written.
    /// </summary>
    public RegSetting? UserEquivalent { get; init; }
    /// <summary>
    /// The Windows Settings page ("ms-settings:…") with the same switch, opened when Windows refuses the registry write.
    /// </summary>
    public string? SettingsUri { get; init; }

    public bool RequiresAdmin => Settings.Any(s => s.Hive == RegHive.LocalMachine);

    /// <summary>Writes a machine-wide policy (Settings may then say "managed by your organization").</summary>
    public bool IsMachinePolicy => Settings.Any(s =>
        s.Hive == RegHive.LocalMachine && s.Path.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase));
}

public enum RegOpKind { SetValue, DeleteValue, DeleteKeyIfEmpty }

public sealed record RegOp(RegOpKind Kind, RegHive Hive, string Path, string? Name = null, RegValue? Value = null)
{
    public override string ToString() => Kind switch
    {
        RegOpKind.SetValue => $"{RegPath.Display(Hive, Path, Name)} = {Value}",
        RegOpKind.DeleteValue => $"{RegPath.Display(Hive, Path, Name)} → (delete)",
        _ => $"{RegPath.Display(Hive, Path)} → (remove key if empty)"
    };
}
