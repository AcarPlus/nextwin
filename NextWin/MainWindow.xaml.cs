using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        SourceInitialized += (_, _) => ApplyBackdrop();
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
            UseNativeCaption(mica);
        }
        catch { SetResourceReference(BackgroundProperty, "BgBrush"); UseNativeCaption(false); }
    }

    // With Mica the frame is extended over the whole window, so DWM already draws the native caption
    // buttons behind our transparent title bar; drawing our own on top doubled them.
    private void UseNativeCaption(bool native)
    {
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
        if (chrome != null) chrome.UseAeroCaptionButtons = native;
        CaptionButtons.Visibility = native ? Visibility.Hidden : Visibility.Visible;
    }

    private void UpdateState()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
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
        base.OnClosing(e);
    }


}
