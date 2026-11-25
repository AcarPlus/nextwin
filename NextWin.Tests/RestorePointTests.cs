using NextWin.Core.Registry;
using NextWin.Core.Restore;
using NextWin.Core.Shell;

namespace NextWin.Tests;

/// <summary>
/// Restore point decisions. A fake System Restore answers every question, so no restore point is ever created and
/// no PowerShell is started.
/// </summary>
public class RestorePointTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FakeRestore : ISystemRestore
    {
        public ProtectionState Protection = ProtectionState.On;
        public int Frequency = 1440;
        public DateTime? Last;
        public CreateResult Result = new(CreateOutcome.Created);
        /// <summary>What GetLast returns after a successful create (null = "now").</summary>
        public DateTime? LastAfterCreate;
        public int Creates;
        public List<string> Descriptions { get; } = new();

        public ProtectionState GetProtection() => Protection;
        public int FrequencyMinutes => Frequency;
        public Task<DateTime?> GetLastPointUtcAsync(CancellationToken ct) => Task.FromResult(Last);
        public Task<CreateResult> CreateAsync(string description, CancellationToken ct)
        {
            Creates++;
            Descriptions.Add(description);
            if (Result.Outcome == CreateOutcome.Created) Last = LastAfterCreate ?? Now;
            return Task.FromResult(Result);
        }
    }

    private sealed class Asker
    {
        public bool Answer = true;
        public List<RestorePrompt> Prompts { get; } = new();
        public Task<bool> Ask(RestorePrompt p) { Prompts.Add(p); return Task.FromResult(Answer); }
    }

    private static (RestorePointGuard Guard, FakeRestore Sr, Asker Ask) New(bool enabled = true)
    {
        var sr = new FakeRestore();
        return (new RestorePointGuard(sr, () => enabled, () => Now), sr, new Asker());
    }

    // ---- policy ----

    [Theory]
    [InlineData(false, false, ProtectionState.On, null, RestoreDecision.Disabled)]
    [InlineData(true, true, ProtectionState.On, null, RestoreDecision.AlreadyThisSession)]
    [InlineData(true, false, ProtectionState.Off, null, RestoreDecision.ProtectionOff)]
    [InlineData(true, false, ProtectionState.On, 3.0, RestoreDecision.RecentExists)]
    [InlineData(true, false, ProtectionState.On, 30.0, RestoreDecision.Create)]
    [InlineData(true, false, ProtectionState.Unknown, null, RestoreDecision.Create)]
    [InlineData(true, false, ProtectionState.On, -2.0, RestoreDecision.Create)] // point "in the future": clock changed
    public void Policy_decides(bool enabled, bool covered, ProtectionState prot, double? hoursAgo, RestoreDecision expected)
    {
        DateTime? last = hoursAgo is double h ? Now.AddHours(-h) : null;
        Assert.Equal(expected, RestorePointPolicy.Decide(enabled, covered, prot, last, Now, 1440));
    }

    [Fact]
    public void Policy_frequency_zero_means_no_limit()
    {
        Assert.Equal(RestoreDecision.Create,
            RestorePointPolicy.Decide(true, false, ProtectionState.On, Now.AddMinutes(-1), Now, 0));
    }

    // ---- guard ----

    [Fact]
    public async Task Creates_once_per_session()
    {
        var (g, sr, ask) = New();
        var r1 = await g.EnsureAsync("nextwin: Ayarlar", ask.Ask, CancellationToken.None);
        var r2 = await g.EnsureAsync("nextwin: Ayarlar", ask.Ask, CancellationToken.None);
        Assert.Equal(GuardOutcome.Created, r1.Outcome);
        Assert.Equal(GuardOutcome.NotNeeded, r2.Outcome);
        Assert.Equal(RestoreDecision.AlreadyThisSession, r2.Decision);
        Assert.Equal(1, sr.Creates);
        Assert.Empty(ask.Prompts);
        Assert.True(g.CoveredThisSession);
    }

    [Fact]
    public async Task Disabled_setting_skips_unless_forced()
    {
        var (g, sr, ask) = New(enabled: false);
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(GuardOutcome.NotNeeded, r.Outcome);
        Assert.Equal(0, sr.Creates);
        var forced = await g.EnsureAsync("x", ask.Ask, CancellationToken.None, force: true);
        Assert.Equal(GuardOutcome.Created, forced.Outcome);
        Assert.Equal(1, sr.Creates);
    }

    [Theory]
    [InlineData(true, GuardOutcome.ContinuedWithout)]
    [InlineData(false, GuardOutcome.Aborted)]
    public async Task Protection_off_asks_and_never_calls_create(bool answer, GuardOutcome expected)
    {
        var (g, sr, ask) = New();
        sr.Protection = ProtectionState.Off;
        ask.Answer = answer;
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(expected, r.Outcome);
        Assert.Equal(answer, r.Proceed);
        Assert.Equal(PromptKind.ProtectionOff, Assert.Single(ask.Prompts).Kind);
        Assert.Equal(0, sr.Creates);
    }

    [Fact]
    public async Task Recent_point_asks_with_its_time_and_continuing_covers_the_session()
    {
        var (g, sr, ask) = New();
        sr.Last = Now.AddHours(-5);
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(GuardOutcome.ContinuedWithout, r.Outcome);
        var p = Assert.Single(ask.Prompts);
        Assert.Equal(PromptKind.RecentExists, p.Kind);
        Assert.Equal(Now.AddHours(-5), p.LastPointUtc);
        Assert.Equal(0, sr.Creates);

        // The next change in the same session does not ask again.
        var r2 = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(GuardOutcome.NotNeeded, r2.Outcome);
        Assert.Single(ask.Prompts);
    }

    [Fact]
    public async Task Aborting_does_not_cover_the_session()
    {
        var (g, sr, ask) = New();
        sr.Last = Now.AddHours(-1);
        ask.Answer = false;
        Assert.Equal(GuardOutcome.Aborted, (await g.EnsureAsync("x", ask.Ask, CancellationToken.None)).Outcome);
        Assert.False(g.CoveredThisSession);
        Assert.Equal(GuardOutcome.Aborted, (await g.EnsureAsync("x", ask.Ask, CancellationToken.None)).Outcome);
        Assert.Equal(2, ask.Prompts.Count); // asked again: nothing was decided for the session
    }

    [Fact]
    public async Task Failure_asks_with_the_error()
    {
        var (g, sr, ask) = New();
        sr.Result = new CreateResult(CreateOutcome.Failed, "access denied");
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(GuardOutcome.ContinuedWithout, r.Outcome);
        var p = Assert.Single(ask.Prompts);
        Assert.Equal(PromptKind.CreateFailed, p.Kind);
        Assert.Equal("access denied", p.Detail);
    }

    [Fact]
    public async Task Windows_skipping_the_point_is_detected_and_asked()
    {
        var (g, sr, ask) = New();
        sr.Result = new CreateResult(CreateOutcome.SkippedByWindows, "already one");
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(PromptKind.RecentExists, Assert.Single(ask.Prompts).Kind);
        Assert.Equal(GuardOutcome.ContinuedWithout, r.Outcome);
    }

    [Fact]
    public async Task Reported_success_without_a_newer_point_counts_as_skipped()
    {
        var (g, sr, ask) = New();
        sr.Frequency = 0; // the old point does not block by our own rule
        sr.Last = Now.AddDays(-3);
        sr.LastAfterCreate = Now.AddDays(-3); // ...but Windows did not make a new one
        var r = await g.EnsureAsync("x", ask.Ask, CancellationToken.None);
        Assert.Equal(PromptKind.RecentExists, Assert.Single(ask.Prompts).Kind);
        Assert.NotEqual(GuardOutcome.Created, r.Outcome);
    }

    [Fact]
    public async Task Description_is_cleaned()
    {
        var (g, sr, ask) = New();
        await g.EnsureAsync("nextwin: Ayarlar'ı uygula \"; rm", ask.Ask, CancellationToken.None);
        Assert.Equal("nextwin: Ayarlar uygula  rm", Assert.Single(sr.Descriptions));
        Assert.Equal("nextwin", RestorePointGuard.CleanDescription("çğü"));
    }

    // ---- real implementation, with fakes underneath ----

    [Fact]
    public void Protection_and_frequency_come_from_the_registry()
    {
        var reg = new MemoryRegistryStore();
        var sr = new WindowsSystemRestore(reg, new FakeProcessRunner((_, _, _) => 0));
        Assert.Equal(ProtectionState.Unknown, sr.GetProtection());
        Assert.Equal(1440, sr.FrequencyMinutes);

        reg.Set(RegHive.LocalMachine, WindowsSystemRestore.Key, "RPSessionInterval", RegValue.DWord(1));
        reg.Set(RegHive.LocalMachine, WindowsSystemRestore.Key, "SystemRestorePointCreationFrequency", RegValue.DWord(0));
        Assert.Equal(ProtectionState.On, sr.GetProtection());
        Assert.Equal(0, sr.FrequencyMinutes);

        reg.Set(RegHive.LocalMachine, WindowsSystemRestore.Key, "RPSessionInterval", RegValue.DWord(0));
        Assert.Equal(ProtectionState.Off, sr.GetProtection());

        reg.Set(RegHive.LocalMachine, WindowsSystemRestore.Key, "RPSessionInterval", RegValue.DWord(1));
        reg.Set(RegHive.LocalMachine, WindowsSystemRestore.PolicyKey, "DisableSR", RegValue.DWord(1));
        Assert.Equal(ProtectionState.Off, sr.GetProtection());
    }

    [Fact]
    public async Task Create_runs_checkpoint_computer_through_encoded_powershell()
    {
        var runner = new FakeProcessRunner((_, _, on) => { on("WARNING: x"); on("NEXTWIN:OK"); return 0; });
        var sr = new WindowsSystemRestore(new MemoryRegistryStore(), runner);
        var r = await sr.CreateAsync("nextwin: test", CancellationToken.None);
        Assert.Equal(CreateOutcome.Created, r.Outcome);
        var call = Assert.Single(runner.Calls);
        Assert.StartsWith("powershell ", call);
        var script = PowerShell.Decode(call)!;
        Assert.Contains("Checkpoint-Computer -Description 'nextwin: test'", script);
        Assert.Contains("MODIFY_SETTINGS", script);
    }

    [Fact]
    public async Task Last_point_is_read_from_the_marker_line()
    {
        var runner = new FakeProcessRunner((_, _, on) => { on("NEXTWIN:LAST 20261125103000.000000+180"); return 0; });
        var sr = new WindowsSystemRestore(new MemoryRegistryStore(), runner);
        Assert.Equal(new DateTime(2026, 11, 25, 7, 30, 0, DateTimeKind.Utc), await sr.GetLastPointUtcAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(new[] { "NEXTWIN:OK" }, 0, CreateOutcome.Created)]
    [InlineData(new[] { "NEXTWIN:SKIPPED A new system restore point cannot be created" }, 0, CreateOutcome.SkippedByWindows)]
    [InlineData(new[] { "NEXTWIN:ERR Erişim engellendi" }, 1, CreateOutcome.Failed)]
    [InlineData(new[] { "garbage" }, 5, CreateOutcome.Failed)]
    [InlineData(new[] { "NEXTWIN:OK" }, 1, CreateOutcome.Failed)]
    public void Create_output_is_parsed(string[] lines, int code, CreateOutcome expected)
    {
        Assert.Equal(expected, RestoreOutput.ParseCreate(lines, code).Outcome);
    }

    [Theory]
    [InlineData("20261125103000.000000-000", 2026, 11, 25, 10, 30)]
    [InlineData("20261125103000.123456+060", 2026, 11, 25, 9, 30)]
    [InlineData("20261125013000.000000-120", 2026, 11, 25, 3, 30)]
    public void Wmi_dates_are_converted_to_utc(string s, int y, int mo, int d, int h, int mi)
    {
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc), RestoreOutput.ParseWmiDate(s));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData("2026")]
    public void Bad_wmi_dates_are_null(string s) => Assert.Null(RestoreOutput.ParseWmiDate(s));

    [Fact]
    public void No_marker_means_no_last_point() => Assert.Null(RestoreOutput.ParseLast(new[] { "NEXTWIN:NONE" }));
}
