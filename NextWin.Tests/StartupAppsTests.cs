using NextWin.Core.Registry;
using NextWin.Core.Startup;

namespace NextWin.Tests;

/// <summary>Startup entries on an in-memory registry and fake folders: nothing on the machine is read or written.</summary>
public class StartupAppsTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 9, 15, 0, DateTimeKind.Utc);

    private sealed class FakeFolders : IStartupFolders
    {
        public List<string> User { get; } = new();
        public List<string> Common { get; } = new();
        public IReadOnlyList<string> Files(bool common) => common ? Common : User;
        public string FolderPath(bool common) => common ? @"X:\Common\Startup" : @"X:\User\Startup";
    }

    private sealed class FakeTasks : ITaskDefinitions
    {
        public List<(string, string)> Items { get; } = new();
        public IEnumerable<(string Path, string Xml)> Read() => Items;
    }

    private static string Approved(string sub) => StartupManager.ApprovedRoot + "\\" + sub;

    private static (StartupManager M, MemoryRegistryStore Reg, FakeFolders F, FakeTasks T) New()
    {
        var reg = new MemoryRegistryStore();
        var f = new FakeFolders();
        var t = new FakeTasks();
        return (new StartupManager(reg, f, t), reg, f, t);
    }

    [Fact]
    public void Lists_run_keys_folders_and_logon_tasks()
    {
        var (m, reg, f, t) = New();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("\"C:\\Apps\\chat.exe\" --min"));
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "", RegValue.Str("ignored default value"));
        reg.Set(RegHive.LocalMachine, StartupManager.RunPath, "Audio", RegValue.Str("audio.exe"));
        reg.Set(RegHive.LocalMachine, StartupManager.Run32Path, "Updater", RegValue.Str("upd.exe"));
        f.User.Add("Notes.lnk");
        f.User.Add("desktop.ini");
        f.Common.Add("Sync.lnk");
        t.Items.Add((@"Vendor\Helper", TaskXml(true, true)));

        var list = m.List();
        Assert.Equal(new[] { "Audio", "Chat", "Helper", "Notes", "Sync", "Updater" }, list.Select(e => e.DisplayName));
        Assert.All(list, e => Assert.True(e.Enabled));
        Assert.Equal(StartupSource.RunMachine32, list.Single(e => e.Name == "Updater").Source);
        Assert.Equal(@"X:\User\Startup\Notes.lnk", list.Single(e => e.Name == "Notes.lnk").Command);
        Assert.False(list.Single(e => e.Name == "Helper").CanToggle);
        Assert.True(list.Single(e => e.Name == "Sync.lnk").IsMachineWide);
    }

    [Fact]
    public void Disable_and_enable_write_only_startup_approved_like_task_manager()
    {
        var (m, reg, _, _) = New();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("chat.exe"));
        var e = Assert.Single(m.List());

        m.SetEnabled(e, false, Now);
        var v = reg.Get(RegHive.CurrentUser, Approved("Run"), "Chat")!;
        Assert.Equal(RegKind.Binary, v.Kind);
        Assert.StartsWith("03000000", v.Text);
        Assert.Equal(24, v.Text.Length);
        var listed = Assert.Single(m.List());
        Assert.False(listed.Enabled);
        Assert.Equal(Now, listed.DisabledUtc);
        // The Run value itself is untouched.
        Assert.Equal("chat.exe", reg.Get(RegHive.CurrentUser, StartupManager.RunPath, "Chat")!.Text);

        m.SetEnabled(listed, true, Now);
        Assert.Equal("020000000000000000000000", reg.Get(RegHive.CurrentUser, Approved("Run"), "Chat")!.Text);
        Assert.True(Assert.Single(m.List()).Enabled);
        Assert.Equal("chat.exe", reg.Get(RegHive.CurrentUser, StartupManager.RunPath, "Chat")!.Text);
    }

    [Theory]
    [InlineData(StartupSource.RunUser, RegHive.CurrentUser, "Run")]
    [InlineData(StartupSource.RunMachine, RegHive.LocalMachine, "Run")]
    [InlineData(StartupSource.RunMachine32, RegHive.LocalMachine, "Run32")]
    [InlineData(StartupSource.FolderUser, RegHive.CurrentUser, "StartupFolder")]
    [InlineData(StartupSource.FolderCommon, RegHive.LocalMachine, "StartupFolder")]
    public void Each_source_uses_task_managers_key(StartupSource src, RegHive hive, string sub)
    {
        var (m, reg, _, _) = New();
        m.SetEnabled(new StartupEntry("Item", "x", src, true), false, Now);
        Assert.False(StartupManager.IsEnabled(reg.Get(hive, Approved(sub), "Item")));
    }

    [Fact]
    public void Folder_items_are_switched_by_file_name()
    {
        var (m, reg, f, _) = New();
        f.Common.Add("Sync.lnk");
        reg.Set(RegHive.LocalMachine, Approved("StartupFolder"), "Sync.lnk", new RegValue(RegKind.Binary, "030000000000000000000000"));
        var e = Assert.Single(m.List());
        Assert.False(e.Enabled);
        Assert.Null(e.DisabledUtc); // FILETIME 0: disabled, time unknown
        m.SetEnabled(e, true, Now);
        Assert.True(Assert.Single(m.List()).Enabled);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("020000000000000000000000", true)]
    [InlineData("060000000000000000000000", true)]
    [InlineData("030000000000000000000000", false)]
    [InlineData("07000000aabbccdd00112233", false)]
    [InlineData("", true)]
    [InlineData("zz", true)]
    public void Enabled_flag_is_the_low_bit_of_the_first_byte(string? hex, bool expected)
    {
        RegValue? v = hex == null ? null : new RegValue(RegKind.Binary, hex);
        Assert.Equal(expected, StartupManager.IsEnabled(v));
    }

    [Fact]
    public void Non_binary_value_counts_as_enabled() =>
        Assert.True(StartupManager.IsEnabled(RegValue.DWord(3)));

    [Fact]
    public void Disabled_bytes_round_trip_the_time()
    {
        var hex = StartupManager.DisabledBytes(Now);
        Assert.Equal(Now, StartupManager.DisabledAt(new RegValue(RegKind.Binary, hex)));
    }

    [Fact]
    public void Logon_tasks_cannot_be_switched()
    {
        var (m, _, _, _) = New();
        Assert.Throws<InvalidOperationException>(() =>
            m.SetEnabled(new StartupEntry("T", "x", StartupSource.LogonTask, true), false, Now));
    }

    [Fact]
    public void Broken_task_source_does_not_break_the_list()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("chat.exe"));
        var m = new StartupManager(reg, new FakeFolders(), new ThrowingTasks());
        Assert.Single(m.List());
    }

    private sealed class ThrowingTasks : ITaskDefinitions
    {
        public IEnumerable<(string Path, string Xml)> Read() => throw new UnauthorizedAccessException();
    }

    // ---- Task Scheduler XML ----

    private static string TaskXml(bool enabled, bool logon, bool triggerEnabled = true) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>
            {(logon ? $"<LogonTrigger><Enabled>{(triggerEnabled ? "true" : "false")}</Enabled></LogonTrigger>" : "<TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary></TimeTrigger>")}
          </Triggers>
          <Settings><Enabled>{(enabled ? "true" : "false")}</Enabled></Settings>
          <Actions Context="Author"><Exec><Command>C:\Tools\helper.exe</Command><Arguments>/tray</Arguments></Exec></Actions>
        </Task>
        """.Trim();

    [Fact]
    public void Logon_task_is_parsed()
    {
        var e = LogonTaskParser.Parse(@"\Vendor\Helper Task", TaskXml(true, true))!;
        Assert.Equal("Helper Task", e.Name);
        Assert.Equal(@"C:\Tools\helper.exe /tray", e.Command);
        Assert.True(e.Enabled);
        Assert.Equal(StartupSource.LogonTask, e.Source);
    }

    [Fact]
    public void Disabled_task_or_trigger_is_disabled()
    {
        Assert.False(LogonTaskParser.Parse("A", TaskXml(false, true))!.Enabled);
        Assert.False(LogonTaskParser.Parse("A", TaskXml(true, true, triggerEnabled: false))!.Enabled);
    }

    [Theory]
    [InlineData("Vendor\\Timer", false)]
    [InlineData("Microsoft\\Windows\\Thing", true)]
    public void Non_logon_and_microsoft_tasks_are_ignored(string path, bool logon)
    {
        Assert.Null(LogonTaskParser.Parse(path, TaskXml(true, logon)));
    }

    [Fact]
    public void Broken_xml_is_ignored() => Assert.Null(LogonTaskParser.Parse("A", "<Task><Triggers>"));
}
