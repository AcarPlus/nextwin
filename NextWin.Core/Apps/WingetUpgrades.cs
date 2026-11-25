using System.Text;

namespace NextWin.Core.Apps;

/// <summary>One row of "winget upgrade".</summary>
/// <param name="ExplicitOnly">From winget's second table: packages that only upgrade when named explicitly (they are left
/// out of "upgrade --all"; nextwin always names the id, so they work, but are not ticked by default).</param>
public sealed record UpgradeRow(string Name, string Id, string Version, string Available, string? Source, bool ExplicitOnly = false)
{
    /// <summary>winget shortens long ids with "…" when the table is too narrow; such an id cannot be used.</summary>
    public bool IdTruncated => Id.EndsWith('…') || Id.EndsWith("...", StringComparison.Ordinal);
    public bool CanUpgrade => !IdTruncated && AppRules.IsSafePackageId(Id);
}

public static class WingetUpgrades
{
    public const string ListArgs = "upgrade --accept-source-agreements --disable-interactivity";

    /// <summary>
    /// Parses the table(s) printed by "winget upgrade". Columns come from each header row (the line above the dashes),
    /// so any language works; rows end at the first blank or non-matching line (the "N upgrades available" footer).
    /// </summary>
    public static List<UpgradeRow> Parse(string text)
    {
        var rows = new List<UpgradeRow>();
        // Progress spinners are redrawn with '\r': keep only what was drawn last on each line.
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Select(l => { int r = l.LastIndexOf('\r'); return (r >= 0 ? l[(r + 1)..] : l).TrimEnd(); }).ToList();

        int table = 0;
        for (int i = 1; i < lines.Count; i++)
        {
            if (!IsDashes(lines[i])) continue;
            var cols = Columns(lines[i - 1]);
            if (cols.Count < 4) continue;
            bool hasSource = cols.Count >= 5;
            for (int j = i + 1; j < lines.Count; j++)
            {
                var l = lines[j];
                if (l.Length == 0 || IsDashes(l) || l.Length <= cols[3]) break;
                var name = Cell(l, cols, 0);
                var id = Cell(l, cols, 1);
                var version = Cell(l, cols, 2);
                var available = Cell(l, cols, 3);
                var source = hasSource ? Cell(l, cols, 4) : "";
                if (name.Length == 0 || id.Length == 0 || id.Contains(' ') || available.Length == 0 || available.Contains(' ')) break;
                if (hasSource && source.Contains(' ')) break;
                rows.Add(new UpgradeRow(name, id, version, available, source.Length == 0 ? null : source, table > 0));
            }
            table++;
        }
        // The same id twice (both tables) is kept once.
        return rows.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    private static bool IsDashes(string l) => l.Length >= 10 && l.All(c => c == '-');

    private static List<int> Columns(string header)
    {
        var cols = new List<int>();
        for (int i = 0; i < header.Length; i++)
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) cols.Add(i);
        return cols;
    }

    private static string Cell(string line, List<int> cols, int i)
    {
        int start = cols[i];
        if (start >= line.Length) return "";
        int end = i + 1 < cols.Count ? Math.Min(cols[i + 1], line.Length) : line.Length;
        return line[start..end].Trim();
    }

    /// <summary>One "winget upgrade --id X --exact" per selected, usable row. The source is passed only when it is a known one.</summary>
    public static List<RestoreStep> Plan(IEnumerable<UpgradeRow> rows) =>
        rows.Where(r => r.CanUpgrade)
            .Select(r =>
            {
                var app = new AppEntry
                {
                    Name = r.Name, PackageId = r.Id, Version = r.Version,
                    Source = r.Source == "msstore" ? AppSource.Store : AppSource.Winget
                };
                var src = r.Source is "winget" or "msstore" ? $" --source {r.Source}" : "";
                return new RestoreStep(app, "winget",
                    $"upgrade --id {r.Id} --exact{src} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity");
            })
            .ToList();

    /// <summary>Runs the read-only "winget upgrade" listing.</summary>
    public static async Task<List<UpgradeRow>> ScanAsync(IProcessRunner runner, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await runner.RunAsync("winget", ListArgs, l => { lock (sb) sb.AppendLine(l); }, ct);
        return Parse(sb.ToString());
    }
}
