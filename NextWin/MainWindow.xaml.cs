using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly WindowFrame _frame;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _frame = new WindowFrame(this, TopBar, MaxBtn);
        SourceInitialized += (_, _) => { _frame.Attach(); ApplyBackdrop(); };
        DpiChanged += (_, _) => LoadTitleIcon();
        Loaded += (_, _) => LoadTitleIcon();
        // Started from a collected package (NextWin.exe next to its installers): open its list right away.
        Loaded += (_, _) => _vm.OpenStartPackage(Path.GetDirectoryName(Environment.ProcessPath));
        // One quiet update check a few seconds after start (nothing is shown unless a newer release exists).
        Loaded += async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            await _vm.Update.CheckOnStartAsync();
        };
        StateChanged += (_, _) => UpdateState();
        ThemeManager.Changed += ApplyBackdrop;
        // Short windows get a compact hero so the pipeline and focus card keep room.
        SizeChanged += (_, _) => Hero.Compact = ActualHeight < 680;
    }

    private void ApplyBackdrop()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var src = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
            if (src?.CompositionTarget != null)
                src.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
            bool mica = ThemeManager.ApplyWindowEffects(hwnd);
            if (mica) Background = System.Windows.Media.Brushes.Transparent;
            else SetResourceReference(BackgroundProperty, "BgBrush");
        }
        catch { SetResourceReference(BackgroundProperty, "BgBrush"); }
    }

    private void LoadTitleIcon()
    {
        var icon = WindowFrame.LoadIcon(new Uri("pack://application:,,,/Assets/nextwin.ico"), TitleIcon.Width, this);
        if (icon != null) TitleIcon.Source = icon;
    }

    private void UpdateState()
    {
        bool max = WindowState == WindowState.Maximized;
        // WM_GETMINMAXINFO (WindowFrame) already fits a maximized window to the work area, so no root margin.
        // The resize border is switched off while maximized so the top edge drags the window (restore) instead.
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
        if (chrome != null) chrome.ResizeBorderThickness = max ? new Thickness(0) : new Thickness(6);
        MaxBtn.Content = max ? "" : "";
    }

    private void OnMin(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMax(object s, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseBtn(object s, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.IsRunning)
        {
            var L = NextWin.Infrastructure.Loc.Instance;
            if (MessageBox.Show(this, L["CloseWhileRunningMsg"], "nextwin",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            // Cancel() runs the runner's registration synchronously: the current process tree is killed
            // before the window goes away, so nothing keeps running orphaned in the background.
            _vm.CancelCommand.Execute(null);
        }
        else if (_vm.Apps.Backup?.IsCopying == true || _vm.Apps.Phone?.IsCopying == true)
        {
            if (MessageBox.Show(this, NextWin.Infrastructure.Loc.Instance["CloseWhileCopyingMsg"], "nextwin",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _vm.Apps.Backup?.CancelCommand.Execute(null);
        }
        _vm.Apps.Phone?.Shutdown();
        base.OnClosing(e);
    }


}
