using System.Globalization;
using System.Xml.Linq;
using NextWin.Core.Registry;

namespace NextWin.Core.Startup;

/// <summary>Where a startup entry is registered.</summary>
public enum StartupSource
{
    /// <summary>HKCU\...\Run: this user.</summary>
    RunUser,
    /// <summary>HKLM\...\Run: every user (64-bit).</summary>
    RunMachine,
    /// <summary>HKLM\...\WOW6432Node\...\Run: every user (32-bit programs).</summary>
    RunMachine32,
    /// <summary>The user's Startup folder.</summary>
    FolderUser,
    /// <summary>The all-users Startup folder.</summary>
    FolderCommon,
    /// <summary>A Task Scheduler task with a logon trigger (shown, managed in Task Scheduler).</summary>
    LogonTask
}

public sealed record StartupEntry(string Name, string Command, StartupSource Source, bool Enabled, DateTime? DisabledUtc = null)
{
    /// <summary>Run value or Startup-folder file: switched on/off like Task Manager does. Logon tasks are read-only here.</summary>
    public bool CanToggle => Source != StartupSource.LogonTask;
    /// <summary>Needs administrator rights to switch (all-users entries).</summary>
    public bool IsMachineWide => Source is StartupSource.RunMachine or StartupSource.RunMachine32 or StartupSource.FolderCommon;
    /// <summary>"Spotify.lnk" → "Spotify"; Run values and tasks keep their name.</summary>
    public string DisplayName => Source is StartupSource.FolderUser or StartupSource.FolderCommon
        ? Path.GetFileNameWithoutExtension(Name) : Name;
}

/// <summary>File names in the two Startup folders; swapped for a fake in tests.</summary>
public interface IStartupFolders
{
    IReadOnlyList<string> Files(bool common);
    string FolderPath(bool common);
}

/// <summary>Task Scheduler task definitions (path + XML); swapped for a fake in tests.</summary>
public interface ITaskDefinitions
{
    IEnumerable<(string Path, string Xml)> Read();
}

/// <summary>
/// Lists startup entries and turns them on/off exactly the way Task Manager's Startup tab does: through the
/// Explorer\StartupApproved values (first byte even = enabled, odd = disabled, then the FILETIME it was disabled).
/// The Run values and the shortcut files themselves are never touched, so every change is reversible.
/// </summary>
public sealed class StartupManager
{
    public const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    private const string EnabledBytes = "020000000000000000000000";

    private readonly IRegistryStore _reg;
    private readonly IStartupFolders _folders;
    private readonly ITaskDefinitions? _tasks;

    public StartupManager(IRegistryStore reg, IStartupFolders folders, ITaskDefinitions? tasks = null)
    {
        _reg = reg;
        _folders = folders;
        _tasks = tasks;
    }

    public List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        AddRun(list, StartupSource.RunUser);
        AddRun(list, StartupSource.RunMachine);
        AddRun(list, StartupSource.RunMachine32);
        AddFolder(list, StartupSource.FolderUser);
        AddFolder(list, StartupSource.FolderCommon);
        if (_tasks != null)
        {
            foreach (var (path, xml) in SafeTasks())
                if (LogonTaskParser.Parse(path, xml) is { } e) list.Add(e);
        }
        return list.OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private IEnumerable<(string, string)> SafeTasks()
    {
        try { return _tasks!.Read().ToList(); }
        catch { return Array.Empty<(string, string)>(); }
    }

    private void AddRun(List<StartupEntry> list, StartupSource src)
    {
        var (hive, path) = RunKey(src);
        foreach (var name in _reg.ValueNames(hive, path))
        {
            if (string.IsNullOrEmpty(name)) continue; // the (Default) value is not a startup entry
            var cmd = _reg.Get(hive, path, name)?.Text ?? "";
            var state = _reg.Get(hive, ApprovedRoot + "\\" + ApprovedSubKey(src), name);
            list.Add(new StartupEntry(name, cmd, src, IsEnabled(state), DisabledAt(state)));
        }
    }

    private void AddFolder(List<StartupEntry> list, StartupSource src)
    {
        bool common = src == StartupSource.FolderCommon;
        IReadOnlyList<string> files;
        try { files = _folders.Files(common); }
        catch { return; }
        foreach (var file in files)
        {
            if (string.Equals(file, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var state = _reg.Get(ApprovedHive(src), ApprovedRoot + "\\" + ApprovedSubKey(src), file);
            string folder;
            try { folder = _folders.FolderPath(common); } catch { folder = ""; }
            list.Add(new StartupEntry(file, Path.Combine(folder, file), src, IsEnabled(state), DisabledAt(state)));
        }
    }

    /// <summary>Writes the StartupApproved value. Never deletes anything.</summary>
    public void SetEnabled(StartupEntry e, bool enabled, DateTime nowUtc)
    {
        if (!e.CanToggle) throw new InvalidOperationException("This entry is managed in Task Scheduler.");
        var value = new RegValue(RegKind.Binary, enabled ? EnabledBytes : DisabledBytes(nowUtc));
        _reg.Set(ApprovedHive(e.Source), ApprovedRoot + "\\" + ApprovedSubKey(e.Source), e.Name, value);
    }

    public static (RegHive Hive, string Path) RunKey(StartupSource src) => src switch
    {
        StartupSource.RunUser => (RegHive.CurrentUser, RunPath),
        StartupSource.RunMachine => (RegHive.LocalMachine, RunPath),
        StartupSource.RunMachine32 => (RegHive.LocalMachine, Run32Path),
        _ => throw new ArgumentOutOfRangeException(nameof(src))
    };

    public static RegHive ApprovedHive(StartupSource src) =>
        src is StartupSource.RunUser or StartupSource.FolderUser ? RegHive.CurrentUser : RegHive.LocalMachine;

    public static string ApprovedSubKey(StartupSource src) => src switch
    {
        StartupSource.RunUser or StartupSource.RunMachine => "Run",
        StartupSource.RunMachine32 => "Run32",
        StartupSource.FolderUser or StartupSource.FolderCommon => "StartupFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(src))
    };

    /// <summary>No value = enabled (Windows default). Otherwise the first byte decides: even = enabled, odd = disabled.</summary>
    public static bool IsEnabled(RegValue? v)
    {
        if (v is null || v.Kind != RegKind.Binary || v.Text.Length < 2) return true;
        return !byte.TryParse(v.Text[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b) || (b & 1) == 0;
    }

    /// <summary>When it was disabled (bytes 4..11 are a FILETIME), if the value says so.</summary>
    public static DateTime? DisabledAt(RegValue? v)
    {
        if (IsEnabled(v) || v!.Text.Length < 24) return null;
        try
        {
            var bytes = Convert.FromHexString(v.Text[..24]);
            long ft = BitConverter.ToInt64(bytes, 4);
            return ft <= 0 ? null : DateTime.FromFileTimeUtc(ft);
        }
        catch { return null; }
    }

    public static string DisabledBytes(DateTime nowUtc)
    {
        var ft = BitConverter.GetBytes(nowUtc.ToFileTimeUtc()); // little-endian like Task Manager writes it
        return "03000000" + Convert.ToHexString(ft).ToLowerInvariant();
    }
}

/// <summary>Reads Task Scheduler XML: tasks with a logon trigger, outside Microsoft's own folder.</summary>
public static class LogonTaskParser
{
    public static StartupEntry? Parse(string taskPath, string xml)
    {
        var p = taskPath.Replace('/', '\\').TrimStart('\\');
        if (p.StartsWith(@"Microsoft\", StringComparison.OrdinalIgnoreCase)) return null;
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return null; }
        var root = doc.Root;
        if (root == null) return null;

        var triggers = Child(root, "Triggers")?.Elements().Where(e => e.Name.LocalName == "LogonTrigger").ToList();
        if (triggers == null || triggers.Count == 0) return null;

        bool taskEnabled = !string.Equals(Child(Child(root, "Settings"), "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        bool anyTrigger = triggers.Any(t => !string.Equals(Child(t, "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase));

        var exec = Child(root, "Actions")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Exec");
        var cmd = Child(exec, "Command")?.Value.Trim() ?? "";
        var args = Child(exec, "Arguments")?.Value.Trim();
        if (!string.IsNullOrEmpty(args)) cmd = cmd + " " + args;

        var name = p.Contains('\\') ? p[(p.LastIndexOf('\\') + 1)..] : p;
        return new StartupEntry(name.Length == 0 ? p : name, cmd, StartupSource.LogonTask, taskEnabled && anyTrigger);
    }

    private static XElement? Child(XElement? e, string local) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == local);
}

/// <summary>The real Startup folders.</summary>
public sealed class WindowsStartupFolders : IStartupFolders
{
    public string FolderPath(bool common) =>
        Environment.GetFolderPath(common ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);

    public IReadOnlyList<string> Files(bool common)
    {
        var dir = FolderPath(common);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.EnumerateFiles(dir).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList();
    }
}

/// <summary>Task definitions from %windir%\System32\Tasks (readable as administrator), Microsoft's folder skipped.</summary>
public sealed class WindowsTaskDefinitions : ITaskDefinitions
{
    public IEnumerable<(string Path, string Xml)> Read()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks");
        if (!Directory.Exists(root)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(root, "*", opts))
        {
            var rel = Path.GetRelativePath(root, file);
            if (rel.StartsWith("Microsoft" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            string xml;
            try
            {
                if (new FileInfo(file).Length > 1_000_000) continue;
                xml = File.ReadAllText(file); // Task XML is UTF-16 with a BOM; ReadAllText detects it
            }
            catch { continue; }
            yield return (rel, xml);
        }
    }
}
