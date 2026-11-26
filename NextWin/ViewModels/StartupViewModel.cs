using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using NextWin.Core.Startup;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>One startup entry with an on/off switch.</summary>
public sealed class StartupRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private readonly StartupViewModel _owner;
    private StartupEntry _entry;

    internal StartupRowViewModel(StartupViewModel owner, StartupEntry entry)
    {
        _owner = owner;
        _entry = entry;
    }

    public StartupEntry Entry => _entry;
    public string Name => _entry.DisplayName;
    public string Command => _entry.Command;
    public string SourceText => L["StSrc_" + _entry.Source];
    public string Glyph => _entry.Source switch
    {
        StartupSource.FolderUser or StartupSource.FolderCommon => "",
        StartupSource.LogonTask => "",
        _ => ""
    };

    /// <summary>The switch. Setting it writes StartupApproved through the owner (which reverts the switch on failure).</summary>
    public bool Enabled
    {
        get => _entry.Enabled;
        set
        {
            if (value == _entry.Enabled) return;
            if (!_owner.Toggle(this, value)) Raise(); // refused or failed: snap the switch back
        }
    }

    /// <summary>Switchable here: not a scheduled task, and all-users entries only as administrator.</summary>
    public bool CanToggle => _entry.CanToggle && (!_entry.IsMachineWide || _owner.IsElevated);

    public string StateText
    {
        get
        {
            if (_entry.Enabled) return L["StOn"];
            return _entry.DisabledUtc is DateTime t
                ? L.Format("StOffSince", t.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture))
                : L["StOff"];
        }
    }

    public string Hint => !_entry.CanToggle ? L["StTaskHint"] : _entry.IsMachineWide && !_owner.IsElevated ? L["StAdminHint"] : "";
    public bool HasHint => Hint.Length > 0;

    internal void Update(StartupEntry e)
    {
        _entry = e;
        foreach (var n in new[] { nameof(Entry), nameof(Enabled), nameof(StateText) }) Raise(n);
    }

    internal void RaiseTexts()
    {
        foreach (var n in new[] { nameof(SourceText), nameof(StateText), nameof(Hint), nameof(HasHint) }) Raise(n);
    }
}

/// <summary>
/// Settings › Startup apps: what starts with Windows, each with a switch that works like Task Manager's (reversible,
/// nothing is deleted). Scheduled logon tasks are listed for completeness but managed in Task Scheduler.
/// </summary>
public sealed class StartupViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private readonly StartupManager _manager;
    private readonly Func<DateTime> _utcNow;
    private bool _loaded, _isLoading;
    private Func<string>? _message;
    private bool _messageIsError;

    public StartupViewModel(StartupManager manager, bool isElevated, Func<DateTime>? utcNow = null)
    {
        _manager = manager;
        IsElevated = isElevated;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        RefreshCommand = new RelayCommand(async _ => await LoadAsync(), _ => !IsLoading);
        L.CultureChanged += () =>
        {
            foreach (var r in Items) r.RaiseTexts();
            Raise(nameof(CountText)); Raise(nameof(Message));
        };
    }

    public bool IsElevated { get; }
    public ObservableCollection<StartupRowViewModel> Items { get; } = new();
    public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) { Raise(nameof(ShowEmpty)); CommandManager.InvalidateRequerySuggested(); } } }
    public bool ShowEmpty => _loaded && !IsLoading && Items.Count == 0;
    public string CountText => L.Format("StCount", Items.Count, Items.Count(i => !i.Enabled));
    public bool HasItems => Items.Count > 0;
    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public ICommand RefreshCommand { get; }

    /// <summary>Loads once, when the tab is first shown.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!_loaded && !IsLoading) await LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var list = await Task.Run(_manager.List);
            Items.Clear();
            foreach (var e in list) Items.Add(new StartupRowViewModel(this, e));
            _loaded = true;
            SetMessage(null);
        }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("StLoadFailed", m), true);
        }
        finally
        {
            IsLoading = false;
            Raise(nameof(CountText)); Raise(nameof(HasItems)); Raise(nameof(ShowEmpty));
        }
    }

    /// <summary>Writes the new state; false (and a message) when it is not allowed or failed.</summary>
    internal bool Toggle(StartupRowViewModel row, bool enabled)
    {
        if (!row.CanToggle)
        {
            SetMessage(() => row.Hint, true);
            return false;
        }
        try
        {
            _manager.SetEnabled(row.Entry, enabled, _utcNow());
            row.Update(row.Entry with { Enabled = enabled, DisabledUtc = enabled ? null : _utcNow() });
            var name = row.Name;
            SetMessage(() => L.Format(enabled ? "StEnabledMsg" : "StDisabledMsg", name));
            Raise(nameof(CountText));
            return true;
        }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("StToggleFailed", m), true);
            return false;
        }
    }

    private void SetMessage(Func<string>? m, bool error = false)
    {
        _message = m; _messageIsError = error;
        Raise(nameof(Message)); Raise(nameof(HasMessage)); Raise(nameof(MessageIsError));
    }
}
