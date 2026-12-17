using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NextWin.Core.Apps;
using NextWin.Core.Backup;
using NextWin.Core.Registry;
using NextWin.Core.IO;
using NextWin.Core.Restore;
using NextWin.Core.Startup;
using NextWin.Core.Tweaks;
using NextWin.Infrastructure;
using NextWin.Models;
using NextWin.Services;

namespace NextWin.ViewModels;

public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}

public sealed class MainViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;

    private readonly TaskRunner _runner = new();
    private CancellationTokenSource? _cts;
    private Func<string> _status = () => L["StatusReady"];
    private bool _isRunning;
    private string _reportDir;
    private LanguageOption _selectedLanguage;
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Stopwatch _runSw = new(), _taskSw = new();

    /// <summary>Raised on the UI thread right after a run ends and the summary is shown.</summary>
    public event Action? RunCompleted;

    public MainViewModel()
    {
        foreach (var t in TaskCatalog.Build())
        {
            t.CheckAvailability();
            t.PropertyChanged += OnTaskChanged;
            Tasks.Add(t);
        }
        for (int i = 0; i < Tasks.Count; i++)
        {
            Tasks[i].IsFirstStep = i == 0;
            Tasks[i].IsLastStep = i == Tasks.Count - 1;
            Tasks[i].ShowCategory = i == 0 || Tasks[i - 1].Category != Tasks[i].Category;
        }
        TasksView = CollectionViewSource.GetDefaultView(Tasks);
        RefreshPlanned();

        Languages = new[] { new LanguageOption("tr", "Türkçe"), new LanguageOption("en", "English") };
        _selectedLanguage = Languages.First(l => l.Code == L.CurrentCode);

        var saved = App.Settings.ReportDir;
        _reportDir = !string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)
            ? saved
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        IsElevated = SystemProbe.IsElevated();

        Dialogs = new WpfUiDialogs();
        RestorePoints = new RestorePointService(
            new RestorePointGuard(new WindowsSystemRestore(new WindowsRegistryStore(), new ProcessRunner()), () => App.Settings.AutoRestorePoint),
            Dialogs);
        if (Tasks.FirstOrDefault(t => t.Id == "restorepoint") is { } rp)
        {
            rp.IsChecked = App.Settings.AutoRestorePoint;
            rp.Action = RestorePointStepAsync;
        }
        Cleanup = new CleanupSteps(CleanupSteps.ForThisPc(), IsElevated);
        Cleanup.Attach(Tasks);
        _ = Cleanup.RefreshEstimatesAsync(Tasks);
        RunCompleted += () => _ = Cleanup.RefreshEstimatesAsync(Tasks);
        L.CultureChanged += () => { if (!IsRunning) _ = Cleanup.RefreshEstimatesAsync(Tasks); };

        Tweaks = new TweaksViewModel(
            new TweakEngine(new WindowsRegistryStore(), new TweakBackupStore(AppPaths.TweakBackupFile), Environment.OSVersion.Version.Build),
            IsElevated, TweakCatalog.Visible, ShellNotify.AfterTweak);
        Tweaks.OpenSettingsPage = uri =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        Tweaks.ConfigureRestorePoint(
            () => RestorePoints.EnsureProceedAsync("nextwin: Ayarlar"),
            () => App.Settings.AutoRestorePoint,
            on =>
            {
                App.Settings.AutoRestorePoint = on;
                App.Settings.Save();
                if (!IsRunning && Tasks.FirstOrDefault(t => t.Id == "restorepoint") is { } task) task.IsChecked = on;
            });
        Tweaks.Startup = new StartupViewModel(
            new StartupManager(new WindowsRegistryStore(), new WindowsStartupFolders(), new WindowsTaskDefinitions()), IsElevated);
        Apps = new AppsViewModel(
            ct => new AppScanner(new ProcessRunner(), new WindowsRegistryStore())
                .ScanAsync(SystemProbe.WingetExists(), Path.Combine(AppPaths.Root, "tmp"), ct),
            new ProcessRunner(), new WpfAppsDialogs(), SystemProbe.WingetExists,
            () => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            a => System.Windows.Application.Current.Dispatcher.BeginInvoke(a),
            () => Environment.OSVersion.VersionString);
        Apps.ProfileTweaks = new TweaksProfileAdapter(Tweaks, () => RestorePoints.EnsureProceedAsync("nextwin: Profil"));
        Apps.Confirmations = Dialogs;
        Apps.Setups = new SetupsViewModel(Apps.ManualAppsAsync,
            new SetupFinder(new RealFileSystem(), new WindowsFileDetails()),
            () => SetupFinder.DefaultRoots().Concat(SetupFinder.RegistryRoots(new WindowsRegistryStore())).ToList(),
            App.Settings.SetupFolders ?? new List<string>(),
            folders => { App.Settings.SetupFolders = folders.ToList(); App.Settings.Save(); },
            Dialogs, WpfAppsDialogs.PickSetupFile, Apps.AppListJson,
            () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            a => System.Windows.Application.Current.Dispatcher.BeginInvoke(a));
        Apps.SetupTempDir = Path.Combine(AppPaths.Root, "tmp", "setups");
        Apps.Setups.WingetApps = Apps.WingetAppsAsync;
        Apps.Setups.Runner = new ProcessRunner();
        Apps.Setups.Downloads = new SetupDownloader(new ProcessRunner(), new SetupCache(Path.Combine(AppPaths.Root, "installers")));
        Apps.Setups.WingetAvailable = SystemProbe.WingetExists;
        Apps.Setups.ProfileJson = Apps.ProfileJson;
        Apps.Setups.SelfExe = () => SetupPackage.CopyableExe(Environment.ProcessPath);
        Apps.Bloat = new BloatViewModel(new BloatRemover(new ProcessRunner()), IsElevated, Dialogs,
            () => RestorePoints.EnsureProceedAsync("nextwin: Uygulama kaldirma"),
            url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }),
            a => System.Windows.Application.Current.Dispatcher.BeginInvoke(a));
        var projects = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Projects");
        Apps.Backup = new BackupViewModel(BackupDisks.List, new ProcessRunner(), new BackupOptions
            {
                Folders = App.Settings.BackupFolders ?? new(),
                Source = App.Settings.BackupSource ?? (Directory.Exists(projects) ? projects : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                DiskId = App.Settings.BackupDiskId, TargetRoot = App.Settings.BackupTargetRoot, TargetFolder = App.Settings.BackupTargetFolder,
                Excludes = App.Settings.BackupExcludes, KeepDays = App.Settings.BackupKeepDays
            },
            o =>
            {
                App.Settings.BackupFolders = o.Folders; App.Settings.BackupSource = o.Source; App.Settings.BackupDiskId = o.DiskId;
                App.Settings.BackupTargetRoot = o.TargetRoot; App.Settings.BackupTargetFolder = o.TargetFolder;
                App.Settings.BackupExcludes = o.Excludes; App.Settings.BackupKeepDays = o.KeepDays;
                App.Settings.Save();
            },
            Dialogs, a => System.Windows.Application.Current.Dispatcher.BeginInvoke(a))
        {
            SelfExe = () => SetupPackage.CopyableExe(Environment.ProcessPath)
        };
        Apps.Phone = new PhoneViewModel(new PhoneOptions { Target = App.Settings.PhoneTarget ?? "", AlsoIn = App.Settings.PhoneAlsoIn ?? new() },
            new ProcessRunner(), IsElevated,
            o => { App.Settings.PhoneTarget = o.Target; App.Settings.PhoneAlsoIn = o.AlsoIn; App.Settings.Save(); },
            Dialogs, a => System.Windows.Application.Current?.Dispatcher.BeginInvoke(a))
        {
            OpenFolder = dir => Launch("explorer.exe", $"\"{dir}\"")
        };
        Nav.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageNavigation.ShowSettings) && Nav.ShowSettings) Tweaks.Refresh();
            if (e.PropertyName == nameof(PageNavigation.ShowApps) && Nav.ShowApps) _ = Apps.ShowSetups && Apps.Setups != null ? Apps.Setups.EnsureScannedAsync() : Apps.EnsureScannedAsync();
            if (e.PropertyName != null) Raise(e.PropertyName);
        };
        ShowMaintenanceCommand = new RelayCommand(_ => Nav.Page = AppPage.Maintenance);
        ShowSettingsCommand = new RelayCommand(_ => ShowSettings = true);
        ShowAppsCommand = new RelayCommand(_ => ShowApps = true);

        RunCommand = new RelayCommand(async _ => await RunAsync(), _ => !IsRunning);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsRunning);
        ChooseReportDirCommand = new RelayCommand(_ => ChooseReportDir(), _ => !IsRunning);
        OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder());
        CleanupPreviewCommand = new RelayCommand(p => { if (p is MaintenanceTask t) _ = Cleanup.TogglePreviewAsync(t); });
        OpenCleanupFolderCommand = new RelayCommand(p => { if (p is string dir && Directory.Exists(dir)) Launch("explorer.exe", $"\"{dir}\""); });
        RevealCleanupFileCommand = new RelayCommand(p => { if (p is string file && File.Exists(file)) Launch("explorer.exe", $"/select,\"{file}\""); });
        HideDetailsCommand = new RelayCommand(_ => ShowDetails = false);
        OpenLinkCommand = new RelayCommand(p => { if (p is string uri) Launch(uri, null); });
        DismissSummaryCommand = new RelayCommand(_ => { ShowSummary = false; RaisePhase(); });

        _live.Tick += (_, _) => LiveTick();

        L.CultureChanged += () =>
        {
            Raise(nameof(StatusText));
            RaiseHealth();
            Raise(nameof(ProgressText));
            Raise(nameof(SummaryText));
            Raise(nameof(SummaryDurationText));
            Raise(nameof(PercentFirst));
            RaisePhase();
            RaiseLive();
        };
        _ = LoadHealthAsync();
    }

    // ---- Health overview ----
    private HealthSnapshot? _health;
    private int _scoreReplay;

    private async Task LoadHealthAsync()
    {
        try { _health = await Task.Run(HealthInfo.Collect); RaiseHealth(); }
        catch { /* cosmetic only */ }
    }

    private void RaiseHealth()
    {
        foreach (var n in new[] { nameof(WinName), nameof(WinShort), nameof(WinSub), nameof(WinVersionText), nameof(DiskUsedPct),
                     nameof(DiskText), nameof(DiskFreeBig), nameof(DiskOfText), nameof(MemTotalText), nameof(MemTotalShort),
                     nameof(MemUsedPct), nameof(MemUsedText), nameof(LastMaintText), nameof(LastMaintHint),
                     nameof(Score), nameof(ScoreLevel), nameof(VerdictText), nameof(HasHealth) })
            Raise(n);
    }

    public bool HasHealth => _health != null;
    public int Score => _health == null ? 0 : HealthInfo.Score(_health, DateTime.Now);
    public int ScoreLevel => _health == null ? 1 : HealthInfo.Level(Score);
    public string VerdictText => _health == null ? "" : L[ScoreLevel switch { 0 => "VerdictExcellent", 1 => "VerdictGood", _ => "VerdictCare" }];
    /// <summary>Incremented to make the score ring sweep again from zero.</summary>
    public int ScoreReplay { get => _scoreReplay; private set => Set(ref _scoreReplay, value); }

    public string WinName => _health?.WinName ?? "Windows";
    /// <summary>"Windows 11" part of the product name.</summary>
    public string WinShort
    {
        get
        {
            var parts = WinName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && parts[0] == "Windows" ? $"{parts[0]} {parts[1]}" : WinName;
        }
    }
    /// <summary>Edition and version, e.g. "Pro · 25H2".</summary>
    public string WinSub
    {
        get
        {
            if (_health == null) return "";
            var edition = WinName.Length > WinShort.Length ? WinName[WinShort.Length..].Trim() : "";
            return string.Join("  ·  ", new[] { edition, _health.WinVersion }.Where(x => x.Length > 0));
        }
    }
    public string WinVersionText => _health == null ? "" :
        string.Join("  ·  ", new[] { _health.WinName, _health.WinVersion, string.IsNullOrEmpty(_health.WinBuild) ? "" : L.Format("BuildLabel", _health.WinBuild) }
            .Where(x => x.Length > 0));
    public double DiskUsedPct => _health?.DiskUsedPct ?? 0;
    public string DiskText => _health == null ? "" : L.Format("DiskFree", Math.Round(_health.DiskFreeGb), Math.Round(_health.DiskTotalGb));
    public string DiskFreeBig => _health == null ? "–" : L.Format("DiskFreeBig", Math.Round(_health.DiskFreeGb));
    public string DiskOfText => _health == null ? "" : L.Format("DiskOf", Math.Round(_health.DiskTotalGb));
    public string MemTotalText => _health == null ? "" : L.Format("MemTotal", Math.Round(_health.MemTotalGb));
    public string MemTotalShort => _health == null ? "–" : $"{Math.Round(_health.MemTotalGb)} GB";
    public double MemUsedPct => _health?.MemUsedPct ?? 0;
    public string MemUsedText => _health == null ? "" : L.Format("MemUsed", Math.Round(_health.MemUsedPct));
    public string LastMaintText
    {
        get
        {
            if (_health == null) return "–";
            if (_health.LastMaintenance is not DateTime t) return L["Never"];
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return L["JustNow"];
            if (d.TotalHours < 1) return L.Format("MinutesAgo", (int)d.TotalMinutes);
            if (d.TotalDays < 1) return L.Format("HoursAgo", (int)d.TotalHours);
            return L.Format("DaysAgo", (int)d.TotalDays);
        }
    }
    public string LastMaintHint => L["LastMaintHint"];

    // ---- Plan ----
    public ObservableCollection<MaintenanceTask> PlannedTasks { get; } = new();

    private void RefreshPlanned()
    {
        PlannedTasks.Clear();
        foreach (var t in Tasks.Where(t => t.IsChecked && t.IsAvailable)) PlannedTasks.Add(t);
        Raise(nameof(EstimateText));
        Raise(nameof(PlanText));
        Raise(nameof(HasPlan));
    }

    public bool HasPlan => PlannedTasks.Count > 0;
    public string EstimateText
    {
        get
        {
            double m = PlannedTasks.Sum(t => t.EstimatedMinutes);
            return m < 1 ? L["UnderAMinute"] : L.Format("AboutMinutes", (int)Math.Ceiling(m));
        }
    }
    public string PlanText => HasPlan ? L.Format("PlanLine", PlannedTasks.Count, EstimateText) : L["PlanEmpty"];

    // ---- Progress and summary ----
    private List<MaintenanceTask>? _runSet;
    private bool _showSummary, _summaryClean, _summaryCancelled, _showDetails;
    private int _sumOk, _sumBad, _sumSkipped;
    private TimeSpan _sumDuration;
    private MaintenanceTask? _current;
    private string _latestLine = "";

    private void OnTaskChanged(object? s, PropertyChangedEventArgs e)
    {
        if (s is not MaintenanceTask t) return;
        if (e.PropertyName == nameof(MaintenanceTask.IsChecked))
        {
            if (!IsRunning) { _runSet = null; RefreshPlanned(); RaisePhase(); }
            RaiseProgress();
        }
        else if (e.PropertyName == nameof(MaintenanceTask.Status))
        {
            if (t.Status == RunStatus.Running) OnStepStarted(t);
            RaiseProgress();
            RaisePhase();
        }
    }

    private void OnStepStarted(MaintenanceTask t)
    {
        Sink.ResetLive();
        t.Progress = null;
        _taskSw.Restart();
        int k = Tasks.IndexOf(t);
        for (int i = 0; i < Tasks.Count; i++)
        {
            if (i < k) Tasks[i].IsPassed = true;
            Tasks[i].IsFeeding = i == k - 1;
        }
        CurrentTask = t;
        LatestLine = "";
        RaiseLive();
    }

    private void LiveTick()
    {
        if (CurrentTask is { Status: RunStatus.Running } t)
        {
            var (pct, line) = Sink.Peek();
            if (pct is double p) t.Progress = p;
            if (line != null) LatestLine = line;
        }
        RaiseLive();
        Raise(nameof(Subtitle));
    }

    private void RaiseLive()
    {
        Raise(nameof(ElapsedText));
        Raise(nameof(StepText));
    }

    private void RaiseProgress()
    {
        Raise(nameof(SelectedCount)); Raise(nameof(CompletedCount));
        Raise(nameof(Progress)); Raise(nameof(ProgressText));
    }

    private void RaisePhase()
    {
        Raise(nameof(IsIdle)); Raise(nameof(Headline)); Raise(nameof(Subtitle)); Raise(nameof(PlanText)); Raise(nameof(EstimateText));
        Raise(nameof(FocusLabel));
    }

    public int SelectedCount => _runSet?.Count ?? Tasks.Count(t => t.IsChecked && t.IsAvailable);
    public int CompletedCount => _runSet?.Count(t => t.Status is RunStatus.Succeeded or RunStatus.Failed
        or RunStatus.Skipped or RunStatus.Cancelled) ?? 0;
    public double Progress => SelectedCount == 0 ? 0 : CompletedCount * 100.0 / SelectedCount;
    public string ProgressText => L.Format("ProgressText", CompletedCount, SelectedCount);

    public bool IsIdle => !IsRunning && !ShowSummary;
    public string Headline => IsRunning ? L["HeadlineRunning"]
        : ShowSummary ? L[_summaryCancelled ? "HeadlineCancelled" : SummaryClean ? "HeadlineDone" : "HeadlineDoneWarn"]
        : L["HeadlineIdle"];
    public string Subtitle => IsRunning ? L.Format("SubtitleRunning", CompletedCount, SelectedCount, Fmt(_runSw.Elapsed))
        : ShowSummary ? $"{SummaryText}  ·  {SummaryDurationText}"
        : PlanText;
    public string FocusLabel => L[IsRunning ? "FocusNow" : ShowSummary ? "FocusSummary" : "FocusNext"];

    public MaintenanceTask? CurrentTask { get => _current; private set => Set(ref _current, value); }
    public string LatestLine { get => _latestLine; private set => Set(ref _latestLine, value); }
    public string ElapsedText => L.Format("Elapsed", Fmt(_taskSw.Elapsed));
    public string StepText => _runSet == null || CurrentTask == null ? ""
        : L.Format("StepOf", _runSet.IndexOf(CurrentTask) + 1, _runSet.Count);
    /// <summary>Turkish writes the percent sign first (%47).</summary>
    public bool PercentFirst => L.CurrentCode == "tr";

    private static string Fmt(TimeSpan t) => t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");

    public ICommand DismissSummaryCommand { get; }
    public bool ShowSummary { get => _showSummary; private set => Set(ref _showSummary, value); }
    public bool SummaryClean { get => _summaryClean; private set => Set(ref _summaryClean, value); }
    public int SumOk => _sumOk;
    public int SumBad => _sumBad;
    public int SumSkipped => _sumSkipped;
    public string SummaryText => L.Format(_summaryCancelled ? "StatusCancelled" : "StatusDone", _sumOk, _sumBad, _sumSkipped);
    public string SummaryDurationText => L.Format("Duration", Fmt(_sumDuration));

    /// <summary>Whether the full terminal is slid in over the focus card.</summary>
    public bool ShowDetails { get => _showDetails; set => Set(ref _showDetails, value); }

    public ObservableCollection<MaintenanceTask> Tasks { get; } = new();
    public ICollectionView TasksView { get; }
    public OutputSink Sink { get; } = new();
    public IReadOnlyList<LanguageOption> Languages { get; }

    /// <summary>The update button in the top bar (GitHub releases of AcarPlus/nextwin).</summary>
    public UpdateViewModel Update { get; } = UpdateViewModel.ForThisApp();
    public bool IsElevated { get; }
    public bool ShowAdminBanner => !IsElevated;

    // ---- Restore point (shared by Maintenance, Settings and the profile) ----
    public IUiDialogs Dialogs { get; }
    public RestorePointService RestorePoints { get; }
    /// <summary>Disk cleanup steps (temp, update cache, component store, Recycle Bin).</summary>
    public CleanupSteps Cleanup { get; }

    /// <summary>The "restore point" pipeline step: only when a selected task changes the system; asks instead of failing.</summary>
    private async Task<StepOutcome> RestorePointStepAsync(OutputSink sink, CancellationToken ct)
    {
        var others = (_runSet ?? new List<MaintenanceTask>()).Where(t => t.Id != "restorepoint");
        if (!others.Any(t => t.ChangesSystem))
        {
            sink.Write(L["RpLogNothing"]);
            return StepOutcome.Skipped;
        }
        sink.Write(L["RpLogWorking"]);
        // The user ticked the step, so it runs even when the automatic restore point is turned off.
        var r = await RestorePoints.EnsureAsync("nextwin: Bakim", ct, force: true);
        sink.Write(RestorePointService.ResultLine(r));
        return r.Outcome switch
        {
            GuardOutcome.Created or GuardOutcome.NotNeeded => StepOutcome.Succeeded,
            GuardOutcome.ContinuedWithout => StepOutcome.Skipped,
            _ => StepOutcome.StopRun
        };
    }

    // ---- Pages (Maintenance / Settings / My apps) ----
    public PageNavigation Nav { get; } = new();
    public TweaksViewModel Tweaks { get; }
    public AppsViewModel Apps { get; }
    public ICommand ShowMaintenanceCommand { get; }
    public ICommand ShowSettingsCommand { get; }
    public ICommand ShowAppsCommand { get; }
    public bool ShowSettings { get => Nav.ShowSettings; set => Nav.ShowSettings = value; }
    public bool ShowApps { get => Nav.ShowApps; set => Nav.ShowApps = value; }

    /// <summary>
    /// nextwin was started from a collected package (installers + list next to the exe, e.g. after a Windows reset):
    /// opens that list in My apps › Restore, so the user only has to start NextWin.exe.
    /// </summary>
    public bool OpenStartPackage(string? exeDir)
    {
        if (SetupPackage.StartList(exeDir) is not { } list) return false;
        ShowApps = true;
        Apps.Mode = AppsMode.Restore;
        Apps.LoadFrom(list);
        return true;
    }
    public bool ShowMaintenance { get => Nav.ShowMaintenance; set => Nav.ShowMaintenance = value; }

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ChooseReportDirCommand { get; }
    public ICommand OpenLogFolderCommand { get; }
    /// <summary>Opens/closes the "what will be deleted" list under a disk cleanup card (parameter: the task).</summary>
    public ICommand CleanupPreviewCommand { get; }
    public ICommand OpenCleanupFolderCommand { get; }
    public ICommand RevealCleanupFileCommand { get; }
    /// <summary>Closes the live output (the "Details" toggle off).</summary>
    public ICommand HideDetailsCommand { get; }
    public ICommand OpenLinkCommand { get; }

    public string StatusText => _status();

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (Set(ref _isRunning, value)) { CommandManager.InvalidateRequerySuggested(); RaisePhase(); }
        }
    }

    public string ReportDir
    {
        get => _reportDir;
        private set => Set(ref _reportDir, value);
    }

    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (value == null || !Set(ref _selectedLanguage, value)) return;
            L.SetCulture(value.Code);
            App.Settings.Language = value.Code;
            App.Settings.Save();
            TasksView.Refresh();
        }
    }

    private void SetStatus(Func<string> f)
    {
        _status = f;
        Raise(nameof(StatusText));
    }

    private void ChooseReportDir()
    {
        var dlg = new OpenFolderDialog { InitialDirectory = ReportDir };
        if (dlg.ShowDialog() == true)
        {
            ReportDir = dlg.FolderName;
            App.Settings.ReportDir = dlg.FolderName;
            App.Settings.Save();
        }
    }

    private static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            Launch("explorer.exe", $"\"{AppPaths.LogDir}\"");
        }
        catch { /* ignore */ }
    }

    private static void Launch(string file, string? args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file) { Arguments = args ?? "", UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private async Task RunAsync()
    {
        var selected = Tasks.Where(t => t.IsChecked && t.IsAvailable).ToList();
        if (selected.Count == 0)
        {
            SetStatus(() => L["NoTasksSelected"]);
            return;
        }

        ShowSummary = false;
        _runSet = selected;
        foreach (var t in Tasks)
        {
            t.IsLocked = true;
            t.Status = RunStatus.Pending;
            t.ExitCode = null;
            t.Progress = null;
            t.IsPassed = false;
            t.IsFeeding = false;
        }
        CurrentTask = null;
        LatestLine = "";
        _runSw.Restart();
        IsRunning = true;
        RaiseProgress();
        _live.Start();

        _cts = new CancellationTokenSource();
        Sink.OpenLog(Path.Combine(AppPaths.LogDir, $"{DateTime.Now:yyyy-MM-dd_HHmmss}.txt"));
        try
        {
            await _runner.RunAsync(
                selected, Sink, ReportDir,
                _ => Task.FromResult(MessageBox.Show(L["RestorePointFailedMsg"], "nextwin",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes),
                (t, i, n) => SetStatus(() => L.Format("StatusRunning", t.Title, i, n)),
                _cts.Token);
        }
        catch (Exception ex)
        {
            Sink.Write("! " + ex.Message);
        }
        finally
        {
            Sink.CloseLog();
            foreach (var t in Tasks) t.IsLocked = false;
        }

        _live.Stop();
        _runSw.Stop();
        _taskSw.Stop();
        foreach (var t in Tasks) t.IsFeeding = false;
        bool cancelled = _cts.IsCancellationRequested;
        int ok = selected.Count(t => t.Status == RunStatus.Succeeded);
        int bad = selected.Count(t => t.Status == RunStatus.Failed);
        int skipped = selected.Count - ok - bad;
        SetStatus(() => L.Format(cancelled ? "StatusCancelled" : "StatusDone", ok, bad, skipped));
        _sumOk = ok; _sumBad = bad; _sumSkipped = skipped; _summaryCancelled = cancelled; _sumDuration = _runSw.Elapsed;
        SummaryClean = bad == 0 && !cancelled;
        foreach (var n in new[] { nameof(SummaryText), nameof(SummaryDurationText), nameof(SumOk), nameof(SumBad), nameof(SumSkipped) })
            Raise(n);
        ShowSummary = true;
        IsRunning = false;
        RaiseProgress();
        RunCompleted?.Invoke();

        // Fresh numbers (last maintenance is now "just now"), then sweep the score ring again.
        await LoadHealthAsync();
        ScoreReplay++;

        if (selected.Any(t => t.RequiresReboot && t.Status == RunStatus.Succeeded) &&
            MessageBox.Show(L["RebootPrompt"], L["RebootTitle"], MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo("shutdown", "/r /t 5") { CreateNoWindow = true, UseShellExecute = false });
            }
            catch { /* ignore */ }
        }
    }
}
