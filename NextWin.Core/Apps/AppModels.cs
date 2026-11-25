using System.Text.Json;
using System.Text.Json.Serialization;

namespace NextWin.Core.Apps;

/// <summary>Where an app can be reinstalled from.</summary>
public enum AppSource
{
    /// <summary>winget community repository: one-click reinstall.</summary>
    Winget,
    /// <summary>Microsoft Store through winget's msstore source: one-click reinstall.</summary>
    Store,
    /// <summary>Not in any source: the user reinstalls it from a link.</summary>
    Manual
}

public sealed class AppEntry
{
    public string Name { get; set; } = "";
    public string? Publisher { get; set; }
    public string? Version { get; set; }
    public AppSource Source { get; set; }
    /// <summary>winget package identifier (Winget/Store only).</summary>
    public string? PackageId { get; set; }
    /// <summary>Vendor web page for manual reinstall, if the installer registered one.</summary>
    public string? Link { get; set; }
    public bool Selected { get; set; } = true;

    [JsonIgnore] public bool OneClick => Source != AppSource.Manual && !string.IsNullOrWhiteSpace(PackageId);
    [JsonIgnore] public string WingetSourceName => Source == AppSource.Store ? "msstore" : "winget";
}

/// <summary>The saved list. Deliberately holds no user name, machine name or paths.</summary>
public sealed class AppSnapshot
{
    public const string FormatName = "nextwin-apps";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string? Windows { get; set; }
    public List<AppEntry> Apps { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Parses and validates a saved list. Throws <see cref="InvalidDataException"/> for anything that is not one.</summary>
    public static AppSnapshot FromJson(string json)
    {
        AppSnapshot? s;
        try { s = JsonSerializer.Deserialize<AppSnapshot>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("Not a nextwin app list.", ex); }
        if (s == null || s.Format != FormatName) throw new InvalidDataException("Not a nextwin app list.");
        if (s.Version > CurrentVersion) throw new InvalidDataException("This list was saved by a newer nextwin.");
        s.Apps = Sanitize(s.Apps);
        return s;
    }

    /// <summary>Drops nameless entries and anything a hand-edited file could abuse (ids that are not ids, links that are not web links).</summary>
    public static List<AppEntry> Sanitize(List<AppEntry>? apps)
    {
        apps ??= new();
        apps.RemoveAll(a => a == null || string.IsNullOrWhiteSpace(a.Name));
        foreach (var a in apps)
        {
            // Never trust a hand-edited file to carry a command line in the id.
            if (a.PackageId != null && !AppRules.IsSafePackageId(a.PackageId)) { a.PackageId = null; a.Source = AppSource.Manual; }
            if (a.Link != null && !AppRules.IsWebLink(a.Link)) a.Link = null;
            if (a.Source != AppSource.Manual && a.PackageId == null) a.Source = AppSource.Manual;
        }
        return apps;
    }
}

public static class SnapshotBuilder
{
    /// <summary>Builds the file content from the apps the user left ticked. Entries are copied, so the caller's list is not touched.</summary>
    public static AppSnapshot Create(IEnumerable<AppEntry> apps, string? windows, DateTime? createdUtc = null) => new()
    {
        CreatedUtc = createdUtc ?? DateTime.UtcNow,
        Windows = windows,
        Apps = apps.Where(a => a.Selected && !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => new AppEntry
            {
                Name = a.Name, Publisher = a.Publisher, Version = a.Version, Source = a.Source,
                PackageId = a.PackageId, Link = a.Link, Selected = true
            }).ToList()
    };
}

public static class ManualInstall
{
    /// <summary>The page to open for an app winget cannot install: the vendor link if one was saved, otherwise a web search.</summary>
    public static string LinkFor(AppEntry app)
    {
        if (AppRules.IsWebLink(app.Link)) return app.Link!.Trim();
        var query = string.IsNullOrWhiteSpace(app.Publisher) ? app.Name : app.Name + " " + app.Publisher;
        return "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim() + " download");
    }

    public static bool HasVendorLink(AppEntry app) => AppRules.IsWebLink(app.Link);
}
