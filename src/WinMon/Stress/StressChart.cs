using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Stress;

internal readonly record struct StressPoint(
    double Seconds,
    double? Cpu,
    double? Gpu,
    double? WorkerGpu,
    double? CpuTemperature,
    double? GpuTemperature);

internal sealed class StressChart : FrameworkElement
{
    private const double SeriesThickness = 2;
    private const int TemperatureStep = 10;

    internal IReadOnlyList<StressPoint> Points { get; set; } = [];
    internal double Seconds { get; set; }
    internal bool UseSeriesPatterns { get; set; }
    internal TemperatureUnit TemperatureUnit { get; set; }
    internal double? CpuLimit { get; set; }
    internal double? GpuLimit { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var temperature = GetTemperatureRange();
        var right = temperature is { } range
            ? Math.Max(AxisTemperature(range.Minimum).Width, AxisTemperature(range.Maximum).Width) + 12
            : 14;
        var top = temperature.HasValue ? 27 : 8;
        if (ActualWidth <= 44 + right || ActualHeight <= top + 24) return;
        var plot = new Rect(44, top, ActualWidth - 44 - right, ActualHeight - top - 24);
        var grid = new Pen((Brush)FindResource("Line"), 1);
        var surface = (Brush)FindResource("PlotSurface");
        dc.DrawRectangle(surface, grid, plot);
        var horizon = DrawGrid(dc, plot, grid);

        var cpuBrush = (Brush)FindResource("CpuChartAccent");
        var gpuBrush = (Brush)FindResource("GpuChartAccent");
        if (temperature is { } axis)
        {
            DrawTemperatureAxis(dc, plot, axis, grid);
            var legend = plot.Left;
            if (axis.HasCpu) legend = DrawLegend(dc, legend, Strings.CPU, cpuBrush, DashStyles.Dash);
            if (axis.HasGpu) DrawLegend(dc, legend, Strings.GPU, gpuBrush, DashStyles.Dot);
            var limitPen = new Pen((Brush)FindResource("Muted"), 1) { DashStyle = DashStyles.DashDot };
            DrawLimitLine(dc, plot, axis, CpuLimit, limitPen);
            DrawLimitLine(dc, plot, axis, GpuLimit, limitPen);
        }

        DrawSeries(dc, plot, horizon, cpuBrush, gpuBrush, temperature);

        if (temperature is { } limits)
        {
            DrawLimitLabel(dc, plot, limits, CpuLimit, Strings.CPU, false, surface);
            DrawLimitLabel(dc, plot, limits, GpuLimit, Strings.GPU, true, surface);
        }
    }

    private double DrawGrid(DrawingContext dc, Rect plot, Pen grid)
    {
        var percentTicks = plot.Height < 72 ? 2 : 4;
        for (var step = 0; step <= percentTicks; step++)
        {
            var y = plot.Bottom - plot.Height * step / percentTicks;
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text((step / (double)percentTicks).ToString("P0", CultureInfo.CurrentCulture));
            dc.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        var horizon = Points.Count == 0 ? 15 : Math.Max(1, Seconds);
        var ticks = Math.Clamp((int)horizon, 1, 4);
        for (var step = 0; step <= ticks; step++)
        {
            var x = plot.Left + plot.Width * step / ticks;
            dc.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            if (Points.Count == 0) continue;
            var label = Text(TimeSpan.FromSeconds(horizon * step / ticks)
                .ToString(@"mm\:ss", CultureInfo.InvariantCulture));
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width)),
                plot.Bottom + 5));
        }

        return horizon;
    }

    private void DrawSeries(DrawingContext dc, Rect plot, double horizon, Brush cpuBrush, Brush gpuBrush,
        TemperatureRange? temperature)
    {
        // The 0% and 100% strokes are centered on the plot's horizontal edges.
        var seriesClip = plot;
        seriesClip.Inflate(0, SeriesThickness / 2);
        dc.PushClip(new RectangleGeometry(seriesClip));
        Plot(dc, plot, horizon, new Pen(cpuBrush, SeriesThickness), static point => point.Cpu, 0, 100, 5);
        var gpuPen = new Pen(gpuBrush, SeriesThickness);
        if (UseSeriesPatterns || SystemParameters.HighContrast) gpuPen.DashStyle = DashStyles.Dash;
        Plot(dc, plot, horizon, gpuPen, static point => point.Gpu, 0, 100, 5);
        if (temperature is { } thermal)
        {
            if (thermal.HasCpu)
                Plot(dc, plot, horizon, new Pen(cpuBrush, 1.25) { DashStyle = DashStyles.Dash },
                    static point => point.CpuTemperature, thermal.Minimum, thermal.Maximum, 2.5);
            if (thermal.HasGpu)
                Plot(dc, plot, horizon, new Pen(gpuBrush, 1.25) { DashStyle = DashStyles.Dot },
                    static point => point.GpuTemperature, thermal.Minimum, thermal.Maximum, 2.5);
        }

        dc.Pop();
    }

    private TemperatureRange? GetTemperatureRange()
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        var cpu = false;
        var gpu = false;
        foreach (var point in Points)
        {
            cpu |= Include(point.CpuTemperature);
            gpu |= Include(point.GpuTemperature);
        }

        if (!cpu && !gpu) return null;
        Include(CpuLimit);
        Include(GpuLimit);
        return new TemperatureRange((int)Math.Floor((minimum - 3) / TemperatureStep) * TemperatureStep,
            (int)Math.Ceiling((maximum + 3) / TemperatureStep) * TemperatureStep, cpu, gpu);

        bool Include(double? value)
        {
            if (value is not { } reading || !double.IsFinite(reading)) return false;
            minimum = Math.Min(minimum, reading);
            maximum = Math.Max(maximum, reading);
            return true;
        }
    }

    private void DrawTemperatureAxis(DrawingContext dc, Rect plot, TemperatureRange axis, Pen grid)
    {
        DrawTick(axis.Minimum);
        DrawTick(axis.Maximum);
        var minimumStep = (axis.Maximum - axis.Minimum) * 18 / plot.Height;
        var step = Math.Max(TemperatureStep, (int)Math.Ceiling(minimumStep / TemperatureStep) * TemperatureStep);
        for (var value = axis.Minimum + step; value <= axis.Maximum - minimumStep; value += step)
            DrawTick(value);

        void DrawTick(int value)
        {
            var y = PlotY(plot, value, axis.Minimum, axis.Maximum);
            dc.DrawLine(grid, new Point(plot.Right, y), new Point(plot.Right + 4, y));
            var text = AxisTemperature(value);
            dc.DrawText(text, new Point(plot.Right + 7, y - text.Height / 2));
        }
    }

    private double DrawLegend(DrawingContext dc, double x, string name, Brush brush, DashStyle pattern)
    {
        var label = Text($"{name} · {Strings.StressTemperature}");
        dc.DrawLine(new Pen(brush, 1.25) { DashStyle = pattern }, new Point(x, 12), new Point(x + 20, 12));
        dc.DrawText(label, new Point(x + 24, 12 - label.Height / 2));
        return x + 24 + label.Width + 16;
    }

    private static void DrawLimitLine(DrawingContext dc, Rect plot, TemperatureRange axis, double? value, Pen pen)
    {
        if (value is not { } limit) return;
        var y = PlotY(plot, limit, axis.Minimum, axis.Maximum);
        dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
    }

    private void DrawLimitLabel(DrawingContext dc, Rect plot, TemperatureRange axis, double? value, string resource,
        bool alignRight, Brush surface)
    {
        if (value is not { } limit) return;
        var y = PlotY(plot, limit, axis.Minimum, axis.Maximum);
        var title = Text(Strings.Format(Strings.StressLimitLabel, resource,
            GaugeReadoutText.Temperature(limit, TemperatureUnit)));
        var x = alignRight ? plot.Right - title.Width - 6 : plot.Left + 6;
        var textTop = Math.Clamp(y - title.Height, plot.Top, Math.Max(plot.Top, plot.Bottom - title.Height));
        dc.DrawRectangle(surface, null, new Rect(x - 2, textTop, title.Width + 4, title.Height));
        dc.DrawText(title, new Point(x, textTop));
    }

    private void Plot(DrawingContext dc, Rect plot, double horizon, Pen pen, Func<StressPoint, double?> value,
        double minimum, double maximum, double maxGap)
    {
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            var hasPrevious = false;
            double lastTime = 0;
            Point? isolated = null;
            foreach (var sample in Points)
            {
                if (value(sample) is not { } reading || !double.IsFinite(reading))
                {
                    DrawIsolated();
                    hasPrevious = false;
                    continue;
                }

                var at = new Point(plot.Left + sample.Seconds / horizon * plot.Width,
                    PlotY(plot, reading, minimum, maximum));
                if (hasPrevious && sample.Seconds - lastTime <= maxGap)
                {
                    figure.LineTo(at, true, false);
                    isolated = null;
                }
                else
                {
                    DrawIsolated();
                    figure.BeginFigure(at, false, false);
                    isolated = at;
                }

                hasPrevious = true;
                lastTime = sample.Seconds;
            }

            DrawIsolated();

            void DrawIsolated()
            {
                if (isolated is not { } point) return;
                dc.DrawEllipse(pen.Brush, null, point, pen.Thickness / 2, pen.Thickness / 2);
                isolated = null;
            }
        }

        dc.DrawGeometry(null, pen, geometry);
    }

    private static double PlotY(Rect plot, double value, double minimum, double maximum)
    {
        return plot.Bottom - (Math.Clamp(value, minimum, maximum) - minimum) * plot.Height / (maximum - minimum);
    }

    private FormattedText AxisTemperature(int value)
    {
        return Text(GaugeReadoutText.Temperature(value, TemperatureUnit));
    }

    private FormattedText Text(string value)
    {
        return new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, (Brush)FindResource("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private readonly record struct TemperatureRange(int Minimum, int Maximum, bool HasCpu, bool HasGpu);
}