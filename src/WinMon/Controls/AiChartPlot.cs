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
    public string Start => Chart.Start?.LocalDateTime.ToString("t") ?? "";
    public string End => Chart.End?.LocalDateTime.ToString("t") ?? "";
    public string Aggregation => Strings.Format(Strings.AiChartBucketPeak, Chart.BucketMinutes);
    public string Summary => $"{Title}\n{Coverage}" + (IsTimeline ? $"\n{Aggregation}" : "");
    public string TopTick => 1d.ToString("P0");
    public string MiddleTick => 0.5d.ToString("P0");
    public string BottomTick => 0d.ToString("P0");
    public double Maximum { get; } = Math.Max(1, chart.Points.Max(point => point.Value));
    public AiChartRow[] Rows { get; } = chart.Points.Select(point => new AiChartRow(
        point.Time is { } time ? AiSkillData.Timestamp(time) : point.Label!,
        chart.Metric switch
        {
            AiChartMetric.CpuHistory => (point.Value / 100).ToString("P1"),
            AiChartMetric.AppIo => UsageText.Bytes(point.Value),
            _ => $"{point.Value:0.##} {Strings.AutoCaptureSecondsUnit}"
        }, point.Value)).ToArray();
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
        if (View?.Chart is not { IsTimeline: true, Start: { } start, End: { } end } chart) return;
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
        Point? previous = null;
        foreach (var reading in chart.Points)
        {
            var point = new Point(3 + width * (reading.Time!.Value - start).TotalSeconds / duration,
                3 + height * (1 - reading.Value / 100));
            if (previous is { } from && !reading.StartsSegment) drawingContext.DrawLine(line, from, point);
            drawingContext.DrawEllipse(Stroke, null, point, 2, 2);
            previous = point;
        }
    }
}
