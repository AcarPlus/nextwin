using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Core.Backup;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum BackupView { Changes, Env, Excludes }

/// <summary>What the folder backup remembers between runs.</summary>
public sealed class BackupOptions
{
    /// <summary>The folders to back up, each with its name on the disk.</summary>
    public List<BackupFolder> Folders { get; set; } = new();
    /// <summary>The single folder of earlier versions; starts the list when that is empty.</summary>
    public string Source { get; set; } = "";
    public string? DiskId { get; set; }
    /// <summary>The backup folder the user chose: its drive and the folder on it; null = "ProjelerYedek" on any disk.</summary>
    public string? TargetRoot { get; set; }
    public string? TargetFolder { get; set; }
    /// <summary>The skip list text; null = the default list.</summary>
    public string? Excludes { get; set; }
    public int KeepDays { get; set; } = 30;
}

/// <summary>A disk in the disk picker.</summary>
public sealed class BackupDiskRow : ObservableObject
{
    private static Loc L => Loc.Instance;
    public BackupDiskRow(BackupDisk disk) => Disk = disk;
    internal void RaiseTexts() => Raise(nameof(Text));
    public BackupDisk Disk { get; }
    public string Text => L.Format("BkDiskItem", Disk.Label.Length > 0 ? Disk.Label : L[Disk.Removable ? "BkDiskUsb" : "BkDiskNoLabel"],
        Disk.Letter + ":", BackupViewModel.SizeText(Disk.Free)) + (Disk.HasBackup ? "  ·  " + L["BkDiskHasBackup"] : "");
    public override string ToString() => Text;
}

/// <summary>A folder in the list of folders to back up: path + remove.</summary>
public sealed class BackupFolderRow
{
    public BackupFolderRow(BackupFolder folder, ICommand remove) { Folder = folder; RemoveCommand = remove; }
    public BackupFolder Folder { get; }
    public string Path => Folder.Path;
    public ICommand RemoveCommand { get; }
}

/// <summary>One file the backup would write or move.</summary>
public sealed class BackupChangeRow
{
    private static Loc L => Loc.Instance;
    public BackupChangeRow(ChangeKind kind, string path, long size)
    {
        Kind = kind; Path = path; Size = size;
        var i = path.LastIndexOf('\\');
        Name = i < 0 ? path : path[(i + 1)..];
        Folder = i < 0 ? "" : path[..i];
    }
    public ChangeKind Kind { get; }
    public string Path { get; }
    public string Name { get; }
    public string Folder { get; }
    public long Size { get; }
    public string SizeText => Kind == ChangeKind.Deleted ? "" : BackupViewModel.SizeText(Size);
    public string KindText => L["BkKind_" + Kind];
    public bool IsNew => Kind == ChangeKind.New;
    public bool IsDeleted => Kind == ChangeKind.Deleted;
}

/// <summary>One thing of the environment record: tick (missing ones), name, detail, installed / status.</summary>
public sealed class EnvRowViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private bool _selected;
    private RestoreStatus _status = RestoreStatus.Skipped;

    public EnvRowViewModel(EnvItem item)
    {
        Item = item;
        _selected = !item.Installed && item.CanInstall;
    }

    public EnvItem Item { get; }
    public string Name => Item.Name;
    public string Detail => Item.Kind switch
    {
        EnvItemKind.GlobalPackages => Item.Missing > 0 ? L.Format("BkEnvPackagesMissing", Item.Count, Item.Missing) : L.Format("BkEnvPackages", Item.Count),
        EnvItemKind.Venv => L.Format("BkEnvVenvDetail", Item.Detail, Item.Count),
        _ => Item.Detail
    };
    public bool CanTick => !Item.Installed && Item.CanInstall;
    public bool Selected { get => _selected; set { if (CanTick || !value) Set(ref _selected, value); } }
    public string StateText => _status != RestoreStatus.Skipped ? L["AppsSt_" + _status]
        : !Item.CanInstall ? L["BkEnvManual"] : Item.Installed ? L["BkEnvInstalled"] : L["BkEnvMissing"];
    public bool IsOk => _status is RestoreStatus.Installed or RestoreStatus.AlreadyInstalled || (_status == RestoreStatus.Skipped && Item.Installed);
    public bool IsBad => _status == RestoreStatus.Failed;
    public RestoreStatus Status
    {
        get => _status;
        internal set { if (Set(ref _status, value)) { Raise(nameof(StateText)); Raise(nameof(IsOk)); Raise(nameof(IsBad)); } }
    }
    internal void RaiseTexts() { Raise(nameof(Detail)); Raise(nameof(StateText)); }
}

/// <summary>
/// My apps › Back up files: copies the listed folders (C:\Projects by default) to a USB / external disk by hand, writing only
/// new and changed files after showing them; skips what can be rebuilt (.venv, node_modules, build output) and keeps a
/// record of how to rebuild it, which the Environment view installs on a new PC. Nothing runs in the background.
/// </summary>
public sealed class BackupViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 400;

    private readonly Func<IReadOnlyList<BackupDisk>> _listDisks;
    private readonly IProcessRunner _runner;
    private readonly IUiDialogs? _dialogs;
    private readonly Action<Action> _post;
    private readonly BackupOptions _options;
    private readonly Action<BackupOptions> _save;
    private readonly Func<DateTime> _now;
    private readonly List<string> _log = new();

    private BackupView _view;
    private bool _started, _isScanning, _isCopying, _isEnvBusy, _envChecked, _isEnvChecking;
    private CancellationTokenSource? _cts;
    private SourceScan? _scan;
    private BackupDiff? _diff;
    /// <summary>The folders the current change list is about (missing ones were left out).</summary>
    private IReadOnlyList<BackupFolder> _scanFolders = Array.Empty<BackupFolder>();
    private DevEnvRecord? _pendingRecord;
    private DevEnvRecord? _envRecord;
    private Func<string>? _message;
    private bool _messageIsError;

    /// <param name="listDisks">The disks that can hold the backup (read-only probe).</param>
    /// <param name="post">Runs an action on the UI thread. Tests pass a direct call.</param>
    public BackupViewModel(Func<IReadOnlyList<BackupDisk>> listDisks, IProcessRunner runner, BackupOptions options,
        Action<BackupOptions>? save = null, IUiDialogs? dialogs = null, Action<Action>? post = null, Func<DateTime>? now = null)
    {
        _listDisks = listDisks;
        _runner = runner;
        _options = options;
        _save = save ?? (_ => { });
        _dialogs = dialogs;
        _post = post ?? (a => a());
        _now = now ?? (() => DateTime.Now);
        _excludesText = options.Excludes ?? BackupExcludes.DefaultText;
        if (_options.Folders.Count == 0 && _options.Source.Trim().Length > 0) BackupFolders.Add(_options.Folders, _options.Source, out _);
        RebuildFolders();

        RefreshDisksCommand = new RelayCommand(async _ =>
        {
            RefreshDisks();
            if (await FindMovedAsync() is { } found) SetMessage(() => L.Format("BkTargetFound", found));
        }, _ => !IsBusy);
        AddFolderCommand = new RelayCommand(_ =>
        {
            if (_dialogs?.PickFolders(_options.Folders.LastOrDefault()?.Path ?? "") is { Count: > 0 } picked) AddFolders(picked);
        }, _ => !IsBusy);
        ChangeTargetCommand = new RelayCommand(_ => ChangeTarget(), _ => !IsBusy && SelectedDisk != null);
        ScanCommand = new RelayCommand(async _ => await ScanAsync(), _ => !IsBusy && SelectedDisk != null && HasFolders);
        BackupCommand = new RelayCommand(async _ => await BackupAsync(), _ => !IsBusy && SelectedDisk != null && _diff is { IsEmpty: false });
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy);
        CheckEnvCommand = new RelayCommand(async _ => await CheckEnvAsync(), _ => !IsBusy);
        InstallEnvCommand = new RelayCommand(async _ => await InstallEnvAsync(), _ => !IsBusy && SelectedEnvCount > 0);
        SaveExcludesCommand = new RelayCommand(_ => SaveExcludes(), _ => !IsBusy && ExcludesDirty);
        ResetExcludesCommand = new RelayCommand(_ => ExcludesText = BackupExcludes.DefaultText, _ => !IsBusy);
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");

        L.CultureChanged += () =>
        {
            // Only raise texts here: the handler is a static event, so it must not change collections.
            foreach (var r in Disks) r.RaiseTexts();
            foreach (var r in EnvRows) r.RaiseTexts();
            Raise(string.Empty);
        };
    }

    // ---- disks ----
    private IReadOnlyList<BackupDisk> _disks = Array.Empty<BackupDisk>();
    public ObservableCollection<BackupDiskRow> Disks { get; } = new();
    public bool HasDisks => Disks.Count > 0;
    public bool NoDisks => Disks.Count == 0;

    private BackupDiskRow? _selected;
    public BackupDiskRow? SelectedDisk
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            ResetScan();
            _envRecord = null; _envChecked = false;
            EnvRows.Clear();
            RaiseEnv();
            Raise(nameof(LastBackupText)); Raise(nameof(TargetText)); Raise(nameof(HasTarget));
            if (_view == BackupView.Env && value != null) _ = CheckEnvAsync();
        }
    }

    public string LastBackupText
    {
        get
        {
            if (_selected == null) return L["BkNoDisk"];
            if (!_selected.Disk.HasBackup) return L["BkLastNone"];
            var t = BackupDisks.LastBackup(_selected.Disk.BackupRoot);
            return t == null ? L["BkLastUnknown"] : L.Format("BkLast", DateText(t.Value));
        }
    }

    public void RefreshDisks()
    {
        IReadOnlyList<BackupDisk> list;
        try { list = WithChosenFolder(_listDisks()); }
        catch (Exception) { list = Array.Empty<BackupDisk>(); }
        var keep = _selected?.Disk.Root;
        _disks = list;
        Disks.Clear();
        foreach (var d in list) Disks.Add(new BackupDiskRow(d));
        var pick = Disks.FirstOrDefault(r => r.Disk.Root == keep)
                   ?? Disks.FirstOrDefault(r => IsLastBackup(r.Disk))
                   ?? (_options.TargetFolder != null ? Disks.FirstOrDefault(r => SameRoot(r.Disk.Root, _options.TargetRoot)) : null)
                   ?? (BackupDisks.Preferred(list, null) is { } p ? Disks.First(r => r.Disk == p) : null)
                   ?? (Disks.Count == 1 ? Disks[0] : null);
        if (pick != _selected) SelectedDisk = pick;
        else { Raise(nameof(LastBackupText)); Raise(nameof(TargetText)); }
        Raise(nameof(HasDisks)); Raise(nameof(NoDisks));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- backup folder on the disk ----
    public ICommand ChangeTargetCommand { get; }
    public bool HasTarget => _selected != null;
    public string TargetText => _selected?.Disk.BackupRoot ?? "";

    /// <summary>One disk by its root (the folder picker also reaches drives the disk list leaves out).</summary>
    public Func<string, BackupDisk?> ProbeDisk { get; set; } = BackupDisks.Probe;

    private static bool SameRoot(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the chosen folder on its disk. The drive letter may have changed since: a disk that carries a backup in that
    /// folder counts too. A drive the list leaves out (the Windows disk) joins it when the folder was chosen there.
    /// </summary>
    private IReadOnlyList<BackupDisk> WithChosenFolder(IReadOnlyList<BackupDisk> disks)
    {
        if (_options.TargetFolder is not { Length: > 0 } folder) return disks;
        var list = disks.Select(d => SameRoot(d.Root, _options.TargetRoot) || d.In(folder).HasBackup ? d.In(folder) : d).ToList();
        if (_options.TargetRoot is { } root && !list.Any(d => SameRoot(d.Root, root)) && !list.Any(d => d.HasBackup && d.Folder == folder)
            && ProbeDisk(root) is { } extra) list.Add(extra.In(folder));
        return list;
    }

    /// <summary>The disk carries the backup that was last written (or chosen).</summary>
    private bool IsLastBackup(BackupDisk d) => _options.DiskId is { } id && d.HasBackup && BackupDisks.ReadId(d.BackupRoot) == id;

    /// <summary>
    /// The last backup is not where it was: it may have been moved in Explorer. Looks for it on the disks (read-only) and goes
    /// on with it there; otherwise everything would count as new. Returns where it was found.
    /// </summary>
    private async Task<string?> FindMovedAsync()
    {
        if (IsBusy || _options.DiskId is not { } id || Disks.Count == 0 || Disks.Any(r => IsLastBackup(r.Disk))) return null;
        var roots = Disks.Select(r => r.Disk.Root).ToList();
        string? found;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _cts = cts;
        IsScanning = true;
        try { found = await Task.Run(() => roots.Select(r => BackupDisks.Find(r, id, 5, ct: cts.Token)).FirstOrDefault(f => f != null)); }
        finally { _cts = null; IsScanning = false; }
        if (found == null) return null;
        var root = roots.First(r => BackupFolders.Contains(r, found));
        SaveTarget(root, BackupDisks.FolderFor(root, found));
        return found;
    }

    /// <summary>Asks for the backup folder. An existing backup on the same drive can move along (renamed, not copied).</summary>
    private bool ChangeTarget()
    {
        if (_selected == null || _dialogs == null) return false;
        var old = _selected.Disk;
        var start = Directory.Exists(old.BackupRoot) ? old.BackupRoot : old.Root;
        if (_dialogs.PickFolder(start) is not { Length: > 0 } picked) return false;
        // Not the drive's root but the disk's: test disks are plain folders.
        var root = BackupFolders.Contains(old.Root, picked) ? old.Root : Path.GetPathRoot(Path.GetFullPath(picked)) ?? "";
        if (root.Length < 3 || root.StartsWith(@"\\")) { SetMessage(() => L["BkTargetNoDrive"], true); return false; }
        if (_options.Folders.FirstOrDefault(f => BackupFolders.Contains(f.Path, picked)) is { } own)
        {
            SetMessage(() => L.Format("BkFolderOnDisk", own.Path), true);
            return false;
        }
        // A folder inside a backup means that backup; a folder around one probably does too (a new one would copy everything again).
        string? instead = null;
        if (!BackupDisks.HasMarker(picked))
        {
            if (BackupDisks.Around(picked) is { } around && BackupFolders.Contains(root, around)) picked = instead = around;
            else if (BackupDisks.Find(picked, null, 3, 1000) is { } inside && !SameRoot(inside, old.BackupRoot)
                     && _dialogs.Confirm(Lines("BkTargetInside", inside), false)) picked = inside;
        }
        var folder = BackupDisks.FolderFor(root, picked);
        // The folder holds something called like one of our folders and is not a backup: use a new folder in it unless told otherwise.
        if (BackupDisks.ForeignFolders(Path.Combine(root, folder), _options.Folders.Select(f => f.Target)) is { Count: > 0 } foreign
            && !_dialogs.Confirm(Lines("BkTargetForeign", Path.Combine(root, folder), string.Join(", ", foreign), BackupDisks.FolderName)))
            folder = Path.Combine(folder, BackupDisks.FolderName);
        var to = Path.Combine(root, folder);
        if (string.Equals(to, old.BackupRoot, StringComparison.OrdinalIgnoreCase)) { SaveTarget(root, folder); return true; }

        Func<string>? message = instead == null ? null : () => L.Format("BkTargetAround", instead);
        bool error = false;
        if (old.HasBackup && BackupDisks.CanMove(old.BackupRoot, to)
            && _dialogs.Confirm(Lines("BkTargetMove", old.BackupRoot, to), false))
        {
            try { BackupDisks.Move(old.BackupRoot, to); message = () => L.Format("BkTargetMoved", to); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                var m = e.Message;
                message = () => L.Format("BkTargetMoveFailed", m);
                error = true;
                to = old.BackupRoot; folder = old.Folder; root = old.Root;
            }
        }
        SaveTarget(root, folder);
        if (message != null) SetMessage(message, error); else SetMessage(null);
        return !error;
    }

    /// <summary>A text with \\n line breaks; the arguments go in afterwards (a path like C:\\new is not a line break).</summary>
    private static string Lines(string key, params object[] args) => string.Format(L.Culture, L[key].Replace("\\n", "\n"), args);

    private void SaveTarget(string root, string folder)
    {
        _options.TargetRoot = root;
        _options.TargetFolder = folder;
        _options.DiskId = BackupDisks.ReadId(Path.Combine(root, folder)); // a new folder has none until its first backup
        _save(_options);
        ResetScan();
        SelectedDisk = null;
        RefreshDisks();
        SelectedDisk = Disks.FirstOrDefault(r => SameRoot(r.Disk.Root, root));
    }

    /// <summary>The first backup to a disk asks where it goes; later ones know. False when the user cancelled.</summary>
    private bool EnsureTarget()
    {
        if (_selected == null || _dialogs == null || _selected.Disk.HasBackup) return true;
        if (_options.TargetFolder != null && SameRoot(_selected.Disk.Root, _options.TargetRoot)) return true;
        if (ChangeTarget()) return _selected != null;
        if (!MessageIsError) SetMessage(() => L["BkTargetNeeded"]);
        return false;
    }

    /// <summary>First visit: list the disks and, when the backup disk is plugged in, show what changed (read-only).</summary>
    public async Task EnsureStartedAsync()
    {
        if (_started || IsBusy) return;
        _started = true;
        RefreshDisks();
        var found = await FindMovedAsync();
        if (_selected?.Disk.HasBackup == true) await ScanAsync();
        if (found != null && !MessageIsError) SetMessage(() => L.Format("BkTargetFound", found));
    }

    // ---- folders ----
    public ObservableCollection<BackupFolderRow> Folders { get; } = new();
    public bool HasFolders => _options.Folders.Count > 0;
    public bool NoFolders => !HasFolders;
    /// <summary>The first folder: the environment record's relative paths belong to it.</summary>
    private string MainFolder => _options.Folders.FirstOrDefault()?.Path ?? "";

    /// <summary>Adds folders to the list; one that overlaps a listed folder is refused with a message.</summary>
    public void AddFolders(IEnumerable<string> paths)
    {
        if (IsBusy) return;
        bool added = false;
        (string Path, string Other)? nested = null;
        foreach (var p in paths)
        {
            var r = BackupFolders.Add(_options.Folders, p, out var other);
            added |= r == AddFolderResult.Added;
            if (r == AddFolderResult.Nested) nested ??= (p, other!.Path);
        }
        if (added) FoldersChanged();
        if (nested is { } n) SetMessage(() => L.Format("BkFolderNested", n.Path, n.Other), true);
        else if (added) SetMessage(null);
    }

    /// <summary>Takes a folder off the list. Its copy on the disk stays as it is.</summary>
    private void RemoveFolder(BackupFolder folder)
    {
        if (IsBusy || !_options.Folders.Remove(folder)) return;
        FoldersChanged();
        SetMessage(() => L.Format("BkFolderRemoved", folder.Path));
    }

    private void FoldersChanged()
    {
        _options.Source = MainFolder;
        _save(_options);
        RebuildFolders();
        ResetScan();
    }

    private void RebuildFolders()
    {
        Folders.Clear();
        foreach (var f in _options.Folders) Folders.Add(new BackupFolderRow(f, new RelayCommand(_ => RemoveFolder(f), _ => !IsBusy)));
        Raise(nameof(HasFolders)); Raise(nameof(NoFolders));
    }

    // ---- views ----
    public BackupView View
    {
        get => _view;
        set
        {
            if (!Set(ref _view, value)) return;
            Raise(nameof(ShowChanges)); Raise(nameof(ShowEnv)); Raise(nameof(ShowExcludes));
            if (value == BackupView.Env && !_envChecked && !IsBusy && _selected != null) _ = CheckEnvAsync();
        }
    }
    public bool ShowChanges { get => _view == BackupView.Changes; set { if (value) View = BackupView.Changes; else Raise(); } }
    public bool ShowEnv { get => _view == BackupView.Env; set => View = value ? BackupView.Env : BackupView.Changes; }
    public bool ShowExcludes { get => _view == BackupView.Excludes; set => View = value ? BackupView.Excludes : BackupView.Changes; }

    // ---- busy ----
    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) RaiseBusy(); } }
    public bool IsCopying { get => _isCopying; private set { if (Set(ref _isCopying, value)) RaiseBusy(); } }
    public bool IsEnvBusy { get => _isEnvBusy; private set { if (Set(ref _isEnvBusy, value)) RaiseBusy(); } }
    /// <summary>Comparing the record with this PC (not installing).</summary>
    public bool IsEnvChecking { get => _isEnvChecking; private set => Set(ref _isEnvChecking, value); }
    public bool IsBusy => _isScanning || _isCopying || _isEnvBusy;
    public bool IsIdle => !IsBusy;
    /// <summary>Stop shows while something long runs (copy or install).</summary>
    public bool CanStop => _isCopying || _isEnvBusy;
    private void RaiseBusy()
    {
        foreach (var n in new[] { nameof(IsBusy), nameof(IsIdle), nameof(CanStop), nameof(ShowIntro), nameof(ShowUpToDate), nameof(ShowProgress), nameof(ProgressText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- changes ----
    private List<BackupChangeRow> _rows = new();
    private IReadOnlyList<BackupChangeRow> _visible = Array.Empty<BackupChangeRow>();
    private ChangeKind? _filter;
    private string _search = "";

    public IReadOnlyList<BackupChangeRow> VisibleChanges => _visible;
    public bool HasChanges => _rows.Count > 0;
    public bool HasScanned => _diff != null;
    public bool ShowIntro => _diff == null && !IsScanning;
    public bool ShowUpToDate => _diff is { IsEmpty: true } && !IsBusy;
    public bool ShowNoMatches => _rows.Count > 0 && _visible.Count == 0;
    public int NewCount => _diff?.New.Count ?? 0;
    public int ChangedCount => _diff?.Changed.Count ?? 0;
    public int DeletedCount => _diff?.Deleted.Count ?? 0;
    public string ChipAllText => L.Format("AppsChipAll", _rows.Count);
    public string ChipNewText => L.Format("BkChipNew", NewCount);
    public string ChipChangedText => L.Format("BkChipChanged", ChangedCount);
    public string ChipDeletedText => L.Format("BkChipDeleted", DeletedCount);
    public bool FilterAll { get => _filter == null; set { if (value) SetFilter(null); else Raise(); } }
    public bool FilterNew { get => _filter == ChangeKind.New; set => SetFilter(value ? ChangeKind.New : null); }
    public bool FilterChanged { get => _filter == ChangeKind.Changed; set => SetFilter(value ? ChangeKind.Changed : null); }
    public bool FilterDeleted { get => _filter == ChangeKind.Deleted; set => SetFilter(value ? ChangeKind.Deleted : null); }

    public ICommand ClearSearchCommand { get; }
    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(HasSearch)); ApplyFilter(); } }
    }
    public bool HasSearch => _search.Length > 0;

    private void SetFilter(ChangeKind? f) { _filter = f; ApplyFilter(); }

    private void ApplyFilter()
    {
        var s = _search.Trim();
        _visible = _rows.Where(r => (_filter == null || r.Kind == _filter)
                                    && (s.Length == 0 || r.Path.Contains(s, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var n in new[] { nameof(VisibleChanges), nameof(FilterAll), nameof(FilterNew), nameof(FilterChanged), nameof(FilterDeleted), nameof(ShowNoMatches) })
            Raise(n);
    }

    public string SummaryText => _scan == null ? "" : L.Format("BkSummary", _scan.Files.Count.ToString("N0", L.Culture), SizeText(_scan.TotalBytes),
        _scan.SkippedDirs, _scan.Venvs.Count, _scan.NodeProjects.Count);
    public string UpToDateSub => _scan == null ? "" : L.Format("BkUpToDateSub", _scan.Files.Count.ToString("N0", L.Culture));
    public string BackupButtonText => _diff is { IsEmpty: false } d
        ? L.Format("BkBackupN", (d.New.Count + d.Changed.Count).ToString("N0", L.Culture), SizeText(d.CopyBytes)) : L["BkBackup"];

    private void ResetScan()
    {
        _scan = null; _diff = null; _pendingRecord = null; _scanFolders = Array.Empty<BackupFolder>();
        _rows = new(); _filter = null;
        ApplyFilter();
        RaiseScan();
    }

    private void RaiseScan()
    {
        foreach (var n in new[] { nameof(HasChanges), nameof(HasScanned), nameof(ShowIntro), nameof(ShowUpToDate), nameof(UpToDateSub),
                     nameof(SummaryText), nameof(BackupButtonText), nameof(ChipAllText), nameof(ChipNewText), nameof(ChipChangedText),
                     nameof(ChipDeletedText), nameof(NewCount), nameof(ChangedCount), nameof(DeletedCount) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    public ICommand RefreshDisksCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand BackupCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>Walks the folders and their backup on the disk and lists what a backup would write (nothing is written).</summary>
    public async Task ScanAsync()
    {
        if (IsBusy || _selected == null || !HasFolders || !EnsureTarget()) return;
        var disk = _selected.Disk;
        if (_options.Folders.FirstOrDefault(f => BackupFolders.Contains(f.Path, disk.BackupRoot) || BackupFolders.Contains(disk.BackupRoot, f.Path)) is { } own)
        {
            SetMessage(() => L.Format("BkFolderOnDisk", own.Path), true);
            return;
        }
        // A folder that is not there (unplugged drive, renamed) is left out: its backup must not look deleted.
        var folders = _options.Folders.Where(f => Directory.Exists(f.Path)).ToList();
        var missing = string.Join(", ", _options.Folders.Except(folders).Select(f => f.Path));
        if (folders.Count == 0) { SetMessage(() => L.Format("BkNoSource", missing), true); return; }
        var excludes = BackupExcludes.Parse(_options.Excludes ?? BackupExcludes.DefaultText);
        ResetScan();
        if (missing.Length > 0) SetMessage(() => L.Format("BkFolderMissing", missing), true);
        else SetMessage(null);
        View = View == BackupView.Excludes ? BackupView.Changes : View;
        IsScanning = true;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var (scan, diff) = await Task.Run(() =>
            {
                // Two different disks: read both at the same time.
                var target = Task.Run(() => BackupScanner.ScanTargets(disk.BackupRoot, folders, cts.Token), cts.Token);
                var s = BackupScanner.ScanFolders(folders, excludes, cts.Token);
                return (s, BackupScanner.Diff(s, target.GetAwaiter().GetResult()));
            }, cts.Token);
            _scan = scan; _diff = diff; _scanFolders = folders;
            _rows = diff.New.Select(r => new BackupChangeRow(ChangeKind.New, r, scan.Files[r].Size))
                .Concat(diff.Changed.Select(r => new BackupChangeRow(ChangeKind.Changed, r, scan.Files[r].Size)))
                .Concat(diff.Deleted.Select(r => new BackupChangeRow(ChangeKind.Deleted, r, 0)))
                .OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
            ApplyFilter();
            try { _pendingRecord = await new DevEnvCollector(_runner).CollectAsync(folders[0].Path, scan, cts.Token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { _pendingRecord = null; } // the backup still works without the record
        }
        catch (OperationCanceledException) { ResetScan(); }
        catch (Exception ex)
        {
            var m = ex.Message;
            ResetScan();
            SetMessage(() => L.Format("BkScanFailed", m), true);
        }
        finally
        {
            _cts = null;
            IsScanning = false;
            RaiseScan();
        }
    }

    // ---- copy ----
    private BackupProgress? _progress;
    public double Percent => _progress is { TotalBytes: > 0 } p ? p.Bytes * 100.0 / p.TotalBytes : 0;
    public bool ShowProgress => _isCopying;
    public string ProgressText
    {
        get
        {
            if (_isEnvBusy) return _envNow.Length > 0 ? L.Format("BkEnvNow", _envDone, _envTotal, _envNow) : "";
            if (!_isCopying || _progress is not { } p) return "";
            var speed = p.Elapsed.TotalSeconds > 0.5 ? p.Bytes / p.Elapsed.TotalSeconds : 0;
            var text = L.Format("BkProgress", p.FileIndex.ToString("N0", L.Culture), p.FileCount.ToString("N0", L.Culture),
                SizeText(p.Bytes), SizeText(p.TotalBytes), SizeText((long)speed));
            return p.Remaining is { } left ? text + "  ·  " + LeftText(left) : text;
        }
    }

    internal static string LeftText(TimeSpan left) => left.TotalSeconds < 60 ? L["BkLeftSoon"]
        : left.TotalMinutes < 60 ? L.Format("BkLeftMinutes", (int)Math.Ceiling(left.TotalMinutes))
        : L.Format("BkLeftHours", (int)left.TotalHours, left.Minutes);

    /// <summary>Copies the listed files to the disk (after the space check), then writes the environment record.</summary>
    public async Task BackupAsync()
    {
        if (IsBusy || _selected == null || _scan == null || _diff is not { IsEmpty: false } diff) return;
        var disk = _selected.Disk;
        var scan = _scan;
        long free;
        try { free = FreeSpace(disk.Root); }
        catch (Exception) { free = disk.Free; }
        if (diff.CopyBytes > free)
        {
            SetMessage(() => L.Format("BkNoSpace", SizeText(diff.CopyBytes), SizeText(free)), true);
            return;
        }

        var folders = _scanFolders;
        var keep = Math.Max(1, _options.KeepDays);
        var now = _now();
        ClearLog();
        SetMessage(null);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        _progress = new BackupProgress();
        IsCopying = true;
        BackupResult result;
        bool flushed = false;
        try
        {
            var id = BackupDisks.Mark(disk.BackupRoot, now);
            if (_options.DiskId != id) { _options.DiskId = id; _save(_options); }
            result = await Task.Run(() => BackupCopier.Run(folders, disk.BackupRoot, scan, diff, keep, now,
                p => _post(() => { KeepAwake.Touch(); _progress = p; Raise(nameof(Percent)); Raise(nameof(ProgressText)); }),
                line => _post(() => AppendLog(line)), cts.Token));
            if (!result.DiskGone)
            {
                if (!result.Stopped) WriteLastBackup(disk.BackupRoot, now, result);
                WriteRestoreNote(disk.BackupRoot, keep);
                _pendingRecord?.Save(Path.Combine(disk.BackupRoot, BackupDisks.EnvName));
                CopySelf(disk.BackupRoot);
                // "Done" must mean on the disk, not in Windows' write cache: people unplug right after it.
                flushed = await Task.Run(() => FlushDisk(disk.BackupRoot));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("BkFailed", m), true);
            return;
        }
        finally
        {
            _cts = null;
            IsCopying = false;
        }

        int copied = result.Copied, moved = result.Moved, failed = result.Failed;
        long bytes = result.Bytes;
        if (result.DiskGone) SetMessage(() => L["BkDiskGone"], true);
        else if (result.Stopped) SetMessage(() => L.Format("BkStopped", copied.ToString("N0", L.Culture), SizeText(bytes)), false);
        else SetMessage(() => L.Format("BkDone", copied.ToString("N0", L.Culture), SizeText(bytes), moved, failed)
            + (flushed ? " " + L["BkDoneFlushed"] : ""), failed > 0);

        // The list is what was there before the copy: start over (the next Scan shows what is left, if anything).
        RefreshDisks();
        ResetScan();
    }

    /// <summary>Free bytes on a disk right now (the list may be minutes old).</summary>
    public Func<string, long> FreeSpace { get; set; } = root => new DriveInfo(root).AvailableFreeSpace;

    /// <summary>Makes Windows write what it still holds in memory for the disk.</summary>
    public Func<string, bool> FlushDisk { get; set; } = BackupCopier.FlushDisk;

    /// <summary>Copies the running nextwin.exe next to the backup, so the new PC can start right from the disk.</summary>
    public Func<string?> SelfExe { get; set; } = () => null;

    private void CopySelf(string backupRoot)
    {
        try
        {
            if (SelfExe() is not { } exe) return;
            var to = Path.Combine(backupRoot, "NextWin.exe");
            var src = new FileInfo(exe);
            if (File.Exists(to) && new FileInfo(to) is { } d && d.Length == src.Length && d.LastWriteTimeUtc == src.LastWriteTimeUtc) return;
            File.Copy(exe, to, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void WriteLastBackup(string backupRoot, DateTime now, BackupResult r) =>
        File.WriteAllText(Path.Combine(backupRoot, BackupDisks.LastBackupName),
            $"Son yedek: {now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}\n" +
            $"Kopyalanan: {r.Copied} ({SizeText(r.Bytes)})\n_Silinenler: {r.Moved}\nHata: {r.Failed}\n");

    private void WriteRestoreNote(string backupRoot, int keepDays)
    {
        try
        {
            // The line breaks of the text are written as \n in the resources; the paths go in afterwards (C:\new is not a line break).
            var lines = string.Join("\n", _options.Folders.Select(f => $"   {f.Target}  →  {f.Path}"));
            File.WriteAllText(Path.Combine(backupRoot, L["BkRestoreFile"]),
                L.Format("BkRestoreText", "\u0001", keepDays).Replace("\\n", "\n").Replace("\u0001", lines));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- environment (new PC) ----
    public ObservableCollection<EnvRowViewModel> EnvRows { get; } = new();
    public IEnumerable<EnvRowViewModel> ToolRows => EnvRows.Where(r => r.Item.Kind == EnvItemKind.Tool);
    public IEnumerable<EnvRowViewModel> GlobalRows => EnvRows.Where(r => r.Item.Kind == EnvItemKind.GlobalPackages);
    public IEnumerable<EnvRowViewModel> VenvRows => EnvRows.Where(r => r.Item.Kind == EnvItemKind.Venv);
    public IEnumerable<EnvRowViewModel> NodeRows => EnvRows.Where(r => r.Item.Kind == EnvItemKind.Node);
    public bool HasToolRows => ToolRows.Any();
    public bool HasGlobalRows => GlobalRows.Any();
    public bool HasVenvRows => VenvRows.Any();
    public bool HasNodeRows => NodeRows.Any();
    public bool HasEnvRecord => _envRecord != null;
    public bool ShowNoEnvRecord => _envChecked && _envRecord == null && !_isEnvBusy;
    public int MissingCount => EnvRows.Count(r => r.CanTick);
    public int SelectedEnvCount => EnvRows.Count(r => r.Selected && r.CanTick);
    public string EnvSummaryText => _envRecord == null ? "" : L.Format("BkEnvSummary", ToolRows.Count(), VenvRows.Count(), NodeRows.Count(), MissingCount);
    public string EnvChipText => _envChecked && _envRecord != null && MissingCount > 0 ? L.Format("BkViewEnvMissing", MissingCount) : L["BkViewEnv"];
    public string InstallEnvText => SelectedEnvCount > 0 ? L.Format("BkEnvInstallN", SelectedEnvCount) : L["BkEnvInstall"];
    public ICommand CheckEnvCommand { get; }
    public ICommand InstallEnvCommand { get; }

    private int _envDone, _envTotal;
    private string _envNow = "";

    /// <summary>Where the record's relative paths belong: the folder it was made from when that is listed, else the first one.</summary>
    private string EnvRoot => _options.Folders.FirstOrDefault(f => string.Equals(f.Path, _envRecord?.Source, StringComparison.OrdinalIgnoreCase))?.Path
                              ?? (HasFolders ? MainFolder : _envRecord?.Source ?? "");

    /// <summary>The record on the disk (or, from the earlier tool, inside the backed-up folder).</summary>
    private DevEnvRecord? LoadRecord()
    {
        var candidates = new List<string>();
        if (_selected != null)
        {
            candidates.Add(Path.Combine(_selected.Disk.BackupRoot, BackupDisks.EnvName));
            if (HasFolders) candidates.Add(Path.Combine(_selected.Disk.BackupRoot, _options.Folders[0].Target, "yedekci", "ortam-kaydi", "ortam.json"));
        }
        if (HasFolders) candidates.Add(Path.Combine(MainFolder, "yedekci", "ortam-kaydi", "ortam.json"));
        return candidates.Select(DevEnvRecord.TryLoad).FirstOrDefault(r => r != null);
    }

    /// <summary>Compares the record with this PC (read-only: version queries and folder checks).</summary>
    public async Task CheckEnvAsync()
    {
        if (IsBusy) return;
        IsEnvChecking = true;
        IsEnvBusy = true;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            _envRecord = LoadRecord();
            foreach (var r in EnvRows) r.PropertyChanged -= OnEnvRowChanged;
            EnvRows.Clear();
            if (_envRecord != null)
            {
                var items = await new DevEnvSetup(_runner).PlanAsync(_envRecord, EnvRoot, cts.Token);
                foreach (var i in items)
                {
                    var row = new EnvRowViewModel(i);
                    row.PropertyChanged += OnEnvRowChanged;
                    EnvRows.Add(row);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("BkScanFailed", m), true);
        }
        finally
        {
            _envChecked = true;
            _cts = null;
            IsEnvChecking = false;
            IsEnvBusy = false;
            RaiseEnv();
        }
    }

    private void OnEnvRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvRowViewModel.Selected)) RaiseEnv();
    }

    private void RaiseEnv()
    {
        foreach (var n in new[] { nameof(ToolRows), nameof(GlobalRows), nameof(VenvRows), nameof(NodeRows), nameof(HasToolRows),
                     nameof(HasGlobalRows), nameof(HasVenvRows), nameof(HasNodeRows), nameof(HasEnvRecord), nameof(ShowNoEnvRecord),
                     nameof(MissingCount), nameof(SelectedEnvCount), nameof(EnvSummaryText), nameof(EnvChipText), nameof(InstallEnvText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Installs the ticked items (tools with winget, then pip and npm), then checks this PC again.</summary>
    public async Task InstallEnvAsync()
    {
        if (IsBusy || _envRecord == null) return;
        var rows = EnvRows.Where(r => r.Selected && r.CanTick).ToList();
        if (rows.Count == 0) return;
        var names = string.Join(", ", rows.Take(6).Select(r => r.Name)) + (rows.Count > 6 ? ", …" : "");
        if (_dialogs != null && !_dialogs.Confirm(L.Format("BkEnvConfirm", rows.Count, names), warning: false)) return;

        var byItem = rows.ToDictionary(r => r.Item);
        int ok = 0, fail = 0, cancelled = 0;
        ClearLog();
        SetMessage(null);
        _envDone = 0; _envTotal = rows.Count; _envNow = "";
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsEnvBusy = true;
        try
        {
            await new DevEnvSetup(_runner).RunAsync(rows.Select(r => r.Item).ToList(), _envRecord, EnvRoot, (item, st) => _post(() =>
            {
                var row = byItem[item];
                row.Status = st;
                if (st == RestoreStatus.Running) _envNow = row.Name;
                if (st is RestoreStatus.Installed or RestoreStatus.AlreadyInstalled) { ok++; _envDone++; }
                else if (st == RestoreStatus.Failed) { fail++; _envDone++; }
                else if (st == RestoreStatus.Cancelled) { cancelled++; _envDone++; }
                Raise(nameof(ProgressText));
            }), line => _post(() => AppendLog(line)), cts.Token);
        }
        finally
        {
            _cts = null;
            _envNow = "";
            IsEnvBusy = false;
        }
        int o = ok, f = fail, c = cancelled;
        var statuses = rows.ToDictionary(r => r.Name, r => r.Status);
        await CheckEnvAsync();
        foreach (var r in EnvRows) if (statuses.TryGetValue(r.Name, out var st) && st == RestoreStatus.Failed) r.Status = st;
        SetMessage(() => L.Format(c > 0 ? "BkEnvCancelled" : "BkEnvDone", o, f, c), f > 0);
    }

    // ---- skip list ----
    private string _excludesText;
    public string ExcludesText
    {
        get => _excludesText;
        set { if (Set(ref _excludesText, value ?? "")) { Raise(nameof(ExcludesDirty)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool ExcludesDirty => _excludesText != (_options.Excludes ?? BackupExcludes.DefaultText);
    public ICommand SaveExcludesCommand { get; }
    public ICommand ResetExcludesCommand { get; }

    private void SaveExcludes()
    {
        _options.Excludes = _excludesText.Trim() == BackupExcludes.DefaultText.Trim() ? null : _excludesText;
        _save(_options);
        Raise(nameof(ExcludesDirty));
        ResetScan();
        SetMessage(() => L["BkExcludesSaved"]);
    }

    // ---- message + log ----
    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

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

    // ---- formatting ----
    public static string SizeText(long bytes)
    {
        var c = Loc.Instance.Culture;
        return bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", c) + " GB"
            : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.0", c) + " MB"
            : bytes >= 1024 ? (bytes / 1024) + " KB" : bytes + " B";
    }

    private static string DateText(DateTime t)
    {
        var c = Loc.Instance.Culture;
        return t.Year == DateTime.Now.Year ? t.ToString("d MMMM HH:mm", c) : t.ToString("d MMMM yyyy HH:mm", c);
    }
}
