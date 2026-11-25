using System.Diagnostics;
using System.Text;
using NextWin.Core.Registry;

namespace NextWin.Core.Apps;

/// <summary>Runs an external program and streams its output; swapped for a fake in tests.</summary>
public interface IProcessRunner
{
    Task<int> RunAsync(string file, string args, Action<string> onLine, CancellationToken ct);
}

public sealed class ProcessRunner : IProcessRunner
{
    private readonly Encoding _encoding;

    /// <param name="encoding">How the program writes its output: UTF-8 (winget, PowerShell scripts that switch to UTF-8) by
    /// default; console tools such as pnputil and DISM write the OEM code page.</param>
    public ProcessRunner(Encoding? encoding = null) => _encoding = encoding ?? new UTF8Encoding(false);

    public async Task<int> RunAsync(string file, string args, Action<string> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = _encoding, StandardErrorEncoding = _encoding
        };
        using var p = new Process { StartInfo = psi };
        p.Start();
        try { p.StandardInput.Close(); } catch { /* already exited */ }
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { /* gone */ } });
        var pumps = Task.WhenAll(Pump(p.StandardOutput, onLine), Pump(p.StandardError, onLine));
        await p.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAny(pumps, Task.Delay(5000));
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }

    private static async Task Pump(StreamReader r, Action<string> onLine)
    {
        string? line;
        while ((line = await r.ReadLineAsync()) != null) onLine(line);
    }
}

public sealed record ScanResult(List<AppEntry> Apps, bool UsedWinget, string? Warning);

/// <summary>Finds installed apps: winget (list + export) when available, the registry always.</summary>
public sealed class AppScanner
{
    private readonly IProcessRunner _runner;
    private readonly IRegistryStore _reg;

    public AppScanner(IProcessRunner runner, IRegistryStore reg) { _runner = runner; _reg = reg; }

    public async Task<ScanResult> ScanAsync(bool wingetAvailable, string tempDir, CancellationToken ct)
    {
        var uninstall = await Task.Run(() => UninstallScanner.Scan(_reg), ct);
        if (!wingetAvailable) return new ScanResult(AppMerger.Merge(null, null, uninstall), false, "winget-missing");

        List<WingetListRow>? rows = null;
        List<ExportPackage>? export = null;
        string? warning = null;
        try
        {
            var sb = new StringBuilder();
            int code = await _runner.RunAsync("winget", "list --accept-source-agreements --disable-interactivity",
                l => sb.AppendLine(l), ct);
            rows = WingetParsers.ParseList(sb.ToString());
            if (rows.Count == 0) { rows = null; warning = $"winget-list-{code}"; }

            Directory.CreateDirectory(tempDir);
            var file = Path.Combine(tempDir, $"winget-export-{Guid.NewGuid():N}.json");
            try
            {
                await _runner.RunAsync("winget", $"export -o \"{file}\" --accept-source-agreements --disable-interactivity", _ => { }, ct);
                if (File.Exists(file)) export = WingetParsers.ParseExport(await File.ReadAllTextAsync(file, ct));
            }
            finally { try { File.Delete(file); } catch { /* temp file */ } }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { warning = ex.Message; }

        return new ScanResult(AppMerger.Merge(rows, export, uninstall), rows != null || export != null, warning);
    }
}

public enum RestoreStatus { Pending, Running, Installed, AlreadyInstalled, Failed, Cancelled, Skipped }

public sealed record RestoreStep(AppEntry App, string File, string Args)
{
    public string CommandLine => $"{File} {Args}";
}

public static class RestorePlanner
{
    public const int AlreadyInstalled = unchecked((int)0x8A150061);
    public const int NoApplicableUpgrade = unchecked((int)0x8A15002B);
    public const int RebootRequired = unchecked((int)0x8A150109);

    /// <summary>One winget install per selected one-click app; manual apps are not part of the run.</summary>
    public static List<RestoreStep> Plan(IEnumerable<AppEntry> apps) =>
        apps.Where(a => a.Selected && a.OneClick && AppRules.IsSafePackageId(a.PackageId!))
            .Select(a => new RestoreStep(a, "winget",
                $"install --id {a.PackageId} --exact --source {a.WingetSourceName} --silent " +
                "--accept-package-agreements --accept-source-agreements --disable-interactivity"))
            .ToList();

    public static RestoreStatus Interpret(int exitCode) => exitCode switch
    {
        0 or RebootRequired => RestoreStatus.Installed,
        AlreadyInstalled or NoApplicableUpgrade => RestoreStatus.AlreadyInstalled,
        _ => RestoreStatus.Failed
    };
}

/// <summary>Installs the planned apps one after another; a failure does not stop the rest.</summary>
public sealed class AppRestorer
{
    private readonly IProcessRunner _runner;
    public AppRestorer(IProcessRunner runner) => _runner = runner;

    public async Task RunAsync(IReadOnlyList<RestoreStep> steps, Action<RestoreStep, RestoreStatus, int?> onStatus,
        Action<string> onLine, CancellationToken ct)
    {
        foreach (var s in steps) onStatus(s, RestoreStatus.Pending, null);
        foreach (var s in steps)
        {
            if (ct.IsCancellationRequested) { onStatus(s, RestoreStatus.Cancelled, null); continue; }
            onStatus(s, RestoreStatus.Running, null);
            onLine($"> {s.CommandLine}");
            try
            {
                int code = await _runner.RunAsync(s.File, s.Args, onLine, ct);
                onStatus(s, RestorePlanner.Interpret(code), code);
            }
            catch (OperationCanceledException) { onStatus(s, RestoreStatus.Cancelled, null); }
            catch (Exception ex) { onLine("! " + ex.Message); onStatus(s, RestoreStatus.Failed, null); }
        }
    }
}
