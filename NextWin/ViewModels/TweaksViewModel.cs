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
        ApplyCommand = new RelayCommand(_ => _owner.Apply(this), _ => CanApply && !_owner.IsBusy);
        RevertCommand = new RelayCommand(_ => _owner.Revert(this), _ => CanRevert && !_owner.IsBusy);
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

public enum SettingsMode { Tweaks, Startup }

/// <summary>A titled group of tweaks: one category.</summary>
public sealed class TweakSection : ObservableObject
{
    public TweakSection(string titleKey, IReadOnlyList<TweakItemViewModel> items)
    {
        TitleKey = titleKey;
        Items = items;
    }

    public string TitleKey { get; }
    public string Title => Loc.Instance[TitleKey];
    public IReadOnlyList<TweakItemViewModel> Items { get; }

    internal void RaiseTexts() => Raise(nameof(Title));
}

/// <summary>
/// The Settings page: lists the tweaks it is given (normally <see cref="TweakCatalog.Visible"/>), shows their state and
/// applies / reverts them through the <see cref="TweakEngine"/> (which saves the JSON backup before the first change).
/// </summary>
public sealed class TweaksViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;

    private readonly Action<TweakEffect>? _afterChange;
    private Func<Task<bool>>? _beforeApply;
    private Func<bool>? _getAutoRestore;
    private Action<bool>? _setAutoRestore;
    private bool _isBusy;
    private SettingsMode _mode;
    private StartupViewModel? _startup;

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
            // Administrator-only tweaks stay in their own category (their card carries the "Administrator" badge),
            // after the per-user ones, so e.g. the update settings are not scattered into a separate group.
            var list = items.Where(i => i.Tweak.Category == cat).OrderBy(i => i.RequiresAdmin).ToList();
            if (list.Count > 0) sections.Add(new TweakSection($"TwCat_{cat}", list));
        }
        Items = items;
        Sections = sections;

        L.CultureChanged += () =>
        {
            foreach (var i in Items) i.RaiseTexts();
            foreach (var s in Sections) s.RaiseTexts();
        };
    }

    internal TweakEngine Engine { get; }

    /// <summary>Opens a Windows Settings page ("ms-settings:…") for the few switches Windows does not let apps change.</summary>
    public Action<string>? OpenSettingsPage { get; set; }

    /// <summary>
    /// Wires the restore point: <paramref name="beforeApply"/> runs before a tweak is applied (false = do not apply);
    /// the getter/setter back the "restore point before changes" switch on the page.
    /// </summary>
    public void ConfigureRestorePoint(Func<Task<bool>> beforeApply, Func<bool> getAuto, Action<bool> setAuto)
    {
        _beforeApply = beforeApply;
        _getAutoRestore = getAuto;
        _setAutoRestore = setAuto;
        Raise(nameof(AutoRestorePoint)); Raise(nameof(HasRestoreToggle));
    }

    public bool HasRestoreToggle => _getAutoRestore != null;
    public bool AutoRestorePoint
    {
        get => _getAutoRestore?.Invoke() ?? false;
        set { if (_setAutoRestore == null || value == AutoRestorePoint) return; _setAutoRestore(value); Raise(); }
    }

    /// <summary>A restore point is being made: Apply / Undo wait.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set { if (Set(ref _isBusy, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }

    public bool IsElevated { get; }
    public IReadOnlyList<TweakItemViewModel> Items { get; }
    public IReadOnlyList<TweakSection> Sections { get; }
    public bool HasItems => Items.Count > 0;

    /// <summary>Re-reads every tweak's state (call when the page is shown).</summary>
    public void Refresh()
    {
        foreach (var i in Items) i.Refresh();
    }

    /// <summary>Applies the tweak (after the restore point, if one is configured). Without a restore point hook it
    /// completes synchronously.</summary>
    public void Apply(TweakItemViewModel item) => _ = RunAsync(item, apply: true);
    public void Revert(TweakItemViewModel item) => _ = RunAsync(item, apply: false);
    public Task ApplyAsync(TweakItemViewModel item) => RunAsync(item, apply: true);

    // ---- page modes: recommended settings / startup apps ----
    public SettingsMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            Raise(nameof(ShowTweaks)); Raise(nameof(ShowStartup));
            if (value == SettingsMode.Startup && Startup != null) _ = Startup.EnsureLoadedAsync();
        }
    }
    // Two pills, one mode: switching either off selects the other.
    public bool ShowTweaks { get => _mode == SettingsMode.Tweaks; set => Mode = value ? SettingsMode.Tweaks : SettingsMode.Startup; }
    public bool ShowStartup { get => _mode == SettingsMode.Startup; set => Mode = value ? SettingsMode.Startup : SettingsMode.Tweaks; }
    /// <summary>The startup apps tab; null hides it.</summary>
    public StartupViewModel? Startup { get => _startup; set { if (Set(ref _startup, value)) Raise(nameof(HasStartup)); } }
    public bool HasStartup => _startup != null;

    // ---- used by the profile (My apps page): the same code path as the Apply button ----

    /// <summary>Ids of the listed tweaks that are fully on right now.</summary>
    public IReadOnlyList<string> AppliedIds()
    {
        foreach (var i in Items) i.Refresh();
        return Items.Where(i => i.IsOn).Select(i => i.Id).ToList();
    }

    public TweakItemViewModel? Find(string id) => Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Applies one listed tweak without asking for a restore point (the caller already did). True when it is on afterwards.</summary>
    public bool ApplyWithoutGate(TweakItemViewModel item)
    {
        Apply(item, gate: false).GetAwaiter().GetResult();
        return item.IsOn;
    }

    private Task Apply(TweakItemViewModel item, bool gate) => RunAsync(item, true, gate);

    private async Task RunAsync(TweakItemViewModel item, bool apply, bool gate = true)
    {
        if (!Items.Contains(item) || IsBusy) return;
        item.Refresh();
        if (item.AdminBlocked) { item.SetMessage(() => L["TwNeedsAdmin"], true); return; }
        if (!item.IsSupported) { item.SetMessage(() => L["TwUnsupported"], true); return; }
        if (apply ? !item.CanApply : !item.CanRevert) return;

        if (apply && gate && _beforeApply != null)
        {
            IsBusy = true;
            item.SetMessage(() => L["RpCreating"]);
            bool go;
            try { go = await _beforeApply(); }
            catch { go = false; }
            finally { IsBusy = false; }
            if (!go) { item.SetMessage(() => L["RpAbortedTweak"], true); return; }
            item.SetMessage(null);
            item.Refresh();
            if (!item.CanApply) return;
        }

        var t = item.Tweak;
        var result = apply ? Engine.Apply(t) : Engine.Revert(t);
        item.Refresh();
        // Windows keeps this switch to itself (refused the write, or an undo that only the Settings switch can do).
        if (t.SettingsUri is { } uri && (result.Ok ? !apply && item.IsOn : result.Denied))
        {
            // Not from a profile: that applies many settings in a row and only reports.
            bool opened = false;
            if (gate && OpenSettingsPage != null)
                try { OpenSettingsPage(uri); opened = true; } catch { /* the text below then says where to go */ }
            item.SetMessage(() => L[opened ? "TwUseSettingsOpened" : "TwUseSettings"], isError: !opened);
            return;
        }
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
