using System.Collections.ObjectModel;
using NextWin.Core.Apps;
using NextWin.Infrastructure;

namespace NextWin.ViewModels;

/// <summary>Which apps the source pills show.</summary>
public enum AppSourceFilter { All, Winget, Store, Manual }

/// <summary>
/// One heading of an app list (winget / Microsoft Store / installed by hand) with its rows. Rows stay in the group while
/// a search or filter hides them; the heading hides when none of its rows is visible.
/// </summary>
public sealed class AppGroupViewModel : ObservableObject
{
    private static Loc L => Loc.Instance;
    private int _visible;
    private bool _filteredOut;

    public AppGroupViewModel(AppSource source, bool manualRows = false)
    {
        Source = source;
        UsesManualRows = manualRows;
    }

    public AppSource Source { get; }
    /// <summary>Restore list: apps winget cannot install use the "download link" row, the others a tick box row.</summary>
    public bool UsesManualRows { get; }
    public bool UsesCheckRows => !UsesManualRows;
    public ObservableCollection<AppRowViewModel> Items { get; } = new();

    public string Title => L["AppsGroup" + Source];
    public string Note => Source == AppSource.Manual && UsesManualRows ? L["AppsSecManualNote"] : "";
    public bool HasNote => Note.Length > 0;
    public int VisibleCount => _visible;
    public string CountText => _visible == Items.Count ? _visible.ToString() : L.Format("AppsGroupCount", _visible, Items.Count);
    public bool IsVisible => _visible > 0 && !_filteredOut;

    /// <summary>Applies the search to the rows and the source pill to the whole group.</summary>
    public void Apply(string? search, AppSourceFilter filter)
    {
        int n = 0;
        foreach (var r in Items)
        {
            r.IsVisible = AppSearch.Matches(search, r.Name, r.Publisher, r.Entry.PackageId);
            if (r.IsVisible) n++;
        }
        _visible = n;
        _filteredOut = filter != AppSourceFilter.All && filter.ToString() != Source.ToString();
        Raise(nameof(VisibleCount)); Raise(nameof(CountText)); Raise(nameof(IsVisible));
    }

    /// <summary>Rows the user can see right now (search and pill applied).</summary>
    public IEnumerable<AppRowViewModel> VisibleItems => IsVisible ? Items.Where(i => i.IsVisible) : Enumerable.Empty<AppRowViewModel>();

    internal void RaiseTexts() { Raise(nameof(Title)); Raise(nameof(Note)); Raise(nameof(CountText)); }
}
