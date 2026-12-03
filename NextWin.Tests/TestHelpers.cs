using NextWin.Core.Apps;
using NextWin.Core.Registry;

namespace NextWin.Tests;

/// <summary>Wraps the in-memory registry and starts throwing after a number of writes (simulates access denied mid-apply).</summary>
internal sealed class FailingRegistryStore : IRegistryStore
{
    private readonly IRegistryStore _inner;
    private int _writesLeft;

    public FailingRegistryStore(IRegistryStore inner, int writesBeforeFailure)
    {
        _inner = inner;
        _writesLeft = writesBeforeFailure;
    }

    public bool Armed { get; set; } = true;

    private void Write()
    {
        if (!Armed) return;
        if (_writesLeft-- <= 0) throw new UnauthorizedAccessException("simulated access denied");
    }

    public bool KeyExists(RegHive hive, string path) => _inner.KeyExists(hive, path);
    public RegValue? Get(RegHive hive, string path, string name) => _inner.Get(hive, path, name);
    public IReadOnlyList<string> SubKeyNames(RegHive hive, string path) => _inner.SubKeyNames(hive, path);
    public IReadOnlyList<string> ValueNames(RegHive hive, string path) => _inner.ValueNames(hive, path);
    public void Set(RegHive hive, string path, string name, RegValue value) { Write(); _inner.Set(hive, path, name, value); }
    public void DeleteValue(RegHive hive, string path, string name) { Write(); _inner.DeleteValue(hive, path, name); }
    public bool DeleteKeyIfEmpty(RegHive hive, string path) { Write(); return _inner.DeleteKeyIfEmpty(hive, path); }
}

/// <summary>Records calls instead of starting processes.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<string, string, Action<string>, int> _handler;
    public List<string> Calls { get; } = new();

    public FakeProcessRunner(Func<string, string, Action<string>, int> handler) => _handler = handler;

    public Task<int> RunAsync(string file, string args, Action<string> onLine, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add($"{file} {args}");
        return Task.FromResult(_handler(file, args, onLine));
    }
}

/// <summary>A fresh temp folder per test, removed afterwards.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nextwin-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { /* best effort */ } }
}

/// <summary>An in-memory file system (paths case-insensitive). Files can be marked locked to simulate "in use".</summary>
internal sealed class MemoryFileSystem : NextWin.Core.IO.IFileSystem
{
    private readonly Dictionary<string, NextWin.Core.IO.FileItem> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Locked { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Deleted { get; } = new();

    private static string Norm(string p) => p.TrimEnd('\\');

    public void AddFile(string path, long length, DateTime? lastWriteUtc = null)
    {
        _files[Norm(path)] = new NextWin.Core.IO.FileItem(Norm(path), length, lastWriteUtc ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        for (var d = System.IO.Path.GetDirectoryName(Norm(path)); !string.IsNullOrEmpty(d); d = System.IO.Path.GetDirectoryName(d))
            _dirs.Add(Norm(d));
    }

    public bool Exists(string path) => _files.ContainsKey(Norm(path));
    public bool DirectoryExists(string path) => _dirs.Contains(Norm(path));
    public void CreateDirectory(string path) => _dirs.Add(Norm(path));

    private static bool Under(string path, string root) => path.StartsWith(Norm(root) + "\\", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<NextWin.Core.IO.FileItem> EnumerateFiles(string root, string pattern = "*")
    {
        var ext = pattern.StartsWith("*.") ? pattern[1..] : null;
        return _files.Values.Where(f => Under(f.Path, root) && (ext == null || f.Path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public IEnumerable<string> EnumerateDirectories(string root) => _dirs.Where(d => Under(d, root)).ToList();

    public void DeleteFile(string path)
    {
        if (Locked.Contains(Norm(path))) throw new IOException("The process cannot access the file because it is being used by another process.");
        if (!_files.Remove(Norm(path))) throw new FileNotFoundException(path);
        Deleted.Add(Norm(path));
    }

    public bool TryDeleteEmptyDirectory(string path)
    {
        var p = Norm(path);
        if (HasEntries(p)) return false;
        return _dirs.Remove(p);
    }

    public bool HasEntries(string dir) => _files.Keys.Any(f => Under(f, dir)) || _dirs.Any(d => Under(d, dir));
}

/// <summary>Answers the yes/no and folder questions of a page.</summary>
internal sealed class FakeDialogs : NextWin.ViewModels.IUiDialogs
{
    public bool Answer = true;
    public string? Folder;
    public List<string> Asked { get; } = new();
    public bool Confirm(string message, bool warning = true) { Asked.Add(message); return Answer; }
    public string? PickFolder(string initialDir) => Folder;
}
