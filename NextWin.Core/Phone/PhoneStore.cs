using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NextWin.Core.Phone;

/// <summary>One photo or video as the phone lists it. Times are Unix milliseconds; taken 0 = unknown.</summary>
public sealed record PhoneItem(string Id, string Path, long Size, long Time, long Taken);

/// <summary>
/// The folder the phone's gallery goes to and the record of what already came. The record outlives the files: a photo the
/// user deleted on the PC is not sent again. Files that are in the folder (or in one of the extra folders) under the same
/// name with the same size count as backed up wherever they were sorted to; so do photos that carry their date as their name
/// (<see cref="PhoneNames"/>) with the same size.
/// </summary>
public sealed class PhoneStore
{
    public const string DataName = ".nextwin-telefon";
    private const string RecordName = "kayit.txt", PartName = "yarim";
    /// <summary>Interrupted files smaller than this start over.</summary>
    internal const long ResumeFrom = 4 * 1024 * 1024;

    private readonly IReadOnlyList<string> _alsoIn;
    private readonly object _lock = new();
    private HashSet<string> _record = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _stems;
    private readonly string _videos;

    private static readonly string[] VideoFolders = { "Videolar", "Videos" };

    /// <param name="videos">The folder for videos inside the target; one that is there already in another language is kept.</param>
    public PhoneStore(string target, IReadOnlyList<string>? alsoIn = null, string videos = "Videos")
    {
        _videos = videos;
        Target = Path.GetFullPath(target);
        _alsoIn = alsoIn ?? Array.Empty<string>();
    }

    public string Target { get; }
    private string DataDir => Path.Combine(Target, DataName);
    private string RecordFile => Path.Combine(DataDir, RecordName);
    private string PartDir => Path.Combine(DataDir, PartName);

    /// <summary>Creates the folders and reads the record.</summary>
    public void Open()
    {
        Directory.CreateDirectory(PartDir);
        try { File.SetAttributes(DataDir, File.GetAttributes(DataDir) | FileAttributes.Hidden); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        lock (_lock)
            _record = File.Exists(RecordFile)
                ? new HashSet<string>(File.ReadLines(RecordFile, Encoding.UTF8).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(PartDir))
            try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string KeyOf(PhoneItem i) =>
        string.Create(CultureInfo.InvariantCulture, $"{i.Size}|{i.Time / 1000}|{i.Path.Replace('\n', ' ').Replace('\r', ' ')}");
    private static string NameKey(string name, long size) => name + "|" + size.ToString(CultureInfo.InvariantCulture);

    /// <summary>The items that are not backed up yet. Those found in the folders go into the record.</summary>
    public List<PhoneItem> Missing(IReadOnlyList<PhoneItem> items, CancellationToken ct = default)
    {
        var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in _alsoIn.Prepend(Target).Where(Directory.Exists))
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (f.FullName.Contains("\\" + DataName + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                here.Add(NameKey(f.Name, f.Length));
                if (PhoneNames.DateOf(Path.GetFileNameWithoutExtension(f.Name)) is { } date) here.Add(NameKey(date + f.Extension, f.Length));
            }
        var missing = new List<PhoneItem>();
        var found = new List<string>();
        lock (_lock)
        {
            foreach (var i in items)
            {
                var key = KeyOf(i);
                if (_record.Contains(key)) continue;
                var name = SafeName(i.Path[(i.Path.LastIndexOf('/') + 1)..]);
                if (here.Contains(NameKey(name, i.Size)) ||
                    (!PhoneNames.IsVideo(i) && PhoneNames.PossibleStems(i).Any(s => here.Contains(NameKey(s + Path.GetExtension(name), i.Size)))))
                {
                    if (_record.Add(key)) found.Add(key);
                }
                else missing.Add(i);
            }
            if (found.Count > 0) File.AppendAllLines(RecordFile, found, Encoding.UTF8);
        }
        return missing;
    }

    public bool IsRecorded(PhoneItem item) { lock (_lock) return _record.Contains(KeyOf(item)); }

    internal string PartFile(PhoneItem item) =>
        Path.Combine(PartDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(KeyOf(item))))[..32] + ".part");

    /// <summary>Puts a complete file in its place (<see cref="PhoneNames"/>) with the phone's times and records it. Returns the path.</summary>
    internal string Commit(string part, PhoneItem item)
    {
        string path;
        static DateTime? Utc(long ms) => ms is > 0 and < 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;
        try
        {
            if ((Utc(item.Taken) ?? Utc(item.Time)) is { } made) File.SetCreationTimeUtc(part, made);
            if (Utc(item.Time) is { } time) File.SetLastWriteTimeUtc(part, time);
        }
        catch (Exception e) when (e is IOException or ArgumentOutOfRangeException) { } // a date Windows cannot keep
        lock (_lock)
        {
            path = PhoneNames.IsVideo(item) ? VideoPath(item) : PhotoPath(item);
            File.Move(part, path);
            var key = KeyOf(item);
            if (_record.Add(key)) File.AppendAllLines(RecordFile, new[] { key }, Encoding.UTF8);
        }
        return path;
    }

    private static string NameOf(PhoneItem item) => SafeName(item.Path[(item.Path.LastIndexOf('/') + 1)..]);

    private string VideoPath(PhoneItem item)
    {
        var dir = Path.Combine(Target, VideoFolders.FirstOrDefault(v => Directory.Exists(Path.Combine(Target, v))) ?? _videos);
        Directory.CreateDirectory(dir);
        return FreeName(Path.Combine(dir, NameOf(item)));
    }

    /// <summary>"2024-08-12_18-56-47.jpg"; "…_2.jpg" when that moment is taken, whatever the format. Only the day known: "2024-08-12_001.jpg".</summary>
    private string PhotoPath(PhoneItem item)
    {
        _stems ??= Directory.EnumerateFiles(Target).Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (date, dayOnly) = PhoneNames.Stem(item);
        var ext = Path.GetExtension(NameOf(item)).ToLowerInvariant();
        for (int i = 1; ; i++)
        {
            var stem = dayOnly ? $"{date}_{i:000}" : i == 1 ? date : $"{date}_{i}";
            var path = Path.Combine(Target, stem + ext);
            if (_stems.Add(stem) && !Path.Exists(path)) return path;
        }
    }

    /// <summary>"IMG.jpg", or "IMG (2).jpg" when another picture has that name: nothing is ever overwritten.</summary>
    private static string FreeName(string path)
    {
        if (!Path.Exists(path)) return path;
        var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        for (int i = 2; ; i++)
        {
            var p = $"{stem} ({i}){Path.GetExtension(path)}";
            if (!Path.Exists(p)) return p;
        }
    }

    private static readonly HashSet<char> Invalid = new(Path.GetInvalidFileNameChars());

    /// <summary>The phone's file name as a Windows file name: one that cannot lead into another folder.</summary>
    public static string SafeName(string name)
    {
        var s = new string(name.Select(c => Invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        if (s.Length == 0) return "_";
        if (s.Length > 150)
        {
            var ext = Path.GetExtension(s);
            if (ext.Length > 20) ext = "";
            s = s[..(150 - ext.Length)] + ext;
        }
        var stem = s.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return reserved || s.Equals(DataName, StringComparison.OrdinalIgnoreCase) ? "_" + s : s;
    }
}
