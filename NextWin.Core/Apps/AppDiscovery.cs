using System.Text.Json;
using NextWin.Core.Registry;

namespace NextWin.Core.Apps;

public sealed record WingetListRow(string Name, string Id, string? Version, string? Source);

public sealed record ExportPackage(string Id, string Source);

public sealed record UninstallRecord(string Name, string? Publisher, string? Version, string? Link);

public static class WingetParsers
{
    /// <summary>
    /// Parses the table printed by "winget list". Columns are located from the header row (the line above the
    /// dashes), so it works whatever language winget prints its headers in.
    /// </summary>
    public static List<WingetListRow> ParseList(string text)
    {
        var rows = new List<WingetListRow>();
        // Progress spinners are redrawn with '\r': keep only what was drawn last on each line.
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Select(l => { int r = l.LastIndexOf('\r'); return (r >= 0 ? l[(r + 1)..] : l).TrimEnd(); }).ToList();

        int dash = lines.FindIndex(l => l.Length >= 10 && l.All(c => c == '-'));
        if (dash < 1) return rows;
        var header = lines[dash - 1];
        var cols = new List<int>();
        for (int i = 0; i < header.Length; i++)
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) cols.Add(i);
        if (cols.Count < 3) return rows;

        var data = lines.Skip(dash + 1).Where(l => l.Length > cols[2]).ToList();
        int sourceCol = -1;
        if (cols.Count >= 5) sourceCol = cols.Count - 1;
        else if (cols.Count == 4)
        {
            var last = data.Select(l => Cell(l, cols, 3)).ToList();
            if (last.Any(v => v.Length > 0) && last.All(v => v.Length == 0 || IsSourceName(v))) sourceCol = 3;
        }

        foreach (var l in data)
        {
            var id = Cell(l, cols, 1);
            var name = Cell(l, cols, 0);
            if (id.Length == 0 || name.Length == 0) continue;
            var src = sourceCol >= 0 ? Cell(l, cols, sourceCol) : "";
            rows.Add(new WingetListRow(name, id, AppRules.CleanVersion(Cell(l, cols, 2)), src.Length == 0 ? null : src));
        }
        return rows;
    }

    private static bool IsSourceName(string v) => v is "winget" or "msstore" || (!v.Contains(' ') && !char.IsDigit(v[0]));

    private static string Cell(string line, List<int> cols, int i)
    {
        int start = cols[i];
        if (start >= line.Length) return "";
        int end = i + 1 < cols.Count ? Math.Min(cols[i + 1], line.Length) : line.Length;
        return line[start..end].Trim();
    }

    /// <summary>Parses the JSON written by "winget export".</summary>
    public static List<ExportPackage> ParseExport(string json)
    {
        var list = new List<ExportPackage>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        if (!doc.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in sources.EnumerateArray())
        {
            var srcName = s.TryGetProperty("SourceDetails", out var d) && d.TryGetProperty("Name", out var n) ? n.GetString() ?? "winget" : "winget";
            if (!s.TryGetProperty("Packages", out var pkgs) || pkgs.ValueKind != JsonValueKind.Array) continue;
            foreach (var p in pkgs.EnumerateArray())
                if (p.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } sid)
                    list.Add(new ExportPackage(sid, srcName));
        }
        return list;
    }
}

/// <summary>Reads "Apps and features" entries from the registry (machine 64/32-bit and per-user).</summary>
public static class UninstallScanner
{
    private static readonly (RegHive Hive, string Path)[] Roots =
    {
        (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
    };

    public static List<UninstallRecord> Scan(IRegistryStore reg)
    {
        var list = new List<UninstallRecord>();
        foreach (var (hive, root) in Roots)
        {
            IReadOnlyList<string> subs;
            try { subs = reg.SubKeyNames(hive, root); } catch { continue; }
            foreach (var sub in subs)
            {
                try
                {
                    var path = root + "\\" + sub;
                    var name = reg.Get(hive, path, "DisplayName")?.Text?.Trim();
                    if (string.IsNullOrEmpty(name) || AppRules.IsNoiseName(name)) continue;
                    if (reg.Get(hive, path, "SystemComponent")?.Text == "1") continue;
                    if (reg.Get(hive, path, "ParentKeyName") != null) continue;
                    var release = reg.Get(hive, path, "ReleaseType")?.Text ?? "";
                    if (release.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                        release.Contains("Hotfix", StringComparison.OrdinalIgnoreCase) ||
                        release.Contains("Service Pack", StringComparison.OrdinalIgnoreCase)) continue;

                    string? link = null;
                    foreach (var v in new[] { "URLInfoAbout", "URLUpdateInfo", "HelpLink" })
                    {
                        var s = reg.Get(hive, path, v)?.Text?.Trim();
                        if (AppRules.IsWebLink(s)) { link = s; break; }
                    }
                    list.Add(new UninstallRecord(name, reg.Get(hive, path, "Publisher")?.Text?.Trim(),
                        AppRules.CleanVersion(reg.Get(hive, path, "DisplayVersion")?.Text), link));
                }
                catch { /* one unreadable entry must not stop the scan */ }
            }
        }
        return list;
    }
}

/// <summary>Combines winget's view (what can be reinstalled automatically) with the registry (names, publishers, links).</summary>
public static class AppMerger
{
    public static List<AppEntry> Merge(IReadOnlyList<WingetListRow>? list, IReadOnlyList<ExportPackage>? export,
        IReadOnlyList<UninstallRecord> uninstall)
    {
        var byName = new Dictionary<string, UninstallRecord>();
        foreach (var r in uninstall)
            byName.TryAdd(AppRules.Normalize(r.Name), r);
        UninstallRecord? Match(string name) => byName.GetValueOrDefault(AppRules.Normalize(name.TrimEnd('…')));

        var result = new List<AppEntry>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (list != null)
        {
            foreach (var row in list)
            {
                bool sourced = row.Source is { } s && (s.Equals("winget", StringComparison.OrdinalIgnoreCase) || s.Equals("msstore", StringComparison.OrdinalIgnoreCase));
                var rec = Match(row.Name);
                var name = row.Name.EndsWith('…') && rec != null ? rec.Name : row.Name.TrimEnd('…').Trim();
                if (AppRules.IsNoiseName(name)) continue;

                if (sourced)
                {
                    var id = ResolveId(row.Id, export);
                    if (id == null || AppRules.IsNoiseId(id) || !AppRules.IsSafePackageId(id) || !ids.Add(id)) continue;
                    result.Add(new AppEntry
                    {
                        Name = name, Publisher = rec?.Publisher, Version = row.Version, PackageId = id, Link = rec?.Link,
                        Source = row.Source!.Equals("msstore", StringComparison.OrdinalIgnoreCase) ? AppSource.Store : AppSource.Winget
                    });
                }
                else
                {
                    // Unsourced MSIX packages are system components, frameworks or sideloaded test apps.
                    if (row.Id.StartsWith(@"MSIX\", StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new AppEntry { Name = name, Publisher = rec?.Publisher, Version = row.Version ?? rec?.Version, Link = rec?.Link, Source = AppSource.Manual });
                }
            }
        }
        else
        {
            foreach (var r in uninstall)
                result.Add(new AppEntry { Name = r.Name, Publisher = r.Publisher, Version = r.Version, Link = r.Link, Source = AppSource.Manual });
        }

        // Exported packages that the list did not show (should be rare).
        if (export != null)
            foreach (var p in export)
                if (!AppRules.IsNoiseId(p.Id) && AppRules.IsSafePackageId(p.Id) && ids.Add(p.Id))
                    result.Add(new AppEntry
                    {
                        Name = AppRules.PrettyName(p.Id), PackageId = p.Id,
                        Source = p.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) ? AppSource.Store : AppSource.Winget
                    });

        // One entry per app: a one-click entry wins over a manual one with the same name.
        var oneClickNames = new HashSet<string>(result.Where(a => a.OneClick).Select(a => AppRules.Normalize(a.Name)));
        var seenManual = new HashSet<string>();
        result.RemoveAll(a => !a.OneClick && (oneClickNames.Contains(AppRules.Normalize(a.Name)) || !seenManual.Add(AppRules.Normalize(a.Name))));

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.InvariantCultureIgnoreCase));
        return result;
    }

    /// <summary>winget list may cut long ids with "…": complete them from the export, which never truncates.</summary>
    private static string? ResolveId(string id, IReadOnlyList<ExportPackage>? export)
    {
        if (!id.EndsWith('…')) return id;
        var prefix = id.TrimEnd('…');
        var hits = export?.Where(p => p.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits is { Count: 1 } ? hits[0].Id : null;
    }
}
