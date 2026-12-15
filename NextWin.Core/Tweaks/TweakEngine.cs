using System.Text.Json;
using System.Text.Json.Serialization;
using NextWin.Core.Registry;

namespace NextWin.Core.Tweaks;

/// <summary>Original state of one managed value, captured before the first apply.</summary>
public sealed record ValueBackup(RegHive Hive, string Path, string Name, RegValue? Original);

public sealed record TweakBackup(string TweakId, DateTime CapturedUtc, IReadOnlyList<ValueBackup> Values, IReadOnlyList<string> CreatedKeys, RegHive CreatedHive);

/// <summary>Keeps backups in a JSON file so reverting works across restarts of the app.</summary>
public sealed class TweakBackupStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string? _file;
    private readonly Dictionary<string, TweakBackup> _items = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="file">null = memory only (tests).</param>
    public TweakBackupStore(string? file)
    {
        _file = file;
        if (file == null || !File.Exists(file)) return;
        try
        {
            var list = JsonSerializer.Deserialize<List<TweakBackup>>(File.ReadAllText(file), Json);
            if (list != null) foreach (var b in list) _items[b.TweakId] = b;
        }
        catch { /* a corrupt backup file must not break the app; reverting then falls back to Windows defaults */ }
    }

    public TweakBackup? Get(string id) => _items.GetValueOrDefault(id);
    public bool Has(string id) => _items.ContainsKey(id);

    public void Put(TweakBackup b) { _items[b.TweakId] = b; Save(); }
    public void Remove(string id) { if (_items.Remove(id)) Save(); }

    private void Save()
    {
        if (_file == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_items.Values.ToList(), Json));
        File.Move(tmp, _file, overwrite: true);
    }
}

public sealed record TweakResult(Tweak Tweak, bool Ok, IReadOnlyList<RegOp> Ops, string? Error = null)
{
    /// <summary>Windows refused the write (access denied), as opposed to any other failure.</summary>
    public bool Denied { get; init; }
}

/// <summary>
/// Reads, applies and reverts tweaks. Every apply first records the original values (once, so repeated
/// applies keep the true original) and reverting restores exactly those values and removes keys nextwin created.
/// </summary>
public sealed class TweakEngine
{
    private readonly IRegistryStore _reg;
    private readonly TweakBackupStore _backups;
    private readonly int _build;

    public TweakEngine(IRegistryStore reg, TweakBackupStore backups, int windowsBuild)
    {
        _reg = reg;
        _backups = backups;
        _build = windowsBuild;
    }

    public bool IsSupported(Tweak t) => t.MinBuild == 0 || _build >= t.MinBuild;
    public bool HasBackup(Tweak t) => _backups.Has(t.Id);

    public TweakState GetState(Tweak t)
    {
        if (!IsSupported(t)) return TweakState.Unsupported;
        if (t.UserEquivalent is { } u && u.Desired.SameAs(_reg.Get(u.Hive, u.Path, u.Name))) return TweakState.On;
        int on = t.Settings.Count(s => s.Desired.SameAs(_reg.Get(s.Hive, s.Path, s.Name)));
        return on == 0 ? TweakState.Off : on == t.Settings.Count ? TweakState.On : TweakState.Partial;
    }

    /// <summary>Operations that would turn the tweak on (only values that differ).</summary>
    public IReadOnlyList<RegOp> PlanApply(Tweak t) =>
        t.Settings.Where(s => !s.Desired.SameAs(_reg.Get(s.Hive, s.Path, s.Name)))
            .Select(s => new RegOp(RegOpKind.SetValue, s.Hive, s.Path, s.Name, s.Desired)).ToList();

    /// <summary>Operations that would turn the tweak off: the backup if there is one, otherwise Windows defaults.</summary>
    public IReadOnlyList<RegOp> PlanRevert(Tweak t)
    {
        var ops = new List<RegOp>();
        var b = _backups.Get(t.Id);
        if (b != null)
        {
            foreach (var v in b.Values)
                ops.Add(v.Original is null
                    ? new RegOp(RegOpKind.DeleteValue, v.Hive, v.Path, v.Name)
                    : new RegOp(RegOpKind.SetValue, v.Hive, v.Path, v.Name, v.Original));
            foreach (var k in b.CreatedKeys) ops.Add(new RegOp(RegOpKind.DeleteKeyIfEmpty, b.CreatedHive, k));
        }
        else
        {
            foreach (var s in t.Settings)
                ops.Add(s.Default is null
                    ? new RegOp(RegOpKind.DeleteValue, s.Hive, s.Path, s.Name)
                    : new RegOp(RegOpKind.SetValue, s.Hive, s.Path, s.Name, s.Default));
            var hive = t.Settings.Count > 0 ? t.Settings[0].Hive : RegHive.CurrentUser;
            foreach (var k in t.CleanupKeys) ops.Add(new RegOp(RegOpKind.DeleteKeyIfEmpty, hive, k));
        }
        // Skip value writes that would change nothing.
        return ops.Where(o => o.Kind switch
        {
            RegOpKind.SetValue => !o.Value!.SameAs(_reg.Get(o.Hive, o.Path, o.Name!)),
            RegOpKind.DeleteValue => _reg.Get(o.Hive, o.Path, o.Name!) != null,
            _ => true
        }).ToList();
    }

    public TweakResult Apply(Tweak t, bool dryRun = false)
    {
        if (!IsSupported(t)) return new TweakResult(t, false, Array.Empty<RegOp>(), "unsupported");
        var ops = PlanApply(t);
        if (dryRun || ops.Count == 0) return new TweakResult(t, true, ops);
        try
        {
            if (!_backups.Has(t.Id)) _backups.Put(Capture(t));
            Execute(ops);
            return new TweakResult(t, true, ops);
        }
        catch (Exception ex)
        {
            // Nothing was written: no original to keep, so the card must not offer "Undo".
            if (IsDenied(ex) && PlanApply(t).Count == t.Settings.Count) DropUnusedBackup(t);
            return new TweakResult(t, false, ops, ex.Message) { Denied = IsDenied(ex) };
        }
    }

    public TweakResult Revert(Tweak t, bool dryRun = false)
    {
        var ops = PlanRevert(t);
        if (dryRun) return new TweakResult(t, true, ops);
        try
        {
            Execute(ops);
            _backups.Remove(t.Id);
            return new TweakResult(t, true, ops);
        }
        catch (Exception ex)
        {
            return new TweakResult(t, false, ops, ex.Message) { Denied = IsDenied(ex) };
        }
    }

    private static bool IsDenied(Exception ex) => ex is UnauthorizedAccessException or System.Security.SecurityException;

    /// <summary>After a refused apply: removes the empty keys it left behind and forgets the backup.</summary>
    private void DropUnusedBackup(Tweak t)
    {
        if (_backups.Get(t.Id) is not { } b) return;
        // An older backup with real originals belongs to an earlier, successful apply: keep it.
        if (b.Values.Any(v => !Same(v.Original, _reg.Get(v.Hive, v.Path, v.Name)))) return;
        foreach (var k in b.CreatedKeys)
            try { _reg.DeleteKeyIfEmpty(b.CreatedHive, k); } catch (Exception ex) when (IsDenied(ex) || ex is IOException) { }
        _backups.Remove(t.Id);
    }

    private static bool Same(RegValue? a, RegValue? b) => a is null ? b is null : a.SameAs(b);

    private TweakBackup Capture(Tweak t)
    {
        var values = t.Settings.Select(s => new ValueBackup(s.Hive, s.Path, s.Name, _reg.Get(s.Hive, s.Path, s.Name))).ToList();
        // Keys that do not exist yet will be created by the writes: remember them (deepest first) to remove them on revert.
        var created = new List<string>();
        var hive = t.Settings.Count > 0 ? t.Settings[0].Hive : RegHive.CurrentUser;
        foreach (var path in t.Settings.Where(s => s.Hive == hive).Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for (var p = path; p != null && !_reg.KeyExists(hive, p); p = RegPath.Parent(p))
                if (!created.Contains(p, StringComparer.OrdinalIgnoreCase)) created.Add(p);
        }
        created = created.OrderByDescending(p => p.Count(c => c == '\\')).ToList();
        return new TweakBackup(t.Id, DateTime.UtcNow, values, created, hive);
    }

    private void Execute(IEnumerable<RegOp> ops)
    {
        foreach (var o in ops)
        {
            switch (o.Kind)
            {
                case RegOpKind.SetValue: _reg.Set(o.Hive, o.Path, o.Name!, o.Value!); break;
                case RegOpKind.DeleteValue: _reg.DeleteValue(o.Hive, o.Path, o.Name!); break;
                case RegOpKind.DeleteKeyIfEmpty: _reg.DeleteKeyIfEmpty(o.Hive, o.Path); break;
            }
        }
    }
}
