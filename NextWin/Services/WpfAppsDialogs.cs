using System.Diagnostics;
using Microsoft.Win32;
using NextWin.Core.Apps;
using NextWin.ViewModels;

namespace NextWin.Services;

/// <summary>The real file dialogs and link opener behind <see cref="IAppsDialogs"/>.</summary>
public sealed class WpfAppsDialogs : IAppsDialogs
{
    private const string Filter = "nextwin app list (*.json)|*.json|All files (*.*)|*.*";

    public string? PickSavePath(string suggestedName, string initialDir)
    {
        var dlg = new SaveFileDialog
        {
            FileName = suggestedName, DefaultExt = ".json", AddExtension = true, Filter = Filter,
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : "", OverwritePrompt = true
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? PickOpenPath(string initialDir)
    {
        var dlg = new OpenFileDialog
        {
            DefaultExt = ".json", Filter = Filter, CheckFileExists = true,
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : ""
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? PickSetupLibrary(string initialDir)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "nextwin (nextwin-setups.json, *.zip)|nextwin-setups.json;*.zip|All files (*.*)|*.*", CheckFileExists = true,
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : ""
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    /// <summary>Picks one installer (.exe / .msi) for the setup files tab.</summary>
    public static string? PickSetupFile(string initialDir)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Setup (*.exe;*.msi)|*.exe;*.msi", CheckFileExists = true,
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : ""
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public void OpenUrl(string url)
    {
        // Only ever open web pages, never a path or a program.
        if (!AppRules.IsWebLink(url)) throw new ArgumentException("Not a web link.", nameof(url));
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
