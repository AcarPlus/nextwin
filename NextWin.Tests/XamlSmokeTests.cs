using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NextWin.Core.Apps;
using NextWin.Core.Drivers;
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
        if (root is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) list.Add(tb.Text);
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

        // ---- My apps: save, restore, drivers ----
        var fs = new MemoryFileSystem();
        var runner = new FakeProcessRunner((_, _, _) => 0);
        var apps = new AppsViewModel(_ => Task.FromResult(new ScanResult(new List<AppEntry>
            {
                new() { Name = "Alpha", Source = AppSource.Winget, PackageId = "Alpha.App" },
                new() { Name = "Beta", Source = AppSource.Manual }
            }, true, null)), runner, new NoDialogs(), () => true, () => @"D:\Docs");
        apps.Drivers = new DriversViewModel(new DriverBackup(runner, fs), fs, new DriversViewModelTests.FakeDialogs(), true, () => @"D:\Docs");
        apps.ScanAsync().GetAwaiter().GetResult();
        var ap = new AppsPage { DataContext = apps };
        Shows(ap, "Alpha");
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
        var listing = new FakeProcessRunner((_, _, on) =>
        {
            on("Name          Id              Version  Available  Source");
            on("--------------------------------------------------------");
            on("Gamma         Gamma.App       1.0      1.1        winget");
            return 0;
        });
        apps.Updates = new UpdatesViewModel(listing, () => true);
        apps.Updates.ScanAsync().GetAwaiter().GetResult();
        apps.ShowUpdates = true;
        Shows(ap, "Gamma.App");
        apps.ShowDrivers = true;
        Shows(ap, Loc("DrBackupTitle"));
    }
}
