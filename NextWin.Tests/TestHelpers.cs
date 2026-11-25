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
