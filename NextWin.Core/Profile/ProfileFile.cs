using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NextWin.Core.Apps;
using NextWin.Core.Tweaks;

namespace NextWin.Core.Profile;

/// <summary>
/// One file with everything a fresh Windows needs from nextwin: the app list (same entries as the "nextwin-apps" list)
/// and the ids of the tweaks that were on. A file only: no account, no user name, no paths.
/// </summary>
public sealed class ProfileDocument
{
    public const string FormatName = "nextwin-profile";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string? Windows { get; set; }
    public List<AppEntry> Apps { get; set; } = new();
    /// <summary>Ids of the tweaks that were applied (TweakCatalog ids).</summary>
    public List<string> Tweaks { get; set; } = new();
}

/// <summary>A loaded profile or app list, already sanitized.</summary>
public sealed record LoadedProfile(List<AppEntry> Apps, List<string> TweakIds, bool IsAppListOnly, DateTime CreatedUtc, string? Windows);

public static partial class ProfileFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SuggestedName(DateTime local) => $"nextwin-profil-{local:yyyy-MM-dd}.json";

    /// <summary>The ticked apps (copied like the app list does) and the given tweak ids.</summary>
    public static ProfileDocument Create(IEnumerable<AppEntry> apps, IEnumerable<string> tweakIds, string? windows, DateTime? createdUtc = null)
    {
        var snap = SnapshotBuilder.Create(apps, windows, createdUtc);
        return new ProfileDocument
        {
            CreatedUtc = snap.CreatedUtc,
            Windows = windows,
            Apps = snap.Apps,
            Tweaks = CleanIds(tweakIds)
        };
    }

    public static string ToJson(ProfileDocument doc) => JsonSerializer.Serialize(doc, Json);

    /// <summary>
    /// Reads a profile, or an app list saved by older nextwin versions ("nextwin-apps"). Throws
    /// <see cref="InvalidDataException"/> for anything else or for files from a newer nextwin.
    /// </summary>
    public static LoadedProfile Parse(string json)
    {
        string? format;
        try
        {
            using var d = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            format = d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("Format", out var f) && f.ValueKind == JsonValueKind.String
                ? f.GetString() : null;
        }
        catch (JsonException ex) { throw new InvalidDataException("Not a nextwin file.", ex); }

        if (format == AppSnapshot.FormatName)
        {
            var snap = AppSnapshot.FromJson(json);
            return new LoadedProfile(snap.Apps, new List<string>(), true, snap.CreatedUtc, snap.Windows);
        }
        if (format != ProfileDocument.FormatName) throw new InvalidDataException("Not a nextwin file.");

        ProfileDocument? doc;
        try { doc = JsonSerializer.Deserialize<ProfileDocument>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("Not a nextwin profile.", ex); }
        if (doc == null) throw new InvalidDataException("Not a nextwin profile.");
        if (doc.Version > ProfileDocument.CurrentVersion) throw new InvalidDataException("This profile was saved by a newer nextwin.");
        return new LoadedProfile(AppSnapshot.Sanitize(doc.Apps), CleanIds(doc.Tweaks ?? new()), false, doc.CreatedUtc, doc.Windows);
    }

    /// <summary>Ids of the given tweaks that are fully on (read through the engine, so the catalog is never hard-coded).</summary>
    public static List<string> AppliedTweakIds(TweakEngine engine, IEnumerable<Tweak> tweaks) =>
        tweaks.Where(t => engine.GetState(t) == TweakState.On).Select(t => t.Id).ToList();

    /// <summary>Splits saved ids into tweaks this nextwin knows and ids it does not (removed, hidden or from a newer version).</summary>
    public static (List<Tweak> Known, List<string> Unknown) Resolve(IEnumerable<string> ids, IEnumerable<Tweak> catalog)
    {
        var byId = catalog.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var known = new List<Tweak>();
        var unknown = new List<string>();
        foreach (var id in CleanIds(ids))
        {
            if (byId.TryGetValue(id, out var t)) known.Add(t);
            else unknown.Add(id);
        }
        return (known, unknown);
    }

    public static bool IsSafeTweakId(string? id) => id != null && SafeId().IsMatch(id);

    private static List<string> CleanIds(IEnumerable<string> ids) =>
        ids.Where(IsSafeTweakId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_\-]{0,63}$")]
    private static partial Regex SafeId();
}
