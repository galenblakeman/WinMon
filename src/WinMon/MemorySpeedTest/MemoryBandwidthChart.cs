using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WinMon.MemorySpeedTest;

internal sealed class MemoryBandwidthChart : FrameworkElement
{
    private const int RateDivisions = 5;

    internal IReadOnlyList<MemoryBandwidth> Points { get; set; } = [];

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var peak = Points.Count == 0 ? 0 : Points.Max(pass => Math.Max(pass.Read, Math.Max(pass.Write, pass.Copy)));
        var step = RateStep(peak);
        var unit = Text(Strings.GigabytesPerSecond);
        var left = Math.Max(Number(RateDivisions * step).Width, unit.Width) + 8;
        const int right = 8;
        if (ActualWidth <= left + right || ActualHeight <= 50) return;

        var plot = new Rect(left, 24, ActualWidth - left - right, ActualHeight - 46);
        var grid = new Pen((Brush)FindResource("Line"), 1);
        drawing.DrawText(unit, new Point(0, 0));
        for (var tick = 0; tick <= RateDivisions; tick++)
        {
            var y = plot.Bottom - plot.Height * tick / RateDivisions;
            drawing.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Number(step * tick);
            drawing.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        for (var pass = 0; pass < MemoryBenchmark.PassCount; pass++)
        {
            var x = PassX(plot, pass);
            drawing.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = Number(pass + 1);
            drawing.DrawText(label, new Point(x - label.Width / 2, plot.Bottom + 4));
        }

        var maximum = step * RateDivisions;
        DrawSeries(drawing, plot, maximum, static point => point.Read, "MemoryChartAccent", DashStyles.Solid);
        DrawSeries(drawing, plot, maximum, static point => point.Copy, "GpuChartAccent", DashStyles.Dash);
        DrawSeries(drawing, plot, maximum, static point => point.Write, "DiskChartAccent", DashStyles.Dot);
    }

    private void DrawSeries(DrawingContext drawing, Rect plot, double maximum, Func<MemoryBandwidth, double> value,
        string color, DashStyle dash)
    {
        var brush = (Brush)FindResource(color);
        var pen = new Pen(brush, 2) { DashStyle = dash };
        var path = new StreamGeometry();
        using (var geometry = path.Open())
        {
            for (var pass = 0; pass < Points.Count; pass++)
            {
                var position = Position(pass);
                if (pass == 0) geometry.BeginFigure(position, false, false);
                else geometry.LineTo(position, true, false);
            }
        }

        drawing.DrawGeometry(null, pen, path);
        for (var pass = 0; pass < Points.Count; pass++)
            drawing.DrawEllipse(brush, null, Position(pass), 3, 3);

        Point Position(int pass)
        {
            return new Point(PassX(plot, pass), plot.Bottom - plot.Height * value(Points[pass]) / maximum);
        }
    }

    private static double RateStep(double peak)
    {
        var step = Math.Max(RateDivisions, peak) / RateDivisions;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        var normalized = step / magnitude;
        return magnitude * (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10);
    }

    private static double PassX(Rect plot, int pass)
    {
        return plot.Left + plot.Width * (pass + 0.5) / MemoryBenchmark.PassCount;
    }

    private FormattedText Number(double value)
    {
        return Text(value.ToString("0.#", CultureInfo.CurrentCulture));
    }

    private FormattedText Text(string text)
    {
        return new FormattedText(text, CultureInfo.CurrentUICulture,
            FlowDirection, new Typeface("Segoe UI"), 11, (Brush)FindResource("Muted"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}