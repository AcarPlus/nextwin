using System.Windows;
using System.Windows.Media;
using NextWin.Core.Phone;

namespace NextWin.Controls;

/// <summary>Draws a text as a QR code: always dark on white with the quiet zone, whatever the theme (cameras need it).</summary>
public sealed class QrImage : FrameworkElement
{
    private static readonly Brush Dark = Frozen(Color.FromRgb(0x12, 0x14, 0x22));
    private QrCode? _code;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(QrImage), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender,
            (d, e) => ((QrImage)d)._code = e.NewValue is string { Length: > 0 } s ? QrCode.Encode(s) : null));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(ActualWidth, ActualHeight);
        if (side <= 0) return;
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect((ActualWidth - side) / 2, (ActualHeight - side) / 2, side, side), 16, 16);
        if (_code is not { } qr) return;
        // Whole device pixels per module keep the edges sharp.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double module = Math.Max(1, Math.Floor(side * scale / (qr.Size + 8))) / scale;
        double left = Math.Round((ActualWidth - module * qr.Size) / 2 * scale) / scale, top = Math.Round((ActualHeight - module * qr.Size) / 2 * scale) / scale;
        var g = new StreamGeometry();
        using (var c = g.Open())
            for (int y = 0; y < qr.Size; y++)
                for (int x = 0; x < qr.Size; x++)
                {
                    if (!qr[x, y]) continue;
                    int end = x;
                    while (end + 1 < qr.Size && qr[end + 1, y]) end++;
                    var r = new Rect(left + x * module, top + y * module, (end - x + 1) * module, module);
                    c.BeginFigure(r.TopLeft, true, true);
                    c.PolyLineTo(new[] { r.TopRight, r.BottomRight, r.BottomLeft }, false, false);
                    x = end;
                }
        g.Freeze();
        dc.DrawGeometry(Dark, null, g);
    }
}
