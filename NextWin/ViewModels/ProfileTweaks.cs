using NextWin.Core.Apps;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum ProfileTweakState
{
    /// <summary>Not offered by this nextwin (removed, hidden or from a newer version): skipped.</summary>
    Unknown,
    AlreadyOn,
    Available,
    /// <summary>Needs administrator rights and nextwin is not elevated.</summary>
    NeedsAdmin
}

/// <summary>What the profile needs from the Settings page; the real one goes through <see cref="TweaksViewModel"/>
/// (same code path as its Apply button), tests use a fake.</summary>
public interface IProfileTweaks
{
    /// <summary>Ids of the tweaks that are on now (saved into a profile).</summary>
    IReadOnlyList<string> AppliedIds();
    string? TitleOf(string id);
    ProfileTweakState StateOf(string id);
    /// <summary>Restore point before the first change; false = do not change anything.</summary>
    Task<bool> BeforeApplyAsync();
    /// <summary>Applies one tweak; true when it is on afterwards.</summary>
    bool Apply(string id);
}

/// <summary>The Settings page as the profile's tweak source.</summary>
public sealed class TweaksProfileAdapter : IProfileTweaks
{
    private readonly TweaksViewModel _tweaks;
    private readonly Func<Task<bool>> _beforeApply;

    public TweaksProfileAdapter(TweaksViewModel tweaks, Func<Task<bool>> beforeApply)
    {
        _tweaks = tweaks;
        _beforeApply = beforeApply;
    }

    public IReadOnlyList<string> AppliedIds() => _tweaks.AppliedIds();
    public string? TitleOf(string id) => _tweaks.Find(id)?.Title;

    public ProfileTweakState StateOf(string id)
    {
        var item = _tweaks.Find(id);
        if (item == null || !item.IsSupported) return ProfileTweakState.Unknown;
        item.Refresh();
        if (item.IsOn) return ProfileTweakState.AlreadyOn;
        return item.AdminBlocked ? ProfileTweakState.NeedsAdmin : ProfileTweakState.Available;
    }

    public Task<bool> BeforeApplyAsync() => _beforeApply();

    public bool Apply(string id) => _tweaks.Find(id) is { } item && _tweaks.ApplyWithoutGate(item);
}

/// <summary>One tweak of a loaded profile (restore side of My apps).</summary>
public sealed class ProfileTweakRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private readonly Func<string?> _title;
    private bool _selected;
    private RestoreStatus _status = RestoreStatus.Skipped;

    internal ProfileTweakRowViewModel(string id, Func<string?> title, ProfileTweakState state)
    {
        Id = id;
        _title = title;
        State = state;
        _selected = CanApply;
    }

    public string Id { get; }
    public string Title => _title() ?? Id;
    public ProfileTweakState State { get; }
    public bool CanApply => State == ProfileTweakState.Available;

    public bool Selected
    {
        get => _selected;
        set
        {
            var v = value && CanApply; // a tweak that cannot be applied stays unticked
            if (!Set(ref _selected, v) && v != value) Raise();
        }
    }

    public string Note => State switch
    {
        ProfileTweakState.Unknown => L["PrTweakUnknown"],
        ProfileTweakState.AlreadyOn => L["PrTweakAlreadyOn"],
        ProfileTweakState.NeedsAdmin => L["PrTweakNeedsAdmin"],
        _ => ""
    };
    public bool HasNote => Note.Length > 0;

    public RestoreStatus Status
    {
        get => _status;
        internal set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(HasStatus)); } }
    }
    public bool HasStatus => _status != RestoreStatus.Skipped;
    public string StatusText => _status == RestoreStatus.Skipped ? "" : L["PrSt_" + _status];

    internal void RaiseTexts() { Raise(nameof(Title)); Raise(nameof(Note)); Raise(nameof(StatusText)); }
}
