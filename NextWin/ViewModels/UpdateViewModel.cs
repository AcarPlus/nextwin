using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using NextWin.Core.Update;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Failed }

/// <summary>
/// The update button in the top bar: checks GitHub once shortly after start (silently; no network = nothing shown) and
/// on click; when a newer verified release exists the button turns into "Update · x.y.z", which downloads it, checks
/// its SHA-256, swaps the exe and restarts nextwin.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;

    private readonly UpdateChecker _checker;
    private readonly Func<string?> _exePath;
    private readonly Action<string> _restart;
    private UpdateState _state = UpdateState.Idle;
    private UpdateInfo? _info;
    private double _progress;
    private string _error = "";

    public UpdateViewModel(UpdateChecker checker, Version current, Func<string?> exePath, Action<string> restart)
    {
        _checker = checker;
        Current = current;
        _exePath = exePath;
        _restart = restart;
        CheckCommand = new RelayCommand(async _ => await CheckAsync(manual: true), _ => !Busy);
        ApplyCommand = new RelayCommand(async _ => await ApplyAsync(), _ => _state == UpdateState.Available);
        PrimaryCommand = new RelayCommand(_ =>
        {
            if (_state == UpdateState.Available) ApplyCommand.Execute(null);
            else CheckCommand.Execute(null);
        }, _ => !Busy);
        L.CultureChanged += () => Raise(nameof(Label));
    }

    /// <summary>The real thing: GitHub over HTTPS, this exe, restart = start the new exe and quit.</summary>
    public static UpdateViewModel ForThisApp()
    {
        var v = CurrentVersion();
        return new UpdateViewModel(new UpdateChecker(new GitHubHttp(v.ToString(3))), v, () => Environment.ProcessPath, path =>
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Application.Current.Shutdown();
        });
    }

    public static Version CurrentVersion()
    {
        var info = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return UpdateChecker.ParseVersion(info) ?? Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
    }

    public Version Current { get; }
    public ICommand CheckCommand { get; }
    public ICommand ApplyCommand { get; }
    /// <summary>The one top-bar button: check, or update when one is waiting.</summary>
    public ICommand PrimaryCommand { get; }

    public UpdateState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(Label)); Raise(nameof(IsAvailable)); Raise(nameof(Busy)); Raise(nameof(Tooltip));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public UpdateInfo? Info => _info;
    public bool IsAvailable => _state == UpdateState.Available;
    public bool Busy => _state is UpdateState.Checking or UpdateState.Downloading;
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) Raise(nameof(Label)); } }

    public string Label => _state switch
    {
        UpdateState.Checking => L["UpdChecking"],
        UpdateState.UpToDate => L["UpdUpToDate"],
        UpdateState.Available => L.Format("UpdAvailable", _info!.Version.ToString(3)),
        UpdateState.Downloading => L.Format("UpdDownloading", (int)Math.Round(_progress * 100)),
        UpdateState.Failed => L["UpdFailed"],
        _ => L["UpdCheck"]
    };

    public string Tooltip => _state switch
    {
        UpdateState.Available => L.Format("UpdAvailableTip", Current.ToString(3), _info!.Version.ToString(3)),
        UpdateState.Failed => L.Format("UpdFailedTip", _error),
        _ => L.Format("UpdCurrentTip", Current.ToString(3))
    };

    /// <summary>Silent check after start: only a found update is shown; errors and "up to date" leave the button as is.</summary>
    public Task CheckOnStartAsync() => CheckAsync(manual: false);

    public async Task CheckAsync(bool manual)
    {
        if (Busy) return;
        State = UpdateState.Checking;
        try
        {
            _info = await _checker.CheckAsync(Current, CancellationToken.None);
            State = _info != null ? UpdateState.Available : manual ? UpdateState.UpToDate : UpdateState.Idle;
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            State = manual ? UpdateState.Failed : UpdateState.Idle;
        }
    }

    public async Task ApplyAsync()
    {
        if (_info == null || Busy) return;
        var exe = _exePath();
        // Only a published nextwin exe replaces itself (not "dotnet NextWin.dll" or a test host).
        if (exe == null || !string.Equals(Path.GetFileName(exe), UpdateChecker.AssetName, StringComparison.OrdinalIgnoreCase))
        {
            _error = L["UpdNotExe"];
            State = UpdateState.Failed;
            return;
        }
        State = UpdateState.Downloading;
        Progress = 0;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "nextwin-update");
            var progress = new Progress<double>(p => Progress = p);
            var file = await _checker.DownloadAsync(_info, folder, progress, CancellationToken.None);
            ExeSwap.Replace(exe, file);
            _restart(exe);
        }
        catch (Exception ex)
        {
            _error = ex.Message == "sha256-mismatch" ? L["UpdHashMismatch"] : ex.Message;
            State = UpdateState.Failed;
        }
    }
}
