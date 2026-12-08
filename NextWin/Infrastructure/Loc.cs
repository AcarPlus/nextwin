using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace NextWin.Infrastructure;

/// <summary>Runtime-switchable localization. Bind with {Binding [Key], Source={x:Static inf:Loc.Instance}}.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    private readonly ResourceManager _rm = new("NextWin.Resources.Strings", typeof(Loc).Assembly);
    /// <summary>Texts of the later feature pages (startup apps, drivers, profile, updates, cleanup, restore points).</summary>
    private readonly ResourceManager _features = new("NextWin.Resources.Features", typeof(Loc).Assembly);
    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? CultureChanged;

    public string CurrentCode => _culture.TwoLetterISOLanguageName;
    public CultureInfo Culture => _culture;

    public string this[string key] => _rm.GetString(key, _culture) ?? _features.GetString(key, _culture) ?? key;

    public string Format(string key, params object[] args) => string.Format(_culture, this[key], args);

    public void SetCulture(string code)
    {
        _culture = CultureInfo.GetCultureInfo(code == "tr" ? "tr" : "en");
        CultureInfo.CurrentUICulture = _culture;
        CultureInfo.DefaultThreadCurrentUICulture = _culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        CultureChanged?.Invoke();
    }
}
