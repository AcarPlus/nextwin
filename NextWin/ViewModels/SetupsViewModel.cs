using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Core.IO;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum SetupFilter { All, Winget, Found, Missing }

/// <summary>Which list file goes into the package: the app list, or the profile (apps + the settings that are on).</summary>
public enum SetupListKind { AppList, Profile }

/// <summary>An app installed by hand and the installer found (or picked) for it. Ticked = goes into the package.</summary>
public sealed class SetupRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private SetupFile? _file;
    private bool _selected = true, _isVisible = true;

    internal SetupRowViewModel(AppEntry app, SetupFile? file, Action<SetupRowViewModel> pick)
    {
        App = app;
        _file = file;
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
            if (value != null) Selected = true;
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

    /// <summary>Ticked: the app goes into the list (and its installer, when there is one, into the folder).</summary>
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }

    internal static string SizeText(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    internal void RaiseTexts() { Raise(nameof(FileName)); Raise(nameof(Detail)); Raise(nameof(PickText)); }
}

/// <summary>An app winget (or the Microsoft Store) installs with one click. Ticked = goes into the package.</summary>
public sealed class WingetSetupRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private bool _selected = true, _isVisible = true;
    internal WingetSetupRowViewModel(AppEntry app) { App = app; }
    public AppEntry App { get; }
    public string Name => App.Name;
    public string Publisher => App.Publisher ?? "";
    public string PackageId => App.PackageId ?? "";
    public bool IsStore => App.Source == AppSource.Store;
    public string Detail => string.Join("  ·  ", new[] { IsStore ? L["AppsKindStore"] : App.PackageId, App.Version }
        .Where(s => !string.IsNullOrEmpty(s)));
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }
    internal void RaiseTexts() => Raise(nameof(Detail));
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
/// My apps › Create setup package: lists every app in three groups (winget / Store apps first, then apps installed by hand
/// whose installer was found, then the ones without one). The ticked apps go into one dated folder or zip (on the Desktop
/// by default) with their installers, the app list or the profile, optionally the winget installers and nextwin itself,
/// so a fresh Windows only has to start NextWin.exe from it.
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
    private readonly Func<IReadOnlyList<AppEntry>, string?> _appListJson;
    private readonly Func<string> _baseDir;
    private readonly Action<Action> _post;
    private readonly List<string> _log = new();

    private bool _scanned, _isScanning, _isCollecting, _zip = true;
    private string _target, _search = "";
    private SetupFilter _filter = SetupFilter.All;
    private int _done, _total;
    private string _currentName = "";
    private Func<string>? _message;
    private bool _messageIsError;
    private CancellationTokenSource? _cts;
    private CollectStatus? _status;
    private long _keptBytes;

    /// <param name="manualApps">The apps installed by hand (scans the PC first if needed).</param>
    /// <param name="defaultRoots">Downloads, Package Cache and registered install sources.</param>
    /// <param name="savedFolders">The user's own search folders remembered from last time.</param>
    /// <param name="pickFile">Shows a file picker for one installer; null = cancelled.</param>
    /// <param name="appListJson">The app list file for the given apps.</param>
    /// <param name="baseDir">Where the dated package folder goes by default (the Desktop in the app).</param>
    public SetupsViewModel(Func<Task<IReadOnlyList<AppEntry>>> manualApps, SetupFinder finder, Func<IReadOnlyList<SetupRoot>> defaultRoots,
        IEnumerable<string> savedFolders, Action<IReadOnlyList<string>> saveFolders, IUiDialogs dialogs, Func<string, string?> pickFile,
        Func<IReadOnlyList<AppEntry>, string?> appListJson, Func<string> baseDir, Action<Action>? post = null, Func<DateTime>? now = null)
    {
        _manualApps = manualApps; _finder = finder; _defaultRoots = defaultRoots; _saveFolders = saveFolders;
        _dialogs = dialogs; _pickFile = pickFile; _appListJson = appListJson; _baseDir = baseDir;
        _post = post ?? (a => a());
        _target = Path.Combine(baseDir(), SetupCollector.FolderName(now?.Invoke() ?? DateTime.Now));
        foreach (var f in savedFolders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
            Folders.Add(new SetupFolderViewModel(f, RemoveFolder));

        RefreshCommand = new RelayCommand(async _ => await ScanAsync(), _ => !IsBusy);
        AddFolderCommand = new RelayCommand(async _ => await AddFolderAsync(), _ => !IsBusy);
        SelectAllCommand = new RelayCommand(_ => SetVisible(true), _ => !IsBusy);
        SelectNoneCommand = new RelayCommand(_ => SetVisible(false), _ => !IsBusy);
        ChooseTargetCommand = new RelayCommand(_ => ChooseTarget(), _ => !IsBusy);
        CollectCommand = new RelayCommand(async _ => await CollectAsync(), _ => !IsBusy && HasWork);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy);
        ClearKeptCommand = new RelayCommand(async _ => await ClearKeptAsync(), _ => !IsBusy);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");

        L.CultureChanged += () =>
        {
            foreach (var r in Items) r.RaiseTexts();
            foreach (var w in WingetItems) w.RaiseTexts();
            RaiseCounts(); Raise(nameof(ProgressText)); Raise(nameof(Message)); Raise(nameof(KeptText));
        };
    }

    /// <summary>Every app installed by hand (found and missing); <see cref="FoundItems"/> / <see cref="MissingItems"/> show them split.</summary>
    public ObservableCollection<SetupRowViewModel> Items { get; } = new();
    public ObservableCollection<SetupRowViewModel> FoundItems { get; } = new();
    public ObservableCollection<SetupRowViewModel> MissingItems { get; } = new();
    /// <summary>The winget and Store apps (shown first).</summary>
    public ObservableCollection<WingetSetupRowViewModel> WingetItems { get; } = new();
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

    // ---- list, groups, search, filter ----
    public bool HasItems => Items.Count > 0 || WingetItems.Count > 0;
    public bool ShowEmpty => _scanned && !IsBusy && !HasItems;
    public bool ShowNoMatches => HasItems && !ShowWingetGroup && !ShowFoundGroup && !ShowMissingGroup;
    public bool ShowWingetGroup => WingetItems.Any(i => i.IsVisible);
    public bool ShowFoundGroup => FoundItems.Any(i => i.IsVisible);
    public bool ShowMissingGroup => MissingItems.Any(i => i.IsVisible);
    public int FoundCount => Items.Count(i => i.HasFile);
    public int SelectedCount => Items.Count(i => i.Selected) + WingetItems.Count(i => i.Selected);
    public long SelectedBytes => Items.Where(i => i.Selected && i.File != null).Sum(i => i.File!.Length);
    public string CountText => L.Format("SuCount", SelectedCount, SetupRowViewModel.SizeText(SelectedBytes));
    public int WingetSelectedCount => WingetItems.Count(i => i.Selected);
    public string WingetHeaderText => L.Format("SuGroupWinget", WingetSelectedCount, WingetItems.Count);
    public string FoundHeaderText => L.Format("SuGroupFound", FoundItems.Count(i => i.Selected), FoundItems.Count);
    public string MissingHeaderText => L.Format("SuGroupMissing", MissingItems.Count(i => i.Selected), MissingItems.Count);

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(HasSearch)); ApplyFilter(); } }
    }
    public bool HasSearch => _search.Length > 0;
    public ICommand ClearSearchCommand { get; }

    public SetupFilter Filter { get => _filter; set { if (Set(ref _filter, value)) ApplyFilter(); } }
    public bool FilterAll { get => _filter == SetupFilter.All; set { if (value) Filter = SetupFilter.All; else Raise(); } }
    public bool FilterWinget { get => _filter == SetupFilter.Winget; set => Filter = value ? SetupFilter.Winget : SetupFilter.All; }
    public bool FilterFound { get => _filter == SetupFilter.Found; set => Filter = value ? SetupFilter.Found : SetupFilter.All; }
    public bool FilterMissing { get => _filter == SetupFilter.Missing; set => Filter = value ? SetupFilter.Missing : SetupFilter.All; }
    private bool Hit(SetupRowViewModel i) => AppSearch.Matches(_search, i.Name, i.Publisher, i.File?.FileName);
    private bool Hit(WingetSetupRowViewModel w) => AppSearch.Matches(_search, w.Name, w.Publisher, w.PackageId);
    public string ChipAllText => L.Format("AppsChipAll", Items.Count(Hit) + WingetItems.Count(Hit));
    public string ChipWingetText => L.Format("AppsChipWinget", WingetItems.Count(Hit));
    public string ChipFoundText => L.Format("SuChipFound", Items.Count(i => i.HasFile && Hit(i)));
    public string ChipMissingText => L.Format("SuChipMissing", Items.Count(i => !i.HasFile && Hit(i)));

    private void ApplyFilter()
    {
        foreach (var r in Items)
            r.IsVisible = Hit(r) && (_filter == SetupFilter.All || (_filter == SetupFilter.Found && r.HasFile) || (_filter == SetupFilter.Missing && !r.HasFile));
        foreach (var w in WingetItems)
            w.IsVisible = Hit(w) && _filter is SetupFilter.All or SetupFilter.Winget;
        RaiseCounts();
    }

    /// <summary>Puts every manual row under its heading (found first, then missing), in name order.</summary>
    private void Regroup()
    {
        static void Fill(ObservableCollection<SetupRowViewModel> target, IEnumerable<SetupRowViewModel> rows)
        {
            var list = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (target.SequenceEqual(list)) return;
            target.Clear();
            foreach (var r in list) target.Add(r);
        }
        Fill(FoundItems, Items.Where(i => i.HasFile));
        Fill(MissingItems, Items.Where(i => !i.HasFile));
    }

    private void SetVisible(bool value)
    {
        foreach (var r in Items.Where(r => r.IsVisible)) r.Selected = value;
        foreach (var w in WingetItems.Where(w => w.IsVisible)) w.Selected = value;
    }

    private void RaiseCounts()
    {
        foreach (var n in new[] { nameof(HasItems), nameof(ShowEmpty), nameof(ShowNoMatches), nameof(FoundCount), nameof(SelectedCount),
                     nameof(SelectedBytes), nameof(CountText), nameof(FilterAll), nameof(FilterWinget), nameof(FilterFound), nameof(FilterMissing),
                     nameof(ChipAllText), nameof(ChipWingetText), nameof(ChipFoundText), nameof(ChipMissingText), nameof(HasFolders),
                     nameof(ShowWingetGroup), nameof(ShowFoundGroup), nameof(ShowMissingGroup), nameof(WingetSelectedCount),
                     nameof(WingetHeaderText), nameof(FoundHeaderText), nameof(MissingHeaderText), nameof(IncludeWingetText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- what goes into the package ----
    public string TargetFolder { get => _target; set => Set(ref _target, value ?? ""); }
    /// <summary>One zip instead of a folder (on by default: one file to carry).</summary>
    public bool Zip { get => _zip; set => Set(ref _zip, value); }

    private bool _includeWinget, _includeSelf = true;
    private SetupListKind _listKind = SetupListKind.AppList;
    private Func<IReadOnlyList<AppEntry>, string?>? _profileJson;
    private Func<string?>? _selfExe;

    /// <summary>The winget and Store apps on this PC (null = none shown).</summary>
    public Func<Task<IReadOnlyList<AppEntry>>>? WingetApps { get; set; }
    /// <summary>Runs "winget download".</summary>
    public IProcessRunner? Runner { get; set; }
    public Func<bool> WingetAvailable { get; set; } = () => true;
    /// <summary>Downloads the winget installers and keeps them for the next package; null = "winget download" does it every time.</summary>
    public SetupDownloader? Downloads { get; set; }
    public ICommand ClearKeptCommand { get; }
    public bool HasKept => _keptBytes > 0;
    public string KeptText => L.Format("SuKept", SetupRowViewModel.SizeText(_keptBytes));

    private async Task ReadKeptAsync()
    {
        if (Downloads is not { } d) return;
        _keptBytes = await Task.Run(d.Cache.Size);
        Raise(nameof(HasKept)); Raise(nameof(KeptText));
    }

    private async Task ClearKeptAsync()
    {
        if (Downloads is not { } d) return;
        await Task.Run(d.Cache.Clear);
        await ReadKeptAsync();
    }
    public bool CanIncludeWinget => WingetApps != null && Runner != null;
    /// <summary>Also let winget download the installers of the ticked winget apps (Store apps cannot be downloaded).</summary>
    public bool IncludeWinget { get => _includeWinget; set { if (Set(ref _includeWinget, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string IncludeWingetText => L.Format("SuIncludeWingetSel", WingetItems.Count(w => w.Selected && !w.IsStore));

    /// <summary>The profile file (apps + the settings that are on) for the given apps; null hides the choice.</summary>
    public Func<IReadOnlyList<AppEntry>, string?>? ProfileJson
    {
        get => _profileJson;
        set { _profileJson = value; if (value == null && _listKind == SetupListKind.Profile) ListKind = SetupListKind.AppList; Raise(nameof(CanIncludeProfile)); }
    }
    public bool CanIncludeProfile => _profileJson != null;
    /// <summary>The package holds one list: the app list, or the profile (which already lists the apps).</summary>
    public SetupListKind ListKind
    {
        get => _listKind;
        set { if (Set(ref _listKind, value)) { Raise(nameof(UseAppList)); Raise(nameof(UseProfile)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool UseAppList { get => _listKind == SetupListKind.AppList; set { if (value) ListKind = SetupListKind.AppList; else Raise(); } }
    public bool UseProfile { get => _listKind == SetupListKind.Profile; set { if (value && CanIncludeProfile) ListKind = SetupListKind.Profile; else Raise(); } }

    /// <summary>The running nextwin exe when it can be copied into the package; null hides the option.</summary>
    public Func<string?>? SelfExe { get => _selfExe; set { _selfExe = value; Raise(nameof(CanIncludeSelf)); } }
    public bool CanIncludeSelf => _selfExe?.Invoke() != null;
    public bool IncludeSelf { get => _includeSelf; set => Set(ref _includeSelf, value); }

    private async Task LoadWingetAppsAsync()
    {
        if (WingetApps == null) return;
        IReadOnlyList<AppEntry> apps;
        try { apps = await WingetApps(); } catch { apps = Array.Empty<AppEntry>(); }
        // Keep the user's ticks when the list is read again (a new app starts ticked).
        var ticks = WingetItems.GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Selected, StringComparer.OrdinalIgnoreCase);
        foreach (var w in WingetItems) w.PropertyChanged -= OnRowChanged;
        WingetItems.Clear();
        foreach (var a in apps.Where(a => a.OneClick).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new WingetSetupRowViewModel(a);
            row.Selected = ticks.GetValueOrDefault(Key(row), true);
            row.PropertyChanged += OnRowChanged;
            WingetItems.Add(row);
        }
    }
    private static string Key(WingetSetupRowViewModel w) => w.App.PackageId ?? w.App.Name;

    private bool HasWork => SelectedCount > 0 || UseProfile;

    public int Done { get => _done; private set { if (Set(ref _done, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); } } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); Raise(nameof(ShowProgress)); } } }
    public double Percent => _status is { TotalBytes: > 0 } s ? Math.Min(100, s.Bytes * 100.0 / s.TotalBytes) : _total == 0 ? 0 : _done * 100.0 / _total;
    public bool ShowProgress => IsCollecting || _total > 0;
    public string ProgressText => !IsBusy ? "" : IsScanning ? L["SuScanning"] : StatusText ?? L.Format(_currentName.Length > 0 ? "SuCopyingNow" : "SuCopying", Done, Total, _currentName);

    /// <summary>The steps that take a while say how far they are: sizes, speed, time left.</summary>
    private string? StatusText
    {
        get
        {
            if (_status is not { } s) return null;
            static string Size(long b) => SetupRowViewModel.SizeText(b);
            switch (s.Stage)
            {
                case CollectStage.Checking: return L.Format("SuChecking", s.Done, s.Total);
                case CollectStage.Zipping: return L.Format("SuZipping", Size(s.FileBytes), Size(s.FileSize));
                case CollectStage.Downloading:
                    var text = L.Format("SuDownloading", s.Done + 1, s.Total, s.Name);
                    if (s.FileSize > 0) text += "  ·  " + L.Format("SuOf", Size(s.FileBytes), Size(s.FileSize));
                    if (s.TotalBytes > 0) text += "  ·  " + L.Format("SuOfAll", Size(s.Bytes), Size(s.TotalBytes));
                    if (s.Speed > 1000) text += "  ·  " + L.Format("SuSpeed", Size((long)s.Speed));
                    return s.Left is { } left ? text + "  ·  " + BackupViewModel.LeftText(left) : text;
                default: return null;
            }
        }
    }

    private void SetStatus(CollectStatus? s)
    {
        _status = s;
        Raise(nameof(ProgressText)); Raise(nameof(Percent));
    }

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
            var ticks = Items.GroupBy(i => i.App.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Selected, StringComparer.OrdinalIgnoreCase);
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
                if (ticks.TryGetValue(app.Name, out var t)) row.Selected = t;
                row.PropertyChanged += OnRowChanged;
                Items.Add(row);
            }
            _scanned = true;
            Done = 0; Total = 0;
            await LoadWingetAppsAsync();
            await ReadKeptAsync();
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
            Regroup();
            ApplyFilter();
        }
    }

    private void OnRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupRowViewModel.File)) { Regroup(); ApplyFilter(); }
        else if (e.PropertyName == nameof(SetupRowViewModel.Selected)) RaiseCounts();
    }

    private void Pick(SetupRowViewModel row)
    {
        var start = row.File != null ? Path.GetDirectoryName(row.File.Path) ?? _baseDir()
            : Folders.FirstOrDefault()?.Path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var path = _pickFile(start);
        if (string.IsNullOrEmpty(path) || !SetupFinder.IsSetupFile(path)) return;
        try
        {
            var fi = new FileInfo(path);
            row.File = _finder.Describe(path, fi.Length, fi.LastWriteTimeUtc);
        }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("SuScanFailed", m), true);
        }
    }

    private async Task AddFolderAsync()
    {
        var picked = _dialogs.PickFolder(Folders.LastOrDefault()?.Path ?? _baseDir());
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
        var start = Path.GetDirectoryName(TargetFolder) is { Length: > 0 } p && Directory.Exists(p) ? p : _baseDir();
        var picked = _dialogs.PickFolder(start);
        if (picked == null) return;
        // A parent folder gets the dated subfolder, so the installers never mix with other files.
        TargetFolder = Path.Combine(picked, Path.GetFileName(TargetFolder.TrimEnd('\\')));
    }

    public async Task CollectAsync()
    {
        if (IsBusy || !HasWork) return;
        var picks = Items.Where(i => i.Selected && i.File != null).Select(i => new SetupPick(i.App, i.File!.Path, i.File.Length)).ToList();
        var listed = WingetItems.Where(w => w.Selected).Select(w => w.App).Concat(Items.Where(i => i.Selected).Select(i => i.App)).ToList();
        IReadOnlyList<AppEntry> winget = _includeWinget && Runner != null && WingetAvailable()
            ? WingetItems.Where(w => w.Selected && !w.IsStore).Select(w => w.App).ToList() : Array.Empty<AppEntry>();
        var folder = TargetFolder.Trim();
        if (FolderCheck.Check(folder) != FolderProblem.None) { SetMessage(() => L["SuBadFolder"], true); return; }
        if (picks.Any(p => p.SourcePath.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
        { SetMessage(() => L["SuTargetInside"], true); return; }

        ClearLog();
        SetMessage(null);
        Done = 0; Total = picks.Count; _currentName = "";
        SetStatus(null);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsCollecting = true;
        try
        {
            // One list only: the profile already holds the apps.
            var profile = UseProfile ? _profileJson?.Invoke(listed) : null;
            var list = profile == null ? _appListJson(listed) : null;
            var r = await SetupCollector.CollectAsync(picks, folder, Zip, list,
                (d, t, name) => _post(() => { _currentName = name; Total = t; Done = d; Raise(nameof(ProgressText)); }),
                l => _post(() => AppendLog(l)), cts.Token,
                new CollectExtras(winget, Runner, profile, _includeSelf ? _selfExe?.Invoke() : null,
                    Downloads, s => _post(() => { if (IsCollecting) SetStatus(s); }), L["SuArchive"]));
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
            SetStatus(null);
            await ReadKeptAsync();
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
