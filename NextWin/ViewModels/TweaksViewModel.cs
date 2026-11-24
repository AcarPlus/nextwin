using System.Windows.Input;
using NextWin.Core.Tweaks;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>One tweak as shown on the Settings page. Texts come from the resources ("Tw.{Id}.T/D/W").</summary>
public sealed class TweakItemViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;

    private readonly TweaksViewModel _owner;
    private TweakState _state;
    private bool _hasBackup;
    private Func<string>? _message;
    private bool _messageIsError;

    internal TweakItemViewModel(TweaksViewModel owner, Tweak tweak)
    {
        _owner = owner;
        Tweak = tweak;
        ApplyCommand = new RelayCommand(_ => _owner.Apply(this), _ => CanApply);
        RevertCommand = new RelayCommand(_ => _owner.Revert(this), _ => CanRevert);
        Refresh();
    }

    public Tweak Tweak { get; }
    public string Id => Tweak.Id;
    public string Icon => Tweak.Icon;
    public string Title => L[$"Tw.{Id}.T"];
    public string Description => L[$"Tw.{Id}.D"];
    public string Why => L[$"Tw.{Id}.W"];
    public bool RequiresAdmin => Tweak.RequiresAdmin;

    public TweakState State { get => _state; private set => Set(ref _state, value); }
    public bool IsSupported => State != TweakState.Unsupported;
    public bool IsOn => State == TweakState.On;

    public string StateText => L[State switch
    {
        TweakState.On => "TwStateOn",
        TweakState.Partial => "TwStatePartial",
        TweakState.Unsupported => "TwStateUnsupported",
        _ => "TwStateOff"
    }];

    /// <summary>Admin-only tweak while nextwin runs without administrator rights.</summary>
    public bool AdminBlocked => RequiresAdmin && !_owner.IsElevated;

    public bool CanApply => IsSupported && !IsOn && !AdminBlocked;
    /// <summary>Reverting makes sense when there is a saved original or the tweak is currently (partly) on.</summary>
    public bool CanRevert => IsSupported && !AdminBlocked && (_hasBackup || State != TweakState.Off);

    public string Hint => AdminBlocked ? L["TwNeedsAdmin"] : State == TweakState.Unsupported ? L["TwUnsupported"] : "";
    public bool HasHint => Hint.Length > 0;

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;

    public ICommand ApplyCommand { get; }
    public ICommand RevertCommand { get; }

    internal void SetMessage(Func<string>? message, bool isError = false)
    {
        _message = message;
        _messageIsError = isError;
        Raise(nameof(Message)); Raise(nameof(HasMessage)); Raise(nameof(MessageIsError));
    }

    /// <summary>Re-reads the state from the engine.</summary>
    internal void Refresh()
    {
        State = _owner.Engine.GetState(Tweak);
        _hasBackup = _owner.Engine.HasBackup(Tweak);
        foreach (var n in new[] { nameof(IsSupported), nameof(IsOn), nameof(StateText), nameof(AdminBlocked), nameof(CanApply),
                     nameof(CanRevert), nameof(Hint), nameof(HasHint) })
            Raise(n);
    }

    internal void RaiseTexts()
    {
        foreach (var n in new[] { nameof(Title), nameof(Description), nameof(Why), nameof(StateText), nameof(Hint), nameof(Message) })
            Raise(n);
    }
}

/// <summary>A titled group of tweaks (a category, or the "needs administrator" group).</summary>
public sealed class TweakSection : ObservableObject
{
    public TweakSection(string titleKey, bool isAdmin, IReadOnlyList<TweakItemViewModel> items)
    {
        TitleKey = titleKey;
        IsAdmin = isAdmin;
        Items = items;
    }

    public string TitleKey { get; }
    public string Title => Loc.Instance[TitleKey];
    public string Note => IsAdmin ? Loc.Instance["TwAdminNote"] : "";
    public bool IsAdmin { get; }
    public IReadOnlyList<TweakItemViewModel> Items { get; }

    internal void RaiseTexts() { Raise(nameof(Title)); Raise(nameof(Note)); }
}

/// <summary>
/// The Settings page: lists the tweaks it is given (normally <see cref="TweakCatalog.Visible"/>), shows their state and
/// applies / reverts them through the <see cref="TweakEngine"/> (which saves the JSON backup before the first change).
/// </summary>
public sealed class TweaksViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;

    private readonly Action<TweakEffect>? _afterChange;

    /// <param name="afterChange">Called after a successful change with the tweak's effect (e.g. broadcast a settings change).</param>
    public TweaksViewModel(TweakEngine engine, bool isElevated, IEnumerable<Tweak> tweaks, Action<TweakEffect>? afterChange = null)
    {
        Engine = engine;
        IsElevated = isElevated;
        _afterChange = afterChange;

        var items = tweaks.Select(t => new TweakItemViewModel(this, t)).ToList();
        var sections = new List<TweakSection>();
        foreach (var cat in Enum.GetValues<TweakCategory>())
        {
            var list = items.Where(i => !i.RequiresAdmin && i.Tweak.Category == cat).ToList();
            if (list.Count > 0) sections.Add(new TweakSection($"TwCat_{cat}", false, list));
        }
        var admin = items.Where(i => i.RequiresAdmin).ToList();
        if (admin.Count > 0) sections.Add(new TweakSection("TwCat_Admin", true, admin));
        Items = items;
        Sections = sections;

        L.CultureChanged += () =>
        {
            foreach (var i in Items) i.RaiseTexts();
            foreach (var s in Sections) s.RaiseTexts();
        };
    }

    internal TweakEngine Engine { get; }
    public bool IsElevated { get; }
    public IReadOnlyList<TweakItemViewModel> Items { get; }
    public IReadOnlyList<TweakSection> Sections { get; }
    public bool HasItems => Items.Count > 0;

    /// <summary>Re-reads every tweak's state (call when the page is shown).</summary>
    public void Refresh()
    {
        foreach (var i in Items) i.Refresh();
    }

    public void Apply(TweakItemViewModel item) => Run(item, apply: true);
    public void Revert(TweakItemViewModel item) => Run(item, apply: false);

    private void Run(TweakItemViewModel item, bool apply)
    {
        if (!Items.Contains(item)) return;
        item.Refresh();
        if (item.AdminBlocked) { item.SetMessage(() => L["TwNeedsAdmin"], true); return; }
        if (!item.IsSupported) { item.SetMessage(() => L["TwUnsupported"], true); return; }
        if (apply ? !item.CanApply : !item.CanRevert) return;

        var t = item.Tweak;
        var result = apply ? Engine.Apply(t) : Engine.Revert(t);
        item.Refresh();
        if (!result.Ok)
        {
            var err = result.Error ?? "";
            item.SetMessage(() => L.Format("TwFailed", err), true);
            return;
        }

        try { _afterChange?.Invoke(t.Effect); } catch { /* cosmetic notification only */ }
        item.SetMessage(() => L[apply ? "TwApplied" : "TwReverted"] + EffectNote(t.Effect));
    }

    private static string EffectNote(TweakEffect e)
    {
        if (e.HasFlag(TweakEffect.Reboot)) return " " + L["TwEff_Reboot"];
        if (e.HasFlag(TweakEffect.SignOut)) return " " + L["TwEff_SignOut"];
        if (e.HasFlag(TweakEffect.RestartExplorer)) return " " + L["TwEff_RestartExplorer"];
        return "";
    }
}
