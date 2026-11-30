using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WinMon.Stress;

internal readonly record struct StressPoint(double Seconds, double? Cpu, double? Gpu);

internal sealed class StressChart : FrameworkElement
{
    internal IReadOnlyList<StressPoint> Points { get; set; } = [];
    internal double Seconds { get; set; }
    internal bool UseSeriesPatterns { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 54 || ActualHeight <= 36) return;
        var plot = new Rect(44, 8, ActualWidth - 58, ActualHeight - 32);
        var grid = new Pen((Brush)FindResource("Line"), 1);
        dc.DrawRectangle((Brush)FindResource("PlotSurface"), grid, plot);
        for (var step = 0; step <= 4; step++)
        {
            var y = plot.Bottom - plot.Height * step / 4;
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text((step / 4d).ToString("P0", CultureInfo.CurrentCulture));
            dc.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        var horizon = Points.Count == 0 ? 15 : Math.Max(1, Seconds);
        var ticks = Math.Clamp((int)horizon, 1, 4);
        for (var step = 0; step <= ticks; step++)
        {
            var x = plot.Left + plot.Width * step / ticks;
            dc.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            if (Points.Count == 0) continue;
            var label = Text(TimeSpan.FromSeconds(horizon * step / ticks).ToString(@"mm\:ss", CultureInfo.InvariantCulture));
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width)),
                plot.Bottom + 5));
        }

        dc.PushClip(new RectangleGeometry(plot));
        Plot(dc, plot, horizon, true);
        Plot(dc, plot, horizon, false);
        dc.Pop();
    }

    private void Plot(DrawingContext dc, Rect plot, double horizon, bool cpu)
    {
        var key = cpu ? "CpuChartAccent" : "GpuChartAccent";
        var pen = new Pen((Brush)FindResource(key), 2);
        if (!cpu && (UseSeriesPatterns || SystemParameters.HighContrast)) pen.DashStyle = DashStyles.Dash;
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            var hasPrevious = false;
            double lastTime = 0;
            foreach (var sample in Points)
            {
                var percent = cpu ? sample.Cpu : sample.Gpu;
                if (percent is null)
                {
                    hasPrevious = false;
                    continue;
                }

                var at = new Point(plot.Left + sample.Seconds / horizon * plot.Width,
                    plot.Bottom - Math.Clamp(percent.Value, 0, 100) * plot.Height / 100);
                if (hasPrevious && sample.Seconds - lastTime <= 5) figure.LineTo(at, true, false);
                else figure.BeginFigure(at, false, false);
                hasPrevious = true;
                lastTime = sample.Seconds;
            }
        }

        dc.DrawGeometry(null, pen, geometry);
    }

    private FormattedText Text(string value) => new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), 11, (Brush)FindResource("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
