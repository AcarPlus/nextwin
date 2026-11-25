using System.Globalization;
using System.Resources;
using NextWin.Core.Registry;
using NextWin.Core.Tweaks;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin.Tests;

/// <summary>Texts of the feature pages exist in both languages; the restore point hook in front of Apply.</summary>
public class FeatureStringsTests
{
    private static HashSet<string> Keys(CultureInfo culture)
    {
        var rm = new ResourceManager("NextWin.Resources.Features", typeof(Loc).Assembly);
        var set = rm.GetResourceSet(culture, true, false);
        Assert.NotNull(set);
        return set!.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
    }

    [Fact]
    public void English_and_turkish_have_the_same_keys()
    {
        var en = Keys(CultureInfo.InvariantCulture);
        var tr = Keys(CultureInfo.GetCultureInfo("tr"));
        Assert.NotEmpty(en);
        Assert.Empty(en.Except(tr));
        Assert.Empty(tr.Except(en));
    }

    [Fact]
    public void Turkish_texts_differ_from_english()
    {
        var rm = new ResourceManager("NextWin.Resources.Features", typeof(Loc).Assembly);
        var en = CultureInfo.InvariantCulture;
        var tr = CultureInfo.GetCultureInfo("tr");
        int same = Keys(en).Count(k => rm.GetString(k, en) == rm.GetString(k, tr) && (rm.GetString(k, en) ?? "").Any(char.IsLetter));
        // A handful may legitimately match (product names, "winget"); most must be translated.
        Assert.True(same <= Keys(en).Count / 10, $"{same} untranslated texts");
    }

    [Fact]
    public void Feature_keys_resolve_through_loc()
    {
        var l = Loc.Instance;
        string before = l.CurrentCode;
        try
        {
            l.SetCulture("tr");
            Assert.NotEqual("RpToggle", l["RpToggle"]);
            Assert.Contains("geri yükleme", l["RpToggle"]);
        }
        finally { l.SetCulture(before); }
    }

    // ---- restore point in front of Apply ----

    private static (TweaksViewModel Vm, MemoryRegistryStore Reg) NewTweaks()
    {
        var reg = new MemoryRegistryStore();
        var vm = new TweaksViewModel(new TweakEngine(reg, new TweakBackupStore(null), 26100), true, TweakCatalog.Visible);
        return (vm, reg);
    }

    [Fact]
    public async Task Declined_restore_point_leaves_the_tweak_off()
    {
        var (vm, reg) = NewTweaks();
        int asked = 0;
        bool auto = true;
        vm.ConfigureRestorePoint(() => { asked++; return Task.FromResult(false); }, () => auto, v => auto = v);
        var item = vm.Items.First(i => !i.RequiresAdmin);
        await vm.ApplyAsync(item);
        Assert.Equal(1, asked);
        Assert.False(item.IsOn);
        Assert.Equal(0, reg.WriteCount);
        Assert.True(item.MessageIsError);
    }

    [Fact]
    public async Task Accepted_restore_point_applies()
    {
        var (vm, _) = NewTweaks();
        bool auto = true;
        vm.ConfigureRestorePoint(() => Task.FromResult(true), () => auto, v => auto = v);
        var item = vm.Items.First(i => !i.RequiresAdmin);
        await vm.ApplyAsync(item);
        Assert.True(item.IsOn);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void Switch_writes_through_the_setter()
    {
        var (vm, _) = NewTweaks();
        Assert.False(vm.HasRestoreToggle);
        bool auto = true;
        vm.ConfigureRestorePoint(() => Task.FromResult(true), () => auto, v => auto = v);
        Assert.True(vm.HasRestoreToggle);
        Assert.True(vm.AutoRestorePoint);
        vm.AutoRestorePoint = false;
        Assert.False(auto);
    }

    [Fact]
    public void Applied_ids_and_apply_without_gate()
    {
        var (vm, _) = NewTweaks();
        int asked = 0;
        vm.ConfigureRestorePoint(() => { asked++; return Task.FromResult(false); }, () => true, _ => { });
        var item = vm.Items.First(i => !i.RequiresAdmin);
        Assert.DoesNotContain(item.Id, vm.AppliedIds());
        Assert.True(vm.ApplyWithoutGate(item));
        Assert.Equal(0, asked);
        Assert.Contains(item.Id, vm.AppliedIds());
        Assert.Same(item, vm.Find(item.Id.ToUpperInvariant()));
    }
}
