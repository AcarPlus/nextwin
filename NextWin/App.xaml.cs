using System.Globalization;
using System.Text;
using System.Windows;
using NextWin.Infrastructure;

namespace NextWin;

public partial class App : Application
{
    public static AppSettings Settings { get; } = AppSettings.Load();

    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // The exe an update replaced ("NextWin.exe.old") is removed once the new one runs.
        if (Environment.ProcessPath is string exe) NextWin.Core.Update.ExeSwap.CleanupOld(exe);
        var lang = Settings.Language
                   ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en");
        Loc.Instance.SetCulture(lang);
        ThemeManager.Start();
        base.OnStartup(e);
    }
}
