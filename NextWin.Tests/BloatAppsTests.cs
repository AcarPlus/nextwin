using System.Globalization;
using System.Resources;
using System.Text;
using NextWin.Core.Apps;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>My apps › Unneeded apps: catalog guards, PowerShell scripts, scan parsing and the tab's flow (fake PowerShell).</summary>
public class BloatAppsTests
{
    // ---- catalog ----
    [Fact]
    public void No_catalog_app_is_a_protected_package()
    {
        foreach (var s in BloatCatalog.All)
            Assert.False(BloatCatalog.IsProtected(s.Prefix ? s.Name + "Something" : s.Name), s.Id);
    }

    [Fact]
    public void Catalog_ids_and_names_are_unique_and_safe()
    {
        Assert.Equal(BloatCatalog.All.Count, BloatCatalog.All.Select(s => s.Id).Distinct().Count());
        Assert.Equal(BloatCatalog.All.Count, BloatCatalog.All.Select(s => s.Name.ToLowerInvariant()).Distinct().Count());
        Assert.All(BloatCatalog.All, s => Assert.True(BloatRemover.IsSafeName(s.Name.TrimEnd('.')), s.Name));
    }

    [Fact]
    public void Every_catalog_app_has_a_title_and_description_in_both_languages()
    {
        var rm = new ResourceManager("NextWin.Resources.Features", typeof(NextWin.Infrastructure.Loc).Assembly);
        foreach (var lang in new[] { "en", "tr" })
        {
            var c = CultureInfo.GetCultureInfo(lang);
            foreach (var s in BloatCatalog.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(rm.GetString("Bl_" + s.Id, c)), $"{lang} Bl_{s.Id}");
                Assert.False(string.IsNullOrWhiteSpace(rm.GetString("Bl_" + s.Id + "_D", c)), $"{lang} Bl_{s.Id}_D");
            }
        }
        Assert.Equal("Güvenle kaldırılabilir", rm.GetString("BlGroupSafe", CultureInfo.GetCultureInfo("tr")));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.VCLibs.140.00.UWPDesktop")]
    [InlineData("Microsoft.HEVCVideoExtension")]
    [InlineData("Microsoft.VP9VideoExtensions")]
    [InlineData("Microsoft.XboxIdentityProvider")]
    [InlineData("Microsoft.GamingServices")]
    [InlineData("MicrosoftWindows.Client.WebExperience")]
    [InlineData("Microsoft.Windows.Photos")]
    [InlineData("Microsoft.ScreenSketch")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("")]
    public void System_packages_are_protected(string name) => Assert.True(BloatCatalog.IsProtected(name));

    [Theory]
    [InlineData("Clipchamp.Clipchamp")]
    [InlineData("Microsoft.BingNews")]
    [InlineData("Microsoft.GamingApp")]
    public void Catalog_apps_are_not_protected(string name) => Assert.False(BloatCatalog.IsProtected(name));

    [Fact]
    public void Match_keeps_catalog_apps_only_safe_first_and_merges_provisioned_copies()
    {
        var items = BloatCatalog.Match(new[]
        {
            new AppxPackage("Microsoft.GamingApp", "2.1", false, false),
            new AppxPackage("Clipchamp.Clipchamp", "3.0", false, false),
            new AppxPackage("Clipchamp.Clipchamp", "3.0", false, true),
            new AppxPackage("Microsoft.BingNews", "4.0", false, true),
            new AppxPackage("king.com.CandyCrushSaga", "1.0", false, false),
            new AppxPackage("Microsoft.WindowsStore", "22", false, false),
            new AppxPackage("Microsoft.Todos", "2.0", true, false),       // NonRemovable: never offered
            new AppxPackage("Some.OtherApp", "1.0", false, false),
        });
        Assert.Equal(new[] { "Clipchamp.Clipchamp", "Microsoft.BingNews", "king.com.CandyCrushSaga", "Microsoft.GamingApp" },
            items.Select(i => i.PackageName));
        var clip = items[0];
        Assert.True(clip.Installed && clip.Provisioned);
        var news = items[1];
        Assert.False(news.Installed);
        Assert.True(news.Provisioned);
        Assert.Equal("candycrush", items[2].Spec.Id);
        Assert.Equal(BloatLevel.Careful, items[3].Spec.Level);
    }

    // ---- scripts ----
    [Fact]
    public void Scan_output_is_parsed_and_noise_ignored()
    {
        var list = BloatRemover.ParseScan(new[]
        {
            "P|Clipchamp.Clipchamp|3.0.1|False", "V|Microsoft.BingNews|4.1|", "P|Microsoft.Todos|2.0|True",
            "WARNING: something", "", "P||1|False", "X|foo|1"
        });
        Assert.Equal(3, list.Count);
        Assert.Equal(new AppxPackage("Clipchamp.Clipchamp", "3.0.1", false, false), list[0]);
        Assert.Equal(new AppxPackage("Microsoft.BingNews", "4.1", false, true), list[1]);
        Assert.True(list[2].NonRemovable);
    }

    [Theory]
    [InlineData("a'; Remove-Item C:\\ -Recurse; '")]
    [InlineData("two words")]
    [InlineData("$env:x")]
    [InlineData("")]
    public void Remove_script_refuses_unsafe_names(string name) =>
        Assert.Throws<ArgumentException>(() => BloatRemover.RemoveScript(name, true));

    [Fact]
    public void Remove_script_covers_all_users_and_new_users_only_when_asked()
    {
        var s = BloatRemover.RemoveScript("Clipchamp.Clipchamp", true);
        Assert.Contains("$n = 'Clipchamp.Clipchamp'", s);
        Assert.Contains("Remove-AppxPackage -Package $x.PackageFullName -AllUsers", s);
        Assert.Contains("Remove-AppxProvisionedPackage", s);
        Assert.DoesNotContain("Remove-AppxProvisionedPackage", BloatRemover.RemoveScript("Clipchamp.Clipchamp", false));
    }

    [Fact]
    public void Scripts_are_passed_encoded()
    {
        var args = BloatRemover.EncodedArgs("'ü' | Out-Null");
        Assert.StartsWith("-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ", args);
        Assert.Equal("'ü' | Out-Null", Decode(args));
    }

    [Fact]
    public async Task Protected_package_is_never_sent_to_PowerShell()
    {
        var runner = new FakeProcessRunner((_, _, _) => 0);
        var item = new BloatItem(BloatCatalog.All[0], "Microsoft.WindowsStore", null, true, false);
        Assert.False(await new BloatRemover(runner).RemoveAsync(item, true, _ => { }, CancellationToken.None));
        Assert.Empty(runner.Calls);
    }

    // ---- tab flow ----
    internal static string Decode(string args) =>
        Encoding.Unicode.GetString(Convert.FromBase64String(args[(args.LastIndexOf(' ') + 1)..]));

    private sealed class Rig
    {
        public readonly List<string> Removed = new();
        public readonly List<string> Scripts = new();
        public readonly HashSet<string> Failing = new();
        public readonly DriversViewModelTests.FakeDialogs Dialogs = new();
        public readonly List<string> Opened = new();
        public bool BeforeAnswer = true;
        public int BeforeCalls;
        public FakeProcessRunner Runner { get; }
        public BloatViewModel Vm { get; }

        public Rig(bool elevated = true)
        {
            Runner = new FakeProcessRunner((file, args, on) =>
            {
                Assert.Equal(BloatRemover.Exe, file);
                var script = Decode(args);
                Scripts.Add(script);
                if (script.Contains("'P|'"))
                {
                    on("P|Clipchamp.Clipchamp|3.0|False");
                    on("P|Microsoft.BingWeather|4.0|False");
                    on("P|Microsoft.GamingApp|2.0|False");
                    on("P|Microsoft.WindowsStore|22|False");
                    return 0;
                }
                var name = script.Split('\'')[1];
                if (Failing.Contains(name)) { on("error: 0x80073CFA"); return 1; }
                Removed.Add(name);
                on("removed: " + name + "_1.0_x64");
                return 0;
            });
            Vm = new BloatViewModel(new BloatRemover(Runner), elevated, Dialogs,
                () => { BeforeCalls++; return Task.FromResult(BeforeAnswer); }, url => Opened.Add(url));
        }
    }

    [Fact]
    public async Task Scan_groups_apps_and_ticks_nothing()
    {
        var r = new Rig();
        await r.Vm.ScanAsync();
        Assert.Equal(new[] { "Clipchamp.Clipchamp", "Microsoft.BingWeather" }, r.Vm.SafeItems.Select(i => i.PackageName));
        Assert.Equal(new[] { "Microsoft.GamingApp" }, r.Vm.CarefulItems.Select(i => i.PackageName));
        Assert.Equal(0, r.Vm.SelectedCount);
        Assert.False(r.Vm.RemoveCommand.CanExecute(null));
        Assert.False(r.Vm.ShowEmpty);

        r.Vm.SelectSafeCommand.Execute(null);
        Assert.Equal(2, r.Vm.SelectedCount);
        Assert.False(r.Vm.CarefulItems[0].Selected);
        Assert.True(r.Vm.RemoveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Remove_asks_makes_restore_point_and_removes_ticked_apps()
    {
        var r = new Rig();
        await r.Vm.ScanAsync();
        r.Vm.SafeItems[0].Selected = true;
        r.Vm.CarefulItems[0].Selected = true;
        r.Failing.Add("Microsoft.GamingApp");
        await r.Vm.RemoveSelectedAsync();

        Assert.Single(r.Dialogs.Asked);
        Assert.Equal(1, r.BeforeCalls);
        Assert.Equal(new[] { "Clipchamp.Clipchamp" }, r.Removed);
        Assert.Equal(BloatStatus.Removed, r.Vm.SafeItems[0].Status);
        Assert.False(r.Vm.SafeItems[0].Selected);
        Assert.Equal(BloatStatus.Failed, r.Vm.CarefulItems[0].Status);
        Assert.Equal(BloatStatus.None, r.Vm.SafeItems[1].Status);
        Assert.True(r.Vm.MessageIsError);
        Assert.Equal(2, r.Vm.Done);
        Assert.Contains("0x80073CFA", r.Vm.LogText);
        Assert.Contains(r.Scripts, s => s.Contains("Remove-AppxProvisionedPackage"));
    }

    [Fact]
    public async Task Nothing_is_removed_when_the_user_says_no_or_the_restore_point_is_refused()
    {
        var r = new Rig();
        await r.Vm.ScanAsync();
        r.Vm.SafeItems[0].Selected = true;
        r.Dialogs.Answer = false;
        await r.Vm.RemoveSelectedAsync();
        Assert.Equal(0, r.BeforeCalls);
        r.Dialogs.Answer = true;
        r.BeforeAnswer = false;
        await r.Vm.RemoveSelectedAsync();
        Assert.Empty(r.Removed);
        Assert.True(r.Vm.MessageIsError);
    }

    [Fact]
    public async Task New_users_switch_off_keeps_the_provisioned_copy()
    {
        var r = new Rig();
        await r.Vm.ScanAsync();
        r.Vm.AlsoNewUsers = false;
        r.Vm.SafeItems[1].Selected = true;
        await r.Vm.RemoveSelectedAsync();
        Assert.Equal(new[] { "Microsoft.BingWeather" }, r.Removed);
        Assert.DoesNotContain(r.Scripts.Skip(1), s => s.Contains("Remove-AppxProvisionedPackage"));
    }

    [Fact]
    public async Task Without_admin_rights_nothing_can_be_removed()
    {
        var r = new Rig(elevated: false);
        await r.Vm.ScanAsync();
        r.Vm.SafeItems[0].Selected = true;
        Assert.True(r.Vm.ShowAdminWarning);
        Assert.False(r.Vm.RemoveCommand.CanExecute(null));
        await r.Vm.RemoveSelectedAsync();
        Assert.Empty(r.Removed);
    }

    [Fact]
    public async Task Removed_app_offers_the_Store_search_by_English_name()
    {
        var r = new Rig();
        await r.Vm.ScanAsync();
        r.Vm.SafeItems[1].StoreCommand.Execute(null);
        Assert.Equal(new[] { "ms-windows-store://search/?query=MSN%20Weather" }, r.Opened);
    }

    [Fact]
    public async Task Empty_state_when_no_catalog_app_is_installed()
    {
        var runner = new FakeProcessRunner((_, _, on) => { on("P|Microsoft.WindowsStore|22|False"); return 0; });
        var vm = new BloatViewModel(new BloatRemover(runner), true);
        await vm.ScanAsync();
        Assert.True(vm.ShowEmpty);
        Assert.False(vm.HasItems);
    }

    [Fact]
    public async Task Apps_page_scans_when_the_tab_opens()
    {
        var r = new Rig();
        var apps = new AppsViewModel(_ => Task.FromResult(new ScanResult(new List<AppEntry>(), true, null)),
            r.Runner, new NoAppsDialogs(), () => true, () => @"D:\Docs") { Bloat = r.Vm };
        Assert.True(apps.HasBloat);
        apps.ShowBloat = true;
        await Task.Yield();
        Assert.Equal(AppsMode.Bloat, apps.Mode);
        Assert.Equal(3, r.Vm.SafeItems.Count + r.Vm.CarefulItems.Count);
        apps.ShowBloat = false;
        Assert.Equal(AppsMode.Save, apps.Mode);
    }

    private sealed class NoAppsDialogs : IAppsDialogs
    {
        public string? PickSavePath(string suggestedName, string initialDir) => null;
        public string? PickOpenPath(string initialDir) => null;
        public void OpenUrl(string url) { }
    }
}
