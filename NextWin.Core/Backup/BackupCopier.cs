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
    /// <summary>Estimated time left; null until there is something to go by.</summary>
    public TimeSpan? Remaining { get; internal set; }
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
/// Writes a <see cref="BackupDiff"/> to the backup disk, times and attributes included. Small files go first, a few at a
/// time (a hard disk spends milliseconds on creating each, whatever its size), then the large ones one by one.
/// Files deleted on the PC move to "_Silinenler\date\folder" on the disk and are purged after the given number of days.
/// </summary>
public static class BackupCopier
{
    private const int Chunk = 4 * 1024 * 1024;
    /// <summary>Below this a file costs the disk more time to create than to write; several are written side by side.</summary>
    private const int SmallFile = 1024 * 1024;
    private const int SmallWorkers = 4;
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
        var small = new List<(string Rel, bool New)>();
        var large = new List<(string Rel, bool New)>();
        foreach (var (rel, isNew) in diff.New.Select(r => (r, true)).Concat(diff.Changed.Select(r => (r, false))))
            (scan.Files[rel].Size < SmallFile ? small : large).Add((rel, isNew));
        var p = new BackupProgress { FileCount = small.Count + large.Count, TotalBytes = diff.CopyBytes };
        var eta = new BackupEta(small.Count, large.Sum(f => scan.Files[f.Rel].Size));
        var clock = Stopwatch.StartNew();
        long lastReport = -reportEveryMs;
        var gate = new object(); // progress, result and log: the small files are written by several threads

        void Report(bool force)
        {
            if (progress == null) return;
            var ms = clock.ElapsedMilliseconds;
            if (!force && ms - lastReport < reportEveryMs) return;
            lastReport = ms;
            p.Elapsed = clock.Elapsed;
            p.Remaining = eta.Remaining(clock.Elapsed);
            progress(p);
        }

        foreach (var rel in diff.Leftovers) TryDelete(Path.Combine(backupRoot, rel));

        // Folders first, once each: asking the disk about the folder again for every file is slow on a hard disk.
        foreach (var dir in small.Concat(large).Select(f => Path.GetDirectoryName(f.Rel)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { Directory.CreateDirectory(Path.Combine(backupRoot, dir)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // reported by its files
        }

        // False = stop everything (cancelled or the disk is gone).
        bool CopyOne((string Rel, bool New) file, byte[] buffer)
        {
            var (rel, isNew) = file;
            lock (gate)
            {
                if (result.Stopped || result.DiskGone) return false;
                p.Current = rel;
                p.FileIndex++;
                Report(false);
            }
            long done = 0;
            var size = scan.Files[rel].Size;
            try
            {
                bool whole = CopyFile(SourceOf(rel), Path.Combine(backupRoot, rel), isNew, size, buffer,
                    n => { lock (gate) { done += n; p.Bytes += n; if (size >= SmallFile) eta.LargeBytes(n); Report(false); } }, ct);
                lock (gate)
                {
                    if (!whole)
                    {
                        p.Bytes -= done;
                        result.Stopped = true;
                        return false;
                    }
                    p.Bytes += size - done; // the file may have changed since the scan; the total must still add up
                    if (size < SmallFile) eta.SmallDone();
                    result.Copied++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lock (gate)
                {
                    p.Bytes -= done;
                    if (size < SmallFile) eta.SmallDone();
                    result.Failed++;
                    log?.Invoke($"✗ {rel}: {e.Message}");
                    if (!BackupDisks.HasMarker(backupRoot)) { result.DiskGone = true; return false; }
                }
            }
            return true;
        }

        if (small.Count > 0)
        {
            int next = -1;
            void Work()
            {
                var buffer = new byte[SmallFile];
                int i;
                while ((i = Interlocked.Increment(ref next)) < small.Count)
                    if (!CopyOne(small[i], buffer)) return;
            }
            var threads = Enumerable.Range(0, Math.Min(SmallWorkers, small.Count))
                .Select(_ => Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            Task.WaitAll(threads);
        }
        if (large.Count > 0 && !result.Stopped && !result.DiskGone)
        {
            eta.LargePhase(clock.Elapsed);
            var buffer = new byte[Chunk];
            foreach (var f in large)
                if (!CopyOne(f, buffer)) break;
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

    /// <summary>
    /// Copies one file with its times and attributes; false when cancelled (nothing is left behind). A file that is not in
    /// the backup yet is written under its own name: its time is set last, so a half-written one (pulled disk) still looks
    /// changed to the next backup. A changed file goes to a temporary name first: the old copy stays until the new one is whole.
    /// </summary>
    private static bool CopyFile(string src, string dst, bool isNew, long size, byte[] buffer, Action<int> onChunk, CancellationToken ct)
    {
        var to = isNew ? dst : dst + BackupScanner.TempSuffix;
        bool whole = false;
        try
        {
            using (var input = File.OpenHandle(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan))
            using (var output = File.OpenHandle(to, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, size >= SmallFile ? size : 0))
            {
                long at = 0;
                int n;
                while ((n = RandomAccess.Read(input, buffer, at)) > 0)
                {
                    if (ct.IsCancellationRequested) return false;
                    RandomAccess.Write(output, buffer.AsSpan(0, n), at);
                    at += n;
                    onChunk(n);
                }
                if (ct.IsCancellationRequested) return false;
                if (at < size && size >= SmallFile) RandomAccess.SetLength(output, at); // shorter than at the scan
                FileTimes.Copy(input, output);
            }
            if (!isNew)
            {
                if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
                File.Move(to, dst, true);
            }
            whole = true;
            return true;
        }
        finally { if (!whole) TryDelete(to); }
    }

    /// <summary>
    /// Writes everything Windows still holds in memory for the disk (needs administrator rights). Without this a disk pulled
    /// right after "done" can lose the last files. False when it could not be done.
    /// </summary>
    public static bool FlushDisk(string path)
    {
        if (Path.GetPathRoot(Path.GetFullPath(path)) is not { Length: >= 2 } root || root[1] != ':') return false;
        try
        {
            using var volume = File.OpenHandle($@"\\.\{root[..2]}", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            RandomAccess.FlushToDisk(volume);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return false; }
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
