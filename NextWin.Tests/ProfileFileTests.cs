using NextWin.Core.Apps;
using NextWin.Core.Profile;
using NextWin.Core.Registry;
using NextWin.Core.Tweaks;

namespace NextWin.Tests;

/// <summary>Profile file round trip, old app lists, ids from the catalog. All data is made up.</summary>
public class ProfileFileTests
{
    private static readonly DateTime Created = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);

    private static List<AppEntry> Apps() => new()
    {
        new AppEntry { Name = "Alpha Editor", Publisher = "Alpha Inc", Version = "1.2", Source = AppSource.Winget, PackageId = "Alpha.Editor" },
        new AppEntry { Name = "Beta Player", Source = AppSource.Store, PackageId = "9NBETAPLAYER" },
        new AppEntry { Name = "Gamma Tool", Source = AppSource.Manual, Link = "https://gamma.example/download" },
        new AppEntry { Name = "Unticked", Source = AppSource.Winget, PackageId = "No.Thanks", Selected = false }
    };

    [Fact]
    public void Round_trip_keeps_apps_and_tweaks()
    {
        var ids = TweakCatalog.All.Take(3).Select(t => t.Id).ToList();
        var json = ProfileFile.ToJson(ProfileFile.Create(Apps(), ids, "Windows test", Created));
        Assert.Contains("\"Format\": \"nextwin-profile\"", json);

        var p = ProfileFile.Parse(json);
        Assert.False(p.IsAppListOnly);
        Assert.Equal(new[] { "Alpha Editor", "Beta Player", "Gamma Tool" }, p.Apps.Select(a => a.Name));
        Assert.Equal(AppSource.Store, p.Apps[1].Source);
        Assert.Equal("https://gamma.example/download", p.Apps[2].Link);
        Assert.Equal(ids, p.TweakIds);
        Assert.Equal(Created, p.CreatedUtc);
        Assert.Equal("Windows test", p.Windows);
    }

    [Fact]
    public void Old_app_list_still_loads()
    {
        var json = SnapshotBuilder.Create(Apps(), "Windows old", Created).ToJson();
        var p = ProfileFile.Parse(json);
        Assert.True(p.IsAppListOnly);
        Assert.Empty(p.TweakIds);
        Assert.Equal(3, p.Apps.Count);
    }

    [Fact]
    public void Hand_edited_profile_is_sanitized()
    {
        const string json = """
            {
              "Format": "nextwin-profile", "Version": 1,
              "Apps": [
                { "Name": "Bad", "Source": "Winget", "PackageId": "x & del C:\\*" },
                { "Name": "", "Source": "Winget", "PackageId": "Empty.Name" },
                { "Name": "Phish", "Source": "Manual", "Link": "file:///C:/Windows/System32/cmd.exe" }
              ],
              "Tweaks": [ "fileExt", "FILEEXT", "rm -rf", "", "x;y", "fineId_2" ],
            }
            """;
        var p = ProfileFile.Parse(json);
        Assert.Equal(new[] { "Bad", "Phish" }, p.Apps.Select(a => a.Name));
        Assert.Null(p.Apps[0].PackageId);
        Assert.Equal(AppSource.Manual, p.Apps[0].Source);
        Assert.Null(p.Apps[1].Link);
        Assert.Equal(new[] { "fileExt", "fineId_2" }, p.TweakIds);
    }

    [Theory]
    [InlineData("""{ "Format": "something-else", "Apps": [] }""")]
    [InlineData("""[1, 2, 3]""")]
    [InlineData("""not json""")]
    [InlineData("""{ "Apps": [] }""")]
    [InlineData("""{ "Format": "nextwin-profile", "Version": 99 }""")]
    [InlineData("""{ "Format": "nextwin-apps", "Version": 99, "Apps": [] }""")]
    public void Other_files_are_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => ProfileFile.Parse(json));

    [Fact]
    public void Profile_without_tweaks_section_loads()
    {
        var p = ProfileFile.Parse("""{ "Format": "nextwin-profile", "Version": 1, "Apps": [ { "Name": "A", "Source": "Manual" } ] }""");
        Assert.Single(p.Apps);
        Assert.Empty(p.TweakIds);
        Assert.False(p.IsAppListOnly);
    }

    [Fact]
    public void Applied_ids_come_from_the_engine_and_resolve_against_the_catalog()
    {
        var reg = new MemoryRegistryStore();
        var engine = new TweakEngine(reg, new TweakBackupStore(null), 26100);
        var userTweaks = TweakCatalog.All.Where(t => !t.RequiresAdmin).Take(2).ToList();
        foreach (var t in userTweaks) Assert.True(engine.Apply(t).Ok);

        var ids = ProfileFile.AppliedTweakIds(engine, TweakCatalog.All);
        Assert.Equal(userTweaks.Select(t => t.Id).Order(), ids.Order());

        var (known, unknown) = ProfileFile.Resolve(ids.Append("removedInFuture"), TweakCatalog.All);
        Assert.Equal(userTweaks.Select(t => t.Id).Order(), known.Select(t => t.Id).Order());
        Assert.Equal(new[] { "removedInFuture" }, unknown);
    }

    [Fact]
    public void Suggested_name_is_dated() =>
        Assert.Equal("nextwin-profil-2026-11-26.json", ProfileFile.SuggestedName(new DateTime(2026, 11, 26)));
}
