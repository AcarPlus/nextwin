using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum AppPage { Maintenance, Settings, Apps }

/// <summary>Which page the main area shows. The top-bar pills bind to <see cref="ShowSettings"/> / <see cref="ShowApps"/>;
/// switching one on switches the other off, switching the active one off returns to Maintenance.</summary>
public sealed class PageNavigation : ObservableObject
{
    private AppPage _page;

    public AppPage Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            Raise(nameof(ShowSettings)); Raise(nameof(ShowApps)); Raise(nameof(ShowMaintenance));
        }
    }

    public bool ShowSettings { get => _page == AppPage.Settings; set => Toggle(AppPage.Settings, value); }
    public bool ShowApps { get => _page == AppPage.Apps; set => Toggle(AppPage.Apps, value); }
    public bool ShowMaintenance => _page == AppPage.Maintenance;

    private void Toggle(AppPage page, bool on)
    {
        if (on) Page = page;
        else if (_page == page) Page = AppPage.Maintenance;
    }
}
