using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WinMon.DiskSpeed;

internal sealed record DiskPassTraces(IReadOnlyList<DiskTestSample> Reads, IReadOnlyList<DiskTestSample> Writes);

internal sealed class DiskSpeedChart : FrameworkElement
{
    private static readonly string[] PassBrushKeys =
        ["DiskChartAccent", "MemoryChartAccent", "GpuChartAccent", "NetworkChartAccent", "SecondaryDiskChartAccent"];

    private bool _overlay;
    internal IReadOnlyList<DiskPassTraces> Passes { get; private set; } = [];
    internal int HighlightedPass { get; private set; } = -1;

    internal static string PassBrushKey(int index)
    {
        return PassBrushKeys[index];
    }

    internal void SetPasses(IReadOnlyList<DiskPassTraces> passes, bool overlay = false)
    {
        Passes = passes;
        _overlay = overlay;
        HighlightedPass = -1;
        InvalidateVisual();
    }

    internal void HighlightPass(int index)
    {
        HighlightedPass = index;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var muted = (Brush)FindResource("Muted");
        if (!Passes.Any(pass => pass.Reads.Count != 0 || pass.Writes.Count != 0))
        {
            var placeholder = Label(Strings.SpeedTestChartEmpty, muted);
            drawing.DrawText(placeholder,
                new Point((ActualWidth - placeholder.Width) / 2, (ActualHeight - placeholder.Height) / 2));
            return;
        }

        var read = _overlay ? muted : (Brush)FindResource("DiskChartAccent");
        var write = _overlay ? muted : (Brush)FindResource("MemoryChartAccent");
        var grid = new Pen((Brush)FindResource("Line"), 1);

        var (rateStep, rateDivisions) = GetRateAxis();
        var (timeStep, timeDivisions) = GetTimeAxis();
        var maximumRate = rateStep * rateDivisions;
        var maximumTime = timeStep * timeDivisions;
        var gutter = Math.Max(Label(RateLabel(maximumRate), muted).Width,
            Label(TimeLabel(maximumTime), muted).Width / 2) + 10;
        if (ActualWidth <= gutter * 2 || ActualHeight <= 56) return;

        var plot = new Rect(gutter, 9, ActualWidth - gutter * 2, ActualHeight - 33);
        for (var tick = 0; tick <= rateDivisions; tick++)
        {
            var y = plot.Bottom - plot.Height * tick / rateDivisions;
            drawing.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));

            var rate = RateLabel(rateStep * tick);
            var left = Label(rate, read);
            var right = Label(rate, write);
            drawing.DrawText(left, new Point(plot.Left - left.Width - 6, y - left.Height / 2));
            drawing.DrawText(right, new Point(plot.Right + 6, y - right.Height / 2));
        }

        for (var tick = 0; tick <= timeDivisions; tick++)
        {
            var x = plot.Left + plot.Width * tick / timeDivisions;
            drawing.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var time = Label(TimeLabel(timeStep * tick), muted);
            drawing.DrawText(time, new Point(x - time.Width / 2, plot.Bottom + 4));
        }

        drawing.DrawLine(new Pen(read, 1), plot.TopLeft, plot.BottomLeft);
        drawing.DrawLine(new Pen(write, 1), plot.TopRight, plot.BottomRight);
        drawing.PushClip(new RectangleGeometry(plot));
        if (HighlightedPass >= 0) drawing.PushOpacity(0.22);
        for (var index = 0; index < Passes.Count; index++)
            if (index != HighlightedPass)
                DrawPass(index, 2);
        if (HighlightedPass >= 0)
        {
            drawing.Pop();
            DrawPass(HighlightedPass, 3);
        }

        drawing.Pop();

        void DrawPass(int index, double thickness)
        {
            var pass = Passes[index];
            var color = _overlay ? (Brush)FindResource(PassBrushKey(index)) : null;
            DrawSeries(drawing, pass.Reads, plot, maximumTime, maximumRate, new Pen(color ?? read, thickness));
            DrawSeries(drawing, pass.Writes, plot, maximumTime, maximumRate,
                new Pen(color ?? write, thickness) { DashStyle = DashStyles.Dash });
        }
    }

    internal (double Step, int Divisions) GetRateAxis()
    {
        return FitAxis(Passes.Count == 0 ? 0 : Passes.Max(pass => Math.Max(Peak(pass.Reads), Peak(pass.Writes))) * 1.05,
            5, 1);
    }

    internal (double Step, int Divisions) GetTimeAxis()
    {
        return FitAxis(Passes.Count == 0 ? 0 : Passes.Max(pass => Math.Max(EndTime(pass.Reads), EndTime(pass.Writes))),
            6, 0.01);
    }

    private static double EndTime(IReadOnlyList<DiskTestSample> samples)
    {
        return samples.Count == 0 ? 0 : samples[^1].Seconds;
    }

    private static (double Step, int Divisions) FitAxis(double extent, int targetDivisions, double minimumStep)
    {
        var step = NiceStep(extent / targetDivisions, minimumStep);
        return (step, Math.Max(1, (int)Math.Ceiling(extent / step)));
    }

    private static void DrawSeries(DrawingContext drawing, IReadOnlyList<DiskTestSample> samples, Rect plot,
        double maximumTime, double maximumRate, Pen pen)
    {
        if (samples.Count < 2) return;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(Position(samples[0]), false, false);
            for (var index = 1; index < samples.Count; index++) path.LineTo(Position(samples[index]), true, false);
        }

        drawing.DrawGeometry(null, pen, geometry);

        Point Position(DiskTestSample sample)
        {
            return new Point(plot.Left + plot.Width * sample.Seconds / maximumTime,
                plot.Bottom - plot.Height * sample.MegabytesPerSecond / maximumRate);
        }
    }

    private static double Peak(IReadOnlyList<DiskTestSample> samples)
    {
        return samples.Count == 0 ? 0 : samples.Max(sample => sample.MegabytesPerSecond);
    }

    private static double NiceStep(double value, double minimum)
    {
        value = Math.Max(minimum, value);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        var scaled = value / magnitude;
        var step = scaled switch { <= 1 => 1, <= 2 => 2, <= 2.5 => 2.5, <= 5 => 5, _ => 10 };
        return step * magnitude;
    }

    private static string RateLabel(double value)
    {
        return value.ToString("#,0.##", CultureInfo.CurrentCulture);
    }

    private static string TimeLabel(double seconds)
    {
        return Strings.Format(Strings.DiskTestSeconds, seconds);
    }

    private FormattedText Label(string text, Brush brush)
    {
        return new FormattedText(text, CultureInfo.CurrentUICulture,
            FlowDirection, new Typeface("Segoe UI"), 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}