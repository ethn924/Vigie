using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Vigie.App.Controls;

/// <summary>Lightweight live line chart: the last N samples, filled underneath. Redraws only when Values changes.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(nameof(Capacity), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double> Values
    {
        get => (IReadOnlyList<double>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>Fixed top of the scale (100 for percentages). NaN: automatic, from the data.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var v = Values;
        if (v is null || v.Count < 2 || w <= 0 || h <= 0)
        {
            return;
        }

        var max = double.IsNaN(Maximum) ? Math.Max(1e-9, v.Max() * 1.15) : Maximum;
        var step = w / Math.Max(1, Capacity - 1);
        var x0 = w - (v.Count - 1) * step;
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open())
        using (var a = area.Open())
        {
            a.BeginFigure(new Point(x0, h), true, true);
            for (var i = 0; i < v.Count; i++)
            {
                var p = new Point(x0 + i * step, h - Math.Clamp(v[i] / max, 0, 1) * (h - 2) - 1);
                if (i == 0)
                {
                    g.BeginFigure(p, false, false);
                }
                else
                {
                    g.LineTo(p, true, true);
                }

                a.LineTo(p, false, true);
            }

            a.LineTo(new Point(x0 + (v.Count - 1) * step, h), false, true);
        }

        line.Freeze();
        area.Freeze();

        // Quiet guides at a quarter, half and three quarters of the scale.
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)), 1);
        grid.Freeze();
        foreach (var f in new[] { 0.25, 0.5, 0.75 })
        {
            var y = Math.Round(h * f) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(w, y));
        }

        var color = Stroke is SolidColorBrush solid ? solid.Color : Color.FromRgb(0x14, 0xB8, 0xA6);
        var fill = new LinearGradientBrush(Color.FromArgb(90, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
        fill.Freeze();
        dc.DrawGeometry(fill, null, area);
        var pen = new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);

        // The latest value, where the eye looks first.
        var last = new Point(x0 + (v.Count - 1) * step, h - Math.Clamp(v[^1] / max, 0, 1) * (h - 2) - 1);
        var halo = new SolidColorBrush(Color.FromArgb(60, color.R, color.G, color.B));
        halo.Freeze();
        dc.DrawEllipse(halo, null, last, 6, 6);
        dc.DrawEllipse(Stroke, null, last, 3, 3);
    }
}

/// <summary>Circular score from 0 to 100. Null shows a dash: "not evaluated" is never drawn as a score.</summary>
public sealed class ScoreGauge : FrameworkElement
{
    public static readonly DependencyProperty ScoreProperty = DependencyProperty.Register(nameof(Score), typeof(int?), typeof(ScoreGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(ScoreGauge),
        new FrameworkPropertyMetadata(Brushes.SeaGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(ScoreGauge),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int? Score
    {
        get => (int?)GetValue(ScoreProperty);
        set => SetValue(ScoreProperty, value);
    }

    public Brush Brush
    {
        get => (Brush)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= Thickness * 2)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = (size - Thickness) / 2;
        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // A faint lit disc inside the ring, then the track.
        var disc = new RadialGradientBrush(Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
        disc.Freeze();
        dc.DrawEllipse(disc, null, center, r - Thickness / 2, r - Thickness / 2);
        var track = new Pen(new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), Thickness);
        dc.DrawEllipse(null, track, center, r, r);

        if (Score is { } s)
        {
            var frac = Math.Clamp(s / 100.0, 0, 0.9999);
            var start = new Point(center.X, center.Y - r);
            var angle = frac * 2 * Math.PI;
            var end = new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle));
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(start, false, false);
                g.ArcTo(end, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
            }

            geo.Freeze();
            var color = Brush is SolidColorBrush solid ? solid.Color : Color.FromRgb(0x2B, 0xC4, 0x8A);

            // Glow: the same arc, wider and transparent, under the stroke (no bitmap effect, so text stays sharp).
            var glow = new SolidColorBrush(Color.FromArgb(46, color.R, color.G, color.B));
            dc.DrawGeometry(null, new Pen(glow, Thickness * 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);

            // Stroke: a lighter tint at the start of the arc into the full status colour at its end.
            var stroke = new LinearGradientBrush(Lighten(color, 0.45), color, new Point(0.5, 0), new Point(0.5, 1));
            stroke.Freeze();
            dc.DrawGeometry(null, new Pen(stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
        }

        var primary = (Brush)(TryFindResource("TextFillColorPrimaryBrush") ?? Brushes.White);
        var figures = new Typeface(new FontFamily("Bahnschrift, Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var text = new FormattedText(Score?.ToString(CultureInfo.InvariantCulture) ?? "—", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            figures, size * 0.32, primary, dip);

        // Large dials say what the figure is out of; small ones have no room for it.
        if (size >= 100 && Score is not null)
        {
            var outOf = new FormattedText("/ 100", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, figures, size * 0.1,
                (Brush)(TryFindResource("TextFillColorTertiaryBrush") ?? Brushes.Gray), dip);
            var top = center.Y - (text.Height + outOf.Height) / 2 + size * 0.02;
            dc.DrawText(text, new Point(center.X - text.Width / 2, top));
            dc.DrawText(outOf, new Point(center.X - outOf.Width / 2, top + text.Height - size * 0.04));
            return;
        }

        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    private static Color Lighten(Color c, double amount) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount));
}
