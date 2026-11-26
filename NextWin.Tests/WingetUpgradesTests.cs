using NextWin.Core.Apps;

namespace NextWin.Tests;

/// <summary>"winget upgrade" output parsing (made-up packages) and the upgrade commands; winget never runs.</summary>
public class WingetUpgradesTests
{
    private const string English =
        "   - \r   \\ \r" +
        "Name                       Id                       Version      Available    Source\n" +
        "-------------------------------------------------------------------------------------\n" +
        "Alpha Editor               Alpha.Editor             1.2.0        1.3.1        winget\n" +
        "Beta Player (x64)          Beta.Player              24.08        26.01        winget\n" +
        "Store Thing                9NSTORETHING1            3.0.0.0      3.1.0.0      msstore\n" +
        "Very Long Package Name Th… VeryLongPublisher.Very…  2.0          2.1          winget\n" +
        "4 upgrades available.\n" +
        "\n" +
        "The following packages have an upgrade available, but require explicit targeting for upgrade:\n" +
        "Name           Id                Version Available Source\n" +
        "---------------------------------------------------------\n" +
        "Chat App       Vendor.ChatApp    1.0.5   1.0.9     winget\n" +
        "\n" +
        "2 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results.\n";

    private const string Turkish =
        "Ad                 Kimlik             Sürüm   Kullanılabilir Kaynak\n" +
        "-------------------------------------------------------------------\n" +
        "Gamma Araç         Gamma.Tool         5.1     5.2            winget\n" +
        "Delta Ofis Paketi  Delta.Office       < 16.0  16.0.1         winget\n" +
        "2 yükseltme kullanılabilir.\n";

    [Fact]
    public void English_output_with_both_tables()
    {
        var rows = WingetUpgrades.Parse(English);
        Assert.Equal(new[] { "Alpha.Editor", "Beta.Player", "9NSTORETHING1", "VeryLongPublisher.Very…", "Vendor.ChatApp" },
            rows.Select(r => r.Id));
        var alpha = rows[0];
        Assert.Equal("Alpha Editor", alpha.Name);
        Assert.Equal("1.2.0", alpha.Version);
        Assert.Equal("1.3.1", alpha.Available);
        Assert.Equal("winget", alpha.Source);
        Assert.False(alpha.ExplicitOnly);
        Assert.Equal("msstore", rows[2].Source);
        Assert.True(rows[3].IdTruncated);
        Assert.False(rows[3].CanUpgrade);
        Assert.True(rows[4].ExplicitOnly);
        Assert.True(rows[4].CanUpgrade);
    }

    [Fact]
    public void Turkish_output_and_version_with_space()
    {
        var rows = WingetUpgrades.Parse(Turkish);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Gamma Araç", rows[0].Name);
        Assert.Equal("< 16.0", rows[1].Version);
        Assert.Equal("16.0.1", rows[1].Available);
    }

    [Theory]
    [InlineData("No installed package found matching input criteria.")]
    [InlineData("Kullanılabilir yükseltme bulunamadı.")]
    [InlineData("")]
    [InlineData("Name Id\n----------\n")]
    public void Nothing_to_upgrade(string text) => Assert.Empty(WingetUpgrades.Parse(text));

    [Fact]
    public void Table_without_source_column()
    {
        const string text =
            "Name        Id            Version  Available\n" +
            "--------------------------------------------\n" +
            "Alpha       Alpha.App     1.0      2.0\n";
        var row = Assert.Single(WingetUpgrades.Parse(text));
        Assert.Null(row.Source);
        Assert.Equal("2.0", row.Available);
    }

    [Fact]
    public void Plan_upgrades_by_exact_id_and_skips_unusable_ids()
    {
        var rows = WingetUpgrades.Parse(English);
        var steps = WingetUpgrades.Plan(rows);
        Assert.Equal(4, steps.Count); // the truncated id is left out
        Assert.Equal("upgrade --id Alpha.Editor --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            steps[0].Args);
        Assert.Contains("--source msstore", steps[2].Args);
        Assert.Equal(AppSource.Store, steps[2].App.Source);
        Assert.All(steps, s => Assert.Equal("winget", s.File));
    }

    [Fact]
    public void Unknown_source_is_not_passed_and_unsafe_ids_are_refused()
    {
        var steps = WingetUpgrades.Plan(new[]
        {
            new UpgradeRow("A", "Alpha.App", "1", "2", "company-repo"),
            new UpgradeRow("B", "x&calc", "1", "2", "winget"),
        });
        var s = Assert.Single(steps);
        Assert.DoesNotContain("--source", s.Args);
    }

    [Fact]
    public async Task Scan_runs_the_read_only_listing()
    {
        var runner = new FakeProcessRunner((_, _, on) => { foreach (var l in Turkish.Split('\n')) on(l); return 0; });
        var rows = await WingetUpgrades.ScanAsync(runner, CancellationToken.None);
        Assert.Equal(2, rows.Count);
        Assert.Equal("winget " + WingetUpgrades.ListArgs, Assert.Single(runner.Calls));
        Assert.DoesNotContain("--all", runner.Calls[0]);
    }

    [Theory]
    [InlineData(0, RestoreStatus.Installed)]
    [InlineData(RestorePlanner.NoApplicableUpgrade, RestoreStatus.AlreadyInstalled)]
    [InlineData(1, RestoreStatus.Failed)]
    public void Exit_codes(int code, RestoreStatus expected) => Assert.Equal(expected, RestorePlanner.Interpret(code));
}
