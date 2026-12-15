using System.Windows;
using Microsoft.Win32;
using NextWin.ViewModels;

namespace NextWin.Services;

/// <summary>The real confirmation boxes and folder picker behind <see cref="IUiDialogs"/>.</summary>
public sealed class WpfUiDialogs : IUiDialogs
{
    public bool Confirm(string message, bool warning = true)
    {
        var owner = Application.Current?.MainWindow;
        var icon = warning ? MessageBoxImage.Warning : MessageBoxImage.Question;
        var r = owner != null
            ? MessageBox.Show(owner, message, "nextwin", MessageBoxButton.YesNo, icon, MessageBoxResult.No)
            : MessageBox.Show(message, "nextwin", MessageBoxButton.YesNo, icon, MessageBoxResult.No);
        return r == MessageBoxResult.Yes;
    }

    public string? PickFolder(string initialDir)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = Directory.Exists(initialDir) ? initialDir : "" };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public IReadOnlyList<string> PickFolders(string initialDir)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = Directory.Exists(initialDir) ? initialDir : "", Multiselect = true };
        return dlg.ShowDialog() == true ? dlg.FolderNames : Array.Empty<string>();
    }
}
