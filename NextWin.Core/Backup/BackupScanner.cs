namespace NextWin.Core.Backup;

/// <summary>Size + last write time of one file (UTC ticks).</summary>
public readonly record struct FileStamp(long Size, long WriteTicks);

/// <summary>The files of the source folder that go into the backup, plus what was skipped and can be rebuilt.</summary>
public sealed class SourceScan
{
    public Dictionary<string, FileStamp> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int SkippedDirs { get; internal set; }
    /// <summary>
    /// Skipped Python virtual environments (folders with pyvenv.cfg): relative paths; full paths for the folders after the
    /// first one when several are scanned together.
    /// </summary>
    public List<string> Venvs { get; } = new();
    /// <summary>Folders whose node_modules was skipped (they have a package.json); paths as in <see cref="Venvs"/>.</summary>
    public List<string> NodeProjects { get; } = new();
    public long TotalBytes => Files.Values.Sum(f => f.Size);
}

public enum ChangeKind { New, Changed, Deleted }

/// <summary>What a backup would do: new and changed files are copied, deleted ones move to the deleted-files folder.</summary>
public sealed class BackupDiff
{
    public BackupDiff(IReadOnlyList<string> added, IReadOnlyList<string> changed, IReadOnlyList<string> deleted, long copyBytes)
    {
        New = added; Changed = changed; Deleted = deleted; CopyBytes = copyBytes;
    }
    public IReadOnlyList<string> New { get; }
    public IReadOnlyList<string> Changed { get; }
    public IReadOnlyList<string> Deleted { get; }
    /// <summary>Bytes to copy (new + changed).</summary>
    public long CopyBytes { get; }
    public bool IsEmpty => New.Count + Changed.Count + Deleted.Count == 0;
    /// <summary>Half-written files a stopped backup left behind; removed by the next backup.</summary>
    public IReadOnlyList<string> Leftovers { get; init; } = Array.Empty<string>();
    public IEnumerable<string> ToCopy => New.Concat(Changed);
}

/// <summary>Walks the source and the backup copy (read-only) and works out the difference.</summary>
public static class BackupScanner
{
    /// <summary>A file being written to the backup; renamed over the real name when complete.</summary>
    public const string TempSuffix = ".nextwin-tmp";
    /// <summary>The same for backups made by the earlier stand-alone tool.</summary>
    public const string OldTempSuffix = ".yedekci-tmp";

    private static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false
    };

    /// <summary>
    /// Scans several folders as one: each file's path starts with its folder's name on the disk ("Projects\app\main.py").
    /// </summary>
    public static SourceScan ScanFolders(IReadOnlyList<BackupFolder> folders, BackupExcludes excludes, CancellationToken ct = default)
    {
        var all = new SourceScan();
        for (int i = 0; i < folders.Count; i++)
        {
            var f = folders[i];
            var one = ScanSource(f.Path, excludes, ct, f.Target);
            foreach (var (rel, stamp) in one.Files) all.Files[f.Target + "\\" + rel] = stamp;
            all.SkippedDirs += one.SkippedDirs;
            // The environment record keeps the first folder's paths relative (as before); a full path stands on its own.
            string Key(string rel) => i == 0 ? rel : Path.Combine(f.Path, rel);
            all.Venvs.AddRange(one.Venvs.Select(Key));
            all.NodeProjects.AddRange(one.NodeProjects.Select(Key));
        }
        return all;
    }

    /// <summary>The folders' copies on the disk, with the same paths as <see cref="ScanFolders"/>.</summary>
    public static Dictionary<string, FileStamp> ScanTargets(string backupRoot, IReadOnlyList<BackupFolder> folders, CancellationToken ct = default)
    {
        var all = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders)
            foreach (var (rel, stamp) in ScanTarget(Path.Combine(backupRoot, f.Target), ct))
                all[f.Target + "\\" + rel] = stamp;
        return all;
    }

    /// <param name="listedAs">The folder's name in the change list: "path:" entries may start with it.</param>
    public static SourceScan ScanSource(string root, BackupExcludes excludes, CancellationToken ct = default, string? listedAs = null)
    {
        var scan = new SourceScan();
        var stack = new Stack<string>();
        stack.Push("");
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var relDir = stack.Pop();
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(Path.Combine(root, relDir)).EnumerateFileSystemInfos("*", Shallow).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var names = entries.Select(e => e.Name).ToList();
            foreach (var e in entries)
            {
                var rel = relDir.Length == 0 ? e.Name : relDir + "\\" + e.Name;
                try
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue; // links and junctions point elsewhere
                    if (e is DirectoryInfo)
                    {
                        if (!excludes.SkipDir(e.Name, rel, names) && (listedAs == null || !excludes.Paths.Contains(listedAs + "\\" + rel)))
                        {
                            stack.Push(rel);
                            continue;
                        }
                        scan.SkippedDirs++;
                        if (File.Exists(Path.Combine(e.FullName, "pyvenv.cfg"))) scan.Venvs.Add(rel);
                        else if (e.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                                 && names.Contains("package.json", StringComparer.OrdinalIgnoreCase))
                            scan.NodeProjects.Add(relDir);
                    }
                    else if (e is FileInfo f && !excludes.SkipFile(f.Name))
                        scan.Files[rel] = new FileStamp(f.Length, f.LastWriteTimeUtc.Ticks);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        scan.Venvs.Sort(StringComparer.OrdinalIgnoreCase);
        scan.NodeProjects.Sort(StringComparer.OrdinalIgnoreCase);
        return scan;
    }

    /// <summary>Every file under the backup copy (nothing skipped).</summary>
    public static Dictionary<string, FileStamp> ScanTarget(string dir, CancellationToken ct = default)
    {
        var files = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return files;
        var stack = new Stack<string>();
        stack.Push("");
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var relDir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(Path.Combine(dir, relDir)).EnumerateFileSystemInfos("*", Shallow).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                var rel = relDir.Length == 0 ? e.Name : relDir + "\\" + e.Name;
                try
                {
                    if (e is DirectoryInfo) stack.Push(rel);
                    else if (e is FileInfo f) files[rel] = new FileStamp(f.Length, f.LastWriteTimeUtc.Ticks);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return files;
    }

    /// <summary>
    /// Same size and the same time give or take 2 seconds (FAT/exFAT keep times in 2 s steps), or exactly one hour apart
    /// (daylight saving on FAT disks), counts as unchanged.
    /// </summary>
    public static bool IsChanged(FileStamp source, FileStamp? target)
    {
        if (target is not { } t) return true;
        if (source.Size != t.Size) return true;
        var diff = Math.Abs(source.WriteTicks - t.WriteTicks);
        var two = TimeSpan.TicksPerSecond * 2;
        return !(diff <= two || Math.Abs(diff - TimeSpan.TicksPerHour) <= two);
    }

    public static BackupDiff Diff(SourceScan source, IReadOnlyDictionary<string, FileStamp> target)
    {
        var added = new List<string>();
        var changed = new List<string>();
        long bytes = 0;
        foreach (var (rel, st) in source.Files)
        {
            if (!target.TryGetValue(rel, out var t)) { added.Add(rel); bytes += st.Size; }
            else if (IsChanged(st, t)) { changed.Add(rel); bytes += st.Size; }
        }
        static bool IsTemp(string r) => r.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase)
            || r.EndsWith(OldTempSuffix, StringComparison.OrdinalIgnoreCase);
        var deleted = target.Keys.Where(r => !source.Files.ContainsKey(r) && !IsTemp(r)).ToList();
        var leftovers = target.Keys.Where(IsTemp).ToList();
        added.Sort(StringComparer.OrdinalIgnoreCase);
        changed.Sort(StringComparer.OrdinalIgnoreCase);
        deleted.Sort(StringComparer.OrdinalIgnoreCase);
        return new BackupDiff(added, changed, deleted, bytes) { Leftovers = leftovers };
    }
}
