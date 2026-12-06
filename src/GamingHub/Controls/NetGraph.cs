using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GamingHub.Controls;

/// <summary>
/// Ping-Verlauf der letzten 2 Minuten: Internet (Akzentfarbe) und Router (lila).
/// Rote Striche unten = verlorene Pakete. Neueste Werte rechts.
/// </summary>
public sealed class NetGraph : FrameworkElement
{
    private double?[] _internet = Array.Empty<double?>();
    private double?[] _router = Array.Empty<double?>();

    public int Capacity { get; set; } = 120;
    public Brush InternetBrush { get; set; } = Brushes.DodgerBlue;
    public Brush RouterBrush { get; set; } = Freeze(new SolidColorBrush(Color.FromRgb(0xB3, 0x7C, 0xFF)));

    private static readonly Pen GridPen = MakePen(Color.FromArgb(0x30, 0x7D, 0x8B, 0xA8), 1);
    private static readonly Pen LossPen = MakePen(Color.FromRgb(0xFF, 0x4D, 0x5E), 2);
    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0x8B, 0xA8)));
    private static Pen MakePen(Color c, double t) { var p = new Pen(new SolidColorBrush(c), t); p.Freeze(); return p; }
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public void SetValues(double?[] internet, double?[] router)
    {
        _internet = internet;
        _router = router;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double plotH = h - 8; // Platz für Verlust-Striche
        double maxVal = 0;
        foreach (var v in _internet.Concat(_router))
            if (v is double d && !double.IsNaN(d)) maxVal = Math.Max(maxVal, d);
        double max = Math.Clamp(maxVal * 1.15, 60, 400);

        foreach (var ms in new[] { 20.0, 50, 100, 200 })
        {
            if (ms > max) continue;
            double y = plotH - ms / max * plotH;
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
            var label = new FormattedText($"{ms:0} ms", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10, Muted, dpi);
            dc.DrawText(label, new Point(2, y - label.Height));
        }

        if (_internet.Length < 2 && _router.Length < 2)
        {
            var t = new FormattedText("Messung läuft …", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Muted, dpi);
            dc.DrawText(t, new Point((w - t.Width) / 2, (plotH - t.Height) / 2));
            return;
        }

        double step = w / Math.Max(1, Capacity - 1);
        DrawSeries(dc, _router, RouterBrush, step, w, plotH, max, h, 1.4);
        DrawSeries(dc, _internet, InternetBrush, step, w, plotH, max, h, 1.8);
    }

    private static void DrawSeries(DrawingContext dc, double?[] values, Brush brush, double step, double w, double plotH, double max, double h, double thickness)
    {
        if (values.Length == 0) return;
        double x0 = w - (values.Length - 1) * step; // rechtsbündig
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool open = false;
            for (int i = 0; i < values.Length; i++)
            {
                double x = x0 + i * step;
                if (values[i] is not double v || double.IsNaN(v))
                {
                    open = false;
                    if (values[i] == null) dc.DrawLine(LossPen, new Point(x, h - 6), new Point(x, h));
                    continue;
                }
                var p = new Point(x, plotH - Math.Min(v, max) / max * plotH);
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        var pen = new Pen(brush.IsFrozen ? brush : brush.CloneCurrentValue(), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
