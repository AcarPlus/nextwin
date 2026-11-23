using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NextWin.Models;
using NextWin.ViewModels;

namespace NextWin.Views;

public partial class OutputPane : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool _autoScroll = true;

    public ObservableCollection<OutputLine> Lines { get; } = new();

    public OutputPane()
    {
        InitializeComponent();
        List.ItemsSource = Lines;
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScroll));
        _timer.Tick += (_, _) => Flush();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    private void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        // Only user-driven scrolls (no extent/viewport change) update the autoscroll state.
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            _autoScroll = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 2;
    }

    private void Flush()
    {
        if (DataContext is not MainViewModel vm) return;
        var ops = vm.Sink.Drain();
        if (ops.Count == 0) return;
        foreach (var op in ops)
        {
            if (op.Replace && Lines.Count > 0) Lines[^1].Text = op.Text;
            else Lines.Add(new OutputLine(op.Text));
        }
        if (_autoScroll && Lines.Count > 0) List.ScrollIntoView(Lines[^1]);
    }

    /// <summary>Jump to the newest line (used when the terminal slides in).</summary>
    public void ScrollToEnd()
    {
        Flush();
        _autoScroll = true;
        if (Lines.Count > 0) List.ScrollIntoView(Lines[^1]);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, Lines.Select(l => l.Text))); } catch { /* clipboard busy */ }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        Lines.Clear();
        _autoScroll = true;
    }
}
