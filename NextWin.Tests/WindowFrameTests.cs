using NextWin.Infrastructure;

namespace NextWin.Tests;

public class WindowFrameTests
{
    private static WindowFrame.RECT R(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    [Fact]
    public void Maximized_fills_the_work_area_of_the_primary_monitor()
    {
        var b = WindowFrame.MaximizedBounds(R(0, 0, 1920, 1080), R(0, 0, 1920, 1032), null);
        Assert.Equal((0, 0, 1920, 1032), b);
    }

    [Fact]
    public void Maximized_position_is_relative_to_the_monitor()
    {
        // Second monitor left of the primary, taskbar on its left edge.
        var b = WindowFrame.MaximizedBounds(R(-2560, 0, 0, 1440), R(-2512, 0, 0, 1440), null);
        Assert.Equal((48, 0, 2512, 1440), b);
    }

    [Theory]
    [InlineData(WindowFrame.ABE_BOTTOM, 0, 0, 1920, 1078)]
    [InlineData(WindowFrame.ABE_TOP, 0, 2, 1920, 1078)]
    [InlineData(WindowFrame.ABE_LEFT, 2, 0, 1918, 1080)]
    [InlineData(WindowFrame.ABE_RIGHT, 0, 0, 1918, 1080)]
    public void Auto_hide_taskbar_keeps_a_gap_on_its_edge(int edge, int x, int y, int w, int h)
    {
        var b = WindowFrame.MaximizedBounds(R(0, 0, 1920, 1080), R(0, 0, 1920, 1080), edge);
        Assert.Equal((x, y, w, h), b);
    }

    [Theory]
    [InlineData(24, 1)]   // 32 is the smallest frame >= 24
    [InlineData(32, 1)]
    [InlineData(36, 2)]   // 150 % of 24
    [InlineData(300, 3)]  // nothing that big: the biggest frame
    [InlineData(8, 0)]
    public void Icon_frame_is_the_smallest_one_at_least_as_big_as_wanted(int target, int expected)
    {
        int[] frames = { 16, 32, 48, 256 };
        Assert.Equal(expected, WindowFrame.PickIconFrame(frames, target));
    }

    [Fact]
    public void Icon_frame_order_in_the_file_does_not_matter()
    {
        Assert.Equal(2, WindowFrame.PickIconFrame(new[] { 256, 16, 32, 48 }, 24));
        Assert.Equal(-1, WindowFrame.PickIconFrame(Array.Empty<int>(), 24));
    }
}

/// <summary>Hit test of the top bar that replaces the title bar: 1000x600 DIP window, 44 DIP bar, 6 DIP border,
/// maximize button at x 908..954, y 0..36.</summary>
public class WindowFrameHitTests
{
    private static readonly System.Windows.Size Win = new(1000, 600);
    private static readonly System.Windows.Rect Max = new(908, 0, 46, 36);

    private static int Hit(double x, double y, bool maximized = false, bool control = false) =>
        WindowFrame.HitTest(new System.Windows.Point(x, y), Win, maximized ? 0 : 6, 44, Max, control);

    [Theory]
    [InlineData(200, 20)]  // between the pills and the tools
    [InlineData(20, 22)]   // the small app icon on the left
    [InlineData(500, 43)]  // last row of the bar
    public void Empty_top_bar_space_drags_the_window(double x, double y) =>
        Assert.Equal(WindowFrame.HTCAPTION, Hit(x, y));

    [Fact]
    public void Pills_tools_and_min_close_buttons_stay_clickable()
    {
        Assert.Equal(WindowFrame.HTCLIENT, Hit(120, 22, control: true)); // a pill
        Assert.Equal(WindowFrame.HTCLIENT, Hit(980, 18, control: true)); // close button
    }

    [Fact]
    public void Maximize_button_answers_htmaxbutton_for_snap_layouts()
    {
        Assert.Equal(WindowFrame.HTMAXBUTTON, Hit(930, 18, control: true));
        Assert.Equal(WindowFrame.HTMAXBUTTON, Hit(930, 2, maximized: true, control: true)); // top edge when maximized
        Assert.Equal(WindowFrame.HTCAPTION, Hit(930, 40)); // below the button, still the bar
    }

    [Fact]
    public void Below_the_bar_is_client_area()
    {
        Assert.Equal(WindowFrame.HTCLIENT, Hit(500, 44));
        Assert.Equal(WindowFrame.HTCLIENT, Hit(500, 300));
    }

    [Theory]
    [InlineData(500, 2, WindowFrame.HTTOP)]
    [InlineData(500, 598, WindowFrame.HTBOTTOM)]
    [InlineData(2, 300, WindowFrame.HTLEFT)]
    [InlineData(998, 300, WindowFrame.HTRIGHT)]
    [InlineData(5, 2, WindowFrame.HTTOPLEFT)]
    [InlineData(995, 2, WindowFrame.HTTOPRIGHT)]
    [InlineData(2, 595, WindowFrame.HTBOTTOMLEFT)]
    [InlineData(998, 590, WindowFrame.HTBOTTOMRIGHT)]
    [InlineData(930, 3, WindowFrame.HTTOP)] // the resize border wins over the maximize button
    public void Edges_resize_the_window(double x, double y, int expected) =>
        Assert.Equal(expected, Hit(x, y, control: true));

    [Fact]
    public void Maximized_window_has_no_resize_border()
    {
        Assert.Equal(WindowFrame.HTCAPTION, Hit(500, 1, maximized: true));
        Assert.Equal(WindowFrame.HTCLIENT, Hit(999, 1, maximized: true, control: true)); // close button reaches the corner
        Assert.Equal(WindowFrame.HTCLIENT, Hit(0, 300, maximized: true));
    }

    [Fact]
    public void No_maximize_button_rect_is_ignored()
    {
        Assert.Equal(WindowFrame.HTCAPTION,
            WindowFrame.HitTest(new System.Windows.Point(930, 18), Win, 6, 44, System.Windows.Rect.Empty, false));
    }
}
