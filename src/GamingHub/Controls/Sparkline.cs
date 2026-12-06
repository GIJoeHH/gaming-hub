using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GamingHub.Controls;

/// <summary>Frametime-Kurve: je glatter, desto flüssiger. Spitzen = Ruckler.</summary>
public sealed class Sparkline : FrameworkElement
{
    private double[] _values = Array.Empty<double>();
    public Brush LineBrush { get; set; } = Brushes.DodgerBlue;

    private static readonly Pen GridPen = MakePen(Color.FromArgb(0x30, 0x7D, 0x8B, 0xA8), 1);
    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0x8B, 0xA8)));
    private static Pen MakePen(Color c, double t) { var p = new Pen(new SolidColorBrush(c), t); p.Freeze(); return p; }
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public void SetValues(double[] values)
    {
        _values = values;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_values.Length < 2)
        {
            var t = new FormattedText("Warte auf Spiel …", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Muted, dpi);
            dc.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2));
            return;
        }

        // Skala: mindestens 33 ms (30 FPS), damit kleine Schwankungen nicht riesig wirken
        double max = Math.Max(33.4, _values.Max() * 1.1);
        foreach (var ms in new[] { 16.7, 33.3 })
        {
            if (ms > max) continue;
            double y = h - ms / max * h;
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
            var label = new FormattedText($"{ms:0} ms", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10, Muted, dpi);
            dc.DrawText(label, new Point(2, y - label.Height));
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i < _values.Length; i++)
            {
                var p = new Point(i * w / (_values.Length - 1), h - Math.Min(_values[i], max) / max * h);
                if (i == 0) ctx.BeginFigure(p, false, false);
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        var pen = new Pen(LineBrush, 1.6) { LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, pen, geo);
    }
}
