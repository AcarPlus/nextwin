using System.Globalization;
using NextWin.Core.Apps;
using NextWin.Core.Registry;
using NextWin.Core.Shell;

namespace NextWin.Core.Restore;

/// <summary>Whether System Protection (System Restore) is turned on.</summary>
public enum ProtectionState { Unknown, On, Off }

public enum CreateOutcome
{
    Created,
    /// <summary>Windows accepted the call but did not make a point (one was made within the frequency limit).</summary>
    SkippedByWindows,
    Failed
}

public sealed record CreateResult(CreateOutcome Outcome, string? Detail = null);

/// <summary>System Restore as nextwin needs it; swapped for a fake in tests.</summary>
public interface ISystemRestore
{
    ProtectionState GetProtection();
    /// <summary>Minimum minutes between two restore points (Windows default 1440 = 24 hours; 0 = no limit).</summary>
    int FrequencyMinutes { get; }
    /// <summary>Creation time of the newest restore point, or null when there is none or it cannot be read.</summary>
    Task<DateTime?> GetLastPointUtcAsync(CancellationToken ct);
    Task<CreateResult> CreateAsync(string description, CancellationToken ct);
}

public enum RestoreDecision
{
    /// <summary>The automatic restore point is turned off in nextwin's settings.</summary>
    Disabled,
    /// <summary>nextwin already made (or the user already waived) a point in this session.</summary>
    AlreadyThisSession,
    ProtectionOff,
    /// <summary>A point newer than the frequency limit exists: Windows would silently skip a new one.</summary>
    RecentExists,
    Create
}

public static class RestorePointPolicy
{
    public const int DefaultFrequencyMinutes = 1440;

    public static RestoreDecision Decide(bool enabled, bool coveredThisSession, ProtectionState protection,
        DateTime? lastPointUtc, DateTime nowUtc, int frequencyMinutes)
    {
        if (!enabled) return RestoreDecision.Disabled;
        if (coveredThisSession) return RestoreDecision.AlreadyThisSession;
        if (protection == ProtectionState.Off) return RestoreDecision.ProtectionOff;
        if (frequencyMinutes > 0 && lastPointUtc is DateTime last)
        {
            var age = nowUtc - last;
            // A point "from the future" (clock changed) is ignored rather than trusted.
            if (age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(frequencyMinutes)) return RestoreDecision.RecentExists;
        }
        return RestoreDecision.Create;
    }
}

public enum PromptKind { ProtectionOff, RecentExists, CreateFailed }

/// <summary>What the user is asked when no new point can be made. The answer is "continue without a new point?".</summary>
public sealed record RestorePrompt(PromptKind Kind, DateTime? LastPointUtc, string? Detail);

public enum GuardOutcome
{
    /// <summary>A new restore point was created.</summary>
    Created,
    /// <summary>Nothing to do (turned off, or already covered in this session).</summary>
    NotNeeded,
    /// <summary>No new point, the user chose to continue.</summary>
    ContinuedWithout,
    /// <summary>No new point, the user chose to stop.</summary>
    Aborted
}

public sealed record GuardResult(GuardOutcome Outcome, RestoreDecision Decision, DateTime? LastPointUtc = null, string? Detail = null)
{
    public bool Proceed => Outcome != GuardOutcome.Aborted;
}

/// <summary>
/// Makes sure a restore point exists before nextwin changes the system: at most one per app session, never a silent
/// failure. When Windows cannot make one (System Protection off, frequency limit, error) the user decides whether to go on.
/// </summary>
public sealed class RestorePointGuard
{
    private readonly ISystemRestore _sr;
    private readonly Func<bool> _enabled;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RestorePointGuard(ISystemRestore systemRestore, Func<bool> enabled, Func<DateTime>? utcNow = null)
    {
        _sr = systemRestore;
        _enabled = enabled;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>A point was created, or the user agreed to continue without one, earlier in this session.</summary>
    public bool CoveredThisSession { get; private set; }

    /// <param name="description">Shown in Windows' restore point list (ASCII letters, digits, spaces and ":.-" are kept).</param>
    /// <param name="confirm">Asked when no new point can be made; true = continue without one.</param>
    /// <param name="force">Ignore the "automatic restore point" setting (the user explicitly asked for a point).</param>
    public async Task<GuardResult> EnsureAsync(string description, Func<RestorePrompt, Task<bool>> confirm, CancellationToken ct,
        bool force = false)
    {
        await _gate.WaitAsync(ct);
        try
        {
            bool enabled = force || _enabled();
            if (!enabled) return new GuardResult(GuardOutcome.NotNeeded, RestoreDecision.Disabled);
            if (CoveredThisSession) return new GuardResult(GuardOutcome.NotNeeded, RestoreDecision.AlreadyThisSession);

            var protection = SafeProtection();
            DateTime? last = await SafeLastAsync(ct);
            var decision = RestorePointPolicy.Decide(true, false, protection, last, _utcNow(), SafeFrequency());

            switch (decision)
            {
                case RestoreDecision.ProtectionOff:
                    return await AskAsync(confirm, new RestorePrompt(PromptKind.ProtectionOff, last, null), decision, last, null);
                case RestoreDecision.RecentExists:
                    return await AskAsync(confirm, new RestorePrompt(PromptKind.RecentExists, last, null), decision, last, null);
            }

            CreateResult r;
            try { r = await _sr.CreateAsync(CleanDescription(description), ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { r = new CreateResult(CreateOutcome.Failed, ex.Message); }

            if (r.Outcome == CreateOutcome.Created)
            {
                // Verify: Windows may report success and still skip the point (frequency limit set by policy, etc.).
                var after = await SafeLastAsync(ct);
                if (last is DateTime before && after is DateTime now && now <= before)
                    r = new CreateResult(CreateOutcome.SkippedByWindows, r.Detail);
                else
                {
                    CoveredThisSession = true;
                    return new GuardResult(GuardOutcome.Created, decision, after ?? last);
                }
            }

            var prompt = r.Outcome == CreateOutcome.SkippedByWindows
                ? new RestorePrompt(PromptKind.RecentExists, last, r.Detail)
                : new RestorePrompt(PromptKind.CreateFailed, last, r.Detail);
            return await AskAsync(confirm, prompt, decision, last, r.Detail);
        }
        finally { _gate.Release(); }
    }

    private async Task<GuardResult> AskAsync(Func<RestorePrompt, Task<bool>> confirm, RestorePrompt prompt,
        RestoreDecision decision, DateTime? last, string? detail)
    {
        if (!await confirm(prompt)) return new GuardResult(GuardOutcome.Aborted, decision, last, detail);
        // Asked once per session: further changes in this session do not ask again.
        CoveredThisSession = true;
        return new GuardResult(GuardOutcome.ContinuedWithout, decision, last, detail);
    }

    private ProtectionState SafeProtection()
    {
        try { return _sr.GetProtection(); } catch { return ProtectionState.Unknown; }
    }

    private int SafeFrequency()
    {
        try { return _sr.FrequencyMinutes; } catch { return RestorePointPolicy.DefaultFrequencyMinutes; }
    }

    private async Task<DateTime?> SafeLastAsync(CancellationToken ct)
    {
        try { return await _sr.GetLastPointUtcAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public static string CleanDescription(string s)
    {
        var chars = (s ?? "").Where(c => c < 128 && (char.IsLetterOrDigit(c) || c is ' ' or ':' or '.' or '-')).ToArray();
        var clean = new string(chars).Trim();
        if (clean.Length == 0) clean = "nextwin";
        return clean.Length > 64 ? clean[..64] : clean;
    }
}

/// <summary>
/// The real System Restore: protection state and frequency from the registry, points through Windows PowerShell
/// (Get-WmiObject SystemRestore / Checkpoint-Computer), because .NET has no built-in WMI client without extra packages.
/// </summary>
public sealed class WindowsSystemRestore : ISystemRestore
{
    internal const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    internal const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";

    private readonly IRegistryStore _reg;
    private readonly IProcessRunner _runner;

    public WindowsSystemRestore(IRegistryStore reg, IProcessRunner runner) { _reg = reg; _runner = runner; }

    public ProtectionState GetProtection()
    {
        if (Dword(PolicyKey, "DisableSR") == 1) return ProtectionState.Off;
        // 0 when protection is off on every drive, 1 when it is on somewhere.
        return Dword(Key, "RPSessionInterval") switch
        {
            0 => ProtectionState.Off,
            null => ProtectionState.Unknown,
            _ => ProtectionState.On
        };
    }

    public int FrequencyMinutes => (int)Math.Min(int.MaxValue, Dword(Key, "SystemRestorePointCreationFrequency") ?? RestorePointPolicy.DefaultFrequencyMinutes);

    private ulong? Dword(string path, string name) =>
        _reg.Get(RegHive.LocalMachine, path, name) is { Kind: RegKind.DWord } v && ulong.TryParse(v.Text, out var n) ? n : null;

    internal const string LastScript =
        "$p = Get-WmiObject -Namespace root\\default -Class SystemRestore | Sort-Object SequenceNumber | Select-Object -Last 1\n" +
        "if ($p) { 'NEXTWIN:LAST ' + $p.CreationTime } else { 'NEXTWIN:NONE' }";

    internal static string CreateScript(string description) =>
        "try {\n" +
        "  Checkpoint-Computer -Description " + PowerShell.Quote(description) +
        " -RestorePointType MODIFY_SETTINGS -WarningVariable w -WarningAction SilentlyContinue\n" +
        "  if ($w.Count -gt 0) { 'NEXTWIN:SKIPPED ' + $w[0] } else { 'NEXTWIN:OK' }\n" +
        "} catch { 'NEXTWIN:ERR ' + $_.Exception.Message; exit 1 }";

    public async Task<DateTime?> GetLastPointUtcAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        await _runner.RunAsync(PowerShell.Exe, PowerShell.Args(LastScript), l => { lock (lines) lines.Add(l); }, ct);
        return RestoreOutput.ParseLast(lines);
    }

    public async Task<CreateResult> CreateAsync(string description, CancellationToken ct)
    {
        var lines = new List<string>();
        int code = await _runner.RunAsync(PowerShell.Exe, PowerShell.Args(CreateScript(description)), l => { lock (lines) lines.Add(l); }, ct);
        return RestoreOutput.ParseCreate(lines, code);
    }
}

public static class RestoreOutput
{
    /// <summary>Reads the "NEXTWIN:LAST &lt;WMI datetime&gt;" line.</summary>
    public static DateTime? ParseLast(IEnumerable<string> lines)
    {
        var v = PowerShell.FindMarker(lines, "LAST");
        return v == null ? null : ParseWmiDate(v);
    }

    public static CreateResult ParseCreate(IReadOnlyList<string> lines, int exitCode)
    {
        if (PowerShell.FindMarker(lines, "OK") != null && exitCode == 0) return new CreateResult(CreateOutcome.Created);
        if (PowerShell.FindMarker(lines, "SKIPPED") is string w) return new CreateResult(CreateOutcome.SkippedByWindows, w);
        if (PowerShell.FindMarker(lines, "ERR") is string e) return new CreateResult(CreateOutcome.Failed, e);
        var tail = lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        return new CreateResult(CreateOutcome.Failed, tail ?? $"exit code {exitCode}");
    }

    /// <summary>
    /// WMI (CIM_DATETIME) "yyyyMMddHHmmss.ffffff+UUU" where UUU is the offset from UTC in minutes. Returns UTC.
    /// </summary>
    public static DateTime? ParseWmiDate(string s)
    {
        s = s.Trim();
        if (s.Length < 14) return null;
        if (!DateTime.TryParseExact(s[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        int offset = 0;
        if (s.Length >= 25 && (s[21] == '+' || s[21] == '-') &&
            int.TryParse(s[22..25], NumberStyles.None, CultureInfo.InvariantCulture, out var m))
            offset = s[21] == '-' ? -m : m;
        return DateTime.SpecifyKind(local.AddMinutes(-offset), DateTimeKind.Utc);
    }
}
