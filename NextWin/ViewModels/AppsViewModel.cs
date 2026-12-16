using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Core.Profile;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>File pickers and "open this link" behind an interface so the page logic runs in tests without windows.</summary>
public interface IAppsDialogs
{
    /// <summary>Returns the chosen file to save to, or null when the user cancelled.</summary>
    string? PickSavePath(string suggestedName, string initialDir);
    /// <summary>Returns the chosen file to open, or null when the user cancelled.</summary>
    string? PickOpenPath(string initialDir);
    void OpenUrl(string url);
    /// <summary>Asks for a collected setups folder's manifest or zip; null when cancelled.</summary>
    string? PickSetupLibrary(string initialDir) => null;
}

public enum AppsMode { Setups, Restore, Bloat, Backup, Phone }

/// <summary>One app row on the "My apps" page (either list).</summary>
public sealed class AppRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private RestoreStatus _status = RestoreStatus.Skipped;

    internal AppRowViewModel(AppEntry entry, Action<AppEntry> openLink, Action<AppRowViewModel>? runSetup = null)
    {
        Entry = entry;
        OpenLinkCommand = new RelayCommand(_ => openLink(Entry));
        RunSetupCommand = new RelayCommand(_ => runSetup?.Invoke(this), _ => _setup != null);
    }

    private SetupManifestItem? _setup;
    /// <summary>The installer saved for this app in the opened setups folder / zip (restore list only).</summary>
    public SetupManifestItem? Setup
    {
        get => _setup;
        internal set { if (Set(ref _setup, value)) { Raise(nameof(HasSetup)); Raise(nameof(SetupText)); } }
    }
    public bool HasSetup => _setup != null;
    public string SetupText => _setup?.File ?? "";
    public ICommand RunSetupCommand { get; }

    public AppEntry Entry { get; }
    public string Name => Entry.Name;
    public string Publisher => Entry.Publisher ?? "";
    public string Version => Entry.Version ?? "";
    public bool OneClick => Entry.OneClick;
    public bool HasVendorLink => ManualInstall.HasVendorLink(Entry);
    public string LinkButtonText => L[HasVendorLink ? "AppsOpenDownload" : "AppsSearchWeb"];
    public ICommand OpenLinkCommand { get; }

    public string KindText => L[Entry.OneClick ? (Entry.Source == AppSource.Store ? "AppsKindStore" : "AppsKindWinget") : "AppsKindManual"];

    public bool Selected
    {
        get => Entry.Selected;
        set { if (Entry.Selected == value) return; Entry.Selected = value; Raise(); }
    }

    private bool _isVisible = true;
    /// <summary>False while the search hides this row.</summary>
    public bool IsVisible { get => _isVisible; internal set => Set(ref _isVisible, value); }

    /// <summary>Install progress; <see cref="RestoreStatus.Skipped"/> means "not part of a run yet".</summary>
    public RestoreStatus Status
    {
        get => _status;
        internal set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(HasStatus)); } }
    }
    public bool HasStatus => _status != RestoreStatus.Skipped;
    public string StatusText => _status == RestoreStatus.Skipped ? "" : L["AppsSt_" + _status];

    internal void RaiseTexts() { Raise(nameof(KindText)); Raise(nameof(StatusText)); Raise(nameof(LinkButtonText)); }
}

/// <summary>
/// "My apps" page: the setup package tab (see <see cref="SetupsViewModel"/>), Restore (open a list or profile, install the
/// winget apps one by one with progress / cancel, run saved installers, offer download links for the rest) and Unneeded
/// apps. Nothing runs without a click.
/// </summary>
public sealed class AppsViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 300;

    private readonly Func<CancellationToken, Task<ScanResult>> _scan;
    private readonly IProcessRunner _runner;
    private readonly IAppsDialogs _dialogs;
    private readonly Func<bool> _wingetAvailable;
    private readonly Func<string> _documentsDir;
    private readonly Action<Action> _post;
    private readonly Func<string?> _windowsInfo;
    private readonly List<string> _log = new();

    private AppsMode _mode;
    private bool _scanned, _isScanning, _isInstalling;
    private CancellationTokenSource? _cts;
    private Func<string>? _restoreMsg;
    private bool _restoreErr;
    private int _done, _total;
    private string _currentName = "";
    private string? _loadedFile;

    /// <param name="post">Runs an action on the UI thread (output lines arrive on other threads). Tests pass a direct call.</param>
    public AppsViewModel(Func<CancellationToken, Task<ScanResult>> scan, IProcessRunner runner, IAppsDialogs dialogs,
        Func<bool> wingetAvailable, Func<string> documentsDir, Action<Action>? post = null, Func<string?>? windowsInfo = null)
    {
        _scan = scan; _runner = runner; _dialogs = dialogs;
        _wingetAvailable = wingetAvailable; _documentsDir = documentsDir;
        _post = post ?? (a => a());
        _windowsInfo = windowsInfo ?? (() => null);

        ShowRestoreCommand = new RelayCommand(_ => Mode = AppsMode.Restore);
        LoadCommand = new RelayCommand(_ => Load(), _ => !IsBusy);
        RestoreSelectAllCommand = new RelayCommand(_ => { SetAll(VisibleOneClickRows, true); foreach (var t in TweakItems) t.Selected = true; }, _ => !IsInstalling);
        RestoreSelectNoneCommand = new RelayCommand(_ => { SetAll(VisibleOneClickRows, false); foreach (var t in TweakItems) t.Selected = false; }, _ => !IsInstalling);
        InstallCommand = new RelayCommand(async _ => await InstallAsync(), _ => !IsBusy && (SelectedInstallCount > 0 || SelectedTweakCount > 0));
        CancelCommand = new RelayCommand(_ => Cancel(), _ => IsInstalling);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");
        PickLibraryCommand = new RelayCommand(_ =>
        {
            var start = _loadedFile != null ? Path.GetDirectoryName(_loadedFile) ?? _documentsDir() : _documentsDir();
            if (_dialogs.PickSetupLibrary(start) is { Length: > 0 } p) OpenLibrary(p);
        }, _ => !IsInstalling);

        RestoreGroups = new() { new(AppSource.Winget), new(AppSource.Store), new(AppSource.Manual, manualRows: true) };

        L.CultureChanged += () =>
        {
            foreach (var g in RestoreGroups) g.RaiseTexts();
            foreach (var r in OneClickItems.Concat(ManualItems)) r.RaiseTexts();
            foreach (var t in TweakItems) t.RaiseTexts();
            Raise(string.Empty);
        };
    }

    // ---- state ----
    public AppsMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            Raise(nameof(ShowRestore)); Raise(nameof(ShowBloat)); Raise(nameof(ShowSetups)); Raise(nameof(ShowBackup)); Raise(nameof(ShowPhone));
            RaiseFilter();
            if (value == AppsMode.Bloat && Bloat != null) _ = Bloat.EnsureScannedAsync();
            if (value == AppsMode.Backup && Backup != null) _ = Backup.EnsureStartedAsync();
            if (value == AppsMode.Setups && Setups != null) _ = Setups.EnsureScannedAsync();
        }
    }
    // Five pills, one mode: switching one on selects it, switching the active one off returns to the setup package.
    public bool ShowRestore { get => _mode == AppsMode.Restore; set => Toggle(AppsMode.Restore, value); }
    public bool ShowBloat { get => _mode == AppsMode.Bloat; set => Toggle(AppsMode.Bloat, value); }
    public bool ShowBackup { get => _mode == AppsMode.Backup; set => Toggle(AppsMode.Backup, value); }
    public bool ShowPhone { get => _mode == AppsMode.Phone; set => Toggle(AppsMode.Phone, value); }
    public bool ShowSetups { get => _mode == AppsMode.Setups; set { if (value) Mode = AppsMode.Setups; else Raise(); } }

    private SetupsViewModel? _setups;
    /// <summary>The setup package tab (the first tab).</summary>
    public SetupsViewModel? Setups { get => _setups; set { if (Set(ref _setups, value)) Raise(nameof(HasSetups)); } }
    public bool HasSetups => _setups != null;

    /// <summary>The apps winget cannot install (scans first if the PC was never scanned). For the setup package tab.</summary>
    public async Task<IReadOnlyList<AppEntry>> ManualAppsAsync()
    {
        await EnsureScannedAsync();
        return InstalledApps.Where(a => !a.OneClick).ToList();
    }

    /// <summary>The winget and Store apps on this PC (installed with one click on the new PC).</summary>
    public async Task<IReadOnlyList<AppEntry>> WingetAppsAsync()
    {
        await EnsureScannedAsync();
        return InstalledApps.Where(a => a.OneClick).ToList();
    }

    /// <summary>A profile file: the given apps + the settings that are on now.</summary>
    public string? ProfileJson(IReadOnlyList<AppEntry> apps)
    {
        var ids = ProfileTweaks?.AppliedIds() ?? Array.Empty<string>();
        return ProfileFile.ToJson(ProfileFile.Create(Ticked(apps), ids, _windowsInfo()));
    }

    /// <summary>The given apps as an app list file (stored next to collected installers).</summary>
    public string AppListJson(IReadOnlyList<AppEntry> apps) => SnapshotBuilder.Create(Ticked(apps), _windowsInfo()).ToJson();

    private static IEnumerable<AppEntry> Ticked(IEnumerable<AppEntry> apps) => apps.Select(a => { a.Selected = true; return a; });

    // ---- installers saved with the list (restore) ----
    private SetupLibrary? _library;
    /// <summary>Starts an installer (shell execute). Tests record the path instead.</summary>
    public Action<string>? SetupLauncher { get; set; }
    /// <summary>Where installers from a zip are extracted before they run.</summary>
    public string SetupTempDir { get; set; } = Path.Combine(Path.GetTempPath(), "nextwin-setups");
    public ICommand PickLibraryCommand { get; private set; } = null!;
    public bool HasLibrary => _library != null;
    public string LibraryText => _library == null ? "" : L.Format("SuLibrary", _library.Manifest.Items.Count, _library.DisplayName);

    public void OpenLibrary(string path)
    {
        var lib = SetupLibrary.TryOpen(path);
        if (lib == null) { SetRestoreMessage(() => L["SuLibraryInvalid"], true); return; }
        AttachLibrary(lib);
        SetRestoreMessage(null);
    }

    private void AttachLibrary(SetupLibrary? lib)
    {
        _library = lib;
        foreach (var r in ManualItems.Concat(OneClickItems)) r.Setup = lib?.Find(r.Entry);
        Raise(nameof(HasLibrary)); Raise(nameof(LibraryText));
    }

    private void RunSetup(AppRowViewModel row)
    {
        if (_library == null || row.Setup == null) return;
        try
        {
            var path = _library.Prepare(row.Setup, SetupTempDir);
            (SetupLauncher ?? (p => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true })))(path);
            row.Status = RestoreStatus.Running;
            var name = row.Name;
            SetRestoreMessage(() => L.Format("SuStarted", name));
        }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetRestoreMessage(() => L.Format("SuRunFailed", m), true);
        }
    }

    private BloatViewModel? _bloat;
    /// <summary>Unneeded Store apps tab; null hides its pill.</summary>
    public BloatViewModel? Bloat { get => _bloat; set { if (Set(ref _bloat, value)) Raise(nameof(HasBloat)); } }
    public bool HasBloat => _bloat != null;

    private BackupViewModel? _backup;
    /// <summary>Folder backup to a USB / external disk tab; null hides its pill.</summary>
    public BackupViewModel? Backup { get => _backup; set { if (Set(ref _backup, value)) Raise(nameof(HasBackup)); } }
    public bool HasBackup => _backup != null;

    private PhoneViewModel? _phone;
    /// <summary>The phone gallery tab.</summary>
    public PhoneViewModel? Phone { get => _phone; set { if (Set(ref _phone, value)) Raise(nameof(HasPhone)); } }
    public bool HasPhone => _phone != null;

    private void Toggle(AppsMode mode, bool on)
    {
        if (on) Mode = mode;
        else if (_mode == mode) Mode = AppsMode.Setups;
    }

    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RaiseBusy(); } }
    public bool IsInstalling { get => _isInstalling; private set { if (Set(ref _isInstalling, value)) RaiseBusy(); } }
    public bool IsBusy => _isScanning || _isInstalling;
    public bool IsIdle => !IsBusy;
    private void RaiseBusy() { Raise(nameof(IsBusy)); Raise(nameof(IsIdle)); Raise(nameof(ProgressText)); CommandManager.InvalidateRequerySuggested(); }

    // ---- search + source pills (Restore list) ----
    private string _search = "";
    private AppSourceFilter _filter = AppSourceFilter.All;

    public ObservableCollection<AppGroupViewModel> RestoreGroups { get; }
    public ICommand ClearSearchCommand { get; }

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(HasSearch)); ApplyFilter(); } }
    }
    public bool HasSearch => _search.Length > 0;

    public AppSourceFilter SourceFilter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) ApplyFilter(); }
    }
    public bool FilterAll { get => _filter == AppSourceFilter.All; set { if (value) SourceFilter = AppSourceFilter.All; else Raise(); } }
    public bool FilterWinget { get => _filter == AppSourceFilter.Winget; set => PickFilter(AppSourceFilter.Winget, value); }
    public bool FilterStore { get => _filter == AppSourceFilter.Store; set => PickFilter(AppSourceFilter.Store, value); }
    public bool FilterManual { get => _filter == AppSourceFilter.Manual; set => PickFilter(AppSourceFilter.Manual, value); }
    private void PickFilter(AppSourceFilter f, bool on) => SourceFilter = on ? f : AppSourceFilter.All;

    private IReadOnlyList<AppGroupViewModel> CurrentGroups => RestoreGroups;
    private int SearchCount(AppSource? source) => CurrentGroups.Where(g => source == null || g.Source == source)
        .Sum(g => g.Items.Count(r => AppSearch.Matches(_search, r.Name, r.Publisher, r.Entry.PackageId)));
    public string ChipAllText => L.Format("AppsChipAll", SearchCount(null));
    public string ChipWingetText => L.Format("AppsChipWinget", SearchCount(AppSource.Winget));
    public string ChipStoreText => L.Format("AppsChipStore", SearchCount(AppSource.Store));
    public string ChipManualText => L.Format("AppsChipManual", SearchCount(AppSource.Manual));
    /// <summary>There are apps, but the search / pill hides all of them.</summary>
    public bool ShowNoMatches => CurrentGroups.Any(g => g.Items.Count > 0) && !CurrentGroups.Any(g => g.IsVisible);
    public bool HasListItems => CurrentGroups.Any(g => g.Items.Count > 0);

    private IEnumerable<AppRowViewModel> VisibleOneClickRows => RestoreGroups.Where(g => !g.UsesManualRows).SelectMany(g => g.VisibleItems);

    private void ApplyFilter()
    {
        foreach (var g in RestoreGroups) g.Apply(_search, _filter);
        RaiseFilter();
    }

    private void RaiseFilter()
    {
        foreach (var n in new[] { nameof(FilterAll), nameof(FilterWinget), nameof(FilterStore), nameof(FilterManual), nameof(ChipAllText),
                     nameof(ChipWingetText), nameof(ChipStoreText), nameof(ChipManualText), nameof(ShowNoMatches), nameof(HasListItems) })
            Raise(n);
    }

    private static void Fill(IList<AppGroupViewModel> groups, IEnumerable<AppRowViewModel> rows)
    {
        foreach (var g in groups) g.Items.Clear();
        foreach (var r in rows)
        {
            var source = r.OneClick ? r.Entry.Source : AppSource.Manual;
            groups.First(x => x.Source == source).Items.Add(r);
        }
    }

    // ---- the apps on this PC (feed the setup package tab) ----
    public List<AppEntry> InstalledApps { get; } = new();
    /// <summary>Why the last scan found less than it could ("winget-missing" / other warning), or null.</summary>
    public string? ScanWarning { get; private set; }

    // ---- restore side ----
    public ObservableCollection<AppRowViewModel> OneClickItems { get; } = new();
    public ObservableCollection<AppRowViewModel> ManualItems { get; } = new();
    public bool HasLoaded => _loadedFile != null;
    public bool HasOneClick => OneClickItems.Count > 0;
    public bool HasManual => ManualItems.Count > 0;
    public int SelectedInstallCount => OneClickItems.Count(i => i.Selected);
    public string RestoreCountText => L.Format("AppsRestoreCount", OneClickItems.Count, ManualItems.Count);
    public string RestoreMessage => _restoreMsg?.Invoke() ?? "";
    public bool HasRestoreMessage => _restoreMsg != null;
    public bool RestoreMessageIsError => _restoreErr;
    public int Done { get => _done; private set { if (Set(ref _done, value)) Raise(nameof(ProgressText)); } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) Raise(nameof(ProgressText)); } }
    public string ProgressText => Total == 0 ? ""
        : L.Format(IsInstalling && _currentName.Length > 0 ? "AppsProgressNow" : "AppsProgress", Done, Total, _currentName);
    public bool ShowProgress => Total > 0;
    public bool WingetMissing => HasLoaded && HasOneClick && !_wingetAvailable();
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

    public ICommand ShowRestoreCommand { get; }
    public ICommand LoadCommand { get; }
    public ICommand RestoreSelectAllCommand { get; }
    public ICommand RestoreSelectNoneCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand CancelCommand { get; }

    // ---- profile (apps + tweak ids in one file) ----
    private IProfileTweaks? _profileTweaks;
    private bool _isProfile;
    private DateTime? _profileCreatedUtc;

    /// <summary>Source of the tweak ids for "Save profile" and target for applying a loaded profile; null = apps only.</summary>
    public IProfileTweaks? ProfileTweaks { get => _profileTweaks; set { if (Set(ref _profileTweaks, value)) CommandManager.InvalidateRequerySuggested(); } }
    /// <summary>Asks before a profile changes settings; null = no question (tests).</summary>
    public IUiDialogs? Confirmations { get; set; }

    public ObservableCollection<ProfileTweakRowViewModel> TweakItems { get; } = new();
    public bool HasTweakItems => TweakItems.Count > 0;
    public bool IsProfileLoaded => _isProfile;
    public int SelectedTweakCount => TweakItems.Count(t => t.Selected && t.CanApply);
    public string TweakCountText => L.Format("PrTweakCount", SelectedTweakCount, TweakItems.Count);
    public string ProfileSummary => !_isProfile ? "" : L.Format("PrSummary",
        (_profileCreatedUtc ?? DateTime.UtcNow).ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentUICulture),
        OneClickItems.Count + ManualItems.Count, TweakItems.Count);
    public string InstallButtonText => L[SelectedTweakCount > 0 ? "PrApplyButton" : "AppsInstall"];

    private void OnTweakRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProfileTweakRowViewModel.Selected)) RaiseRestore();
    }

    // ---- scan ----
    /// <summary>Scans once; later calls keep the result (the setup package tab has its own refresh).</summary>
    public async Task EnsureScannedAsync()
    {
        if (_scanned) return;
        if (_scanTask != null) { await _scanTask; return; } // a scan is running: wait for its result
        if (!IsBusy) await ScanAsync();
    }

    private Task? _scanTask;
    public Task ScanAsync()
    {
        if (IsBusy) return _scanTask ?? Task.CompletedTask;
        return _scanTask = RunScanAsync();
    }

    private async Task RunScanAsync()
    {
        IsScanning = true;
        try
        {
            using var cts = new CancellationTokenSource();
            _cts = cts;
            var result = await _scan(cts.Token);
            InstalledApps.Clear();
            foreach (var a in result.Apps) { a.Selected = true; InstalledApps.Add(a); }
            ScanWarning = result.Warning;
            _scanned = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ScanWarning = ex.Message; }
        finally { _cts = null; IsScanning = false; _scanTask = null; }
    }

    private static void SetAll(IEnumerable<AppRowViewModel> rows, bool value)
    {
        foreach (var r in rows.ToList()) r.Selected = value;
    }

    // ---- restore ----
    public void Load()
    {
        var path = _dialogs.PickOpenPath(_documentsDir());
        if (!string.IsNullOrWhiteSpace(path)) LoadFrom(path);
    }

    public void LoadFrom(string path)
    {
        LoadedProfile snap;
        try { snap = ProfileFile.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetRestoreMessage(() => L["AppsLoadInvalid"], true);
            return;
        }

        foreach (var r in OneClickItems) r.PropertyChanged -= OnRestoreRowChanged;
        OneClickItems.Clear(); ManualItems.Clear();
        foreach (var a in snap.Apps)
        {
            a.Selected = true;
            var row = new AppRowViewModel(a, OpenLink, RunSetup);
            if (a.OneClick) { row.PropertyChanged += OnRestoreRowChanged; OneClickItems.Add(row); }
            else ManualItems.Add(row);
        }
        Fill(RestoreGroups, OneClickItems.Concat(ManualItems));
        AttachLibrary(SetupLibrary.FindNear(path));
        ApplyFilter();
        foreach (var t in TweakItems) t.PropertyChanged -= OnTweakRowChanged;
        TweakItems.Clear();
        _isProfile = !snap.IsAppListOnly;
        _profileCreatedUtc = snap.CreatedUtc;
        if (ProfileTweaks is { } pt)
        {
            foreach (var id in snap.TweakIds)
            {
                var row = new ProfileTweakRowViewModel(id, () => pt.TitleOf(id), pt.StateOf(id));
                row.PropertyChanged += OnTweakRowChanged;
                TweakItems.Add(row);
            }
        }
        _loadedFile = path;
        Done = 0; Total = 0; _currentName = "";
        ClearLog();
        bool empty = snap.Apps.Count == 0 && TweakItems.Count == 0;
        SetRestoreMessage(empty ? () => L["AppsLoadEmpty"] : null, empty);
        RaiseRestore();
    }

    private void OnRestoreRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppRowViewModel.Selected)) RaiseRestore();
    }

    private void RaiseRestore()
    {
        foreach (var n in new[] { nameof(HasLoaded), nameof(HasOneClick), nameof(HasManual), nameof(SelectedInstallCount),
                     nameof(RestoreCountText), nameof(WingetMissing), nameof(ProgressText), nameof(ShowProgress),
                     nameof(HasTweakItems), nameof(SelectedTweakCount), nameof(TweakCountText), nameof(IsProfileLoaded),
                     nameof(ProfileSummary), nameof(InstallButtonText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Installs the ticked apps; for a profile also applies the ticked tweaks first (after a confirmation and the restore
    /// point), through the Settings page's own apply path.
    /// </summary>
    public async Task InstallAsync()
    {
        if (IsBusy) return;
        var rows = OneClickItems.Where(i => i.Selected).ToList();
        var tweakRows = ProfileTweaks == null ? new List<ProfileTweakRowViewModel>()
            : TweakItems.Where(t => t.Selected && t.CanApply).ToList();
        if (rows.Count == 0 && tweakRows.Count == 0) return;
        bool skipAppsNoWinget = false;
        if (rows.Count > 0 && !_wingetAvailable())
        {
            Raise(nameof(WingetMissing));
            if (tweakRows.Count == 0)
            {
                SetRestoreMessage(() => L["AppsNoWingetInstall"], true);
                return;
            }
            rows.Clear(); // the settings can still be applied
            skipAppsNoWinget = true;
        }
        if (tweakRows.Count > 0 && Confirmations != null &&
            !Confirmations.Confirm(L.Format("PrConfirm", rows.Count, tweakRows.Count), warning: false))
            return;

        var steps = RestorePlanner.Plan(rows.Select(r => r.Entry));
        if (steps.Count == 0 && tweakRows.Count == 0) return;
        var byApp = rows.ToDictionary(r => r.Entry);
        foreach (var r in OneClickItems) r.Status = RestoreStatus.Skipped;
        foreach (var t in TweakItems) t.Status = RestoreStatus.Skipped;
        var counts = new Dictionary<RestoreStatus, int>();
        int tweaksOk = 0, tweaksFailed = 0;
        bool aborted = false;

        ClearLog();
        SetRestoreMessage(null);
        Done = 0; Total = steps.Count + tweakRows.Count; _currentName = "";
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsInstalling = true;
        Raise(nameof(ShowProgress));
        try
        {
            if (tweakRows.Count > 0)
            {
                foreach (var t in tweakRows) t.Status = RestoreStatus.Pending;
                _currentName = L["PrRestorePointNow"];
                Raise(nameof(ProgressText));
                bool go;
                try { go = await ProfileTweaks!.BeforeApplyAsync(); }
                catch { go = false; }
                if (!go)
                {
                    aborted = true;
                    foreach (var t in tweakRows) t.Status = RestoreStatus.Cancelled;
                }
                else
                {
                    foreach (var t in tweakRows)
                    {
                        if (cts.IsCancellationRequested) { t.Status = RestoreStatus.Cancelled; Done++; continue; }
                        t.Status = RestoreStatus.Running;
                        _currentName = t.Title;
                        Raise(nameof(ProgressText));
                        bool applied;
                        try { applied = ProfileTweaks!.Apply(t.Id); }
                        catch { applied = false; }
                        t.Status = applied ? RestoreStatus.Installed : RestoreStatus.Failed;
                        if (applied) tweaksOk++; else tweaksFailed++;
                        AppendLog((applied ? "✓ " : "✗ ") + t.Title);
                        Done++;
                    }
                }
            }

            if (!aborted && steps.Count > 0)
            {
                await new AppRestorer(_runner).RunAsync(steps, (step, status, _) =>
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
                }, line => _post(() => AppendLog(line)), cts.Token);
            }
        }
        finally
        {
            _cts = null;
            _currentName = "";
            IsInstalling = false;
        }

        if (aborted)
        {
            SetRestoreMessage(() => L["RpAbortedTweak"], true);
            return;
        }
        int ok = counts.GetValueOrDefault(RestoreStatus.Installed), had = counts.GetValueOrDefault(RestoreStatus.AlreadyInstalled),
            fail = counts.GetValueOrDefault(RestoreStatus.Failed), cancelled = counts.GetValueOrDefault(RestoreStatus.Cancelled);
        int tOk = tweaksOk, tFail = tweaksFailed;
        bool anyApps = steps.Count > 0, anyTweaks = tweakRows.Count > 0;
        SetRestoreMessage(() =>
        {
            var parts = new List<string>();
            if (anyTweaks) parts.Add(L.Format("PrTweaksDone", tOk, tFail));
            if (anyApps) parts.Add(L.Format(cancelled > 0 ? "AppsRestoreCancelled" : "AppsRestoreDone", ok, had, fail, cancelled));
            if (skipAppsNoWinget) parts.Add(L["AppsNoWingetInstall"]);
            return string.Join("  ", parts);
        }, fail > 0 || tFail > 0 || skipAppsNoWinget);
    }

    public void Cancel() => _cts?.Cancel();

    private void OpenLink(AppEntry app)
    {
        try { _dialogs.OpenUrl(ManualInstall.LinkFor(app)); }
        catch (Exception ex)
        {
            var m = ex.Message;
            var msg = () => L.Format("AppsLinkFailed", m);
            SetRestoreMessage(msg, true);
        }
    }

    // ---- helpers ----
    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        _log.Add(line.TrimEnd());
        if (_log.Count > MaxLogLines) _log.RemoveRange(0, _log.Count - MaxLogLines);
        Raise(nameof(LogText)); Raise(nameof(HasLog));
    }

    private void ClearLog() { _log.Clear(); Raise(nameof(LogText)); Raise(nameof(HasLog)); }

    private void SetRestoreMessage(Func<string>? m, bool error = false)
    {
        _restoreMsg = m; _restoreErr = error;
        Raise(nameof(RestoreMessage)); Raise(nameof(HasRestoreMessage)); Raise(nameof(RestoreMessageIsError));
    }
}
