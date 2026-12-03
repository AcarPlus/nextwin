namespace NextWin.Core.IO;

public enum FolderProblem { None, Empty, NotAbsolute, BadCharacters, DriveRoot }

/// <summary>A target folder nextwin can write a package into safely: absolute, not a drive root, no characters that break paths.</summary>
public static class FolderCheck
{
    public static FolderProblem Check(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return FolderProblem.Empty;
        var f = folder.Trim();
        if (f.IndexOfAny(new[] { '"', '*', '?', '<', '>', '|' }) >= 0 || f.Any(char.IsControl)) return FolderProblem.BadCharacters;
        if (!Path.IsPathFullyQualified(f)) return FolderProblem.NotAbsolute;
        var root = Path.GetPathRoot(f);
        if (root != null && string.Equals(root.TrimEnd('\\'), f.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)) return FolderProblem.DriveRoot;
        return FolderProblem.None;
    }
}
