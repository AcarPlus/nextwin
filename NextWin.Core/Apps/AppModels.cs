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
        s.Apps ??= new();
        s.Apps.RemoveAll(a => string.IsNullOrWhiteSpace(a.Name));
        foreach (var a in s.Apps)
        {
            // Never trust a hand-edited file to carry a command line in the id.
            if (a.PackageId != null && !AppRules.IsSafePackageId(a.PackageId)) { a.PackageId = null; a.Source = AppSource.Manual; }
            if (a.Link != null && !AppRules.IsWebLink(a.Link)) a.Link = null;
            if (a.Source != AppSource.Manual && a.PackageId == null) a.Source = AppSource.Manual;
        }
        return s;
    }
}
