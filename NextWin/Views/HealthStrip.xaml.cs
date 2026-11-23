using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NextWin.ViewModels;

namespace NextWin.Views;

/// <summary>Hero: score ring + headline + metric tiles. Compact shrinks it for short windows.</summary>
public partial class HealthStrip : UserControl
{
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(HealthStrip),
        new PropertyMetadata(false, (d, _) => ((HealthStrip)d).ApplyCompact()));
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

    private MainViewModel? _vm;

    public HealthStrip()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PropertyChanged -= OnVm;
            _vm = DataContext as MainViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVm;
            ApplyLevel();
        };
    }

    private void OnVm(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ScoreLevel)) ApplyLevel();
    }

    private void ApplyLevel()
    {
        int level = _vm?.ScoreLevel ?? 1;
        Color a, b;
        string verdict;
        if (level == 2) { a = Color.FromRgb(0xFF, 0xC8, 0x57); b = Color.FromRgb(0xFF, 0x7A, 0x59); verdict = "WarnBrush"; }
        else { a = Color.FromRgb(0x7C, 0x5C, 0xFF); b = Color.FromRgb(0x2E, 0xC5, 0xFF); verdict = level == 0 ? "SuccessBrush" : "Accent2Brush"; }
        Ring.StartColor = Glow.StartColor = a;
        Ring.EndColor = Glow.EndColor = b;
        Verdict.SetResourceReference(TextBlock.ForegroundProperty, verdict);
    }

    private void ApplyCompact()
    {
        bool c = Compact;
        RingHost.Width = RingHost.Height = c ? 128 : 176;
        Ring.Thickness = Glow.Thickness = c ? 10 : 12;
        ScoreNum.FontSize = c ? 38 : 54;
        ScoreLabel.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
        Headline.FontSize = c ? 24 : 30;
        Side.Margin = new Thickness(c ? 24 : 32, 0, 0, 0);
        Tiles.Margin = new Thickness(0, c ? 12 : 18, 0, 0);
    }
}
