using System.Text.Json;
using System.Text.Json.Nodes;

namespace NextWin.Core.Backup;

/// <summary>A disk that can hold the backup (USB stick or a second internal / external disk).</summary>
public sealed record BackupDisk(string Root, string Label, long Total, long Free, bool Removable, bool HasBackup)
{
    public string Letter => Root.TrimEnd('\\', ':');
    /// <summary>The backup folder on this disk, without the drive: "ProjelerYedek" unless the user chose another one.</summary>
    public string Folder { get; init; } = BackupDisks.FolderName;
    /// <summary>The backup lives here.</summary>
    public string BackupRoot => Path.Combine(Root, Folder);

    /// <summary>The same disk with the backup in another folder.</summary>
    public BackupDisk In(string folder)
    {
        var d = this with { Folder = folder };
        return d with { HasBackup = BackupDisks.HasMarker(d.BackupRoot) };
    }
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

    /// <summary>One disk by its root, whatever kind it is (the user picked a folder on it); null when it is not there.</summary>
    public static BackupDisk? Probe(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            if (!d.IsReady) return null;
            return new BackupDisk(d.RootDirectory.FullName, d.VolumeLabel ?? "", d.TotalSize, d.AvailableFreeSpace,
                d.DriveType == DriveType.Removable, HasMarker(BackupRootOf(d.RootDirectory.FullName)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// The backup folder for a folder the user picked: the folder itself, or "ProjelerYedek" in it when it is a whole drive
    /// (a backup is not strewn over the root). Relative to the drive.
    /// </summary>
    public static string FolderFor(string driveRoot, string picked)
    {
        var rel = Path.GetRelativePath(driveRoot, picked).Trim('\\');
        return rel.Length == 0 || rel == "." ? FolderName : rel;
    }

    /// <summary>Names of the backup's folders that are in a folder which is not a backup yet: somebody else's files.</summary>
    public static IReadOnlyList<string> ForeignFolders(string backupRoot, IEnumerable<string> targets) =>
        HasMarker(backupRoot) ? Array.Empty<string>()
            : targets.Where(t => Directory.Exists(Path.Combine(backupRoot, t)) && Directory.EnumerateFileSystemEntries(Path.Combine(backupRoot, t)).Any()).ToList();

    /// <summary>
    /// Looks for a backup by its marker, nearest folders first (read-only): the one with <paramref name="id"/>, or any when that
    /// is null. Somebody may have moved the backup folder in Explorer. Gives up after <paramref name="maxFolders"/> folders.
    /// </summary>
    public static string? Find(string start, string? id, int maxDepth, int maxFolders = 5000, CancellationToken ct = default)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((start, 0));
        for (int seen = 0; queue.Count > 0 && seen < maxFolders && !ct.IsCancellationRequested; seen++)
        {
            var (dir, depth) = queue.Dequeue();
            if (HasMarker(dir))
            {
                if (id == null || ReadId(dir) == id) return dir;
                continue; // another backup: nothing of ours inside it
            }
            if (depth == maxDepth) continue;
            try { foreach (var d in Directory.EnumerateDirectories(dir, "*", options)) queue.Enqueue((d, depth + 1)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>The backup that a folder lies in ("...\Backup\Projects" was picked instead of "...\Backup"), or null.</summary>
    public static string? Around(string folder)
    {
        for (var d = Path.GetDirectoryName(folder.TrimEnd('\\')); d != null; d = Path.GetDirectoryName(d))
            if (HasMarker(d)) return d;
        return null;
    }

    /// <summary>True when the backup can move by renaming: same drive, neither folder inside the other, no name in the way.</summary>
    public static bool CanMove(string from, string to)
    {
        if (!HasMarker(from) || HasMarker(to)) return false;
        if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase)) return false;
        if (BackupFolders.Contains(from, to) || BackupFolders.Contains(to, from)) return false;
        return !Directory.Exists(to) || Directory.EnumerateFileSystemEntries(from).All(e => !Path.Exists(Path.Combine(to, Path.GetFileName(e))));
    }

    /// <summary>
    /// Moves a backup to another folder of the same drive (renames only, nothing is copied). The marker goes last: until then
    /// the old folder still counts as the backup.
    /// </summary>
    public static void Move(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var e in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var name = Path.GetFileName(e);
            if (name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(e)) Directory.Move(e, Path.Combine(to, name));
            else File.Move(e, Path.Combine(to, name));
        }
        File.Move(Path.Combine(from, MarkerName), Path.Combine(to, MarkerName));
        try { if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
