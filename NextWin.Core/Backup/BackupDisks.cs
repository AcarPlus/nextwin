using System.Text.Json;
using System.Text.Json.Nodes;

namespace NextWin.Core.Backup;

/// <summary>A disk that can hold the backup (USB stick or a second internal / external disk).</summary>
public sealed record BackupDisk(string Root, string Label, long Total, long Free, bool Removable, bool HasBackup)
{
    public string Letter => Root.TrimEnd('\\', ':');
    /// <summary>"ProjelerYedek" on this disk: the backup lives here.</summary>
    public string BackupRoot => BackupDisks.BackupRootOf(Root);
}

/// <summary>
/// Finds the backup disk: the backup folder carries a small marker file with an id; the disk last chosen is preferred.
/// The layout is the same as the earlier stand-alone tool's, so its backups are picked up and continued.
/// </summary>
public static class BackupDisks
{
    public const string FolderName = "ProjelerYedek";
    public const string MarkerName = "yedekci-disk.json";
    public const string DeletedName = "_Silinenler";
    public const string LastBackupName = "son-yedek.txt";
    public const string EnvName = "ortam.json";

    public static string BackupRootOf(string driveRoot) => Path.Combine(driveRoot, FolderName);
    public static bool HasMarker(string backupRoot) => File.Exists(Path.Combine(backupRoot, MarkerName));

    /// <summary>Removable and fixed disks except the Windows disk (read-only probe).</summary>
    public static IReadOnlyList<BackupDisk> List()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var list = new List<BackupDisk>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Removable or DriveType.Fixed) || !d.IsReady) continue;
                if (string.Equals(d.RootDirectory.FullName, system, StringComparison.OrdinalIgnoreCase)) continue;
                if (d.Name.StartsWith("A:", StringComparison.OrdinalIgnoreCase) || d.Name.StartsWith("B:", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new BackupDisk(d.RootDirectory.FullName, d.VolumeLabel ?? "", d.TotalSize, d.AvailableFreeSpace,
                    d.DriveType == DriveType.Removable, HasMarker(BackupRootOf(d.RootDirectory.FullName))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    public static string? ReadId(string backupRoot)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path.Combine(backupRoot, MarkerName)));
            return node?["kimlik"]?.GetValue<string>() is { Length: > 0 } id ? id : null;
        }
        catch { return null; }
    }

    /// <summary>The disk to use: the one whose backup carries <paramref name="preferredId"/>, else the first with a backup.</summary>
    public static BackupDisk? Preferred(IReadOnlyList<BackupDisk> disks, string? preferredId)
    {
        var withBackup = disks.Where(d => d.HasBackup).ToList();
        if (preferredId != null && withBackup.FirstOrDefault(d => ReadId(d.BackupRoot) == preferredId) is { } p) return p;
        return withBackup.FirstOrDefault();
    }

    /// <summary>Makes the disk the backup disk (an existing backup is kept as it is) and returns its id.</summary>
    public static string Mark(string backupRoot, DateTime now)
    {
        Directory.CreateDirectory(backupRoot);
        if (ReadId(backupRoot) is { } id) return id;
        JsonObject obj;
        try { obj = JsonNode.Parse(File.ReadAllText(Path.Combine(backupRoot, MarkerName))) as JsonObject ?? new JsonObject(); }
        catch { obj = new JsonObject(); }
        id = Guid.NewGuid().ToString("N");
        obj["kimlik"] = id;
        if (!obj.ContainsKey("olusturma")) obj["olusturma"] = now.ToString("yyyy-MM-ddTHH:mm:ss");
        File.WriteAllText(Path.Combine(backupRoot, MarkerName), obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return id;
    }

    /// <summary>When the last backup finished (first line "...: yyyy-MM-dd HH:mm"), or null.</summary>
    public static DateTime? LastBackup(string backupRoot)
    {
        try
        {
            var first = File.ReadLines(Path.Combine(backupRoot, LastBackupName)).FirstOrDefault() ?? "";
            var value = first[(first.IndexOf(':') + 1)..].Trim();
            return DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm", null, System.Globalization.DateTimeStyles.None, out var t) ? t : null;
        }
        catch { return null; }
    }
}
