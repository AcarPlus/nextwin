using System.Diagnostics;
using System.Globalization;

namespace NextWin.Core.Backup;

public sealed class BackupProgress
{
    public int FileIndex { get; internal set; }
    public int FileCount { get; internal set; }
    public long Bytes { get; internal set; }
    public long TotalBytes { get; internal set; }
    public string Current { get; internal set; } = "";
    public TimeSpan Elapsed { get; internal set; }
}

public sealed class BackupResult
{
    public int Copied { get; internal set; }
    public long Bytes { get; internal set; }
    /// <summary>Files deleted on the PC that were moved to the deleted-files folder on the disk.</summary>
    public int Moved { get; internal set; }
    public int Failed { get; internal set; }
    /// <summary>Stopped by the user: what was written stays, the rest goes with the next backup.</summary>
    public bool Stopped { get; internal set; }
    /// <summary>The disk went away (unplugged) during the copy.</summary>
    public bool DiskGone { get; internal set; }
}

/// <summary>
/// Writes a <see cref="BackupDiff"/> to the backup disk: each file goes to a temporary name first and replaces the real
/// one only when complete (a pulled USB never leaves a half file under the real name); times and attributes are kept.
/// Files deleted on the PC move to "_Silinenler\date\folder" on the disk and are purged after the given number of days.
/// </summary>
public static class BackupCopier
{
    private const int Chunk = 4 * 1024 * 1024;
    private const string StampFormat = "yyyy-MM-dd_HHmm";

    /// <param name="folders">The scanned folders; the paths in the scan and the diff start with their target names.</param>
    public static BackupResult Run(IReadOnlyList<BackupFolder> folders, string backupRoot, SourceScan scan, BackupDiff diff,
        int keepDays, DateTime now, Action<BackupProgress>? progress = null, Action<string>? log = null, CancellationToken ct = default,
        int reportEveryMs = 120)
    {
        var sources = folders.ToDictionary(f => f.Target, f => f.Path, StringComparer.OrdinalIgnoreCase);
        string SourceOf(string rel)
        {
            var i = rel.IndexOf('\\');
            return Path.Combine(sources[rel[..i]], rel[(i + 1)..]);
        }
        var result = new BackupResult();
        var toCopy = diff.ToCopy.ToList();
        var p = new BackupProgress { FileCount = toCopy.Count, TotalBytes = diff.CopyBytes };
        var clock = Stopwatch.StartNew();
        long lastReport = -reportEveryMs;

        void Report(bool force)
        {
            if (progress == null) return;
            var ms = clock.ElapsedMilliseconds;
            if (!force && ms - lastReport < reportEveryMs) return;
            lastReport = ms;
            p.Elapsed = clock.Elapsed;
            progress(p);
        }

        foreach (var rel in diff.Leftovers) TryDelete(Path.Combine(backupRoot, rel));

        for (int i = 0; i < toCopy.Count; i++)
        {
            var rel = toCopy[i];
            p.FileIndex = i + 1;
            p.Current = rel;
            Report(false);
            var src = SourceOf(rel);
            var dst = Path.Combine(backupRoot, rel);
            var tmp = dst + BackupScanner.TempSuffix;
            long before = p.Bytes;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (!CopyFile(src, tmp, n => { p.Bytes += n; Report(false); }, ct))
                {
                    TryDelete(tmp);
                    p.Bytes = before;
                    result.Stopped = true;
                    break;
                }
                var info = new FileInfo(src);
                if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
                File.Move(tmp, dst, true);
                File.SetCreationTimeUtc(dst, info.CreationTimeUtc);
                File.SetLastWriteTimeUtc(dst, info.LastWriteTimeUtc);
                File.SetAttributes(dst, info.Attributes & ~(FileAttributes.Compressed | FileAttributes.Encrypted | FileAttributes.SparseFile));
                result.Copied++;
                p.Bytes = before + scan.Files[rel].Size;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(tmp);
                p.Bytes = before;
                result.Failed++;
                log?.Invoke($"✗ {rel}: {e.Message}");
                if (!BackupDisks.HasMarker(backupRoot)) { result.DiskGone = true; break; }
            }
            Report(false);
        }
        result.Bytes = p.Bytes;
        Report(true);
        if (result.Stopped || result.DiskGone) return result;

        if (diff.Deleted.Count > 0)
        {
            var bin = Path.Combine(backupRoot, BackupDisks.DeletedName, now.ToString(StampFormat, CultureInfo.InvariantCulture));
            foreach (var rel in diff.Deleted)
            {
                try
                {
                    var to = Path.Combine(bin, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(Path.Combine(backupRoot, rel), to, true);
                    result.Moved++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    result.Failed++;
                    log?.Invoke($"✗ {rel}: {e.Message}");
                }
            }
            foreach (var f in folders) RemoveEmptyDirs(Path.Combine(backupRoot, f.Target));
        }
        PurgeDeleted(backupRoot, keepDays, now, log);
        return result;
    }

    /// <summary>Copies in chunks so progress moves on big files too; false when cancelled (the partial file stays).</summary>
    private static bool CopyFile(string src, string dst, Action<int> onChunk, CancellationToken ct)
    {
        using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk);
        using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, Chunk);
        var buf = new byte[Chunk];
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
        {
            output.Write(buf, 0, n);
            onChunk(n);
            if (ct.IsCancellationRequested) return false;
        }
        return true;
    }

    public static void RemoveEmptyDirs(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            RemoveEmptyDirs(dir);
            try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Removes the deleted-files folders older than <paramref name="keepDays"/>.</summary>
    public static int PurgeDeleted(string backupRoot, int keepDays, DateTime now, Action<string>? log = null)
    {
        var bin = Path.Combine(backupRoot, BackupDisks.DeletedName);
        if (!Directory.Exists(bin)) return 0;
        int purged = 0;
        foreach (var dir in Directory.EnumerateDirectories(bin))
        {
            var name = Path.GetFileName(dir);
            if (!DateTime.TryParseExact(name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) continue;
            if (t >= now.AddDays(-keepDays)) continue;
            try { ClearReadOnly(dir); Directory.Delete(dir, true); purged++; log?.Invoke("− " + BackupDisks.DeletedName + "\\" + name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return purged;
    }

    private static void ClearReadOnly(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            try { File.SetAttributes(f, FileAttributes.Normal); } catch { /* best effort */ }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); } }
        catch { /* best effort */ }
    }
}
