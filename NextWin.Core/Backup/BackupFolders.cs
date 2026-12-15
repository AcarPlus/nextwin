namespace NextWin.Core.Backup;

/// <summary>A folder on the PC and the name of its copy under the backup folder on the disk.</summary>
public sealed record BackupFolder(string Path, string Target);

public enum AddFolderResult { Added, AlreadyListed, Nested }

/// <summary>The list of folders to back up. Every folder keeps its own copy on the disk, under a name no other one uses.</summary>
public static class BackupFolders
{
    private static readonly string[] Reserved =
    {
        BackupDisks.DeletedName, BackupDisks.MarkerName, BackupDisks.LastBackupName, BackupDisks.EnvName, "NextWin.exe"
    };

    /// <summary>Adds a folder; refuses one that is inside (or around) a listed folder, since its files would be stored twice.</summary>
    public static AddFolderResult Add(IList<BackupFolder> list, string path, out BackupFolder? conflict)
    {
        conflict = null;
        path = Normalize(path);
        foreach (var f in list)
        {
            if (Same(f.Path, path)) { conflict = f; return AddFolderResult.AlreadyListed; }
            if (Contains(f.Path, path) || Contains(path, f.Path)) { conflict = f; return AddFolderResult.Nested; }
        }
        list.Add(new BackupFolder(path, UniqueTarget(list, path)));
        return AddFolderResult.Added;
    }

    /// <summary>"Projects" for C:\Projects; "Projects (2)" when another listed folder already has that name.</summary>
    public static string UniqueTarget(IEnumerable<BackupFolder> list, string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        if (name.Length == 0) name = "Backup"; // a whole drive
        var used = new HashSet<string>(list.Select(f => f.Target).Concat(Reserved), StringComparer.OrdinalIgnoreCase);
        var target = name;
        for (int i = 2; used.Contains(target); i++) target = $"{name} ({i})";
        return target;
    }

    /// <summary>True when <paramref name="inner"/> lies under <paramref name="outer"/> (or is the same folder).</summary>
    public static bool Contains(string outer, string inner) =>
        (Normalize(inner).TrimEnd('\\') + "\\").StartsWith(Normalize(outer).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) =>
        string.Equals(Normalize(a).TrimEnd('\\'), Normalize(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Forward slashes and a trailing backslash do not make a different folder; "D:\" stays a root.</summary>
    private static string Normalize(string path)
    {
        var p = path.Trim().Replace('/', '\\').TrimEnd('\\');
        return p.EndsWith(':') ? p + "\\" : p;
    }
}
