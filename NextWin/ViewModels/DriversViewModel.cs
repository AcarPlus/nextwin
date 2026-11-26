using System.Windows.Input;
using NextWin.Core.Drivers;
using NextWin.Core.IO;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>
/// My apps › Drivers: back up every third-party driver to a folder before a reset, install them again from that folder
/// afterwards. pnputil does the work; progress comes from the driver names it prints; the full output is shown.
/// </summary>
public sealed class DriversViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private const int MaxLogLines = 400;

    private readonly DriverBackup _backup;
    private readonly IFileSystem _fs;
    private readonly IUiDialogs _dialogs;
    private readonly Func<string> _documentsDir;
    private readonly Func<Task<bool>>? _beforeRestore;
    private readonly Action<Action> _post;
    private readonly List<string> _log = new();

    private string _exportFolder;
    private string _restoreFolder = "";
    private int _restoreCount = -1;
    private bool _isRunning, _isExport;
    private int _done, _total;
    private Func<string>? _message;
    private bool _messageIsError;
    private CancellationTokenSource? _cts;

    /// <param name="beforeRestore">Runs before drivers are installed (restore point); false = do not install.</param>
    /// <param name="post">Runs an action on the UI thread (pnputil output arrives on other threads). Tests pass a direct call.</param>
    public DriversViewModel(DriverBackup backup, IFileSystem fs, IUiDialogs dialogs, bool isElevated, Func<string> documentsDir,
        Func<Task<bool>>? beforeRestore = null, Action<Action>? post = null, Func<DateTime>? now = null)
    {
        _backup = backup; _fs = fs; _dialogs = dialogs; _documentsDir = documentsDir;
        _beforeRestore = beforeRestore;
        _post = post ?? (a => a());
        IsElevated = isElevated;
        _exportFolder = Path.Combine(documentsDir(), $"nextwin-suruculer-{(now?.Invoke() ?? DateTime.Now):yyyy-MM-dd}");

        ChooseExportCommand = new RelayCommand(_ => ChooseExport(), _ => !IsRunning);
        ChooseRestoreCommand = new RelayCommand(_ => ChooseRestore(), _ => !IsRunning);
        ExportCommand = new RelayCommand(async _ => await ExportAsync(), _ => !IsRunning && IsElevated);
        RestoreCommand = new RelayCommand(async _ => await RestoreAsync(), _ => !IsRunning && IsElevated && _restoreCount > 0);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsRunning);

        L.CultureChanged += () => { Raise(nameof(RestoreCountText)); Raise(nameof(ProgressText)); Raise(nameof(Message)); };
    }

    public bool IsElevated { get; }
    public bool ShowAdminWarning => !IsElevated;

    public string ExportFolder { get => _exportFolder; set => Set(ref _exportFolder, value ?? ""); }
    public string RestoreFolder { get => _restoreFolder; private set { if (Set(ref _restoreFolder, value)) Raise(nameof(HasRestoreFolder)); } }
    public bool HasRestoreFolder => _restoreFolder.Length > 0;
    public string RestoreCountText => _restoreCount < 0 ? "" : _restoreCount == 0 ? L["DrNoInfs"] : L.Format("DrInfsFound", _restoreCount);
    public bool RestoreCountIsWarning => _restoreCount == 0;

    public bool IsRunning
    {
        get => _isRunning;
        private set { if (Set(ref _isRunning, value)) { Raise(nameof(ShowProgress)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool ShowProgress => IsRunning || _total > 0;
    public int Done { get => _done; private set { if (Set(ref _done, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); } } }
    public int Total { get => _total; private set { if (Set(ref _total, value)) { Raise(nameof(ProgressText)); Raise(nameof(Percent)); Raise(nameof(HasTotal)); Raise(nameof(ShowProgress)); } } }
    public bool HasTotal => _total > 0;
    public double Percent => _total == 0 ? 0 : Math.Min(100, _done * 100.0 / _total);
    public string ProgressText => !IsRunning ? "" : _total > 0
        ? L.Format(_isExport ? "DrExporting" : "DrInstalling", _done, _total)
        : L[_isExport ? "DrExportingNoCount" : "DrInstallingNoCount"];

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool HasLog => _log.Count > 0;

    public ICommand ChooseExportCommand { get; }
    public ICommand ChooseRestoreCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand CancelCommand { get; }

    private void ChooseExport()
    {
        var start = Path.GetDirectoryName(ExportFolder) is { Length: > 0 } p ? p : _documentsDir();
        var picked = _dialogs.PickFolder(start);
        if (picked == null) return;
        // A picked parent folder gets a dated subfolder, so the backup never mixes with other files.
        ExportFolder = _fs.HasEntries(picked) ? Path.Combine(picked, Path.GetFileName(ExportFolder)) : picked;
    }

    private void ChooseRestore()
    {
        var picked = _dialogs.PickFolder(HasRestoreFolder ? RestoreFolder : _documentsDir());
        if (picked != null) SetRestoreFolder(picked);
    }

    /// <summary>Selects the backup folder to install from and counts the drivers in it.</summary>
    public void SetRestoreFolder(string folder)
    {
        RestoreFolder = folder;
        _restoreCount = DriverBackup.Check(folder) == FolderProblem.None ? _backup.FindInfs(folder).Count : 0;
        Raise(nameof(RestoreCountText)); Raise(nameof(RestoreCountIsWarning));
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task ExportAsync()
    {
        if (IsRunning) return;
        var folder = ExportFolder.Trim();
        if (DriverBackup.Check(folder) != FolderProblem.None) { SetMessage(() => L["DrBadFolder"], true); return; }
        if (_fs.HasEntries(folder) && !_dialogs.Confirm(L.Format("DrConfirmNotEmpty", folder))) return;

        await RunAsync(true, async (progress, line, ct) =>
        {
            var r = await _backup.ExportAsync(folder, progress, line, ct);
            int n = r.Processed;
            if (r.Ok) SetMessage(() => n == 0 ? L["DrExportNone"] : L.Format("DrExportDone", n, folder));
            else SetMessage(() => L.Format("DrFailed", r.ExitCode), true);
        });
    }

    public async Task RestoreAsync()
    {
        if (IsRunning || !HasRestoreFolder) return;
        var folder = RestoreFolder;
        if (DriverBackup.Check(folder) != FolderProblem.None) { SetMessage(() => L["DrBadFolder"], true); return; }
        int count = _backup.FindInfs(folder).Count;
        if (count == 0) { SetMessage(() => L["DrNoInfs"], true); return; }
        if (!_dialogs.Confirm(L.Format("DrConfirmRestore", count, folder))) return;
        if (_beforeRestore != null && !await _beforeRestore()) { SetMessage(() => L["RpLogAborted"], true); return; }

        await RunAsync(false, async (progress, line, ct) =>
        {
            var r = await _backup.RestoreAsync(folder, progress, line, ct);
            int total = r.Total;
            if (!r.Ok) SetMessage(() => L.Format("DrFailed", r.ExitCode), true);
            else if (r.RebootRequired) SetMessage(() => L.Format("DrRestoreReboot", total));
            else if (r.NothingToDo) SetMessage(() => L["DrRestoreNothing"]);
            else SetMessage(() => L.Format("DrRestoreDone", total));
        });
    }

    private async Task RunAsync(bool export, Func<Action<int, int>, Action<string>, CancellationToken, Task> work)
    {
        _isExport = export;
        ClearLog();
        SetMessage(null);
        Done = 0; Total = 0;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsRunning = true;
        try
        {
            await work((d, t) => _post(() => { Total = t; Done = d; }), l => _post(() => AppendLog(l)), cts.Token);
        }
        catch (OperationCanceledException) { SetMessage(() => L["DrCancelled"], true); }
        catch (Exception ex)
        {
            var m = ex.Message;
            SetMessage(() => L.Format("DrError", m), true);
        }
        finally
        {
            _cts = null;
            IsRunning = false;
            Raise(nameof(ProgressText));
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
