using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Conditioning.Module.Controls;

/// <summary>One point of a learning curve: trial number, V, and whether a +1 reward followed the trial.</summary>
public sealed record CurvePoint(double X, double Y, bool Rewarded);

public sealed record CurveSeries(string Name, string Color, IReadOnlyList<CurvePoint> Points);

public sealed record BarItem(string Label, double Value, string Color);

/// <summary>Shared drawing helpers of the two charts.</summary>
internal static class ChartDrawing
{
    public static readonly Typeface Font = new("Segoe UI");
    public static readonly Brush Axis = Freeze(new SolidColorBrush(Color.FromRgb(0x8E, 0xA1, 0xB6)));
    public static readonly Pen Grid = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x31, 0x3F))), 1));
    public static readonly Pen Zero = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x5A, 0x6B, 0x7E))), 1) { DashStyle = DashStyles.Dash });

    public static Brush Brush(string colour) => Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)));

    public static void Text(DrawingContext context, string text, Point origin, double size, Brush brush, double dpi) =>
        context.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, size, brush, dpi), origin);

    public static (double Min, double Max) Range(IEnumerable<double> values)
    {
        var list = values.Append(0.0).ToArray();
        var (min, max) = (list.Min(), list.Max());
        if (max - min < 1e-9)
        {
            (min, max) = (min - 1, max + 1);
        }

        var pad = (max - min) * 0.08;
        return (min - pad, max + pad);
    }

    public static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}

/// <summary>V per trial for A and B: one line per odour, filled dots where a +1 reward followed the trial.</summary>
public sealed class ValenceChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IReadOnlyList<CurveSeries>), typeof(ValenceChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<CurveSeries>? Series
    {
        get => (IReadOnlyList<CurveSeries>?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        var (width, height) = (ActualWidth, ActualHeight);
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        ChartDrawing.Text(context, "V per trial (approach - avoid, score units); filled dot = reward +1 after the trial", new Point(4, 2), 12, ChartDrawing.Axis, dpi);
        var series = Series?.Where(s => s.Points.Count > 0).ToArray() ?? [];
        if (series.Length == 0 || width < 120 || height < 80)
        {
            ChartDrawing.Text(context, "No trials yet", new Point((width / 2) - 30, height / 2), 12, ChartDrawing.Axis, dpi);
            return;
        }

        var (min, max) = ChartDrawing.Range(series.SelectMany(s => s.Points).Select(p => p.Y));
        var xMax = Math.Max(2, series.Max(s => s.Points.Max(p => p.X)));
        var plot = new Rect(56, 24, Math.Max(10, width - 70), Math.Max(10, height - 50));
        double X(double x) => plot.Left + (plot.Width * (x - 1) / Math.Max(1, xMax - 1));
        double Y(double y) => plot.Bottom - (plot.Height * (y - min) / (max - min));
        for (var i = 0; i <= 4; i++)
        {
            var value = min + ((max - min) * i / 4);
            context.DrawLine(ChartDrawing.Grid, new Point(plot.Left, Y(value)), new Point(plot.Right, Y(value)));
            ChartDrawing.Text(context, value.ToString("+0.00;-0.00;0", CultureInfo.InvariantCulture), new Point(2, Y(value) - 8), 10, ChartDrawing.Axis, dpi);
        }

        context.DrawLine(ChartDrawing.Zero, new Point(plot.Left, Y(0)), new Point(plot.Right, Y(0)));
        ChartDrawing.Text(context, "trial", new Point(plot.Right - 24, plot.Bottom + 4), 10, ChartDrawing.Axis, dpi);
        var legendX = plot.Left;
        foreach (var s in series)
        {
            var brush = ChartDrawing.Brush(s.Color);
            var pen = ChartDrawing.Freeze(new Pen(brush, 2));
            for (var i = 1; i < s.Points.Count; i++)
            {
                context.DrawLine(pen, new Point(X(s.Points[i - 1].X), Y(s.Points[i - 1].Y)), new Point(X(s.Points[i].X), Y(s.Points[i].Y)));
            }

            foreach (var point in s.Points)
            {
                context.DrawEllipse(point.Rewarded ? brush : Brushes.Transparent, pen, new Point(X(point.X), Y(point.Y)), 3.5, 3.5);
            }

            ChartDrawing.Text(context, s.Name, new Point(legendX, plot.Bottom + 4), 11, brush, dpi);
            legendX += 150;
        }
    }
}

/// <summary>Pre vs post bars of V for A and B, around a zero line.</summary>
public sealed class PrePostChart : FrameworkElement
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(
        nameof(Bars), typeof(IReadOnlyList<BarItem>), typeof(PrePostChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BarItem>? Bars
    {
        get => (IReadOnlyList<BarItem>?)GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        var (width, height) = (ActualWidth, ActualHeight);
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        ChartDrawing.Text(context, "V before and after training", new Point(4, 2), 12, ChartDrawing.Axis, dpi);
        var bars = Bars ?? [];
        if (bars.Count == 0 || width < 80 || height < 80)
        {
            ChartDrawing.Text(context, "Pre-test pending", new Point((width / 2) - 40, height / 2), 12, ChartDrawing.Axis, dpi);
            return;
        }

        var (min, max) = ChartDrawing.Range(bars.Select(b => b.Value));
        var plot = new Rect(12, 24, Math.Max(10, width - 24), Math.Max(10, height - 64));
        double Y(double y) => plot.Bottom - (plot.Height * (y - min) / (max - min));
        context.DrawLine(ChartDrawing.Zero, new Point(plot.Left, Y(0)), new Point(plot.Right, Y(0)));
        var slot = plot.Width / 4;
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var left = plot.Left + (slot * i) + (slot * 0.2);
            var top = Math.Min(Y(0), Y(bar.Value));
            var brush = ChartDrawing.Brush(bar.Color);
            var post = bar.Label.EndsWith("post", StringComparison.Ordinal);
            context.DrawRectangle(post ? brush : Brushes.Transparent, ChartDrawing.Freeze(new Pen(brush, 2)), new Rect(left, top, slot * 0.6, Math.Max(1, Math.Abs(Y(bar.Value) - Y(0)))));
            ChartDrawing.Text(context, bar.Label, new Point(left, plot.Bottom + 6), 11, ChartDrawing.Axis, dpi);
            ChartDrawing.Text(context, bar.Value.ToString("+0.00;-0.00;0", CultureInfo.InvariantCulture), new Point(left, plot.Bottom + 22), 11, brush, dpi);
        }
    }
}
