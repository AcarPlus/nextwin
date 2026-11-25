using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace NextWin.Infrastructure;

/// <summary>
/// Win32 side of the window frame. There is no title strip: WindowChrome (MainWindow.xaml) removes the Windows caption
/// and the app's own top bar sits at the window's top edge. WindowChrome keeps Aero Snap, Win+arrow keys, the DWM
/// shadow, Alt+Tab and the system menu. This hook adds:
/// <list type="bullet">
/// <item>WM_NCHITTEST (<see cref="HitTest"/>): resize borders, the top bar's empty space as HTCAPTION (drag, double
/// click to maximize, right click for the window menu), its pills/tools/buttons as HTCLIENT.</item>
/// <item>WM_GETMINMAXINFO: a maximized window covers exactly the work area of its monitor (no overflow
/// past the screen edges, the taskbar stays visible, an auto-hide taskbar can still be revealed).</item>
/// <item>WM_NCHITTEST → HTMAXBUTTON over our maximize button, so Windows 11 shows its Snap Layouts flyout.
/// The button then lives in the non-client area, so hover/press/click are driven from here.</item>
/// <item>No WS_SYSMENU: with the frame extended for Mica, DWM would otherwise draw its own caption buttons under
/// ours (doubled). The system menu itself stays: right click on the top bar's empty space (WindowChrome), Alt+Space and the
/// taskbar's window menu (WM_POPUPSYSTEMMENU) open it from here.</item>
/// </list>
/// </summary>
public sealed class WindowFrame
{
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_STYLECHANGING = 0x007C;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int WM_POPUPSYSTEMMENU = 0x0313;
    private const int GWL_STYLE = -16;
    private const int WS_SYSMENU = 0x00080000;
    private const int SC_KEYMENU = 0xF100;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCMOUSEMOVE = 0x00A0;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCLBUTTONDBLCLK = 0x00A3;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_NCMOUSELEAVE = 0x02A2;
    public const int HTCLIENT = 1, HTCAPTION = 2, HTMAXBUTTON = 9;
    public const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    private readonly Window _window;
    private readonly FrameworkElement _topBar;
    private readonly Button _maxButton;
    private IntPtr _hwnd;
    private bool _hot, _pressed;

    /// <param name="topBar">The app's top bar at the window's top edge: its empty space is the drag area.</param>
    /// <param name="maxButton">The maximize button inside the top bar (answers HTMAXBUTTON for Snap Layouts).</param>
    public WindowFrame(Window window, FrameworkElement topBar, Button maxButton)
    {
        _window = window;
        _topBar = topBar;
        _maxButton = maxButton;
    }

    /// <summary>Call from SourceInitialized (after WindowChrome attached its own hook, so ours runs first).</summary>
    public void Attach()
    {
        _hwnd = new WindowInteropHelper(_window).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        int style = GetWindowLong(_hwnd, GWL_STYLE);
        if ((style & WS_SYSMENU) != 0)
        {
            SetWindowLong(_hwnd, GWL_STYLE, style & ~WS_SYSMENU);
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
    }

    /// <summary>Opens the window menu at a point in this window's coordinates (DIP).</summary>
    private void ShowSystemMenu(Point at) => SystemCommands.ShowSystemMenu(_window, at);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_GETMINMAXINFO:
                // Not marked handled: WPF's Window still fills the min/max track sizes from MinWidth/MinHeight.
                FitMaximizedToWorkArea(hwnd, lParam);
                break;

            case WM_STYLECHANGING:
                if (wParam.ToInt64() == GWL_STYLE)
                {
                    var ss = Marshal.PtrToStructure<STYLESTRUCT>(lParam);
                    if ((ss.styleNew & WS_SYSMENU) != 0)
                    {
                        ss.styleNew &= ~WS_SYSMENU;
                        Marshal.StructureToPtr(ss, lParam, false);
                    }
                }
                break;

            case WM_SYSCOMMAND:
                // Alt+Space (DefWindowProc turns it into SC_KEYMENU with ' '): without WS_SYSMENU nothing would open.
                if ((wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && lParam.ToInt64() == ' ')
                {
                    ShowSystemMenu(new Point(8, 40));
                    handled = true;
                }
                break;

            case WM_POPUPSYSTEMMENU:
                {
                    long lp = lParam.ToInt64();
                    var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                    ShowSystemMenu(_window.PointFromScreen(screen));
                    handled = true;
                }
                break;

            case WM_NCHITTEST:
                {
                    int ht = HitTestScreen(lParam);
                    if (ht == 0) { SetHot(false); break; } // layout not ready: leave it to WindowChrome
                    SetHot(ht == HTMAXBUTTON);
                    handled = true;
                    return new IntPtr(ht);
                }

            case WM_NCMOUSEMOVE:
                if (wParam.ToInt32() == HTMAXBUTTON) TrackNonClientLeave(hwnd);
                break;

            case WM_NCMOUSELEAVE:
            case WM_MOUSEMOVE:
                SetHot(false);
                break;

            case WM_NCLBUTTONDOWN:
            case WM_NCLBUTTONDBLCLK:
                if (wParam.ToInt32() == HTMAXBUTTON)
                {
                    // Handled so Windows does not run its own (invisible) caption button tracking loop.
                    _pressed = true;
                    UpdateVisual();
                    handled = true;
                }
                break;

            case WM_NCLBUTTONUP:
                if (wParam.ToInt32() == HTMAXBUTTON)
                {
                    bool click = _pressed;
                    _pressed = false;
                    UpdateVisual();
                    handled = true;
                    if (click) ToggleMaximize();
                }
                else if (_pressed) { _pressed = false; UpdateVisual(); }
                break;
        }
        return IntPtr.Zero;
    }

    private void ToggleMaximize() =>
        _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>WM_NCHITTEST for a screen point (lParam); 0 when the window cannot be hit tested yet.</summary>
    private int HitTestScreen(IntPtr lParam)
    {
        if (PresentationSource.FromVisual(_window) == null || !_topBar.IsLoaded) return 0;
        long lp = lParam.ToInt64();
        var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
        try
        {
            var p = _window.PointFromScreen(screen); // DIP; the client area is the whole window (no Windows frame)
            var size = new Size(_window.ActualWidth, _window.ActualHeight);
            var bar = _topBar.TransformToAncestor(_window).TransformBounds(new Rect(0, 0, _topBar.ActualWidth, _topBar.ActualHeight));
            var max = _maxButton.IsVisible
                ? _maxButton.TransformToAncestor(_window).TransformBounds(new Rect(0, 0, _maxButton.ActualWidth, _maxButton.ActualHeight))
                : Rect.Empty;
            double border = _window.WindowState == WindowState.Maximized ? 0
                : WindowChrome.GetWindowChrome(_window)?.ResizeBorderThickness.Top ?? 0;
            return HitTest(p, size, border, bar.Bottom, max, IsOverControl(p));
        }
        catch (InvalidOperationException) { return 0; }
    }

    /// <summary>True over an element marked WindowChrome.IsHitTestVisibleInChrome (pills, tools, caption buttons).</summary>
    private bool IsOverControl(Point p) =>
        _window.InputHitTest(p) is { } e && WindowChrome.GetIsHitTestVisibleInChrome(e);

    /// <summary>
    /// Hit test of a point in window coordinates (DIP). Order: resize border (<paramref name="border"/> is 0 while
    /// maximized), maximize button (HTMAXBUTTON, Snap Layouts), a clickable control (HTCLIENT), the rest of the top bar
    /// above <paramref name="barBottom"/> (HTCAPTION: drag area), everything else HTCLIENT.
    /// </summary>
    public static int HitTest(Point p, Size window, double border, double barBottom, Rect maxButton, bool overControl)
    {
        if (border > 0)
        {
            // Corners get a larger grip along the edges, like Windows does.
            double grip = border * 2;
            bool left = p.X < border, right = p.X >= window.Width - border;
            bool top = p.Y < border, bottom = p.Y >= window.Height - border;
            if (top) return p.X < grip ? HTTOPLEFT : p.X >= window.Width - grip ? HTTOPRIGHT : HTTOP;
            if (bottom) return p.X < grip ? HTBOTTOMLEFT : p.X >= window.Width - grip ? HTBOTTOMRIGHT : HTBOTTOM;
            if (left) return p.Y < grip ? HTTOPLEFT : p.Y >= window.Height - grip ? HTBOTTOMLEFT : HTLEFT;
            if (right) return p.Y < grip ? HTTOPRIGHT : p.Y >= window.Height - grip ? HTBOTTOMRIGHT : HTRIGHT;
        }
        if (!maxButton.IsEmpty && p.X >= maxButton.Left && p.X < maxButton.Right && p.Y >= maxButton.Top && p.Y < maxButton.Bottom)
            return HTMAXBUTTON;
        if (overControl) return HTCLIENT;
        return p.Y < barBottom ? HTCAPTION : HTCLIENT;
    }

    private void SetHot(bool hot)
    {
        if (_hot == hot) return;
        _hot = hot;
        if (!hot) _pressed = false;
        UpdateVisual();
    }

    /// <summary>The caption button style animates on Tag = "hot" / "pressed" as well as on IsMouseOver.</summary>
    private void UpdateVisual() => _maxButton.Tag = _pressed ? "pressed" : _hot ? "hot" : null;

    private static void TrackNonClientLeave(IntPtr hwnd)
    {
        var tme = new TRACKMOUSEEVENT
        {
            cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
            dwFlags = TME_LEAVE | TME_NONCLIENT,
            hwndTrack = hwnd,
        };
        TrackMouseEvent(ref tme);
    }

    // ---- maximized bounds ----

    private static void FitMaximizedToWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var b = MaximizedBounds(info.rcMonitor, info.rcWork, AutoHideTaskbarEdge(info.rcMonitor));
        mmi.ptMaxPosition = new POINT { X = b.X, Y = b.Y };
        mmi.ptMaxSize = new POINT { X = b.Width, Y = b.Height };
        Marshal.StructureToPtr(mmi, lParam, false);
    }

    /// <summary>
    /// Maximized position (relative to the monitor's top-left, as WM_GETMINMAXINFO wants it) and size: the work
    /// area. With an auto-hide taskbar on the edge <paramref name="autoHideEdge"/> (ABE_* value) the window stays
    /// 2 px short of that edge, otherwise the hidden taskbar could not be revealed by moving the mouse there.
    /// </summary>
    public static (int X, int Y, int Width, int Height) MaximizedBounds(RECT monitor, RECT work, int? autoHideEdge)
    {
        int x = work.Left - monitor.Left, y = work.Top - monitor.Top;
        int w = work.Right - work.Left, h = work.Bottom - work.Top;
        const int gap = 2;
        switch (autoHideEdge)
        {
            case ABE_LEFT: x += gap; w -= gap; break;
            case ABE_TOP: y += gap; h -= gap; break;
            case ABE_RIGHT: w -= gap; break;
            case ABE_BOTTOM: h -= gap; break;
        }
        return (x, y, w, h);
    }

    /// <summary>Edge of an auto-hide taskbar on this monitor, or null.</summary>
    private static int? AutoHideTaskbarEdge(RECT monitor)
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (((int)SHAppBarMessage(ABM_GETSTATE, ref abd) & ABS_AUTOHIDE) == 0) return null;
        foreach (int edge in new[] { ABE_BOTTOM, ABE_LEFT, ABE_TOP, ABE_RIGHT })
        {
            var q = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), uEdge = (uint)edge, rc = monitor };
            if (SHAppBarMessage(ABM_GETAUTOHIDEBAREX, ref q) != IntPtr.Zero) return edge;
        }
        return null;
    }

    // ---- icon ----

    /// <summary>Index of the icon frame to show at <paramref name="targetPx"/> pixels: the smallest frame that is
    /// at least that big (sharp after downscaling), else the biggest one. -1 for no frames.</summary>
    public static int PickIconFrame(IReadOnlyList<int> framePx, int targetPx)
    {
        int best = -1;
        for (int i = 0; i < framePx.Count; i++)
        {
            if (best < 0) { best = i; continue; }
            int s = framePx[i], b = framePx[best];
            bool sFits = s >= targetPx, bFits = b >= targetPx;
            if (sFits && (!bFits || s < b)) best = i;
            else if (!sFits && !bFits && s > b) best = i;
        }
        return best;
    }

    /// <summary>The app's own .ico at the frame that fits <paramref name="dip"/> on this window's DPI.</summary>
    public static ImageSource? LoadIcon(Uri ico, double dip, Visual dpiFrom)
    {
        try
        {
            var decoder = BitmapDecoder.Create(ico, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frames = decoder.Frames;
            int target = (int)Math.Ceiling(dip * VisualTreeHelper.GetDpi(dpiFrom).DpiScaleX);
            int i = PickIconFrame(frames.Select(f => f.PixelWidth).ToList(), target);
            return i < 0 ? null : frames[i];
        }
        catch { return null; }
    }

    // ---- interop ----

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STYLESTRUCT { public int styleOld, styleNew; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    public const int ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;
    private const uint ABM_GETSTATE = 4, ABM_GETAUTOHIDEBAREX = 11;
    private const int ABS_AUTOHIDE = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint TME_LEAVE = 0x2, TME_NONCLIENT = 0x10;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
}
