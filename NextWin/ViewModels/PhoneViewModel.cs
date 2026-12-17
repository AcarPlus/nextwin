using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Windows.Input;
using NextWin.Core.Apps;
using NextWin.Core.Backup;
using NextWin.Core.Phone;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>What the phone backup remembers between runs.</summary>
public sealed class PhoneOptions
{
    /// <summary>The folder the gallery goes to; empty = not chosen yet.</summary>
    public string Target { get; set; } = "";
    /// <summary>Folders whose pictures count as backed up already.</summary>
    public List<string> AlsoIn { get; set; } = new();
}

/// <summary>
/// My apps › Phone: shows a QR code, waits for the nextwin phone app and writes the gallery to a folder. The port is open
/// only between Start and Stop; with administrator rights the firewall lets the local network in for just that time.
/// </summary>
public sealed class PhoneViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private readonly PhoneOptions _options;
    private readonly Action<PhoneOptions> _save;
    private readonly IUiDialogs? _dialogs;
    private readonly Action<Action> _post;
    private readonly IProcessRunner _runner;
    private readonly bool _elevated;
    private PhoneServer? _server;
    private PhoneStatus? _status;
    private Timer? _timer;
    private string _link = "";
    private bool _busy, _flushed, _firewallOpen;
    private Func<string>? _message;
    private bool _messageIsError;

    public PhoneViewModel(PhoneOptions options, IProcessRunner runner, bool elevated, Action<PhoneOptions>? save = null,
        IUiDialogs? dialogs = null, Action<Action>? post = null)
    {
        _options = options;
        _runner = runner;
        _elevated = elevated;
        _save = save ?? (_ => { });
        _dialogs = dialogs;
        _post = post ?? (a => a());
        RebuildFolders();
        PickTargetCommand = new RelayCommand(_ => PickTarget(), _ => CanChange);
        AddFolderCommand = new RelayCommand(_ => AddFolder(), _ => CanChange);
        StartCommand = new RelayCommand(async _ => await StartAsync(), _ => CanChange);
        StopCommand = new RelayCommand(async _ => await StopAsync(), _ => IsOpen && !_busy);
        OpenTargetCommand = new RelayCommand(_ => OpenFolder?.Invoke(_options.Target), _ => HasTarget && Directory.Exists(_options.Target));
        L.CultureChanged += () => Raise(string.Empty);
    }

    /// <summary>The address to listen on and the addresses the QR code names; tests stay on this PC.</summary>
    public IPAddress ListenOn { get; set; } = IPAddress.Any;
    public Func<IReadOnlyList<string>> Addresses { get; set; } = PhoneServer.LocalAddresses;
    public Func<string, bool> FlushDisk { get; set; } = BackupCopier.FlushDisk;
    public Action<string>? OpenFolder { get; set; }

    public ICommand PickTargetCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand OpenTargetCommand { get; }

    // ---- folders ----
    public bool HasTarget => _options.Target.Length > 0;
    public string TargetText => HasTarget ? _options.Target : L["PhNoTarget"];
    public ObservableCollection<BackupFolderRow> AlsoIn { get; } = new();

    private bool PickTarget()
    {
        if (_dialogs?.PickFolder(_options.Target) is not { Length: > 0 } picked) return false;
        // Not strewn over the root of a drive.
        _options.Target = Path.GetPathRoot(picked) == picked ? Path.Combine(picked, L["PhFolderName"]) : picked;
        _save(_options);
        SetMessage(null);
        Raise(nameof(HasTarget)); Raise(nameof(TargetText));
        return true;
    }

    private void AddFolder()
    {
        foreach (var p in _dialogs?.PickFolders("") ?? Array.Empty<string>())
            if (!_options.AlsoIn.Contains(p, StringComparer.OrdinalIgnoreCase)) _options.AlsoIn.Add(p);
        _save(_options);
        RebuildFolders();
    }

    private void RebuildFolders()
    {
        AlsoIn.Clear();
        foreach (var p in _options.AlsoIn)
            AlsoIn.Add(new BackupFolderRow(new BackupFolder(p, ""), new RelayCommand(_ =>
            {
                _options.AlsoIn.Remove(p);
                _save(_options);
                RebuildFolders();
            }, _ => CanChange)));
    }

    // ---- session ----
    public bool IsOpen => _server != null;
    public bool CanChange => !IsOpen && !_busy;
    public bool IsCopying => _status?.Phase == PhonePhase.Copying;
    public string Link => _link;
    private bool PhoneSeen => _status is { } s && (s.Connected || s.Phase != PhonePhase.Waiting);
    public bool ShowIntro => !IsOpen;
    public bool ShowCode => IsOpen && !PhoneSeen;
    public bool ShowPhone => IsOpen && PhoneSeen;
    public bool IsDone => _status?.Phase == PhonePhase.Done;

    public async Task StartAsync()
    {
        if (!CanChange || (!HasTarget && !PickTarget())) return;
        SetBusy(true);
        SetMessage(null);
        _flushed = false;
        try
        {
            var addresses = Addresses();
            if (addresses.Count == 0) { SetMessage(() => L["PhNoNetwork"], true); return; }
            var target = _options.Target;
            // The firewall rule names the port, so the port comes first; another program may grab it in between.
            for (int attempt = 1; _server == null; attempt++)
            {
                int port = FreePort();
                _firewallOpen = _elevated && await PhoneFirewall.OpenAsync(_runner, port, Environment.ProcessPath);
                var server = new PhoneServer(new PhoneStore(target, _options.AlsoIn.ToList(), L["PhVideoFolder"]), Environment.MachineName);
                try
                {
                    await Task.Run(() => server.Start(ListenOn, port));
                    _server = server;
                }
                catch (SocketException) when (attempt < 4) { await server.DisposeAsync(); }
                catch (Exception) { await server.DisposeAsync(); throw; }
            }
            _link = _server.Link(addresses);
            _status = _server.Status;
            _server.Changed += OnChanged;
            _timer = new Timer(_ => OnChanged(), null, 250, 250);
            if (!_firewallOpen && ListenOn.Equals(IPAddress.Any)) SetMessage(() => L["PhFirewallAsk"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or ArgumentException or NotSupportedException
                                      or System.Security.Cryptography.CryptographicException)
        {
            var m = e.Message;
            SetMessage(() => L.Format("PhStartFailed", m), true);
            await CloseFirewallAsync();
        }
        finally
        {
            SetBusy(false);
            RaiseSession();
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public async Task StopAsync()
    {
        if (_server is not { } server || _busy) return;
        SetBusy(true);
        try { await CloseAsync(server); }
        finally
        {
            _server = null;
            _link = "";
            var last = _status;
            _status = null;
            if (last is { Saved: > 0 }) SetMessage(() => L.Format("PhStopped", last.Saved.ToString("N0", L.Culture), BackupViewModel.SizeText(last.Bytes)));
            else SetMessage(null);
            SetBusy(false);
            RaiseSession();
        }
    }

    private async Task CloseAsync(PhoneServer server)
    {
        server.Changed -= OnChanged;
        _timer?.Dispose();
        _timer = null;
        await Task.Run(async () => await server.DisposeAsync());
        await CloseFirewallAsync();
    }

    /// <summary>The window closes: ends the session and takes the firewall rule away without touching the UI thread.</summary>
    public void Shutdown()
    {
        if (_server is not { } server) return;
        _server = null;
        try { Task.Run(() => CloseAsync(server)).Wait(TimeSpan.FromSeconds(8)); }
        catch (AggregateException) { }
    }

    private async Task CloseFirewallAsync()
    {
        if (!_firewallOpen) return;
        _firewallOpen = false;
        await PhoneFirewall.CloseAsync(_runner);
    }

    private void OnChanged() => _post(Refresh);

    /// <summary>Reads the session's numbers (4 times a second and at every change).</summary>
    public void Refresh()
    {
        if (_server is not { } server) return;
        var before = _status;
        _status = server.Status;
        if (_status.Phase == PhonePhase.Copying) KeepAwake.Touch();
        if (_status.Phase is PhonePhase.Done or PhonePhase.Cancelled && before?.Phase == PhonePhase.Copying) _ = FlushAsync();
        if (before != _status) RaiseSession();
    }

    private async Task FlushAsync()
    {
        var target = _options.Target;
        _flushed = await Task.Run(() => FlushDisk(target));
        _post(RaiseSession);
    }

    private void SetBusy(bool busy) { _busy = busy; RaiseSession(); }

    private void RaiseSession()
    {
        foreach (var n in new[] { nameof(IsOpen), nameof(CanChange), nameof(IsCopying), nameof(Link), nameof(ShowIntro), nameof(ShowCode), nameof(ShowPhone),
                     nameof(IsDone), nameof(Percent), nameof(PercentText), nameof(Title), nameof(Detail), nameof(CurrentText), nameof(StopText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- texts ----
    public double Percent => _status switch
    {
        { Phase: PhonePhase.Done } => 100,
        { NeedBytes: > 0 } s => Math.Min(100, s.Bytes * 100.0 / s.NeedBytes),
        _ => 0
    };
    public string PercentText => ((int)Percent).ToString(L.Culture);
    private static string N(int n) => n.ToString("N0", L.Culture);

    public string Title => _status switch
    {
        null => "",
        { Phase: PhonePhase.Done, Failed: > 0 } s => L.Format("PhDoneFailed", N(s.Failed)),
        { Phase: PhonePhase.Done, Need: 0 } => L["PhUpToDate"],
        { Phase: PhonePhase.Done } => L["PhDone"],
        { Phase: PhonePhase.Cancelled } => L["PhCancelled"],
        { DiskFull: true } => L["PhDiskFull"],
        { Connected: false } => L["PhLost"],
        { Phase: PhonePhase.Listing } => L["PhListing"],
        { Phase: PhonePhase.Planned } => L["PhPlanned"],
        { Phase: PhonePhase.Copying } => L["PhCopying"],
        _ => L["PhConnected"]
    };

    public string Detail
    {
        get
        {
            if (_status is not { } s) return "";
            var device = s.Device.Length > 0 ? s.Device : L["PhPhone"];
            switch (s.Phase)
            {
                case PhonePhase.Waiting: return device;
                case PhonePhase.Listing: return L.Format("PhListed", device, N(s.Listed));
                case PhonePhase.Planned: return L.Format("PhPlan", device, N(s.Need), BackupViewModel.SizeText(s.NeedBytes), N(s.Have));
                case PhonePhase.Copying:
                    var speed = s.Elapsed.TotalSeconds > 1 ? s.Bytes / s.Elapsed.TotalSeconds : 0;
                    var text = L.Format("BkProgress", N(s.Saved), N(s.Need), BackupViewModel.SizeText(s.Bytes), BackupViewModel.SizeText(s.NeedBytes), BackupViewModel.SizeText((long)speed));
                    return s.Elapsed.TotalSeconds > 5 && speed > 0
                        ? text + "  ·  " + BackupViewModel.LeftText(TimeSpan.FromSeconds(Math.Max(0, s.NeedBytes - s.Bytes) / speed)) : text;
                default:
                    return L.Format("PhSaved", N(s.Saved), BackupViewModel.SizeText(s.Bytes)) + (_flushed ? " " + L["BkDoneFlushed"] : "");
            }
        }
    }

    public string CurrentText => IsCopying ? _status!.Current : "";
    public string StopText => L[IsCopying ? "BkStop" : "PhClose"];

    public string Message => _message?.Invoke() ?? "";
    public bool HasMessage => _message != null;
    public bool MessageIsError => _messageIsError;
    private void SetMessage(Func<string>? message, bool error = false)
    {
        _message = message;
        _messageIsError = error;
        Raise(nameof(Message)); Raise(nameof(HasMessage)); Raise(nameof(MessageIsError));
    }
}
