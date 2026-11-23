using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NextWin.Controls;

/// <summary>Circular ring showing 0..100. Animates when Value changes (including the first set).</summary>
public sealed class RingProgress : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RingProgress),
        new PropertyMetadata(0.0, (d, e) => ((RingProgress)d).Animate((double)e.NewValue)));
    public static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        nameof(Shown), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(RingProgress),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(RingProgress),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Shown { get => (double)GetValue(ShownProperty); set => SetValue(ShownProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    private void Animate(double to)
    {
        BeginAnimation(ShownProperty, new DoubleAnimation(Math.Clamp(to, 0, 100), TimeSpan.FromMilliseconds(900))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = (size - Thickness) / 2;
        dc.DrawEllipse(null, new Pen(Track, Thickness), c, r, r);
        double v = Math.Clamp(Shown, 0, 99.99);
        if (v <= 0.01) return;
        dc.DrawGeometry(null, new Pen(Stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Arc.Build(c, r, v));
    }
}

internal static class Arc
{
    public static Geometry Build(Point c, double r, double pct)
    {
        double a = Math.Clamp(pct, 0, 99.99) / 100 * 2 * Math.PI;
        var start = new Point(c.X, c.Y - r);
        var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    public static Point End(Point c, double r, double pct)
    {
        double a = Math.Clamp(pct, 0, 100) / 100 * 2 * Math.PI;
        return new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
    }
}

/// <summary>
/// Hero health ring: watch-face ticks, gradient arc with round caps and a bright knob at the head.
/// Shown eases toward Value; Replay() sweeps it again from zero (used after a run completes).
/// </summary>
public sealed class ScoreRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ScoreRing),
        new PropertyMetadata(0.0, (d, e) => ((ScoreRing)d).AnimateTo((double)e.NewValue, false)));
    public static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        nameof(Shown), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StartColorProperty = DependencyProperty.Register(
        nameof(StartColor), typeof(Color), typeof(ScoreRing),
        new FrameworkPropertyMetadata(Color.FromRgb(0x7C, 0x5C, 0xFF), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EndColorProperty = DependencyProperty.Register(
        nameof(EndColor), typeof(Color), typeof(ScoreRing),
        new FrameworkPropertyMetadata(Color.FromRgb(0x2E, 0xC5, 0xFF), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(ScoreRing),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShowTicksProperty = DependencyProperty.Register(
        nameof(ShowTicks), typeof(bool), typeof(ScoreRing),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ReplayTokenProperty = DependencyProperty.Register(
        nameof(ReplayToken), typeof(int), typeof(ScoreRing),
        new PropertyMetadata(0, (d, e) => ((ScoreRing)d).AnimateTo(((ScoreRing)d).Value, true)));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Shown { get => (double)GetValue(ShownProperty); set => SetValue(ShownProperty, value); }
    public Color StartColor { get => (Color)GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => (Color)GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public bool ShowTicks { get => (bool)GetValue(ShowTicksProperty); set => SetValue(ShowTicksProperty, value); }
    /// <summary>Bind to a counter; every change replays the sweep from zero.</summary>
    public int ReplayToken { get => (int)GetValue(ReplayTokenProperty); set => SetValue(ReplayTokenProperty, value); }

    private void AnimateTo(double to, bool fromZero)
    {
        to = Math.Clamp(to, 0, 100);
        if (!SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(ShownProperty, null);
            Shown = to;
            return;
        }
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(1500))
        { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } };
        if (fromZero) anim.From = 0;
        BeginAnimation(ShownProperty, anim);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double t = Thickness;
        double r = (size - t) / 2;

        dc.DrawEllipse(null, new Pen(Track, t), c, r, r);

        if (ShowTicks)
        {
            var tickPen = new Pen(Track, 1.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double ri = r - t / 2 - 7;
            for (int i = 0; i < 60; i++)
            {
                double a = i / 60.0 * 2 * Math.PI;
                double len = i % 5 == 0 ? 5 : 2.5;
                double sx = Math.Sin(a), cy = Math.Cos(a);
                dc.DrawLine(tickPen, new Point(c.X + ri * sx, c.Y - ri * cy), new Point(c.X + (ri - len) * sx, c.Y - (ri - len) * cy));
            }
        }

        double v = Shown;
        if (v <= 0.2) return;
        var brush = new LinearGradientBrush(StartColor, EndColor, new Point(0, 0), new Point(ActualWidth, ActualHeight))
        { MappingMode = BrushMappingMode.Absolute };
        dc.DrawGeometry(null, new Pen(brush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Arc.Build(c, r, v));
        var head = Arc.End(c, r, Math.Min(v, 99.99));
        dc.DrawEllipse(Brushes.White, null, head, t * 0.27, t * 0.27);
    }
}

/// <summary>Border that paints a soft radial highlight following the mouse (under its content).</summary>
public class GlowCard : Border
{
    public static readonly DependencyProperty SpotColorProperty = DependencyProperty.Register(
        nameof(SpotColor), typeof(Color), typeof(GlowCard),
        new FrameworkPropertyMetadata(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SpotRadiusProperty = DependencyProperty.Register(
        nameof(SpotRadius), typeof(double), typeof(GlowCard),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SpotOpacityProperty = DependencyProperty.Register(
        nameof(SpotOpacity), typeof(double), typeof(GlowCard),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public Color SpotColor { get => (Color)GetValue(SpotColorProperty); set => SetValue(SpotColorProperty, value); }
    public double SpotRadius { get => (double)GetValue(SpotRadiusProperty); set => SetValue(SpotRadiusProperty, value); }
    public double SpotOpacity { get => (double)GetValue(SpotOpacityProperty); set => SetValue(SpotOpacityProperty, value); }

    private Point _pos;

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _pos = e.GetPosition(this);
        Fade(1, 200);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Fade(0, 320);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _pos = e.GetPosition(this);
        InvalidateVisual();
    }

    private void Fade(double to, int ms) =>
        BeginAnimation(SpotOpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double o = SpotOpacity;
        if (o <= 0.01 || ActualWidth <= 0) return;
        var cr = CornerRadius.TopLeft;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), cr, cr));
        var col = SpotColor;
        var inner = Color.FromArgb((byte)(col.A * o), col.R, col.G, col.B);
        var brush = new RadialGradientBrush(inner, Color.FromArgb(0, col.R, col.G, col.B));
        dc.DrawEllipse(brush, null, _pos, SpotRadius, SpotRadius);
        dc.Pop();
    }
}

/// <summary>
/// Living backdrop: a few huge soft color blobs drifting slowly. Each blob is bitmap-cached at low
/// resolution and only its transform changes, so the GPU just recomposes a handful of textures.
/// Active = brighter and faster. Motion is frozen when the system turns client-area animation off.
/// </summary>
public sealed class Aurora : Grid
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(Aurora), new PropertyMetadata(false, (d, _) =>
        {
            var a = (Aurora)d;
            if (a._timer.IsEnabled) return;
            a._intensity = -1; // motion frozen: jump straight to the new brightness
            a.Step();
        }));
    public static readonly DependencyProperty IdleOpacityProperty = DependencyProperty.Register(
        nameof(IdleOpacity), typeof(double), typeof(Aurora), new PropertyMetadata(0.6));
    public static readonly DependencyProperty ActiveOpacityProperty = DependencyProperty.Register(
        nameof(ActiveOpacity), typeof(double), typeof(Aurora), new PropertyMetadata(1.0));

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public double IdleOpacity { get => (double)GetValue(IdleOpacityProperty); set => SetValue(IdleOpacityProperty, value); }
    public double ActiveOpacity { get => (double)GetValue(ActiveOpacityProperty); set => SetValue(ActiveOpacityProperty, value); }

    // home position (fraction of size), drift amplitude, frequency, phase, size factor
    private static readonly (double hx, double hy, double ax, double ay, double fx, double fy, double p, double s)[] Spec =
    {
        (0.12, 0.10, 0.10, 0.08, 0.050, 0.041, 0.0, 0.85),
        (0.88, 0.22, 0.09, 0.10, 0.037, 0.055, 1.7, 0.75),
        (0.55, 0.95, 0.14, 0.07, 0.045, 0.032, 3.1, 0.95),
        (0.35, 0.45, 0.12, 0.12, 0.029, 0.047, 4.6, 0.60),
    };

    private readonly Ellipse[] _blobs = new Ellipse[Spec.Length];
    private readonly TranslateTransform[] _moves = new TranslateTransform[Spec.Length];
    private readonly ScaleTransform[] _scales = new ScaleTransform[Spec.Length];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private double _phase, _speed = 1, _intensity = -1;
    private TimeSpan _last;

    public Aurora()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        for (int i = 0; i < Spec.Length; i++)
        {
            var e = new Ellipse
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                CacheMode = new BitmapCache { RenderAtScale = 0.35 },
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            e.SetResourceReference(Shape.FillProperty, $"AuroraBrush{i + 1}");
            _scales[i] = new ScaleTransform();
            _moves[i] = new TranslateTransform();
            var tg = new TransformGroup();
            tg.Children.Add(_scales[i]);
            tg.Children.Add(_moves[i]);
            e.RenderTransform = tg;
            _blobs[i] = e;
            Children.Add(e);
        }
        _timer.Tick += (_, _) => Step();
        Loaded += (_, _) =>
        {
            _clock.Restart();
            _last = TimeSpan.Zero;
            Step();
            if (SystemParameters.ClientAreaAnimation) _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => Layout();
    }

    private void Layout()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double baseSize = Math.Max(w, h) * 0.8;
        for (int i = 0; i < Spec.Length; i++)
        {
            _blobs[i].Width = _blobs[i].Height = baseSize * Spec[i].s;
        }
        Step();
    }

    private void Step()
    {
        var now = _clock.Elapsed;
        double dt = Math.Min(0.1, (now - _last).TotalSeconds);
        _last = now;

        var win = Window.GetWindow(this);
        if (win?.WindowState == WindowState.Minimized) return;

        double targetSpeed = IsActive ? 3.4 : 1.0;
        _speed += (targetSpeed - _speed) * Math.Min(1, dt * 1.5);
        _phase += dt * _speed;

        double targetI = IsActive ? ActiveOpacity : IdleOpacity;
        _intensity = _intensity < 0 ? targetI : _intensity + (targetI - _intensity) * Math.Min(1, dt * 1.2);
        Opacity = _intensity;

        double w = ActualWidth, h = ActualHeight;
        if (w <= 0) return;
        for (int i = 0; i < Spec.Length; i++)
        {
            var s = Spec[i];
            double size = _blobs[i].Width;
            double x = (s.hx + s.ax * Math.Sin(_phase * s.fx * 2 * Math.PI + s.p)) * w - size / 2;
            double y = (s.hy + s.ay * Math.Cos(_phase * s.fy * 2 * Math.PI + s.p * 1.3)) * h - size / 2;
            _moves[i].X = x;
            _moves[i].Y = y;
            double k = 1 + 0.12 * Math.Sin(_phase * 0.06 * 2 * Math.PI + s.p * 2);
            _scales[i].ScaleX = _scales[i].ScaleY = k;
        }
    }
}

/// <summary>Short confetti-like burst of ~40 particles (1.2 s), then cleans itself up.</summary>
public sealed class ParticleBurst : Canvas
{
    private sealed class P
    {
        public required Shape Shape;
        public required TranslateTransform Move;
        public required RotateTransform Spin;
        public double X, Y, Vx, Vy, Va;
    }

    private readonly List<P> _ps = new();
    private readonly Stopwatch _sw = new();
    private TimeSpan _last;
    private bool _hooked;
    private static readonly Random Rng = new();
    private const double Life = 1.2;

    public ParticleBurst() { IsHitTestVisible = false; ClipToBounds = false; }

    public void Burst(Point center, IReadOnlyList<Color> palette, int count = 40)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Clear();
        for (int i = 0; i < count; i++)
        {
            double ang = Rng.NextDouble() * 2 * Math.PI;
            double speed = 160 + Rng.NextDouble() * 300;
            var col = palette[i % palette.Count];
            Shape sh = (i % 3) switch
            {
                0 => new Ellipse { Width = 7, Height = 7 },
                1 => new Rectangle { Width = 9, Height = 4, RadiusX = 2, RadiusY = 2 },
                _ => new Ellipse { Width = 4.5, Height = 4.5 }
            };
            sh.Fill = new SolidColorBrush(col);
            var move = new TranslateTransform();
            var spin = new RotateTransform(Rng.NextDouble() * 360);
            var tg = new TransformGroup();
            tg.Children.Add(spin);
            tg.Children.Add(move);
            sh.RenderTransform = tg;
            sh.RenderTransformOrigin = new Point(0.5, 0.5);
            Children.Add(sh);
            _ps.Add(new P
            {
                Shape = sh, Move = move, Spin = spin,
                X = center.X - sh.Width / 2, Y = center.Y - sh.Height / 2,
                Vx = Math.Cos(ang) * speed, Vy = Math.Sin(ang) * speed - 120, Va = (Rng.NextDouble() - 0.5) * 720
            });
        }
        _sw.Restart();
        _last = TimeSpan.Zero;
        if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
        OnFrame(null, EventArgs.Empty);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _sw.Elapsed;
        double dt = Math.Min(0.05, (now - _last).TotalSeconds);
        _last = now;
        double t = now.TotalSeconds;
        if (t >= Life) { Clear(); return; }
        double fade = t < Life * 0.55 ? 1 : 1 - (t - Life * 0.55) / (Life * 0.45);
        foreach (var p in _ps)
        {
            p.Vx *= 1 - 1.6 * dt;
            p.Vy = p.Vy * (1 - 1.6 * dt) + 520 * dt;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            p.Move.X = p.X;
            p.Move.Y = p.Y;
            p.Spin.Angle += p.Va * dt;
            p.Shape.Opacity = Math.Max(0, fade);
        }
    }

    private void Clear()
    {
        if (_hooked) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
        Children.Clear();
        _ps.Clear();
    }
}

/// <summary>ProgressBar whose Value eases toward Target (0..100).</summary>
public sealed class SmoothBar : ProgressBar
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(double), typeof(SmoothBar),
        new PropertyMetadata(0.0, (d, e) =>
            ((SmoothBar)d).BeginAnimation(ValueProperty,
                new DoubleAnimation((double)e.NewValue, TimeSpan.FromMilliseconds(450))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } })));
    public double Target { get => (double)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }
}
