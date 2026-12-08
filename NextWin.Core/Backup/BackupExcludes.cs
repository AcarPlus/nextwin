namespace NextWin.Core.Backup;

/// <summary>
/// What the folder backup skips: things that can be downloaded or built again (.venv, node_modules, build output, caches).
/// Text format, one entry per line: "name/" skips every folder with that name (* and ? allowed), "*.ext" skips matching
/// files, "path:a\b" skips only that folder under the source. "#" starts a comment; a comment line right above entries
/// names their group. bin/, obj/ and packages/ are skipped only when a .NET project file sits next to them.
/// </summary>
public sealed class BackupExcludes
{
    public const string DefaultText = """
        # Python
        .venv/
        venv/
        __pycache__/
        .pytest_cache/
        .mypy_cache/
        .ruff_cache/
        .tox/
        *.pyc
        *.pyo

        # Node / web
        node_modules/
        .next/
        .nuxt/
        .parcel-cache/
        .turbo/

        # Build output
        dist/
        build/
        build_*/
        dist-*/
        publish/
        artifacts/
        rel-*/
        TestResults/
        .gradle/
        .kotlin/
        .cxx/

        # Editor and tool caches
        .vs/
        .idea/
        .cache/
        .webview/

        # Temporary files
        *.tmp
        ~$*
        Thumbs.db
        """;

    private static readonly string[] DotNetProjects = { ".csproj", ".vbproj", ".fsproj", ".sln", ".slnx" };

    private readonly List<string> _dirs = new(), _files = new();
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> DirPatterns => _dirs;
    public IReadOnlyList<string> FilePatterns => _files;
    public IReadOnlyCollection<string> Paths => _paths;

    public static BackupExcludes Default { get; } = Parse(DefaultText);

    public static BackupExcludes Parse(string? text)
    {
        var ex = new BackupExcludes();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var s = raw.Split('#', 2)[0].Trim();
            if (s.Length == 0) continue;
            if (s.StartsWith("path:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("yol:", StringComparison.OrdinalIgnoreCase))
                ex._paths.Add(s[(s.IndexOf(':') + 1)..].Trim().Replace('/', '\\').Trim('\\'));
            else if (s.EndsWith('/') || s.EndsWith('\\'))
                ex._dirs.Add(s.TrimEnd('/', '\\').ToLowerInvariant());
            else
                ex._files.Add(s.ToLowerInvariant());
        }
        return ex;
    }

    /// <param name="rel">The folder's path under the source root.</param>
    /// <param name="siblings">Names of the entries next to the folder (to find a .NET project for bin/obj/packages).</param>
    public bool SkipDir(string name, string rel, IReadOnlyList<string> siblings)
    {
        if (_paths.Contains(rel)) return true;
        var a = name.ToLowerInvariant();
        if (a is "bin" or "obj" or "packages")
            return siblings.Any(s => DotNetProjects.Any(e => s.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
        return _dirs.Any(p => Glob(p, a));
    }

    public bool SkipFile(string name)
    {
        if (name.EndsWith(BackupScanner.TempSuffix, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(BackupScanner.OldTempSuffix, StringComparison.OrdinalIgnoreCase)) return true;
        var a = name.ToLowerInvariant();
        return _files.Any(p => Glob(p, a));
    }

    /// <summary>Wildcard match with * (any run) and ? (one character); the caller lower-cases both sides.</summary>
    public static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t])) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
