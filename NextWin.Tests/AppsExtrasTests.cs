using NextWin.Core.Apps;
using NextWin.ViewModels;

namespace NextWin.Tests;

public class SnapshotBuilderTests
{
    [Fact]
    public void Only_ticked_named_apps_are_saved_and_the_originals_are_untouched()
    {
        var apps = new List<AppEntry>
        {
            new() { Name = "Alpha", Source = AppSource.Winget, PackageId = "Alpha.App", Version = "1.0" },
            new() { Name = "Off", Source = AppSource.Winget, PackageId = "Off.App", Selected = false },
            new() { Name = " ", Source = AppSource.Manual }
        };
        var snap = SnapshotBuilder.Create(apps, "Windows test", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.Equal(new[] { "Alpha" }, snap.Apps.Select(a => a.Name));
        Assert.Equal("Windows test", snap.Windows);
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), snap.CreatedUtc);
        Assert.NotSame(apps[0], snap.Apps[0]);
        Assert.False(apps[1].Selected);
    }

    [Fact]
    public void Round_trips_through_json()
    {
        var snap = SnapshotBuilder.Create(new[]
        {
            new AppEntry { Name = "Alpha", Source = AppSource.Store, PackageId = "9NALPHA" },
            new AppEntry { Name = "Gamma", Source = AppSource.Manual, Link = "https://gamma.example" }
        }, null);
        var back = AppSnapshot.FromJson(snap.ToJson());
        Assert.Equal(2, back.Apps.Count);
        Assert.True(back.Apps[0].OneClick);
        Assert.False(back.Apps[1].OneClick);
        Assert.Equal("https://gamma.example", back.Apps[1].Link);
    }
}

public class ManualInstallTests
{
    [Fact]
    public void Vendor_link_wins()
    {
        var a = new AppEntry { Name = "Gamma", Link = " https://gamma.example/get " };
        Assert.Equal("https://gamma.example/get", ManualInstall.LinkFor(a));
        Assert.True(ManualInstall.HasVendorLink(a));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("calc.exe")]
    public void Anything_but_a_web_link_falls_back_to_a_search(string? link)
    {
        var a = new AppEntry { Name = "Gamma Tool", Publisher = "Gamma & Co", Link = link };
        var url = ManualInstall.LinkFor(a);
        Assert.StartsWith("https://www.google.com/search?q=", url);
        Assert.Contains("Gamma%20Tool", url);
        Assert.DoesNotContain("&Co", url); // the & is escaped, not a second parameter
        Assert.False(ManualInstall.HasVendorLink(a));
    }
}

public class PageNavigationTests
{
    [Fact]
    public void Starts_on_maintenance()
    {
        var n = new PageNavigation();
        Assert.True(n.ShowMaintenance);
        Assert.False(n.ShowSettings);
        Assert.False(n.ShowApps);
    }

    [Fact]
    public void Pills_are_exclusive_and_off_returns_to_maintenance()
    {
        var n = new PageNavigation();
        var raised = new List<string>();
        n.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        n.ShowSettings = true;
        Assert.True(n.ShowSettings);
        Assert.Contains(nameof(PageNavigation.ShowMaintenance), raised);

        n.ShowApps = true; // switching straight from Settings to My apps
        Assert.True(n.ShowApps);
        Assert.False(n.ShowSettings);
        Assert.False(n.ShowMaintenance);

        n.ShowSettings = false; // not the active page: no effect
        Assert.True(n.ShowApps);

        n.ShowApps = false;
        Assert.True(n.ShowMaintenance);
        Assert.Equal(AppPage.Maintenance, n.Page);
    }

    [Fact]
    public void Maintenance_pill_switches_back_and_cannot_be_switched_off()
    {
        var n = new PageNavigation { ShowApps = true };
        n.ShowMaintenance = true;
        Assert.Equal(AppPage.Maintenance, n.Page);
        Assert.False(n.ShowApps);

        var raised = new List<string>();
        n.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);
        n.ShowMaintenance = false; // clicking the active pill again
        Assert.True(n.ShowMaintenance);
        Assert.Contains(nameof(PageNavigation.ShowMaintenance), raised); // the pill re-reads "on"
    }

    [Fact]
    public void Switching_notifies_every_pill()
    {
        var n = new PageNavigation { ShowSettings = true };
        var raised = new List<string>();
        n.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);
        n.ShowApps = true;
        Assert.Contains(nameof(PageNavigation.ShowSettings), raised);
        Assert.Contains(nameof(PageNavigation.ShowApps), raised);
    }
}
