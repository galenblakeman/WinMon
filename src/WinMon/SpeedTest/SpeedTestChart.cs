using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WinMon.SpeedTest;

internal sealed class SpeedTestChart : FrameworkElement
{
    private const int RateDivisions = 5;
    private const int MLabDisplaySeconds = 10;

    internal IReadOnlyList<SpeedTestPoint> Points { get; set; } = [];
    internal bool UseAdaptiveTimeAxis { get; set; }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);

        var downloadPeak = 0d;
        var uploadPeak = 0d;
        foreach (var point in Points)
            if (point.Phase == SpeedTestPhase.Download)
                downloadPeak = Math.Max(downloadPeak, point.Mbps);
            else
                uploadPeak = Math.Max(uploadPeak, point.Mbps);

        var downloadStep = RateStep(downloadPeak);
        var uploadStep = RateStep(uploadPeak);
        var unit = Text(Strings.SpeedTestMbps);
        var left = Math.Max(RateLabel(downloadStep * RateDivisions).Width, unit.Width) + 10;
        var right = Math.Max(RateLabel(uploadStep * RateDivisions).Width, unit.Width) + 10;
        if (ActualWidth <= left + right || ActualHeight <= 44) return;

        var plot = new Rect(left, 18, ActualWidth - left - right, ActualHeight - 40);
        var grid = new Pen((Brush)FindResource("Line"), 1);
        drawing.DrawText(unit, new Point(0, 0));
        drawing.DrawText(unit, new Point(ActualWidth - unit.Width, 0));

        for (var tick = 0; tick <= RateDivisions; tick++)
        {
            var y = plot.Bottom - plot.Height * tick / RateDivisions;
            drawing.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var download = RateLabel(downloadStep * tick);
            var upload = RateLabel(uploadStep * tick);
            drawing.DrawText(download, new Point(plot.Left - download.Width - 6, y - download.Height / 2));
            drawing.DrawText(upload, new Point(plot.Right + 6, y - upload.Height / 2));
        }

        var (timeDivisions, secondsPerDivision) = GetTimeAxis();
        var displaySeconds = timeDivisions * secondsPerDivision;
        for (var tick = 0; tick <= timeDivisions; tick++)
        {
            var x = plot.Left + plot.Width * tick / timeDivisions;
            drawing.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = Text(Strings.Format(Strings.SpeedTestSeconds, tick * secondsPerDivision));
            drawing.DrawText(label, new Point(x - label.Width / 2, plot.Bottom + 4));
        }

        drawing.PushClip(new RectangleGeometry(plot));
        DrawSeries(drawing, plot, displaySeconds, downloadStep * RateDivisions, SpeedTestPhase.Download,
            new Pen((Brush)FindResource("NetworkChartAccent"), 2));
        DrawSeries(drawing, plot, displaySeconds, uploadStep * RateDivisions, SpeedTestPhase.Upload,
            new Pen((Brush)FindResource("GpuChartAccent"), 2) { DashStyle = DashStyles.Dash });
        drawing.Pop();
    }

    internal (int Divisions, double SecondsPerDivision) GetTimeAxis()
    {
        if (!UseAdaptiveTimeAxis) return (MLabDisplaySeconds / 2, 2);

        var elapsed = Points.Count == 0 ? 0 : Points.Max(point => point.Seconds);
        var seconds = Math.Max(elapsed, 1);
        var step = seconds switch
        {
            <= 1 => 0.2,
            <= 2 => 0.5,
            <= 5 => 1,
            _ => 2
        };
        return ((int)Math.Ceiling(seconds / step), step);
    }

    private double RateStep(double peak)
    {
        var step = (UseAdaptiveTimeAxis && peak > 0 ? peak : Math.Max(10, peak)) / RateDivisions;
        // Use five shared grid divisions and round each axis independently.
        var granularity = Math.Pow(10, Math.Floor(Math.Log10(step))) / RateDivisions;
        return Math.Ceiling(step / granularity) * granularity;
    }

    private void DrawSeries(DrawingContext drawing, Rect plot, double displaySeconds, double maximum,
        SpeedTestPhase phase, Pen pen)
    {
        var path = new StreamGeometry();
        var count = 0;
        var first = default(Point);
        using (var stream = path.Open())
        {
            foreach (var sample in Points)
            {
                if (sample.Phase != phase) continue;
                var position = new Point(plot.Left + plot.Width * sample.Seconds / displaySeconds,
                    plot.Bottom - plot.Height * sample.Mbps / maximum);
                if (count++ == 0)
                {
                    first = position;
                    stream.BeginFigure(position, false, false);
                }
                else
                {
                    stream.LineTo(position, true, false);
                }
            }
        }

        if (count == 1) drawing.DrawEllipse(pen.Brush, null, first, 2, 2);
        if (count > 1) drawing.DrawGeometry(null, pen, path);
    }

    private FormattedText RateLabel(double rate)
    {
        return Text(rate.ToString("0.###", CultureInfo.CurrentCulture));
    }

    private FormattedText Text(string text)
    {
        return new FormattedText(text, CultureInfo.CurrentUICulture,
            FlowDirection, new Typeface("Segoe UI"), 11, (Brush)FindResource("Muted"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}