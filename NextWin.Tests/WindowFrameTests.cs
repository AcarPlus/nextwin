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
