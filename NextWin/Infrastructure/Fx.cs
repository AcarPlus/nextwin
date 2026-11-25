using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NextWin.Infrastructure;

/// <summary>
/// Entrance motion helpers. Fx.Enter="120" fades and lifts an element in after 120 ms (once, on first load).
/// Fx.Stagger="45" on an ItemsControl does the same for each generated item, 45 ms apart.
/// Both do nothing when Windows has client-area animation turned off.
/// </summary>
public static class Fx
{
    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached(
        "Enter", typeof(double), typeof(Fx), new PropertyMetadata(-1.0, OnEnterChanged));
    public static double GetEnter(DependencyObject d) => (double)d.GetValue(EnterProperty);
    public static void SetEnter(DependencyObject d, double v) => d.SetValue(EnterProperty, v);

    public static readonly DependencyProperty StaggerProperty = DependencyProperty.RegisterAttached(
        "Stagger", typeof(double), typeof(Fx), new PropertyMetadata(-1.0, OnStaggerChanged));
    public static double GetStagger(DependencyObject d) => (double)d.GetValue(StaggerProperty);
    public static void SetStagger(DependencyObject d, double v) => d.SetValue(StaggerProperty, v);

    /// <summary>Fx.Show="40": the element fades and lifts in every time it becomes visible (mode switches, expanders).</summary>
    public static readonly DependencyProperty ShowProperty = DependencyProperty.RegisterAttached(
        "Show", typeof(double), typeof(Fx), new PropertyMetadata(-1.0, OnShowChanged));
    public static double GetShow(DependencyObject d) => (double)d.GetValue(ShowProperty);
    public static void SetShow(DependencyObject d, double v) => d.SetValue(ShowProperty, v);

    private static void OnShowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || (double)e.OldValue >= 0) return;
        fe.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true && Enabled) Play(fe, GetShow(fe), 12);
        };
    }

    private static readonly DependencyProperty DoneProperty = DependencyProperty.RegisterAttached(
        "Done", typeof(bool), typeof(Fx), new PropertyMetadata(false));

    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    private static void OnEnterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || !Enabled) return;
        fe.Loaded += (_, _) =>
        {
            if ((bool)fe.GetValue(DoneProperty) || GetStagger(fe) >= 0) return; // staggered lists animate their items instead
            fe.SetValue(DoneProperty, true);
            Play(fe, GetEnter(fe), 22);
        };
    }

    private static void OnStaggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ItemsControl ic || !Enabled) return;
        ic.Loaded += (_, _) =>
        {
            if ((bool)ic.GetValue(DoneProperty)) return;
            ic.SetValue(DoneProperty, true);
            ic.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                double baseDelay = Math.Max(0, GetEnter(ic));
                for (int i = 0; i < ic.Items.Count; i++)
                    if (ic.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c)
                        Play(c, baseDelay + i * GetStagger(ic), 14);
            });
        };
    }

    /// <summary>Fade + rise with a soft deceleration.</summary>
    public static void Play(FrameworkElement fe, double delayMs, double rise)
    {
        var t = new TranslateTransform(0, rise);
        fe.RenderTransform = t;
        fe.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(Math.Max(0, delayMs));
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(520)) { BeginTime = begin, EasingFunction = ease };
        fade.Completed += (_, _) => { fe.Opacity = 1; fe.BeginAnimation(UIElement.OpacityProperty, null); };
        fe.BeginAnimation(UIElement.OpacityProperty, fade);
        t.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(640)) { BeginTime = begin, EasingFunction = ease });
    }
}
