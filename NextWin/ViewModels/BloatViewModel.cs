using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum BloatStatus { None, Pending, Running, Removed, Failed, Cancelled }

/// <summary>One unneeded app: tick box, name, what it is, safe/careful chip, status, "find in Store" after removal.</summary>
public sealed class BloatRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private bool _selected;
    private BloatStatus _status;

    internal BloatRowViewModel(BloatItem item, Action<BloatRowViewModel> openStore)
    {
        Item = item;
        StoreCommand = new RelayCommand(_ => openStore(this));
    }

    public BloatItem Item { get; }
    public string Name => L["Bl_" + Item.Spec.Id];
    public string Description => L["Bl_" + Item.Spec.Id + "_D"];
    public string PackageName => Item.PackageName;
    public bool IsSafe => Item.Spec.Level == BloatLevel.Safe;
    public string LevelText => L[IsSafe ? "BlLevelSafe" : "BlLevelCareful"];
    /// <summary>Only provisioned (Windows will add it for new users), not installed for anyone yet.</summary>
    public bool OnlyProvisioned => !Item.Installed && Item.Provisioned;
    public string Note => OnlyProvisioned ? L["BlOnlyProvisioned"] : "";
    public bool HasNote => OnlyProvisioned;
    public ICommand StoreCommand { get; }

    public bool Selected { get => _selected; set => Set(ref _selected, value); }

    private bool _isVisible = true;
    /// <summary>False while the search hides this row.</summary>
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }

    public BloatStatus Status
    {
        get => _status;
        internal set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(HasStatus)); Raise(nameof(IsRemoved)); Raise(nameof(IsFailed)); } }
    }
    public bool HasStatus => _status != BloatStatus.None;
    public bool IsRemoved => _status == BloatStatus.Removed;
    public bool IsFailed => _status == BloatStatus.Failed;
    public string StatusText => _status == BloatStatus.None ? "" : L["BlSt_" + _status];

    internal void RaiseTexts()
    {
        Raise(nameof(Name)); Raise(nameof(Description)); Raise(nameof(LevelText)); Raise(nameof(Note)); Raise(nameof(StatusText));
    }
}

/// <summary>
/// My apps › Unneeded apps: lists the catalog apps that are on this PC (read-only scan), nothing ticked; the user picks,
/// confirms, a restore point is made, then the ticked apps are removed one by one with progress and cancel.
/// Removed apps can be installed again from the Microsoft Store (button on the row).
/// </summary>
public sealed class BloatViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 400;

    private readonly BloatRemover _remover;
    private readonly IUiDialogs? _dialogs;
    private readonly Func<Task<bool>>? _beforeRemove;
    private readonly Action<string> _openUrl;
    private readonly Action<Action> _post;
    private readonly List<string> _log = new();
    private bool _scanned, _isScanning, _isRemoving, _alsoNewUsers = true;
    private int _done, _total;
    private string _currentName = "";
    private Func<string>? _message;
    private bool _messageIsError;
    private CancellationTokenSource? _cts;

    /// <param name="beforeRemove">Runs before anything is removed (restore point); false = remove nothing.</param>
    /// <param name="openUrl">Opens a link (the Store search for a removed app).</param>
    /// <param name="post">Runs an action on the UI thread. Tests pass a direct call.</param>
    public BloatViewModel(BloatRemover remover, bool isElevated, IUiDialogs? dialogs = null, Func<Task<bool>>? beforeRemove = null,
        Action<string>? openUrl = null, Action<Action>? post = null)
    {
        _remover = remover;
        IsElevated = isElevated;
        _dialogs = dialogs;
        _beforeRemove = beforeRemove;
        _openUrl = openUrl ?? (_ => { });
        _post = post ?? (a => a());

        RefreshCommand = new RelayCommand(async _ => await ScanAsync(), _ => !IsBusy);
        SelectSafeCommand = new RelayCommand(_ => { foreach (var i in SafeItems) if (!i.IsRemoved && i.IsVisible) i.Selected = true; }, _ => !IsBusy && SafeItems.Count > 0);
        SelectNoneCommand = new RelayCommand(_ => { foreach (var i in AllItems.Where(i => i.IsVisible)) i.Selected = false; }, _ => !IsBusy);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");
        RemoveCommand = new RelayCommand(async _ => await RemoveSelectedAsync(), _ => !IsBusy && IsElevated && SelectedCount > 0);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy);

        L.CultureChanged += () =>
        {
            foreach (var i in AllItems) i.RaiseTexts();
            Raise(nameof(CountText)); Raise(nameof(ProgressText)); Raise(nameof(Message)); Raise(nameof(RemoveButtonText));
        };
    }

    public bool IsElevated { get; }
    public bool ShowAdminWarning => !IsElevated;

    public ObservableCollection<BloatRowViewModel> SafeItems { get; } = new();
    public ObservableCollection<BloatRowViewModel> CarefulItems { get; } = new();
    public IEnumerable<BloatRowViewModel> AllItems => SafeItems.Concat(CarefulItems);
    public bool HasSafe => SafeItems.Any(i => i.IsVisible);
    public bool HasCareful => CarefulItems.Any(i => i.IsVisible);
    public bool HasItems => SafeItems.Count + CarefulItems.Count > 0;
    public bool ShowNoMatches => HasItems && !HasSafe && !HasCareful;

    private string _search = "";
    public ICommand ClearSearchCommand { get; }
    public string SearchText
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value ?? "")) return;
            Raise(nameof(HasSearch));
            ApplySearch();
            RaiseCounts();
        }
    }
    public bool HasSearch => _search.Length > 0;
    private void ApplySearch()
    {
        foreach (var i in AllItems) i.IsVisible = AppSearch.Matches(_search, i.Name, i.Description, i.PackageName);
    }
    /// <summary>Scanned and nothing from the list is on this PC.</summary>
    public bool ShowEmpty => _scanned && !IsBusy && !HasItems;
    public int SelectedCount => AllItems.Count(i => i.Selected && !i.IsRemoved);
    public string CountText => L.Format("BlCount", SafeItems.Count + CarefulItems.Count, SelectedCount);
    public string RemoveButtonText => SelectedCount > 0 ? L.Format("BlRemoveN", SelectedCount) : L["BlRemove"];

    /// <summary>Also remove the copy Windows keeps for new user accounts (so it does not come back for them).</summary>
    public bool AlsoNewUsers { get => _alsoNewUsers; set => Set(ref _alsoNewUsers, value); }

    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RaiseBusy(); } }
    public bool IsRemoving { get => _isRemoving; private set { if (Set(ref _isRemoving, value)) RaiseBusy(); } }
    public bool IsBusy => _isScanning || _isRemoving;
    public bool IsIdle => !IsBusy;
    private void RaiseBusy()
    {
        Raise(nameof(IsBusy)); Raise(nameof(IsIdle)); Raise(nameof(ShowEmpty)); Raise(nameof(ShowProgress)); Raise(nameof(ProgressText));
        CommandManager.InvalidateRequerySuggested();
    }

    public int Done { get => _done; private set { if (Set(ref _done, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); } } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); Raise(nameof(ShowProgress)); } } }
    public double Percent => _total == 0 ? 0 : _done * 100.0 / _total;
    public bool ShowProgress => IsRemoving || _total > 0;
    public string ProgressText => _total == 0 ? ""
        : L.Format(IsRemoving && _currentName.Length > 0 ? "BlProgressNow" : "BlProgress", Done, Total, _currentName);

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

    public ICommand RefreshCommand { get; }
    public ICommand SelectSafeCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand CancelCommand { get; }

    public async Task EnsureScannedAsync()
    {
        if (!_scanned && !IsBusy) await ScanAsync();
    }

    public async Task ScanAsync()
    {
        if (IsBusy) return;
        IsScanning = true;
        SetMessage(null);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var items = await _remover.ScanAsync(cts.Token);
            foreach (var i in AllItems) i.PropertyChanged -= OnRowChanged;
            SafeItems.Clear(); CarefulItems.Clear();
            foreach (var it in items)
            {
                var row = new BloatRowViewModel(it, OpenStore);
                row.PropertyChanged += OnRowChanged;
                (row.IsSafe ? SafeItems : CarefulItems).Add(row);
            }
            _scanned = true;
            ApplySearch();
            Done = 0; Total = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("BlScanFailed", m), true);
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
        if (e.PropertyName is nameof(BloatRowViewModel.Selected) or nameof(BloatRowViewModel.Status)) RaiseCounts();
    }

    private void RaiseCounts()
    {
        foreach (var n in new[] { nameof(HasSafe), nameof(HasCareful), nameof(HasItems), nameof(ShowEmpty), nameof(SelectedCount), nameof(ShowNoMatches),
                     nameof(CountText), nameof(RemoveButtonText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task RemoveSelectedAsync()
    {
        if (IsBusy || !IsElevated) return;
        var rows = AllItems.Where(i => i.Selected && !i.IsRemoved).ToList();
        if (rows.Count == 0) return;
        var names = string.Join(", ", rows.Take(6).Select(r => r.Name)) + (rows.Count > 6 ? ", …" : "");
        if (_dialogs != null && !_dialogs.Confirm(L.Format("BlConfirm", rows.Count, names))) return;
        if (_beforeRemove != null && !await _beforeRemove()) { SetMessage(() => L["RpLogAborted"], true); return; }

        foreach (var i in AllItems) if (i.Status != BloatStatus.Removed) i.Status = BloatStatus.None;
        foreach (var r in rows) r.Status = BloatStatus.Pending;
        int ok = 0, fail = 0, cancelled = 0;
        bool alsoNew = AlsoNewUsers;

        ClearLog();
        SetMessage(null);
        Done = 0; Total = rows.Count; _currentName = "";
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsRemoving = true;
        try
        {
            foreach (var r in rows)
            {
                if (cts.IsCancellationRequested) { r.Status = BloatStatus.Cancelled; cancelled++; Done++; continue; }
                r.Status = BloatStatus.Running;
                _currentName = r.Name;
                Raise(nameof(ProgressText));
                AppendLog("▸ " + r.Name + " (" + r.PackageName + ")");
                bool removed;
                try { removed = await _remover.RemoveAsync(r.Item, alsoNew, l => _post(() => AppendLog(l)), cts.Token); }
                catch (OperationCanceledException) { r.Status = BloatStatus.Cancelled; cancelled++; Done++; continue; }
                catch (Exception ex) { var m = ex.Message; _post(() => AppendLog("error: " + m)); removed = false; }
                r.Status = removed ? BloatStatus.Removed : BloatStatus.Failed;
                if (removed) { ok++; r.Selected = false; } else fail++;
                Done++;
            }
        }
        finally
        {
            _cts = null;
            _currentName = "";
            IsRemoving = false;
            RaiseCounts();
        }
        SetMessage(() => L.Format(cancelled > 0 ? "BlCancelled" : "BlDone", ok, fail, cancelled), fail > 0);
    }

    /// <summary>Store search for the app's English name (the search works in every Store language).</summary>
    public static string StoreSearchUrl(string englishName) => "ms-windows-store://search/?query=" + Uri.EscapeDataString(englishName);

    private void OpenStore(BloatRowViewModel row)
    {
        try { _openUrl(StoreSearchUrl(EnglishName(row))); }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("AppsLinkFailed", m), true);
        }
    }

    private static string EnglishName(BloatRowViewModel row)
    {
        var rm = new System.Resources.ResourceManager("NextWin.Resources.Features", typeof(Loc).Assembly);
        return rm.GetString("Bl_" + row.Item.Spec.Id, System.Globalization.CultureInfo.GetCultureInfo("en")) ?? row.PackageName;
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        _log.Add(line.TrimEnd());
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
