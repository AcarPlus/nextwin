using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>One available upgrade.</summary>
public sealed class UpgradeRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private bool _selected;
    private RestoreStatus _status = RestoreStatus.Skipped;

    internal UpgradeRowViewModel(UpgradeRow row)
    {
        Row = row;
        _selected = row.CanUpgrade && !row.ExplicitOnly;
    }

    public UpgradeRow Row { get; }
    public string Name => Row.Name;
    public string Id => Row.Id;
    public string Version => Row.Version;
    public string Available => Row.Available;
    public bool CanUpgrade => Row.CanUpgrade;

    private bool _isVisible = true;
    /// <summary>False while the search hides this row.</summary>
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }

    public bool Selected
    {
        get => _selected;
        set
        {
            var v = value && CanUpgrade;
            if (!Set(ref _selected, v) && v != value) Raise();
        }
    }

    public string Note => Row.IdTruncated ? L["UpTruncated"] : !Row.CanUpgrade ? L["UpUnsafe"] : Row.ExplicitOnly ? L["UpExplicit"] : "";
    public bool HasNote => Note.Length > 0;

    public RestoreStatus Status
    {
        get => _status;
        internal set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(HasStatus)); Raise(nameof(IsDone)); } }
    }
    public bool HasStatus => _status != RestoreStatus.Skipped;
    public bool IsDone => _status is RestoreStatus.Installed or RestoreStatus.AlreadyInstalled;
    public string StatusText => _status == RestoreStatus.Skipped ? "" : L["UpSt_" + _status];

    internal void RaiseTexts() { Raise(nameof(Note)); Raise(nameof(StatusText)); }
}

/// <summary>
/// My apps › Updates: lists "winget upgrade" (read-only), then upgrades the ticked packages one by one by exact id with
/// progress and cancel. A failure does not stop the rest.
/// </summary>
public sealed class UpdatesViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 400;

    private readonly IProcessRunner _runner;
    private readonly Func<bool> _wingetAvailable;
    private readonly IUiDialogs? _dialogs;
    private readonly Action<Action> _post;
    private readonly List<string> _log = new();
    private bool _scanned, _isScanning, _isUpgrading;
    private int _done, _total;
    private string _currentName = "";
    private Func<string>? _message;
    private bool _messageIsError;
    private CancellationTokenSource? _cts;

    public UpdatesViewModel(IProcessRunner runner, Func<bool> wingetAvailable, IUiDialogs? dialogs = null, Action<Action>? post = null)
    {
        _runner = runner;
        _wingetAvailable = wingetAvailable;
        _dialogs = dialogs;
        _post = post ?? (a => a());
        RefreshCommand = new RelayCommand(async _ => await ScanAsync(), _ => !IsBusy);
        SelectAllCommand = new RelayCommand(_ => { foreach (var i in Items.Where(i => i.IsVisible)) i.Selected = true; }, _ => !IsBusy);
        SelectNoneCommand = new RelayCommand(_ => { foreach (var i in Items.Where(i => i.IsVisible)) i.Selected = false; }, _ => !IsBusy);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");
        UpgradeSelectedCommand = new RelayCommand(async _ => await UpgradeAsync(Items.Where(i => i.Selected).ToList()),
            _ => !IsBusy && SelectedCount > 0);
        UpgradeAllCommand = new RelayCommand(async _ => await UpgradeAsync(Items.Where(i => i.CanUpgrade).ToList()),
            _ => !IsBusy && Items.Any(i => i.CanUpgrade));
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsUpgrading || IsScanning);
        L.CultureChanged += () =>
        {
            foreach (var i in Items) i.RaiseTexts();
            Raise(nameof(CountText)); Raise(nameof(ProgressText)); Raise(nameof(Message));
        };
    }

    public ObservableCollection<UpgradeRowViewModel> Items { get; } = new();

    private string _search = "";
    public ICommand ClearSearchCommand { get; }
    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(HasSearch)); ApplySearch(); } }
    }
    public bool HasSearch => _search.Length > 0;
    public bool ShowNoMatches => Items.Count > 0 && !Items.Any(i => i.IsVisible);
    private void ApplySearch()
    {
        foreach (var i in Items) i.IsVisible = AppSearch.Matches(_search, i.Name, i.Id);
        Raise(nameof(ShowNoMatches));
    }
    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RaiseBusy(); } }
    public bool IsUpgrading { get => _isUpgrading; private set { if (Set(ref _isUpgrading, value)) RaiseBusy(); } }
    public bool IsBusy => _isScanning || _isUpgrading;
    private void RaiseBusy()
    {
        Raise(nameof(IsBusy)); Raise(nameof(ShowEmpty)); Raise(nameof(ShowProgress)); Raise(nameof(ProgressText));
        CommandManager.InvalidateRequerySuggested();
    }

    public bool HasItems => Items.Count > 0;
    /// <summary>Scanned, nothing to upgrade: the "all up to date" state.</summary>
    public bool ShowEmpty => _scanned && !IsBusy && Items.Count == 0;
    public int SelectedCount => Items.Count(i => i.Selected);
    public string CountText => L.Format("UpCount", Items.Count, SelectedCount);
    public bool WingetMissing => !_wingetAvailable();

    public int Done { get => _done; private set { if (Set(ref _done, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); } } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); Raise(nameof(ShowProgress)); } } }
    public double Percent => _total == 0 ? 0 : _done * 100.0 / _total;
    public bool ShowProgress => IsUpgrading || _total > 0;
    public string ProgressText => _total == 0 ? "" : L.Format(IsUpgrading && _currentName.Length > 0 ? "UpProgressNow" : "UpProgress", Done, Total, _currentName);

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

    public ICommand RefreshCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand UpgradeSelectedCommand { get; }
    public ICommand UpgradeAllCommand { get; }
    public ICommand CancelCommand { get; }

    public async Task EnsureScannedAsync()
    {
        if (!_scanned && !IsBusy) await ScanAsync();
    }

    public async Task ScanAsync()
    {
        if (IsBusy) return;
        if (!_wingetAvailable())
        {
            _scanned = true;
            SetMessage(() => L["UpNoWinget"], true);
            Raise(nameof(WingetMissing)); Raise(nameof(ShowEmpty));
            return;
        }
        IsScanning = true;
        SetMessage(null);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var rows = await WingetUpgrades.ScanAsync(_runner, cts.Token);
            foreach (var i in Items) i.PropertyChanged -= OnRowChanged;
            Items.Clear();
            foreach (var r in rows)
            {
                var vm = new UpgradeRowViewModel(r);
                vm.PropertyChanged += OnRowChanged;
                Items.Add(vm);
            }
            _scanned = true;
            ApplySearch();
            Done = 0; Total = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("UpScanFailed", m), true);
        }
        finally
        {
            _cts = null;
            IsScanning = false;
            RaiseCounts();
        }
    }

    private void OnRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpgradeRowViewModel.Selected)) RaiseCounts();
    }

    private void RaiseCounts()
    {
        Raise(nameof(HasItems)); Raise(nameof(ShowEmpty)); Raise(nameof(SelectedCount)); Raise(nameof(CountText));
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task UpgradeAsync(IReadOnlyList<UpgradeRowViewModel> rows)
    {
        if (IsBusy || rows.Count == 0) return;
        var steps = WingetUpgrades.Plan(rows.Select(r => r.Row));
        if (steps.Count == 0) return;
        if (_dialogs != null && !_dialogs.Confirm(L.Format("UpConfirm", steps.Count), warning: false)) return;

        var byApp = new Dictionary<AppEntry, UpgradeRowViewModel>();
        foreach (var (step, row) in steps.Zip(rows.Where(r => r.CanUpgrade))) byApp[step.App] = row;
        foreach (var i in Items) i.Status = RestoreStatus.Skipped;
        var counts = new Dictionary<RestoreStatus, int>();

        ClearLog();
        SetMessage(null);
        Done = 0; Total = steps.Count; _currentName = "";
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsUpgrading = true;
        try
        {
            await new AppRestorer(_runner).RunAsync(steps, (step, status, _) => _post(() =>
            {
                var row = byApp[step.App];
                row.Status = status;
                if (status == RestoreStatus.Running) _currentName = row.Name;
                if (status is RestoreStatus.Installed or RestoreStatus.AlreadyInstalled or RestoreStatus.Failed or RestoreStatus.Cancelled)
                {
                    counts[status] = counts.GetValueOrDefault(status) + 1;
                    Done++;
                }
                Raise(nameof(ProgressText));
            }), line => _post(() => AppendLog(line)), cts.Token);
        }
        finally
        {
            _cts = null;
            _currentName = "";
            IsUpgrading = false;
        }

        _post(() =>
        {
            int ok = counts.GetValueOrDefault(RestoreStatus.Installed), had = counts.GetValueOrDefault(RestoreStatus.AlreadyInstalled),
                fail = counts.GetValueOrDefault(RestoreStatus.Failed), cancelled = counts.GetValueOrDefault(RestoreStatus.Cancelled);
            SetMessage(() => L.Format(cancelled > 0 ? "UpCancelled" : "UpDone", ok, had, fail, cancelled), fail > 0);
        });
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        // winget redraws progress bars with '\r': keep the last state only.
        int r = line.LastIndexOf('\r');
        var text = (r >= 0 ? line[(r + 1)..] : line).TrimEnd();
        if (text.Length == 0) return;
        _log.Add(text);
        if (_log.Count > MaxLogLines) _log.RemoveRange(0, _log.Count - MaxLogLines);
        Raise(nameof(LogText)); Raise(nameof(HasLog));
    }

    private void ClearLog() { _log.Clear(); Raise(nameof(LogText)); Raise(nameof(HasLog)); }

    private void SetMessage(Func<string>? m, bool error = false)
    {
        _message = m; _messageIsError = error;
        Raise(nameof(Message)); Raise(nameof(HasMessage)); Raise(nameof(MessageIsError));
    }
}
