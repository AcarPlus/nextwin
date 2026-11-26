using System.Globalization;
using Microsoft.Win32;

namespace NextWin.Core.Registry;

public enum RegHive { CurrentUser, LocalMachine }

public enum RegKind { DWord, String, ExpandString, QWord, Binary }

/// <summary>
/// A registry value kept as kind + invariant text, so it round-trips through JSON backups unchanged.
/// DWORD/QWORD are unsigned decimal, binary is lowercase hex without separators.
/// </summary>
public sealed record RegValue(RegKind Kind, string Text)
{
    public static RegValue DWord(uint v) => new(RegKind.DWord, v.ToString(CultureInfo.InvariantCulture));
    public static RegValue Str(string s) => new(RegKind.String, s);

    public bool SameAs(RegValue? other)
    {
        if (other is null || other.Kind != Kind) return false;
        return Kind switch
        {
            RegKind.DWord or RegKind.QWord => ulong.TryParse(Text, out var a) && ulong.TryParse(other.Text, out var b) && a == b,
            RegKind.Binary => string.Equals(Text, other.Text, StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(Text, other.Text, StringComparison.Ordinal)
        };
    }

    public override string ToString() => Kind switch
    {
        RegKind.DWord => $"{Text} (DWORD)",
        RegKind.QWord => $"{Text} (QWORD)",
        RegKind.Binary => $"{Text} (BINARY)",
        _ => $"\"{Text}\""
    };
}

public static class RegPath
{
    public static string HiveName(RegHive h) => h == RegHive.CurrentUser ? "HKCU" : "HKLM";
    public static string Display(RegHive h, string path, string? name = null) =>
        name is null ? $@"{HiveName(h)}\{path}" : $@"{HiveName(h)}\{path} : {(name.Length == 0 ? "(Default)" : name)}";
    public static string? Parent(string path)
    {
        int i = path.LastIndexOf('\\');
        return i <= 0 ? null : path[..i];
    }
}

/// <summary>The registry operations nextwin needs; swapped for an in-memory store in tests.</summary>
public interface IRegistryStore
{
    bool KeyExists(RegHive hive, string path);
    RegValue? Get(RegHive hive, string path, string name);
    IReadOnlyList<string> SubKeyNames(RegHive hive, string path);
    /// <summary>Names of the values in a key (empty when the key does not exist).</summary>
    IReadOnlyList<string> ValueNames(RegHive hive, string path);
    /// <summary>Writes a value, creating missing keys.</summary>
    void Set(RegHive hive, string path, string name, RegValue value);
    void DeleteValue(RegHive hive, string path, string name);
    /// <summary>Deletes the key only when it has no values and no subkeys. Returns true if it was deleted (or already gone).</summary>
    bool DeleteKeyIfEmpty(RegHive hive, string path);
}

/// <summary>The real registry, always the 64-bit view.</summary>
public sealed class WindowsRegistryStore : IRegistryStore
{
    private static RegistryKey Base(RegHive h) =>
        RegistryKey.OpenBaseKey(h == RegHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);

    public bool KeyExists(RegHive hive, string path)
    {
        using var b = Base(hive);
        using var k = b.OpenSubKey(path);
        return k != null;
    }

    public RegValue? Get(RegHive hive, string path, string name)
    {
        using var b = Base(hive);
        using var k = b.OpenSubKey(path);
        if (k == null) return null;
        var raw = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw == null) return null;
        return k.GetValueKind(name) switch
        {
            RegistryValueKind.DWord => new RegValue(RegKind.DWord, unchecked((uint)(int)raw).ToString(CultureInfo.InvariantCulture)),
            RegistryValueKind.QWord => new RegValue(RegKind.QWord, unchecked((ulong)(long)raw).ToString(CultureInfo.InvariantCulture)),
            RegistryValueKind.ExpandString => new RegValue(RegKind.ExpandString, (string)raw),
            RegistryValueKind.Binary => new RegValue(RegKind.Binary, Convert.ToHexString((byte[])raw).ToLowerInvariant()),
            RegistryValueKind.String => new RegValue(RegKind.String, (string)raw),
            // Multi-string and others are not something nextwin writes; expose them as text for display only.
            _ => new RegValue(RegKind.String, raw is string[] arr ? string.Join("\n", arr) : raw.ToString() ?? "")
        };
    }

    public IReadOnlyList<string> SubKeyNames(RegHive hive, string path)
    {
        using var b = Base(hive);
        using var k = b.OpenSubKey(path);
        return k?.GetSubKeyNames() ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> ValueNames(RegHive hive, string path)
    {
        using var b = Base(hive);
        using var k = b.OpenSubKey(path);
        return k?.GetValueNames() ?? Array.Empty<string>();
    }

    public void Set(RegHive hive, string path, string name, RegValue value)
    {
        using var b = Base(hive);
        using var k = b.CreateSubKey(path, writable: true);
        switch (value.Kind)
        {
            case RegKind.DWord:
                k.SetValue(name, unchecked((int)uint.Parse(value.Text, CultureInfo.InvariantCulture)), RegistryValueKind.DWord); break;
            case RegKind.QWord:
                k.SetValue(name, unchecked((long)ulong.Parse(value.Text, CultureInfo.InvariantCulture)), RegistryValueKind.QWord); break;
            case RegKind.ExpandString:
                k.SetValue(name, value.Text, RegistryValueKind.ExpandString); break;
            case RegKind.Binary:
                k.SetValue(name, Convert.FromHexString(value.Text), RegistryValueKind.Binary); break;
            default:
                k.SetValue(name, value.Text, RegistryValueKind.String); break;
        }
    }

    public void DeleteValue(RegHive hive, string path, string name)
    {
        using var b = Base(hive);
        using var k = b.OpenSubKey(path, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    }

    public bool DeleteKeyIfEmpty(RegHive hive, string path)
    {
        using var b = Base(hive);
        using (var k = b.OpenSubKey(path))
        {
            if (k == null) return true;
            if (k.ValueCount > 0 || k.SubKeyCount > 0) return false;
        }
        b.DeleteSubKey(path, throwOnMissingSubKey: false);
        return true;
    }
}

/// <summary>In-memory registry for tests and previews. Paths are case-insensitive like the real one.</summary>
public sealed class MemoryRegistryStore : IRegistryStore
{
    private readonly Dictionary<string, Dictionary<string, RegValue>> _keys = new(StringComparer.OrdinalIgnoreCase);

    private static string K(RegHive h, string path) => RegPath.HiveName(h) + "\\" + path.Trim('\\');

    public int WriteCount { get; private set; }

    public bool KeyExists(RegHive hive, string path)
    {
        var k = K(hive, path);
        return _keys.ContainsKey(k);
    }

    public RegValue? Get(RegHive hive, string path, string name) =>
        _keys.TryGetValue(K(hive, path), out var vals) && vals.TryGetValue(name, out var v) ? v : null;

    public IReadOnlyList<string> SubKeyNames(RegHive hive, string path)
    {
        var prefix = K(hive, path) + "\\";
        return _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<string> ValueNames(RegHive hive, string path) =>
        _keys.TryGetValue(K(hive, path), out var vals) ? vals.Keys.ToList() : new List<string>();

    public void Set(RegHive hive, string path, string name, RegValue value)
    {
        WriteCount++;
        // Create every ancestor, like RegistryKey.CreateSubKey does.
        var parts = path.Trim('\\').Split('\\');
        for (int i = 1; i <= parts.Length; i++)
        {
            var k = K(hive, string.Join('\\', parts.Take(i)));
            if (!_keys.ContainsKey(k)) _keys[k] = new(StringComparer.OrdinalIgnoreCase);
        }
        _keys[K(hive, path)][name] = value;
    }

    public void DeleteValue(RegHive hive, string path, string name)
    {
        WriteCount++;
        if (_keys.TryGetValue(K(hive, path), out var vals)) vals.Remove(name);
    }

    public bool DeleteKeyIfEmpty(RegHive hive, string path)
    {
        var k = K(hive, path);
        if (!_keys.TryGetValue(k, out var vals)) return true;
        if (vals.Count > 0 || SubKeyNames(hive, path).Count > 0) return false;
        WriteCount++;
        _keys.Remove(k);
        return true;
    }

    /// <summary>Test helper: creates an empty key (and its ancestors).</summary>
    public void CreateKey(RegHive hive, string path)
    {
        var parts = path.Trim('\\').Split('\\');
        for (int i = 1; i <= parts.Length; i++)
        {
            var k = K(hive, string.Join('\\', parts.Take(i)));
            if (!_keys.ContainsKey(k)) _keys[k] = new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
