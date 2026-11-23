using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace NextWin.Infrastructure;

/// <summary>Follows the system light/dark setting and applies Mica where supported.</summary>
public static class ThemeManager
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static bool IsLight { get; private set; }
    public static bool MicaSupported => Environment.OSVersion.Version.Build >= 22621;
    public static event Action? Changed;

    public static bool ReadSystemLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    public static void Start()
    {
        Apply(ReadSystemLight());
        SystemEvents.UserPreferenceChanged += (_, _) =>
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                var light = ReadSystemLight();
                if (light != IsLight) { Apply(light); Changed?.Invoke(); }
            });
    }

    private static void Apply(bool light)
    {
        IsLight = light;
        var dict = new ResourceDictionary
        {
            Source = new Uri(light ? "Themes/Light.xaml" : "Themes/Dark.xaml", UriKind.Relative)
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
    }

    /// <summary>Applies dark-mode caption flag and Mica backdrop. Returns true when Mica is active.</summary>
    public static bool ApplyWindowEffects(IntPtr hwnd)
    {
        try
        {
            int dark = IsLight ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            if (!MicaSupported) return false;
            int mica = 2;
            return DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int)) == 0;
        }
        catch { return false; }
    }
}
