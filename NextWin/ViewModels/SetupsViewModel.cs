using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum SetupFilter { All, Found, Missing }

/// <summary>An app installed by hand and the installer found (or picked) for it.</summary>
public sealed class SetupRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private SetupFile? _file;
    private bool _selected, _isVisible = true;

    internal SetupRowViewModel(AppEntry app, SetupFile? file, Action<SetupRowViewModel> pick)
    {
        App = app;
        _file = file;
        _selected = file != null;
        PickCommand = new RelayCommand(_ => pick(this));
        ClearCommand = new RelayCommand(_ => File = null, _ => _file != null);
    }

    public AppEntry App { get; }
    public string Name => App.Name;
    public string Publisher => App.Publisher ?? "";
    public ICommand PickCommand { get; }
    public ICommand ClearCommand { get; }

    public SetupFile? File
    {
        get => _file;
        internal set
        {
            if (!Set(ref _file, value)) return;
            Selected = value != null;
            foreach (var n in new[] { nameof(HasFile), nameof(IsMissing), nameof(FileName), nameof(Detail), nameof(PickText) }) Raise(n);
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasFile => _file != null;
    public bool IsMissing => _file == null;
    public string FileName => _file?.FileName ?? L["SuNotFound"];
    public string Detail => _file == null ? "" : string.Join("  ·  ", new[]
    {
        _file.Version, SizeText(_file.Length), L["SuOrigin_" + _file.Origin], Path.GetDirectoryName(_file.Path)
    }.Where(s => !string.IsNullOrEmpty(s)));
    public string PickText => L[_file == null ? "SuPick" : "SuChange"];

    public bool Selected
    {
        get => _selected;
        set { var v = value && _file != null; if (!Set(ref _selected, v) && v != value) Raise(); }
    }
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }

    internal static string SizeText(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    internal void RaiseTexts() { Raise(nameof(FileName)); Raise(nameof(Detail)); Raise(nameof(PickText)); }
}

/// <summary>A folder the user added to the setup search.</summary>
public sealed class SetupFolderViewModel
{
    internal SetupFolderViewModel(string path, Action<SetupFolderViewModel> remove)
    {
        Path = path;
        RemoveCommand = new RelayCommand(_ => remove(this));
    }
    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path;
    public ICommand RemoveCommand { get; }
}

/// <summary>
/// My apps › Setup files: for every app installed by hand, finds its installer (Downloads, Package Cache, registered
/// install sources and the user's own folders, which are remembered), lets the user pick or change one by hand, then
/// copies the ticked installers into one dated folder (optionally a zip) with a manifest and the app list, so a fresh
/// Windows can install them without downloading again.
/// </summary>
public sealed class SetupsViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 300;

    private readonly Func<Task<IReadOnlyList<AppEntry>>> _manualApps;
    private readonly SetupFinder _finder;
    private readonly Func<IReadOnlyList<SetupRoot>> _defaultRoots;
    private readonly Action<IReadOnlyList<string>> _saveFolders;
    private readonly IUiDialogs _dialogs;
    private readonly Func<string, string?> _pickFile;
    private readonly Func<string?> _appListJson;
    private readonly Func<string> _documentsDir;
    private readonly Action<Action> _post;
    private readonly List<string> _log = new();

    private bool _scanned, _isScanning, _isCollecting, _zip;
    private string _target, _search = "";
    private SetupFilter _filter = SetupFilter.All;
    private int _done, _total;
    private string _currentName = "";
    private Func<string>? _message;
    private bool _messageIsError;
    private CancellationTokenSource? _cts;

    /// <param name="manualApps">The apps installed by hand (scans the PC first if needed).</param>
    /// <param name="defaultRoots">Downloads, Package Cache and registered install sources.</param>
    /// <param name="savedFolders">The user's own search folders remembered from last time.</param>
    /// <param name="pickFile">Shows a file picker for one installer; null = cancelled.</param>
    /// <param name="appListJson">The app list to store next to the installers (null = none).</param>
    public SetupsViewModel(Func<Task<IReadOnlyList<AppEntry>>> manualApps, SetupFinder finder, Func<IReadOnlyList<SetupRoot>> defaultRoots,
        IEnumerable<string> savedFolders, Action<IReadOnlyList<string>> saveFolders, IUiDialogs dialogs, Func<string, string?> pickFile,
        Func<string?> appListJson, Func<string> documentsDir, Action<Action>? post = null, Func<DateTime>? now = null)
    {
        _manualApps = manualApps; _finder = finder; _defaultRoots = defaultRoots; _saveFolders = saveFolders;
        _dialogs = dialogs; _pickFile = pickFile; _appListJson = appListJson; _documentsDir = documentsDir;
        _post = post ?? (a => a());
        _target = Path.Combine(documentsDir(), SetupCollector.FolderName(now?.Invoke() ?? DateTime.Now));
        foreach (var f in savedFolders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
            Folders.Add(new SetupFolderViewModel(f, RemoveFolder));

        RefreshCommand = new RelayCommand(async _ => await ScanAsync(), _ => !IsBusy);
        AddFolderCommand = new RelayCommand(async _ => await AddFolderAsync(), _ => !IsBusy);
        SelectAllCommand = new RelayCommand(_ => { foreach (var r in Items.Where(r => r.IsVisible)) r.Selected = true; }, _ => !IsBusy);
        SelectNoneCommand = new RelayCommand(_ => { foreach (var r in Items.Where(r => r.IsVisible)) r.Selected = false; }, _ => !IsBusy);
        ChooseTargetCommand = new RelayCommand(_ => ChooseTarget(), _ => !IsBusy);
        CollectCommand = new RelayCommand(async _ => await CollectAsync(), _ => !IsBusy && HasWork);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");

        L.CultureChanged += () =>
        {
            foreach (var r in Items) r.RaiseTexts();
            RaiseCounts(); Raise(nameof(ProgressText)); Raise(nameof(Message)); Raise(nameof(IncludeWingetText));
        };
    }

    public ObservableCollection<SetupRowViewModel> Items { get; } = new();
    public ObservableCollection<SetupFolderViewModel> Folders { get; } = new();
    public bool HasFolders => Folders.Count > 0;

    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RaiseBusy(); } }
    public bool IsCollecting { get => _isCollecting; private set { if (Set(ref _isCollecting, value)) RaiseBusy(); } }
    public bool IsBusy => _isScanning || _isCollecting;
    public bool IsIdle => !IsBusy;
    private void RaiseBusy()
    {
        Raise(nameof(IsBusy)); Raise(nameof(IsIdle)); Raise(nameof(ShowEmpty)); Raise(nameof(ShowProgress)); Raise(nameof(ProgressText));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- list, search, filter ----
    public bool HasItems => Items.Count > 0;
    public bool ShowEmpty => _scanned && !IsBusy && Items.Count == 0;
    public bool ShowNoMatches => Items.Count > 0 && !Items.Any(i => i.IsVisible);
    public int FoundCount => Items.Count(i => i.HasFile);
    public int SelectedCount => Items.Count(i => i.Selected);
    public long SelectedBytes => Items.Where(i => i.Selected && i.File != null).Sum(i => i.File!.Length);
    public string CountText => L.Format("SuCount", SelectedCount, SetupRowViewModel.SizeText(SelectedBytes));

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(HasSearch)); ApplyFilter(); } }
    }
    public bool HasSearch => _search.Length > 0;
    public ICommand ClearSearchCommand { get; }

    public SetupFilter Filter { get => _filter; set { if (Set(ref _filter, value)) ApplyFilter(); } }
    public bool FilterAll { get => _filter == SetupFilter.All; set { if (value) Filter = SetupFilter.All; else Raise(); } }
    public bool FilterFound { get => _filter == SetupFilter.Found; set => Filter = value ? SetupFilter.Found : SetupFilter.All; }
    public bool FilterMissing { get => _filter == SetupFilter.Missing; set => Filter = value ? SetupFilter.Missing : SetupFilter.All; }
    private int Matching(Func<SetupRowViewModel, bool> f) => Items.Count(i => f(i) && AppSearch.Matches(_search, i.Name, i.Publisher, i.File?.FileName));
    public string ChipAllText => L.Format("AppsChipAll", Matching(_ => true));
    public string ChipFoundText => L.Format("SuChipFound", Matching(i => i.HasFile));
    public string ChipMissingText => L.Format("SuChipMissing", Matching(i => !i.HasFile));

    private void ApplyFilter()
    {
        foreach (var r in Items)
            r.IsVisible = AppSearch.Matches(_search, r.Name, r.Publisher, r.File?.FileName) &&
                          (_filter == SetupFilter.All || (_filter == SetupFilter.Found) == r.HasFile);
        RaiseCounts();
    }

    private void RaiseCounts()
    {
        foreach (var n in new[] { nameof(HasItems), nameof(ShowEmpty), nameof(ShowNoMatches), nameof(FoundCount), nameof(SelectedCount),
                     nameof(SelectedBytes), nameof(CountText), nameof(FilterAll), nameof(FilterFound), nameof(FilterMissing),
                     nameof(ChipAllText), nameof(ChipFoundText), nameof(ChipMissingText), nameof(HasFolders) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- target ----
    public string TargetFolder { get => _target; set => Set(ref _target, value ?? ""); }
    public bool Zip { get => _zip; set => Set(ref _zip, value); }

    // ---- extras: winget installers, profile ----
    private bool _includeWinget, _includeProfile;
    private IReadOnlyList<AppEntry> _wingetApps = Array.Empty<AppEntry>();
    /// <summary>The ticked winget apps of the app list (null = option hidden).</summary>
    public Func<Task<IReadOnlyList<AppEntry>>>? WingetApps { get; set; }
    /// <summary>Runs "winget download".</summary>
    public IProcessRunner? Runner { get; set; }
    public Func<bool> WingetAvailable { get; set; } = () => true;
    /// <summary>The profile file (apps + applied settings); null = option hidden.</summary>
    public Func<string?>? ProfileJson { get; set; }
    public bool CanIncludeWinget => WingetApps != null && Runner != null;
    public bool CanIncludeProfile => ProfileJson != null;
    public bool IncludeWinget
    {
        get => _includeWinget;
        set { if (Set(ref _includeWinget, value)) { if (value) _ = LoadWingetAppsAsync(); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool IncludeProfile { get => _includeProfile; set { if (Set(ref _includeProfile, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string IncludeWingetText => L.Format("SuIncludeWinget", _wingetApps.Count);

    private async Task LoadWingetAppsAsync()
    {
        if (WingetApps == null) return;
        try { _wingetApps = await WingetApps(); } catch { _wingetApps = Array.Empty<AppEntry>(); }
        Raise(nameof(IncludeWingetText));
        CommandManager.InvalidateRequerySuggested();
    }
    private bool HasWork => SelectedCount > 0 || (_includeWinget && _wingetApps.Count > 0) || _includeProfile;

    public int Done { get => _done; private set { if (Set(ref _done, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); } } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); Raise(nameof(ShowProgress)); } } }
    public double Percent => _total == 0 ? 0 : _done * 100.0 / _total;
    public bool ShowProgress => IsCollecting || _total > 0;
    public string ProgressText => !IsBusy ? "" : IsScanning ? L["SuScanning"]
        : L.Format(_currentName.Length > 0 ? "SuCopyingNow" : "SuCopying", Done, Total, _currentName);

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

    public ICommand RefreshCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand ChooseTargetCommand { get; }
    public ICommand CollectCommand { get; }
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
            var apps = await _manualApps();
            var roots = _defaultRoots().Concat(Folders.Select(f => new SetupRoot(f.Path, SetupOrigin.UserFolder))).ToList();
            var picked = Items.Where(i => i.File?.Origin == SetupOrigin.Picked).ToDictionary(i => i.App.Name, i => i.File!, StringComparer.OrdinalIgnoreCase);
            var found = await Task.Run(() =>
            {
                var files = _finder.Collect(roots, cts.Token);
                return apps.Select(a => (App: a, File: picked.GetValueOrDefault(a.Name) ?? SetupFinder.Best(a, files))).ToList();
            }, cts.Token);
            foreach (var r in Items) r.PropertyChanged -= OnRowChanged;
            Items.Clear();
            foreach (var (app, file) in found.OrderBy(x => x.File == null).ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var row = new SetupRowViewModel(app, file, Pick);
                row.PropertyChanged += OnRowChanged;
                Items.Add(row);
            }
            _scanned = true;
            Done = 0; Total = 0;
            await LoadWingetAppsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("SuScanFailed", m), true);
        }
        finally
        {
            _cts = null;
            IsScanning = false;
            ApplyFilter();
        }
    }

    private void OnRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SetupRowViewModel.Selected) or nameof(SetupRowViewModel.File)) RaiseCounts();
    }

    private void Pick(SetupRowViewModel row)
    {
        var start = row.File != null ? Path.GetDirectoryName(row.File.Path) ?? _documentsDir()
            : Folders.FirstOrDefault()?.Path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var path = _pickFile(start);
        if (string.IsNullOrEmpty(path) || !SetupFinder.IsSetupFile(path)) return;
        try
        {
            var fi = new FileInfo(path);
            row.File = _finder.Describe(path, fi.Length, fi.LastWriteTimeUtc);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("SuScanFailed", m), true);
        }
    }

    private async Task AddFolderAsync()
    {
        var picked = _dialogs.PickFolder(Folders.LastOrDefault()?.Path ?? _documentsDir());
        if (string.IsNullOrWhiteSpace(picked) || Folders.Any(f => f.Path.Equals(picked, StringComparison.OrdinalIgnoreCase))) return;
        Folders.Add(new SetupFolderViewModel(picked, RemoveFolder));
        _saveFolders(Folders.Select(f => f.Path).ToList());
        Raise(nameof(HasFolders));
        await ScanAsync();
    }

    private void RemoveFolder(SetupFolderViewModel f)
    {
        if (IsBusy || !Folders.Remove(f)) return;
        _saveFolders(Folders.Select(x => x.Path).ToList());
        Raise(nameof(HasFolders));
        _ = ScanAsync();
    }

    private void ChooseTarget()
    {
        var start = Path.GetDirectoryName(TargetFolder) is { Length: > 0 } p && Directory.Exists(p) ? p : _documentsDir();
        var picked = _dialogs.PickFolder(start);
        if (picked == null) return;
        // A parent folder gets the dated subfolder, so the installers never mix with other files.
        TargetFolder = Path.Combine(picked, Path.GetFileName(TargetFolder.TrimEnd('\\')));
    }

    public async Task CollectAsync()
    {
        if (IsBusy) return;
        var picks = Items.Where(i => i.Selected && i.File != null).Select(i => new SetupPick(i.App, i.File!.Path, i.File.Length)).ToList();
        if (_includeWinget) await LoadWingetAppsAsync();
        var winget = _includeWinget && WingetAvailable() ? _wingetApps : Array.Empty<AppEntry>();
        if (picks.Count == 0 && winget.Count == 0 && !_includeProfile) return;
        var folder = TargetFolder.Trim();
        if (NextWin.Core.Drivers.DriverBackup.Check(folder) != NextWin.Core.Drivers.FolderProblem.None) { SetMessage(() => L["DrBadFolder"], true); return; }
        if (picks.Any(p => p.SourcePath.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
        { SetMessage(() => L["SuTargetInside"], true); return; }

        ClearLog();
        SetMessage(null);
        Done = 0; Total = picks.Count; _currentName = "";
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsCollecting = true;
        try
        {
            var r = await SetupCollector.CollectAsync(picks, folder, Zip, _appListJson(),
                (d, t, name) => _post(() => { _currentName = name; Total = t; Done = d; Raise(nameof(ProgressText)); }),
                l => _post(() => AppendLog(l)), cts.Token,
                new CollectExtras(winget, Runner, _includeProfile ? ProfileJson?.Invoke() : null));
            SetMessage(() => L.Format(r.Zipped ? "SuDoneZip" : "SuDone", r.Copied, SetupRowViewModel.SizeText(r.Bytes), r.Output), r.Failed > 0);
        }
        catch (OperationCanceledException) { SetMessage(() => L["SuCancelled"], true); }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("SuFailed", m), true);
        }
        finally
        {
            _cts = null;
            _currentName = "";
            IsCollecting = false;
        }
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
