using NextWin.Core.Registry;

namespace NextWin.Tests;

public class RegistryStoreTests
{
    [Fact]
    public void Set_creates_all_ancestor_keys()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, @"Software\A\B", "v", RegValue.DWord(1));

        Assert.True(reg.KeyExists(RegHive.CurrentUser, "Software"));
        Assert.True(reg.KeyExists(RegHive.CurrentUser, @"Software\A"));
        Assert.True(reg.KeyExists(RegHive.CurrentUser, @"Software\A\B"));
        Assert.False(reg.KeyExists(RegHive.LocalMachine, "Software"));
        Assert.Equal(new[] { "A" }, reg.SubKeyNames(RegHive.CurrentUser, "Software"));
    }

    [Fact]
    public void Paths_and_names_are_case_insensitive()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, @"Software\Foo", "Name", RegValue.Str("x"));
        Assert.Equal("x", reg.Get(RegHive.CurrentUser, @"SOFTWARE\foo", "NAME")?.Text);
    }

    [Fact]
    public void DeleteKeyIfEmpty_keeps_keys_with_values_or_subkeys()
    {
        var reg = new MemoryRegistryStore();
        reg.Set(RegHive.CurrentUser, @"Software\A\B", "v", RegValue.DWord(1));

        Assert.False(reg.DeleteKeyIfEmpty(RegHive.CurrentUser, @"Software\A\B"));
        Assert.False(reg.DeleteKeyIfEmpty(RegHive.CurrentUser, @"Software\A"));

        reg.DeleteValue(RegHive.CurrentUser, @"Software\A\B", "v");
        Assert.True(reg.DeleteKeyIfEmpty(RegHive.CurrentUser, @"Software\A\B"));
        Assert.True(reg.DeleteKeyIfEmpty(RegHive.CurrentUser, @"Software\A"));
        Assert.True(reg.DeleteKeyIfEmpty(RegHive.CurrentUser, @"Software\A")); // already gone
        Assert.False(reg.KeyExists(RegHive.CurrentUser, @"Software\A"));
    }

    [Theory]
    [InlineData(RegKind.DWord, "1", RegKind.DWord, "01", true)]
    [InlineData(RegKind.DWord, "1", RegKind.String, "1", false)]
    [InlineData(RegKind.String, "Abc", RegKind.String, "abc", false)]
    [InlineData(RegKind.Binary, "0aff", RegKind.Binary, "0AFF", true)]
    [InlineData(RegKind.QWord, "18446744073709551615", RegKind.QWord, "18446744073709551615", true)]
    public void SameAs_compares_by_kind(RegKind ka, string ta, RegKind kb, string tb, bool expected) =>
        Assert.Equal(expected, new RegValue(ka, ta).SameAs(new RegValue(kb, tb)));

    [Fact]
    public void SameAs_null_is_false() => Assert.False(RegValue.DWord(0).SameAs(null));

    [Fact]
    public void Display_formats_default_value_name()
    {
        Assert.Equal(@"HKCU\Software\X : (Default)", RegPath.Display(RegHive.CurrentUser, @"Software\X", ""));
        Assert.Equal(@"HKLM\SYSTEM", RegPath.Display(RegHive.LocalMachine, "SYSTEM"));
        Assert.Null(RegPath.Parent("Software"));
        Assert.Equal("Software", RegPath.Parent(@"Software\X"));
    }
}
