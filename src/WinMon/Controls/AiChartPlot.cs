using System.Windows;
using System.Windows.Media;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Controls;

internal sealed record AiChartRow(string Label, string DisplayValue, double Value)
{
    public string Description => $"{Label} · {DisplayValue}";
}

internal sealed class AiChartView(AiReplyChart chart)
{
    public AiReplyChart Chart { get; } = chart;
    public string Title => Chart.Title;
    public string Coverage => Chart.Coverage;
    public bool IsTimeline => Chart.IsTimeline;
    public string Start => Boundary(Chart.Start);
    public string End => Boundary(Chart.End);
    public string Aggregation => Strings.Format(Strings.AiChartBucketPeak, Chart.BucketMinutes);
    public string Summary => $"{Title}\n{Coverage}" + (IsTimeline ? $"\n{Aggregation}" : "");
    public string TopTick => FormatTick(TimelineScale.Top);
    public string MiddleTick => FormatTick((TimelineScale.Bottom + TimelineScale.Top) / 2);
    public string BottomTick => FormatTick(TimelineScale.Bottom);
    public double Maximum { get; } = Math.Max(1, chart.Points.Max(point => point.Value));
    internal (double Bottom, double Top) TimelineScale { get; } = GetTimelineScale(chart);
    public AiChartRow[] Rows { get; } = chart.Points.Select(point => new AiChartRow(
        PointLabel(point),
        chart.Metric switch
        {
            AiChartMetric.CpuHistory or AiChartMetric.CommitUtilization or AiChartMetric.GpuUtilization
                or AiChartMetric.PrimaryDiskActivity or AiChartMetric.SecondaryDiskActivity =>
                (point.Value / 100).ToString("P1"),
            AiChartMetric.PagingReads => $"{point.Value:0.##} {Strings.CaptureReadsPerSecond}",
            AiChartMetric.CpuTemperature or AiChartMetric.GpuTemperature => $"{point.Value:0.0} °C",
            AiChartMetric.PrimaryDiskLatency or AiChartMetric.SecondaryDiskLatency => Strings.Format(Strings.NetworkProbeMilliseconds, point.Value),
            AiChartMetric.AppIo => UsageText.Bytes(point.Value),
            AiChartMetric.AppCrashCount => point.Value.ToString("N0"),
            _ => $"{point.Value:0.##} {Strings.AutoCaptureSecondsUnit}"
        }, point.Value)).ToArray();

    private static string PointLabel(AiChartPoint point)
    {
        if (point.Time is not { } time) return point.Label!;
        var timestamp = AiSkillData.Timestamp(time);
        return point.Label is { } label ? $"{timestamp} · {label}" : timestamp;
    }

    private string Boundary(DateTimeOffset? value) =>
        value?.LocalDateTime.ToString(Chart.Start?.LocalDateTime.Date == Chart.End?.LocalDateTime.Date ? "t" : "d") ?? "";

    private string FormatTick(double value)
    {
        if (Chart.IsTemperature) return Strings.Format(Strings.TemperatureCelsiusValue, value);
        if (Chart.IsDiskLatency) return Strings.Format(Strings.NetworkProbeMilliseconds, value);
        if (Chart.Metric == AiChartMetric.PagingReads) return $"{value:0.##} {Strings.CaptureReadsPerSecond}";
        return (value / 100).ToString("P0");
    }

    private static (double Bottom, double Top) GetTimelineScale(AiReplyChart chart)
    {
        if (chart.IsDiskLatency || chart.Metric == AiChartMetric.PagingReads)
        {
            var maximum = Math.Max(0.2, chart.Points.Max(point => point.Value));
            var step = Math.Pow(10, Math.Floor(Math.Log10(maximum)));
            return (0, Math.Min(double.MaxValue, Math.Ceiling(maximum / step) * step));
        }
        if (chart.Metric == AiChartMetric.CommitUtilization)
            return (0, Math.Clamp(Math.Ceiling(chart.Points.Max(point => point.Value) / 10) * 10, 100, double.MaxValue));
        if (!chart.IsTemperature) return (0, 100);
        var bottom = Math.Floor(chart.Points.Min(point => point.Value) / 10) * 10;
        var top = Math.Ceiling(chart.Points.Max(point => point.Value) / 10) * 10;
        return top == bottom ? (bottom - 10, top + 10) : (bottom, top);
    }
}

public sealed class AiChartPlot : FrameworkElement
{
    public static readonly DependencyProperty ViewProperty = DependencyProperty.Register("View", typeof(AiChartView),
        typeof(AiChartPlot), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush),
        typeof(AiChartPlot), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(nameof(GridBrush), typeof(Brush),
        typeof(AiChartPlot), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    internal AiChartView? View { get => (AiChartView?)GetValue(ViewProperty); set => SetValue(ViewProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (View is not { Chart: { IsTimeline: true, Start: { } start, End: { } end } chart } view) return;
        var width = Math.Max(0, ActualWidth - 6);
        var height = Math.Max(0, ActualHeight - 6);
        var grid = new Pen(GridBrush, 1);
        for (var step = 0; step < 3; step++)
        {
            var y = 3 + height * step / 2;
            drawingContext.DrawLine(grid, new(3, y), new(3 + width, y));
        }

        var line = new Pen(Stroke, 2);
        var duration = (end - start).TotalSeconds;
        var (bottom, top) = view.TimelineScale;
        Point? previous = null;
        foreach (var reading in chart.Points)
        {
            var point = new Point(3 + width * (reading.Time!.Value - start).TotalSeconds / duration,
                3 + height * ((top - reading.Value) / (top - bottom)));
            if (previous is { } from && !reading.StartsSegment) drawingContext.DrawLine(line, from, point);
            drawingContext.DrawEllipse(Stroke, null, point, 2, 2);
            previous = point;
        }
    }
}
