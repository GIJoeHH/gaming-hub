using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GamingHub.Controls;

/// <summary>Runde Anzeige (270°-Bogen) mit Wert in der Mitte.</summary>
public sealed class Gauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = Reg(nameof(Value), 0.0);
    public static readonly DependencyProperty MaximumProperty = Reg(nameof(Maximum), 100.0);
    public static readonly DependencyProperty TextProperty = Reg(nameof(Text), "–");
    public static readonly DependencyProperty UnitProperty = Reg(nameof(Unit), "");
    public static readonly DependencyProperty CaptionProperty = Reg(nameof(Caption), "");
    public static readonly DependencyProperty WarnAtProperty = Reg(nameof(WarnAt), double.MaxValue);
    public static readonly DependencyProperty AlarmAtProperty = Reg(nameof(AlarmAt), double.MaxValue);
    public static readonly DependencyProperty ArcBrushProperty = Reg<Brush>(nameof(ArcBrush), Brushes.DodgerBlue);

    private static DependencyProperty Reg<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(Gauge), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public double WarnAt { get => (double)GetValue(WarnAtProperty); set => SetValue(WarnAtProperty, value); }
    public double AlarmAt { get => (double)GetValue(AlarmAtProperty); set => SetValue(AlarmAtProperty, value); }
    public Brush ArcBrush { get => (Brush)GetValue(ArcBrushProperty); set => SetValue(ArcBrushProperty, value); }

    private static readonly Brush Track = Frozen(Color.FromRgb(0x1A, 0x22, 0x36));
    private static readonly Brush Warn = Frozen(Color.FromRgb(0xFF, 0xA5, 0x00));
    private static readonly Brush Alarm = Frozen(Color.FromRgb(0xFF, 0x3B, 0x5C));
    private static readonly Brush Muted = Frozen(Color.FromRgb(0x7D, 0x8B, 0xA8));
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    protected override Size MeasureOverride(Size available) => new(120, 120);

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double thickness = size * 0.09;
        double radius = size / 2 - thickness;

        DrawArc(dc, center, radius, 135, 270, new Pen(Track, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        double frac = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
        var brush = Value >= AlarmAt ? Alarm : Value >= WarnAt ? Warn : ArcBrush;
        if (frac > 0.005)
            DrawArc(dc, center, radius, 135, 270 * frac, new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var big = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size * 0.24, Brushes.White, dpi);
        var unit = new FormattedText(Unit, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size * 0.11, Muted, dpi);
        var cap = new FormattedText(Caption, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size * 0.10, Muted, dpi);

        double totalW = big.Width + unit.Width + 2;
        double y = center.Y - big.Height / 2 - size * 0.03;
        dc.DrawText(big, new Point(center.X - totalW / 2, y));
        dc.DrawText(unit, new Point(center.X - totalW / 2 + big.Width + 2, y + big.Height - unit.Height - size * 0.02));
        dc.DrawText(cap, new Point(center.X - cap.Width / 2, center.Y + radius * 0.55));
    }

    private static void DrawArc(DrawingContext dc, Point c, double r, double startDeg, double sweepDeg, Pen pen)
    {
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
