using NextWin.Core.Registry;
using NextWin.Core.Tweaks;

namespace NextWin.Tests;

public class TweakCatalogTests
{
    public static TheoryData<string> Ids()
    {
        var d = new TheoryData<string>();
        foreach (var t in TweakCatalog.All) d.Add(t.Id);
        return d;
    }

    private static Tweak T(string id) => TweakCatalog.All.Single(t => t.Id == id);

    [Fact]
    public void Ids_are_unique_and_every_tweak_has_settings()
    {
        Assert.NotEmpty(TweakCatalog.All);
        Assert.Equal(TweakCatalog.All.Count, TweakCatalog.All.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(TweakCatalog.All, t => Assert.NotEmpty(t.Settings));
    }

    [Fact]
    public void Recommended_tweaks_never_need_admin()
    {
        Assert.All(TweakCatalog.All.Where(t => t.Recommended), t => Assert.False(t.RequiresAdmin, t.Id));
    }

    [Fact]
    public void Machine_wide_policies_are_never_recommended()
    {
        Assert.Contains(TweakCatalog.All, t => t.IsMachinePolicy);
        Assert.All(TweakCatalog.All.Where(t => t.IsMachinePolicy), t =>
        {
            Assert.True(t.RequiresAdmin, t.Id);
            Assert.False(t.Recommended, t.Id);
        });
    }

    [Fact]
    public void No_two_tweaks_manage_the_same_value()
    {
        // Overlapping tweaks would undo each other on revert.
        var values = TweakCatalog.All.SelectMany(t => t.Settings).Select(s => RegPath.Display(s.Hive, s.Path, s.Name).ToLowerInvariant());
        Assert.Empty(values.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void Every_tweak_writes_to_a_single_hive()
    {
        // The backup records the keys it creates in one hive only, so a tweak must not mix HKCU and HKLM.
        Assert.All(TweakCatalog.All, t => Assert.Single(t.Settings.Select(s => s.Hive).Distinct()));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Desired_differs_from_windows_default(string id)
    {
        Assert.All(T(id).Settings, s => Assert.False(s.Desired.SameAs(s.Default), $"{id}: {s.Name}"));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Cleanup_keys_belong_to_the_tweak(string id)
    {
        var t = T(id);
        Assert.All(t.CleanupKeys, k => Assert.Contains(t.Settings,
            s => s.Path.Equals(k, StringComparison.OrdinalIgnoreCase) || s.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Apply_and_revert_round_trip_on_an_empty_registry(string id)
    {
        var reg = new MemoryRegistryStore();
        var engine = new TweakEngine(reg, new TweakBackupStore(null), 26100);
        var t = T(id);

        Assert.True(engine.Apply(t).Ok);
        Assert.Equal(TweakState.On, engine.GetState(t));
        Assert.True(engine.Revert(t).Ok);

        Assert.Equal(TweakState.Off, engine.GetState(t));
        foreach (var s in t.Settings)
            Assert.False(reg.KeyExists(s.Hive, s.Path.Split('\\')[0]), $"{id} left {RegPath.Display(s.Hive, s.Path)}");
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Apply_and_revert_round_trip_restores_custom_values(string id)
    {
        var reg = new MemoryRegistryStore();
        var t = T(id);
        // Something unusual the user (or another tool) had set before nextwin.
        foreach (var s in t.Settings)
            reg.Set(s.Hive, s.Path, s.Name, s.Desired.Kind == RegKind.DWord ? RegValue.DWord(42) : RegValue.Str("custom"));
        var engine = new TweakEngine(reg, new TweakBackupStore(null), 26100);

        engine.Apply(t);
        engine.Revert(t);

        foreach (var s in t.Settings)
            Assert.Equal(s.Desired.Kind == RegKind.DWord ? "42" : "custom", reg.Get(s.Hive, s.Path, s.Name)!.Text);
    }
}
