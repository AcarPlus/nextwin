using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NextWin.Core.Apps;
using NextWin.Core.IO;
using NextWin.Core.Registry;
using NextWin.Core.Startup;
using NextWin.Core.Tweaks;
using NextWin.ViewModels;
using NextWin.Views;

namespace NextWin.Tests;

/// <summary>
/// Builds the pages off-screen with the app's real resources (no window is created or shown) and lays them out in
/// every mode, so a broken StaticResource, template or binding path fails here instead of at the user's desk.
/// Everything behind the pages is fake.
/// </summary>
public class XamlSmokeTests
{
    private sealed class NoDialogs : IAppsDialogs
    {
        public string? PickSavePath(string suggestedName, string initialDir) => null;
        public string? PickOpenPath(string initialDir) => null;
        public void OpenUrl(string url) { }
    }

    private sealed class Folders : IStartupFolders
    {
        public IReadOnlyList<string> Files(bool common) => common ? Array.Empty<string>() : new[] { "Notes.lnk" };
        public string FolderPath(bool common) => @"X:\Startup";
    }

    private static readonly List<string> BindingErrors = new();

    private sealed class Listener : System.Diagnostics.TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message != null && message.Contains("BindingExpression path error")) lock (BindingErrors) BindingErrors.Add(message);
        }
    }

    private static void Layout(FrameworkElement e)
    {
        e.Measure(new Size(1100, 720));
        e.Arrange(new Rect(0, 0, 1100, 720));
        e.UpdateLayout();
    }

    /// <summary>Texts of the visible TextBlocks under an element (proves templates really were generated).</summary>
    private static List<string> Texts(DependencyObject root)
    {
        var list = new List<string>();
        if (root is UIElement { Visibility: not Visibility.Visible }) return list;
        if (root is TextBlock tb)
        {
            // Text set through <Run>s is not in TextBlock.Text.
            var t = !string.IsNullOrEmpty(tb.Text) ? tb.Text : new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text;
            if (!string.IsNullOrEmpty(t)) list.Add(t);
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) list.AddRange(Texts(VisualTreeHelper.GetChild(root, i)));
        return list;
    }

    private static string Loc(string key) => NextWin.Infrastructure.Loc.Instance[key];

    private static void Shows(FrameworkElement page, string text)
    {
        Layout(page);
        var texts = Texts(page);
        if (!texts.Any(t => t.Contains(text))) throw new Xunit.Sdk.XunitException($"'{text}' not shown. Visible: {string.Join(" | ", texts.Take(60))}");
    }

    [Fact]
    public void Pages_build_and_lay_out_in_every_mode()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Run(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        lock (BindingErrors) Assert.True(BindingErrors.Count == 0, string.Join(Environment.NewLine, BindingErrors.Distinct()));
    }

    private static void Run()
    {
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new Listener());
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;

        var app = Application.Current as App ?? new App();
        app.InitializeComponent();

        // Self-check: the listener really sees a broken binding path.
        var probe = new TextBlock { DataContext = new object() };
        probe.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("NoSuchProperty"));
        Layout(probe);
        lock (BindingErrors)
        {
            if (BindingErrors.Count == 0) throw new Xunit.Sdk.XunitException("binding error listener is not working");
            BindingErrors.Clear();
        }

        // ---- Settings: recommended + startup apps ----
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, StartupManager.RunPath, "Chat", RegValue.Str("chat.exe"));
        var tweaks = new TweaksViewModel(new TweakEngine(reg, new TweakBackupStore(null), 26100), true, TweakCatalog.Visible);
        tweaks.ConfigureRestorePoint(() => Task.FromResult(true), () => true, _ => { });
        var startup = new StartupViewModel(new StartupManager(reg, new Folders()), false);
        tweaks.Startup = startup;
        startup.LoadAsync().GetAwaiter().GetResult();
        var tp = new TweaksPage { DataContext = tweaks };
        Layout(tp);
        tweaks.ShowStartup = true;
        Shows(tp, "chat.exe");

        // ---- My apps: restore a profile, unneeded apps ----
        var runner = new FakeProcessRunner((_, _, _) => 0);
        var apps = new AppsViewModel(_ => Task.FromResult(new ScanResult(new List<AppEntry>
            {
                new() { Name = "Alpha", Source = AppSource.Winget, PackageId = "Alpha.App" },
                new() { Name = "Beta", Source = AppSource.Manual }
            }, true, null)), runner, new NoDialogs(), () => true, () => @"D:\Docs");
        apps.ScanAsync().GetAwaiter().GetResult();
        var ap = new AppsPage { DataContext = apps };
        apps.ProfileTweaks = new TweaksProfileAdapter(tweaks, () => Task.FromResult(true));
        using (var dir = new TempDir())
        {
            var path = dir.File("p.json");
            File.WriteAllText(path, NextWin.Core.Profile.ProfileFile.ToJson(NextWin.Core.Profile.ProfileFile.Create(
                new[] { new AppEntry { Name = "Alpha", Source = AppSource.Winget, PackageId = "Alpha.App" } },
                new[] { TweakCatalog.Visible[0].Id, "unknownTweak" }, null)));
            apps.LoadFrom(path);
        }
        apps.ShowRestore = true;
        Shows(ap, "unknownTweak");
        Shows(ap, Loc("PrApplyButton"));
        var appx = new FakeProcessRunner((_, args, on) =>
        {
            if (!BloatAppsTests.Decode(args).Contains("'P|'")) { on("removed"); return 0; }
            foreach (var n in new[] { "Clipchamp.Clipchamp", "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.WindowsFeedbackHub",
                         "Microsoft.Todos", "Microsoft.GamingApp", "Microsoft.YourPhone" })
                on($"P|{n}|1.0|False");
            on("V|Microsoft.MicrosoftSolitaireCollection|4.0|");
            return 0;
        });
        apps.Bloat = new BloatViewModel(new BloatRemover(appx), true);
        apps.Bloat.ScanAsync().GetAwaiter().GetResult();
        apps.Bloat.SafeItems[0].Selected = true;
        apps.Bloat.SafeItems[2].Selected = true;
        apps.ShowBloat = true;
        Shows(ap, Loc("BlGroupCareful"));
        Shows(ap, Loc("Bl_clipchamp_D"));
        Shot(ap, "nextwin-gereksiz-uygulamalar.png");
        apps.Bloat.RemoveSelectedAsync().GetAwaiter().GetResult();
        Shows(ap, Loc("BlSt_Removed"));
        Shot(ap, "nextwin-gereksiz-kaldirildi.png");

        // ---- My apps: back up folders (changes, environment, skip list) ----
        using (var bdir = new TempDir())
        {
            var src = bdir.File("Projects");
            BackupTests.Projects(src);
            var usb = bdir.File("usb") + "\\";
            var root = NextWin.Core.Backup.BackupDisks.BackupRootOf(usb);
            NextWin.Core.Backup.BackupDisks.Mark(root, DateTime.Now);
            BackupTests.Write(root, @"Projects\notes.txt", "old", BackupTests.T0.AddDays(-3));
            BackupTests.Write(root, @"Projects\app\main.py", "print('hi')", BackupTests.T0);
            BackupTests.Write(root, @"Projects\old\draft.md", "gone");
            File.WriteAllText(Path.Combine(root, NextWin.Core.Backup.BackupDisks.LastBackupName), "Son yedek: 2026-12-01 18:05\n");
            var rec = BackupTests.SampleRecord();
            rec.Venvs[@"app\.venv"] = new NextWin.Core.Backup.VenvInfo { Python = "3.11", Packages = new() { "six==1.16.0" } };
            rec.Save(Path.Combine(root, NextWin.Core.Backup.BackupDisks.EnvName));
            var disks = new[]
            {
                new NextWin.Core.Backup.BackupDisk(usb, "Backup USB", 128L << 30, 96L << 30, true, true),
                new NextWin.Core.Backup.BackupDisk(bdir.File("e") + "\\", "Data", 1L << 40, 300L << 30, false, false),
            };
            var photos = bdir.File("Photos");
            BackupTests.Write(photos, @"2026\a.jpg", "jpg", BackupTests.T0);
            var bvm = new BackupViewModel(() => disks, BackupTests.NewPc(new List<string>()), new BackupOptions { Source = src });
            bvm.AddFolders(new[] { photos });
            var ctx0 = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            try { bvm.EnsureStartedAsync().GetAwaiter().GetResult(); }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(ctx0); }
            apps.Backup = bvm;
            apps.ShowBackup = true;
            Shows(ap, "Tool.csproj");
            Shows(ap, photos);
            Shows(ap, Loc("BkChoose"));
            Shows(ap, Loc("BkKind_Deleted"));
            Shows(ap, bvm.BackupButtonText);
            Shot(ap, "nextwin-yedekle.png");
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            try { bvm.CheckEnvAsync().GetAwaiter().GetResult(); }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(ctx0); }
            bvm.ShowEnv = true;
            Shows(ap, Loc("BkEnvGroupVenv"));
            Shows(ap, "Node.js");
            Shows(ap, bvm.InstallEnvText);
            Shot(ap, "nextwin-yedekle-ortam.png");
            bvm.ShowExcludes = true;
            Shows(ap, Loc("BkExcludesReset"));
            Shot(ap, "nextwin-yedekle-haric.png");
            bvm.ShowChanges = true;
        }

        // ---- My apps: phone gallery (start, code) ----
        using (var pdir = new TempDir())
        {
            var pvm = new PhoneViewModel(new PhoneOptions { Target = pdir.File("Photos"), AlsoIn = new() { @"D:\Old photos" } }, runner, false);
            apps.Phone = pvm;
            apps.ShowPhone = true;
            Shows(ap, Loc("PhStart"));
            Shows(ap, @"D:\Old photos");
            Shot(ap, "nextwin-telefon.png");
            var ctx0 = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            // Started before it is shown: its changes arrive on another thread.
            var open = new PhoneViewModel(new PhoneOptions { Target = pdir.File("Photos") }, runner, false)
            { ListenOn = System.Net.IPAddress.Loopback, Addresses = () => new[] { "192.168.1.20" } };
            try { open.StartAsync().GetAwaiter().GetResult(); }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(ctx0); }
            apps.Phone = open;
            Shows(ap, Loc("PhScan"));
            Shot(ap, "nextwin-telefon-kod.png");
            open.Shutdown();
            apps.ShowBackup = true;
        }

        // ---- My apps: grouped list with search + pills, setup files tab, restore with "Install" ----
        var grouped = new AppsViewModel(_ => Task.FromResult(new ScanResult(new List<AppEntry>
            {
                new() { Name = "Visual Studio Code", Publisher = "Microsoft", Version = "1.96", Source = AppSource.Winget, PackageId = "Microsoft.VisualStudioCode" },
                new() { Name = "Discord", Publisher = "Discord Inc.", Version = "1.0.9", Source = AppSource.Winget, PackageId = "Discord.Discord" },
                new() { Name = "WhatsApp", Publisher = "WhatsApp Inc.", Source = AppSource.Store, PackageId = "9NKSQGP7F2NH" },
                new() { Name = "Internet Download Manager", Publisher = "Tonec Inc.", Version = "6.42", Source = AppSource.Manual },
                new() { Name = "Revo Uninstaller Pro", Publisher = "VS Revo Group", Version = "5.3", Source = AppSource.Manual },
            }, true, null)), runner, new NoDialogs(), () => true, () => @"D:\Docs");
        grouped.ScanAsync().GetAwaiter().GetResult();
        grouped.Bloat = apps.Bloat;
        var gp = new AppsPage { DataContext = grouped };

        using (var sdir = new TempDir())
        {
            var dl = sdir.File("Downloads");
            Directory.CreateDirectory(dl);
            File.WriteAllBytes(Path.Combine(dl, "idman642build25.exe"), new byte[180_000]);
            var mine = sdir.File("Kurulumlar");
            Directory.CreateDirectory(mine);
            grouped.Setups = new SetupsViewModel(grouped.ManualAppsAsync,
                new SetupFinder(new RealFileSystem(), new StaticDetails()), () => new[] { new SetupRoot(dl, SetupOrigin.Downloads) },
                new[] { mine }, _ => { }, new FakeDialogs(), _ => null, grouped.AppListJson, () => sdir.File("Docs"));
            grouped.Setups.WingetApps = grouped.WingetAppsAsync;
            grouped.Setups.Runner = new FakeProcessRunner((_, _, _) => 1);
            grouped.Setups.ProfileJson = grouped.ProfileJson;
            grouped.Setups.SelfExe = () => typeof(XamlSmokeTests).Assembly.Location;
            var kept = new SetupCache(Path.Combine(Path.GetTempPath(), "nextwin-kept-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(kept.Root);
            File.WriteAllBytes(Path.Combine(kept.Root, "a.exe"), new byte[5_000_000]);
            grouped.Setups.Downloads = new SetupDownloader(new FakeProcessRunner((_, _, _) => 1), kept);
            grouped.Setups.ScanAsync().GetAwaiter().GetResult();
            Assert.True(grouped.ShowSetups); // the first tab
            Shows(gp, grouped.Setups.KeptText);
            Shows(gp, Loc("SuKeptClear"));
            kept.Clear();
            Assert.True(grouped.Setups.ShowWingetGroup && grouped.Setups.ShowFoundGroup && grouped.Setups.ShowMissingGroup);
            grouped.Setups.WingetItems[0].Selected = false;
            Shows(gp, grouped.Setups.WingetHeaderText);
            Shows(gp, grouped.Setups.FoundHeaderText);
            Shows(gp, grouped.Setups.MissingHeaderText);
            Shows(gp, "idman642build25.exe");
            Shows(gp, Loc("SuNotFound"));
            Shows(gp, Loc("SuKindProfile"));
            Shows(gp, Loc("SuIncludeSelf"));
            Shot(gp, "nextwin-kurulum-dosyasi.png");
            grouped.Setups.UseProfile = true;
            grouped.Setups.IncludeWinget = true;
            Shot(gp, "nextwin-kurulum-secenekler.png");
            grouped.Setups.IncludeWinget = false;
            grouped.Setups.SearchText = "revo";
            Assert.False(grouped.Setups.ShowWingetGroup);
            Shows(gp, "Revo Uninstaller Pro");
            grouped.Setups.SearchText = "";

            grouped.Setups.Zip = false;
            grouped.Setups.CollectAsync().GetAwaiter().GetResult();
            Assert.False(File.Exists(Path.Combine(grouped.Setups.TargetFolder, SetupCollector.AppListName)));
            grouped.LoadFrom(Path.Combine(grouped.Setups.TargetFolder, SetupCollector.ProfileName));
            grouped.ShowRestore = true;
            Shows(gp, Loc("SuRun"));
            Shot(gp, "nextwin-kayittan-kur.png");
        }

        // ---- Maintenance: disk cleanup card with its "what will be deleted" list open ----
        var rig = new DiskCleanerTests.Rig();
        rig.Fs.AddFile(DiskCleanerTests.UserTemp + @"\setup\installer-cache.msi", 812_000_000, DiskCleanerTests.Old);
        rig.Fs.AddFile(DiskCleanerTests.UserTemp + @"\crash.dmp", 96_000_000, DiskCleanerTests.Old);
        rig.Fs.AddFile(DiskCleanerTests.WinTemp + @"\cbs.log", 4_500_000, DiskCleanerTests.Old);
        var clean = new NextWin.Models.MaintenanceTask("cleantemp", NextWin.Models.TaskCategory.Disk, true) { IsChecked = true };
        var steps = new CleanupSteps(rig.Cleaner, true);
        steps.Attach(new[] { clean });
        steps.RefreshEstimatesAsync(new[] { clean }).GetAwaiter().GetResult();
        var plan = new PlanVm(steps, clean);
        // Opened before the panel is built: the continuation runs off this thread (no dispatcher pumps here).
        var ctx = System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(null);
        try { steps.TogglePreviewAsync(clean).GetAwaiter().GetResult(); }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(ctx); }
        Assert.False(clean.PreviewBusy);
        var panel = new TaskPanel { DataContext = plan, Width = 520, Height = 720 };
        Layout(panel);
        Shows(panel, "installer-cache.msi");
        Shows(panel, Loc("ClPreviewFootnote"));
        Shot(panel, "nextwin-temizlik-onizleme.png");
    }

    /// <summary>Saves a picture of an off-screen element when NEXTWIN_SHOTS names a folder (manual visual checks).</summary>
    private static void Shot(FrameworkElement e, string name)
    {
        var dir = Environment.GetEnvironmentVariable("NEXTWIN_SHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        var size = new Size(double.IsNaN(e.Width) ? 1100 : e.Width, double.IsNaN(e.Height) ? 720 : e.Height);
        e.SetValue(TextElement.ForegroundProperty, Application.Current.FindResource("TextBrush"));
        e.Measure(size);
        e.Arrange(new Rect(size));
        e.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var bg = new System.Windows.Shapes.Rectangle { Width = e.ActualWidth, Height = e.ActualHeight, Fill = (Brush)Application.Current.FindResource("BgBrush") };
        bg.Measure(new Size(e.ActualWidth, e.ActualHeight));
        bg.Arrange(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
        bmp.Render(bg);
        bmp.Render(e);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(dir);
        using var f = File.Create(Path.Combine(dir, name));
        enc.Save(f);
    }

    private sealed class StaticDetails : IFileDetails
    {
        public (string? Product, string? Company, string? Description, string? Version) Read(string path) =>
            Path.GetFileName(path).StartsWith("idman", StringComparison.OrdinalIgnoreCase)
                ? ("Internet Download Manager", "Tonec Inc.", "Internet Download Manager Setup", "6.42.25") : default;
    }

    /// <summary>The parts of the main view model the maintenance plan panel binds to.</summary>
    public sealed class PlanVm
    {
        public PlanVm(CleanupSteps steps, NextWin.Models.MaintenanceTask task)
        {
            Tasks = new() { task };
            PlannedTasks = new() { task };
            TasksView = Tasks;
            CleanupPreviewCommand = new NextWin.Infrastructure.RelayCommand(p => _ = steps.TogglePreviewAsync((NextWin.Models.MaintenanceTask)p!));
        }
        public System.Collections.ObjectModel.ObservableCollection<NextWin.Models.MaintenanceTask> Tasks { get; }
        public System.Collections.ObjectModel.ObservableCollection<NextWin.Models.MaintenanceTask> PlannedTasks { get; }
        public System.Collections.IEnumerable TasksView { get; }
        public System.Windows.Input.ICommand RunCommand { get; } = new NextWin.Infrastructure.RelayCommand(_ => { });
        public System.Windows.Input.ICommand OpenLinkCommand { get; } = new NextWin.Infrastructure.RelayCommand(_ => { });
        public System.Windows.Input.ICommand CancelCommand { get; } = new NextWin.Infrastructure.RelayCommand(_ => { });
        public System.Windows.Input.ICommand CleanupPreviewCommand { get; }
        public System.Windows.Input.ICommand OpenCleanupFolderCommand { get; } = new NextWin.Infrastructure.RelayCommand(_ => { });
        public System.Windows.Input.ICommand RevealCleanupFileCommand { get; } = new NextWin.Infrastructure.RelayCommand(_ => { });
        public string StatusText => "";
        public string ProgressText => "";
        public double Progress => 0;
    }
}
