using NextWin.Core.Restore;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>Yes/No questions and a folder picker behind an interface, so page logic runs in tests without windows.</summary>
public interface IUiDialogs
{
    /// <summary>True when the user answered yes.</summary>
    bool Confirm(string message, bool warning = true);
    /// <summary>Returns the chosen folder, or null when the user cancelled.</summary>
    string? PickFolder(string initialDir);
    /// <summary>Returns the chosen folders (one or more), empty when the user cancelled.</summary>
    IReadOnlyList<string> PickFolders(string initialDir) => PickFolder(initialDir) is { Length: > 0 } p ? new[] { p } : Array.Empty<string>();
}

/// <summary>
/// The app side of <see cref="RestorePointGuard"/>: asks the guard's questions in the user's language and turns its
/// results into log lines. One instance is shared by Settings, Maintenance and the profile, so a session gets one point.
/// </summary>
public sealed class RestorePointService
{
    private static Loc L => Loc.Instance;
    private readonly IUiDialogs _dialogs;

    public RestorePointService(RestorePointGuard guard, IUiDialogs dialogs)
    {
        Guard = guard;
        _dialogs = dialogs;
    }

    public RestorePointGuard Guard { get; }

    public Task<GuardResult> EnsureAsync(string description, CancellationToken ct, bool force = false) =>
        Guard.EnsureAsync(description, p => Task.FromResult(_dialogs.Confirm(PromptText(p))), ct, force);

    /// <summary>Convenience for callers that only need "go on or not".</summary>
    public async Task<bool> EnsureProceedAsync(string description, CancellationToken ct = default) =>
        (await EnsureAsync(description, ct)).Proceed;

    public static string PromptText(RestorePrompt p) => p.Kind switch
    {
        PromptKind.ProtectionOff => L["RpAskProtectionOff"],
        PromptKind.RecentExists when p.LastPointUtc is DateTime t =>
            L.Format("RpAskRecent", t.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentUICulture)),
        PromptKind.RecentExists => L["RpAskRecentUnknown"],
        _ => L.Format("RpAskFailed", string.IsNullOrWhiteSpace(p.Detail) ? "?" : p.Detail!)
    };

    public static string ResultLine(GuardResult r) => r.Outcome switch
    {
        GuardOutcome.Created => L["RpLogCreated"],
        GuardOutcome.NotNeeded when r.Decision == RestoreDecision.Disabled => L["RpLogDisabled"],
        GuardOutcome.NotNeeded => L["RpLogSession"],
        GuardOutcome.ContinuedWithout => L["RpLogContinued"],
        _ => L["RpLogAborted"]
    };
}
