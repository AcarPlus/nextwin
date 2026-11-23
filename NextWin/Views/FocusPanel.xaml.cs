using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NextWin.Infrastructure;
using NextWin.ViewModels;

namespace NextWin.Views;

public partial class FocusPanel : UserControl
{
    private MainViewModel? _vm;

    private static readonly Color[] Festive =
    {
        Color.FromRgb(0x7C, 0x5C, 0xFF), Color.FromRgb(0x2E, 0xC5, 0xFF), Color.FromRgb(0x3D, 0xDC, 0x97),
        Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xB1, 0x5C, 0xFF)
    };
    private static readonly Color[] Amber =
    {
        Color.FromRgb(0xFF, 0xC8, 0x57), Color.FromRgb(0xFF, 0x7A, 0x59), Color.FromRgb(0xFF, 0xB8, 0x4D), Color.FromRgb(0xFF, 0xFF, 0xFF)
    };

    public FocusPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) { _vm.PropertyChanged -= OnVm; _vm.RunCompleted -= Celebrate; }
            _vm = DataContext as MainViewModel;
            if (_vm != null) { _vm.PropertyChanged += OnVm; _vm.RunCompleted += Celebrate; }
        };
        foreach (var view in new FrameworkElement[] { IdleView, RunView, DoneView })
            view.IsVisibleChanged += (s, e) =>
            {
                if (e.NewValue is true && Fx.Enabled && s is FrameworkElement fe) Fx.Play(fe, 0, 12);
            };
        BodyHost.SizeChanged += (_, _) =>
            Illus.Visibility = BodyHost.ActualHeight < 330 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnVm(object? s, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ShowDetails):
                SlideTerminal(_vm!.ShowDetails);
                break;
            case nameof(MainViewModel.CurrentTask):
                // New step: start its bar from zero instead of sweeping back from the previous value.
                PctBar.BeginAnimation(ProgressBar.ValueProperty, null);
                PctBar.Value = 0;
                break;
        }
    }

    /// <summary>
    /// Terminal slides up over the card. When hidden it stays in the tree (transparent, disabled, not hit-testable)
    /// so UI Automation can still find outputBox and its lines keep flowing in.
    /// </summary>
    private void SlideTerminal(bool show)
    {
        var move = (TranslateTransform)Term.RenderTransform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Term.IsHitTestVisible = show;
        Term.IsEnabled = show;
        if (show) Term.ScrollToEnd();
        if (!Fx.Enabled)
        {
            Term.BeginAnimation(OpacityProperty, null);
            Term.Opacity = show ? 1 : 0;
            return;
        }
        Term.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 220 : 180)));
        move.BeginAnimation(TranslateTransform.YProperty, show
            ? new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease }
            : new DoubleAnimation(30, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }
    /// <summary>Completion moment: badge pops, check (or "!") draws on, a ripple and a particle burst.</summary>
    private void Celebrate()
    {
        if (_vm == null) return;
        bool clean = _vm.SummaryClean;
        string fill = clean ? "SuccessGradient" : "WarnGradient";
        Disc.SetResourceReference(Shape.FillProperty, fill);
        BadgeGlow.SetResourceReference(Shape.FillProperty, fill);
        Ripple.SetResourceReference(Shape.StrokeProperty, clean ? "SuccessBrush" : "WarnBrush");
        BigCheck.Visibility = clean ? Visibility.Visible : Visibility.Collapsed;
        BigBang.Visibility = BigDot.Visibility = clean ? Visibility.Collapsed : Visibility.Visible;

        if (!Fx.Enabled) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            var scale = (ScaleTransform)Badge.RenderTransform;
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                scale.BeginAnimation(p, new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = back });

            var draw = clean ? BigCheck : BigBang;
            double len = clean ? 9 : 5;
            draw.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(len, 0, TimeSpan.FromMilliseconds(480))
            { BeginTime = TimeSpan.FromMilliseconds(220), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (!clean)
                BigDot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                { BeginTime = TimeSpan.FromMilliseconds(600) });

            var rs = (ScaleTransform)Ripple.RenderTransform;
            var ripEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                rs.BeginAnimation(p, new DoubleAnimation(1, 1.9, TimeSpan.FromMilliseconds(900)) { BeginTime = TimeSpan.FromMilliseconds(150), EasingFunction = ripEase });
            Ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.8, 0, TimeSpan.FromMilliseconds(900)) { BeginTime = TimeSpan.FromMilliseconds(150) });

            var center = Badge.TranslatePoint(new Point(Badge.ActualWidth / 2, Badge.ActualHeight / 2), Burst);
            Burst.Burst(center, clean ? Festive : Amber, 40);
        });
    }
}
