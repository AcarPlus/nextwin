namespace NextWin.Core.IO;

public sealed record FileItem(string Path, long Length, DateTime LastWriteUtc);

/// <summary>The file operations nextwin's cleanup and driver backup need; swapped for an in-memory fake in tests.</summary>
public interface IFileSystem
{
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    /// <summary>Every file under <paramref name="root"/> (recursive). Never follows junctions or symbolic links and skips
    /// what cannot be read.</summary>
    IEnumerable<FileItem> EnumerateFiles(string root, string pattern = "*");
    /// <summary>Every directory under <paramref name="root"/> (recursive, links not followed).</summary>
    IEnumerable<string> EnumerateDirectories(string root);
    /// <summary>Deletes one file; throws IOException / UnauthorizedAccessException when it is in use or protected.</summary>
    void DeleteFile(string path);
    /// <summary>Removes the directory only when it is empty. False when it is not empty or cannot be removed.</summary>
    bool TryDeleteEmptyDirectory(string path);
    bool HasEntries(string dir);
}

public sealed class RealFileSystem : IFileSystem
{
    private static EnumerationOptions Options(bool recurse) => new()
    {
        RecurseSubdirectories = recurse,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // never walk into a junction / symlink (could point anywhere)
        ReturnSpecialDirectories = false
    };

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public IEnumerable<FileItem> EnumerateFiles(string root, string pattern = "*")
    {
        if (!Directory.Exists(root)) yield break;
        IEnumerator<string> e;
        try { e = Directory.EnumerateFiles(root, pattern, Options(true)).GetEnumerator(); }
        catch { yield break; }
        using (e)
        {
            while (true)
            {
                string f;
                try { if (!e.MoveNext()) break; f = e.Current; }
                catch { break; }
                FileItem? item = null;
                try
                {
                    var fi = new FileInfo(f);
                    item = new FileItem(f, fi.Length, fi.LastWriteTimeUtc);
                }
                catch { /* vanished or unreadable */ }
                if (item != null) yield return item;
            }
        }
    }

    public IEnumerable<string> EnumerateDirectories(string root)
    {
        if (!Directory.Exists(root)) return Array.Empty<string>();
        try { return Directory.EnumerateDirectories(root, "*", Options(true)).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    public void DeleteFile(string path)
    {
        var fi = new FileInfo(path);
        if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
        fi.Delete();
    }

    public bool TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(path).Any()) return false;
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch { return false; }
    }

    public bool HasEntries(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }
}
