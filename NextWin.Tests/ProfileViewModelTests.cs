using NextWin.Core.Apps;
using NextWin.Core.Profile;
using NextWin.Core.Registry;
using NextWin.Core.Tweaks;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>My apps: save / load / apply a profile. Fake winget, fake dialogs, in-memory registry; data made up.</summary>
public class ProfileViewModelTests
{
    private sealed class Dialogs : IAppsDialogs
    {
        public string? SavePath, OpenPath;
        public string? PickSavePath(string suggestedName, string initialDir) { Suggested = suggestedName; return SavePath; }
        public string? PickOpenPath(string initialDir) => OpenPath;
        public void OpenUrl(string url) { }
        public string? Suggested;
    }

    private sealed class FakeTweaks : IProfileTweaks
    {
        public Dictionary<string, ProfileTweakState> States { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Applied { get; } = new();
        public bool AllowRestorePoint = true;
        public int RestorePointCalls;
        public IReadOnlyList<string> AppliedIds() => States.Where(s => s.Value == ProfileTweakState.AlreadyOn).Select(s => s.Key).ToList();
        public string? TitleOf(string id) => States.ContainsKey(id) && States[id] != ProfileTweakState.Unknown ? "Title " + id : null;
        public ProfileTweakState StateOf(string id) => States.GetValueOrDefault(id, ProfileTweakState.Unknown);
        public Task<bool> BeforeApplyAsync() { RestorePointCalls++; return Task.FromResult(AllowRestorePoint); }
        public bool Apply(string id) { Applied.Add(id); return id != "breaks"; }
    }

    private sealed class Confirmer : IUiDialogs
    {
        public bool Answer = true;
        public List<string> Asked { get; } = new();
        public bool Confirm(string message, bool warning = true) { Asked.Add(message); return Answer; }
        public string? PickFolder(string initialDir) => null;
    }

    private static List<AppEntry> Apps() => new()
    {
        new AppEntry { Name = "Alpha Editor", Source = AppSource.Winget, PackageId = "Alpha.Editor" },
        new AppEntry { Name = "Gamma Tool", Source = AppSource.Manual }
    };

    private sealed record Env(AppsViewModel Vm, Dialogs Dlg, FakeProcessRunner Runner, FakeTweaks Tweaks, Confirmer Confirm, TempDir Dir);

    private static Env New(bool winget = true)
    {
        var dir = new TempDir();
        var dlg = new Dialogs();
        var runner = new FakeProcessRunner((_, _, _) => 0);
        var tweaks = new FakeTweaks();
        var confirm = new Confirmer();
        var vm = new AppsViewModel(_ => Task.FromResult(new ScanResult(Apps(), true, null)), runner, dlg, () => winget, () => dir.Path)
        {
            ProfileTweaks = tweaks,
            Confirmations = confirm
        };
        return new Env(vm, dlg, runner, tweaks, confirm, dir);
    }

    private static string WriteProfile(TempDir dir, IEnumerable<string> tweakIds)
    {
        var path = dir.File("profile.json");
        File.WriteAllText(path, ProfileFile.ToJson(ProfileFile.Create(Apps(), tweakIds, null)));
        return path;
    }

    [Fact]
    public async Task Save_profile_writes_apps_and_applied_tweaks()
    {
        var env = New();
        env.Tweaks.States["fileExt"] = ProfileTweakState.AlreadyOn;
        env.Tweaks.States["other"] = ProfileTweakState.Available;
        await env.Vm.ScanAsync();
        env.Dlg.SavePath = env.Dir.File("p.json");
        env.Vm.SaveProfile();
        Assert.StartsWith("nextwin-profil-", env.Dlg.Suggested);
        var p = ProfileFile.Parse(File.ReadAllText(env.Dlg.SavePath));
        Assert.Equal(new[] { "fileExt" }, p.TweakIds);
        Assert.Equal(2, p.Apps.Count);
        Assert.False(env.Vm.SaveMessageIsError);
        env.Dir.Dispose();
    }

    [Fact]
    public void Loading_a_profile_lists_its_tweaks_with_state()
    {
        var env = New();
        env.Tweaks.States["a"] = ProfileTweakState.Available;
        env.Tweaks.States["b"] = ProfileTweakState.AlreadyOn;
        env.Tweaks.States["c"] = ProfileTweakState.NeedsAdmin;
        env.Vm.LoadFrom(WriteProfile(env.Dir, new[] { "a", "b", "c", "gone" }));

        Assert.True(env.Vm.IsProfileLoaded);
        Assert.Equal(4, env.Vm.TweakItems.Count);
        Assert.Equal(new[] { true, false, false, false }, env.Vm.TweakItems.Select(t => t.Selected));
        Assert.Equal("gone", env.Vm.TweakItems[3].Title); // unknown id: shown by id
        Assert.Equal(1, env.Vm.SelectedTweakCount);
        Assert.Equal(env.Vm.InstallButtonText, NextWin.Infrastructure.Loc.Instance["PrApplyButton"]);
        env.Vm.TweakItems[1].Selected = true; // already on: cannot be ticked
        Assert.False(env.Vm.TweakItems[1].Selected);
        env.Dir.Dispose();
    }

    [Fact]
    public void Old_app_list_loads_without_tweaks()
    {
        var env = New();
        var path = env.Dir.File("old.json");
        File.WriteAllText(path, SnapshotBuilder.Create(Apps(), null).ToJson());
        env.Vm.LoadFrom(path);
        Assert.False(env.Vm.IsProfileLoaded);
        Assert.False(env.Vm.HasTweakItems);
        Assert.Single(env.Vm.OneClickItems);
        Assert.Single(env.Vm.ManualItems);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Apply_profile_confirms_makes_restore_point_applies_tweaks_then_installs()
    {
        var env = New();
        env.Tweaks.States["a"] = ProfileTweakState.Available;
        env.Tweaks.States["breaks"] = ProfileTweakState.Available;
        env.Vm.LoadFrom(WriteProfile(env.Dir, new[] { "a", "breaks" }));
        await env.Vm.InstallAsync();

        Assert.Single(env.Confirm.Asked);
        Assert.Equal(1, env.Tweaks.RestorePointCalls);
        Assert.Equal(new[] { "a", "breaks" }, env.Tweaks.Applied);
        Assert.Equal(RestoreStatus.Installed, env.Vm.TweakItems[0].Status);
        Assert.Equal(RestoreStatus.Failed, env.Vm.TweakItems[1].Status);
        Assert.Contains(env.Runner.Calls, c => c.Contains("install --id Alpha.Editor"));
        Assert.True(env.Vm.RestoreMessageIsError); // one tweak failed
        Assert.Equal(3, env.Vm.Done);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Declining_the_confirmation_changes_nothing()
    {
        var env = New();
        env.Tweaks.States["a"] = ProfileTweakState.Available;
        env.Vm.LoadFrom(WriteProfile(env.Dir, new[] { "a" }));
        env.Confirm.Answer = false;
        await env.Vm.InstallAsync();
        Assert.Empty(env.Tweaks.Applied);
        Assert.Empty(env.Runner.Calls);
        Assert.Equal(0, env.Tweaks.RestorePointCalls);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Declined_restore_point_changes_nothing()
    {
        var env = New();
        env.Tweaks.States["a"] = ProfileTweakState.Available;
        env.Tweaks.AllowRestorePoint = false;
        env.Vm.LoadFrom(WriteProfile(env.Dir, new[] { "a" }));
        await env.Vm.InstallAsync();
        Assert.Empty(env.Tweaks.Applied);
        Assert.Empty(env.Runner.Calls);
        Assert.True(env.Vm.RestoreMessageIsError);
        Assert.False(env.Vm.IsBusy);
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Without_winget_the_settings_are_still_applied()
    {
        var env = New(winget: false);
        env.Tweaks.States["a"] = ProfileTweakState.Available;
        env.Vm.LoadFrom(WriteProfile(env.Dir, new[] { "a" }));
        await env.Vm.InstallAsync();
        Assert.Equal(new[] { "a" }, env.Tweaks.Applied);
        Assert.Empty(env.Runner.Calls);
        Assert.True(env.Vm.RestoreMessageIsError); // tells that apps were not installed
        env.Dir.Dispose();
    }

    [Fact]
    public async Task Real_settings_page_as_tweak_source()
    {
        var reg = new MemoryRegistryStore();
        var tweaksVm = new TweaksViewModel(new TweakEngine(reg, new TweakBackupStore(null), 26100), false, TweakCatalog.Visible);
        int gates = 0;
        var adapter = new TweaksProfileAdapter(tweaksVm, () => { gates++; return Task.FromResult(true); });
        var user = TweakCatalog.Visible.First(t => !t.RequiresAdmin);
        var admin = TweakCatalog.Visible.FirstOrDefault(t => t.RequiresAdmin);

        Assert.Equal(ProfileTweakState.Available, adapter.StateOf(user.Id));
        Assert.Equal(ProfileTweakState.Unknown, adapter.StateOf("noSuchTweak"));
        if (admin != null) Assert.Equal(ProfileTweakState.NeedsAdmin, adapter.StateOf(admin.Id));
        Assert.True(await adapter.BeforeApplyAsync());
        Assert.True(adapter.Apply(user.Id));
        Assert.Equal(ProfileTweakState.AlreadyOn, adapter.StateOf(user.Id));
        Assert.Contains(user.Id, adapter.AppliedIds());
        Assert.Equal(1, gates);
    }
}
