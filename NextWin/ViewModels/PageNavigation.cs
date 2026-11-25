using NextWin.Infrastructure;

namespace NextWin.ViewModels;

public enum AppPage { Maintenance, Settings, Apps }

/// <summary>Which page the main area shows. The top-bar pills bind to <see cref="ShowMaintenance"/> /
/// <see cref="ShowSettings"/> / <see cref="ShowApps"/>; switching one on switches the others off, switching the active
/// Settings or My apps pill off returns to Maintenance. The Maintenance pill cannot be switched off by itself.</summary>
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
    public bool ShowMaintenance
    {
        get => _page == AppPage.Maintenance;
        set
        {
            if (value) Page = AppPage.Maintenance;
            else Raise(nameof(ShowMaintenance)); // clicking the active pill again: it stays on
        }
    }

    private void Toggle(AppPage page, bool on)
    {
        if (on) Page = page;
        else if (_page == page) Page = AppPage.Maintenance;
    }
}
