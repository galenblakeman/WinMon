using System.Windows;
using System.Windows.Media;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

public sealed partial class CpuGraph
{
    public TemperatureUnit TemperatureUnit { get; set; }
    private const int TemperatureAxisStep = 10;
    private const int TemperatureAxisPadding = 3;
    private const double TemperatureAxisShrinkInterval = 5;
    private const double TemperatureTickSpacing = 18;
    private (int Minimum, int Maximum)? _temperatureAxis;
    private (int Seconds, int Metrics, ResourceChartType Chart) _temperatureAxisContext;
    private double _temperatureAxisEnd;
    private double _temperatureAxisAdjustedAt;
    private CaptureMetric? _focusTemperatureMetric;

    private bool HasFocusTemperature => ChartType == ResourceChartType.Focus &&
                                        _focusTemperatureMetric.HasValue && _temperatureAxis.HasValue;

    // Thinner than the 1.7 activity trace, with a separate palette color.
    private const double FocusTemperatureThickness = 1;
    private static readonly DashStyle FocusTemperaturePattern = Frozen(new DashStyle([4d, 3d], 0));
    private DashStyle FocusTemperatureDash => UseSeriesPatterns ? FocusTemperaturePattern : DashStyles.Solid;
    internal (int Minimum, int Maximum) TemperatureAxis => _temperatureAxis ?? (0, 150);

    private static readonly (CaptureMetric Metric, int Resource)[] TemperatureSeries =
    [
        (CaptureMetric.CpuTemperature, 0), (CaptureMetric.GpuTemperature, 4),
        (CaptureMetric.PrimaryDiskTemperature, 2), (CaptureMetric.SecondaryDiskTemperature, 5)
    ];

    internal static double? TemperatureValue(MonitorSample sample, CaptureMetric metric)
    {
        return sample.IsGap ? null : ThermalMetrics.Value(metric, sample.Resources);
    }

    private void UpdateTemperatureAxis()
    {
        var temperatureMask = TemperatureMask();
        var context = (_seconds, temperatureMask, ChartType);
        var target = temperatureMask == 0 ? null : VisibleTemperatureBounds(temperatureMask);
        if (target is not { } bounds)
        {
            _temperatureAxis = null;
            return;
        }

        if (_temperatureAxis is not { } current || context != _temperatureAxisContext ||
            _end < _temperatureAxisEnd || _end - _temperatureAxisEnd > _seconds)
        {
            _temperatureAxis = bounds;
            _temperatureAxisAdjustedAt = _end;
        }
        else if (bounds.Minimum < current.Minimum || bounds.Maximum > current.Maximum)
        {
            _temperatureAxis = (Math.Min(current.Minimum, bounds.Minimum), Math.Max(current.Maximum, bounds.Maximum));
            _temperatureAxisAdjustedAt = _end;
        }
        else if (bounds == current)
        {
            _temperatureAxisAdjustedAt = _end;
        }
        else if (_end - _temperatureAxisAdjustedAt >= TemperatureAxisShrinkInterval)
        {
            // Advance by one 10 °C step per interval, including after a delayed refresh.
            _temperatureAxis = (Math.Min(current.Minimum + TemperatureAxisStep, bounds.Minimum),
                Math.Max(current.Maximum - TemperatureAxisStep, bounds.Maximum));
            _temperatureAxisAdjustedAt = _end;
        }

        _temperatureAxisContext = context;
        _temperatureAxisEnd = _end;
    }

    private int TemperatureMask()
    {
        _focusTemperatureMetric = null;
        if (!ShowGrid || _process is not null || TileMetric is not null) return 0;
        if (ChartType == ResourceChartType.Temperature) return VisibleMetrics;
        if (ChartType != ResourceChartType.Focus) return 0;
        var focus = FocusedResource();
        foreach (var (metric, resource) in TemperatureSeries)
        {
            if (resource != focus) continue;
            _focusTemperatureMetric = metric;
            return 1 << resource;
        }

        return 0;
    }

    private (int Minimum, int Maximum)? VisibleTemperatureBounds(int temperatureMask)
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        foreach (var sample in _samples)
        {
            if (!InTemperatureWindow(sample) || sample.IsGap) continue;
            foreach (var (metric, resource) in TemperatureSeries)
            {
                if ((temperatureMask & (1 << resource)) == 0 || ThermalMetrics.Value(metric, sample.Resources) is not
                        { } value)
                    continue;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }
        }

        if (double.IsPositiveInfinity(minimum)) return null;
        return (
            Math.Max(0,
                (int)Math.Floor((minimum - TemperatureAxisPadding) / TemperatureAxisStep) * TemperatureAxisStep),
            (int)Math.Ceiling((maximum + TemperatureAxisPadding) / TemperatureAxisStep) * TemperatureAxisStep);
    }

    private bool InTemperatureWindow(MonitorSample sample)
    {
        var moment = Moment(sample);
        return moment >= _end - _seconds && moment <= _end;
    }

    private void DrawTemperatures(DrawingContext dc, Rect plot, Brush line, Brush muted)
    {
        DrawPlotSurface(dc, plot);
        DrawTemperatureTicks(plot, TemperatureAxisStep, DrawTick);

        void DrawTick(int value)
        {
            var y = TemperatureY(value, plot);
            dc.DrawLine(CachedPen(line, .6), new Point(plot.Left, y), new Point(plot.Right, y));
            Label(dc, GaugeReadoutText.Temperature(value, TemperatureUnit), new Point(plot.Left - 6, y - 7), muted, 1);
        }

        // As in Overlay, every outline goes under every trace.
        if (_picture is not null)
            foreach (var (metric, resource) in TemperatureSeries)
                if ((VisibleMetrics & (1 << resource)) != 0)
                    DrawTemperatureTrace(dc, plot, muted, metric, resource, outline: true);

        var legendX = plot.Left;
        foreach (var (metric, resource) in TemperatureSeries)
        {
            if ((VisibleMetrics & (1 << resource)) == 0) continue;
            var brush = MetricBrush(resource, muted);
            var name = MetricName(resource);
            Label(dc, name, new Point(legendX, 5), brush);
            legendX += LabelWidth(name) + 20;
            DrawTemperatureTrace(dc, plot, brush, metric, resource, outline: false);
            if (_selected is { } selected && SelectionInPlot)
                DrawTemperatureSelection(dc, plot, brush, metric, selected, X(selected, plot));
        }

        if (SelectionInPlot)
            dc.DrawLine(CachedPen(muted, 1, DashStyles.Dash), new Point(X(_selected!, plot), plot.Top),
                new Point(X(_selected!, plot), plot.Bottom));
        DrawTimeAxisTick(dc, _seconds, plot.Left, plot.Bottom, muted, 0, _heldEndTime is null ? Ago(_seconds) : null);
        DrawTimeAxisTick(dc, 0, plot.Right, plot.Bottom, muted, 1);
        DrawMarkers(dc, plot);
        DrawSelectedTimestamp(dc, plot, line, muted);
    }

    private double TemperatureY(double celsius, Rect plot)
    {
        var (minimum, maximum) = TemperatureAxis;
        return plot.Bottom - (celsius - minimum) / (maximum - minimum) * plot.Height;
    }

    private void DrawTemperatureTicks(Rect plot, int step, Action<int> drawTick)
    {
        var (minimum, maximum) = TemperatureAxis;
        var span = maximum - minimum;
        var minimumTickStep = TemperatureTickSpacing * span / plot.Height;
        var tickStep = Math.Max(span > 120 ? 50 : span > 60 ? 20 : step,
            (int)Math.Ceiling(minimumTickStep / step) * step);
        drawTick(maximum);
        if (plot.Height < TemperatureTickSpacing) return;
        drawTick(minimum);
        for (var value = minimum + tickStep; value <= maximum - minimumTickStep; value += tickStep)
            drawTick(value);
    }

    private void DrawTemperatureTrace(DrawingContext dc, Rect plot, Brush brush, CaptureMetric metric, int resource,
        DashStyle? dash = null, double? thickness = null, bool? outline = null)
    {
        _segment.Clear();
        MonitorSample? previous = null;
        for (var index = _firstVisible; index < _samples.Count; index++)
        {
            var sample = _samples[index];
            if (!InTemperatureWindow(sample)) continue;
            var value = TemperatureValue(sample, metric);
            if (value is null || (previous is not null && (Moment(sample) - Moment(previous) > 2.5 ||
                                                           !SameTemperatureSource(previous.Resources, sample.Resources,
                                                               resource))))
            {
                DrawSegment(dc, _segment, plot.Bottom, brush, true, resource, false, false, dash, thickness: thickness,
                    outline: outline);
                _segment.Clear();
            }

            if (value is { } celsius) _segment.Add(new Point(X(sample, plot), TemperatureY(celsius, plot)));
            previous = value.HasValue ? sample : null;
        }

        DrawSegment(dc, _segment, plot.Bottom, brush, true, resource, false, false, dash, thickness: thickness,
            outline: outline);
        _segment.Clear();
    }

    private static bool SameTemperatureSource(ResourceSample previous, ResourceSample current, int resource)
    {
        return resource == 0
            ? previous.CpuTemperature is { } before && current.CpuTemperature is { } after &&
              before.Generation == after.Generation && before.HardwareId == after.HardwareId &&
              before.SensorId == after.SensorId
            : SameSource(previous, current, resource);
    }

    private void DrawTemperatureSelection(DrawingContext dc, Rect plot, Brush brush, CaptureMetric metric,
        MonitorSample selected, double x)
    {
        if (InTemperatureWindow(selected) && TemperatureValue(selected, metric) is { } temperature)
            dc.DrawEllipse(Resource("Raised", Brushes.Black), CachedPen(brush, 2),
                new Point(x, TemperatureY(temperature, plot)), 3, 3);
    }

    private double FocusTemperatureAxisWidth()
    {
        var (minimum, maximum) = TemperatureAxis;
        return Math.Ceiling(Math.Max(LabelWidth(GaugeReadoutText.Temperature(minimum, TemperatureUnit)),
            LabelWidth(GaugeReadoutText.Temperature(maximum, TemperatureUnit))) + 13);
    }

    private Brush FocusTemperatureBrush(Brush fallback)
    {
        return TryFindResource("TemperatureOverlayAccent") as Brush ?? Resource("Text", fallback);
    }

    private void DrawFocusTemperatureGuides(DrawingContext dc, Rect plot, int focus, Brush accent, Brush line,
        Brush muted)
    {
        dc.DrawLine(CachedPen(line, VerticalGuideThickness), plot.TopRight, plot.BottomRight);
        DrawTemperatureTicks(plot, focus is 2 or 5 ? 5 : TemperatureAxisStep, value =>
        {
            var y = TemperatureY(value, plot);
            dc.DrawLine(CachedPen(line, HorizontalGuideThickness), new Point(plot.Right, y),
                new Point(plot.Right + 5, y));
            Label(dc, GaugeReadoutText.Temperature(value, TemperatureUnit),
                new Point(plot.Right + 8, Math.Max(0, y - 7)), muted);
        });

        var brush = FocusTemperatureBrush(accent);
        var legendRight = plot.Right - 5;
        var legend = new Point(legendRight - LabelWidth(Strings.DetailTemperature) - 26, plot.Top + 4);
        if (legend.X > plot.Left + plot.Width / 2)
            LegendItem(dc, ref legend, legendRight, Strings.DetailTemperature, brush, brush, FocusTemperatureDash,
                lineThickness: FocusTemperatureThickness);
    }

    private string FocusTemperatureText(MonitorSample sample, CaptureMetric metric)
    {
        var label = metric == CaptureMetric.CpuTemperature && TemperatureValue(sample, metric).HasValue &&
                    sample.Resources.CpuTemperature is { SensorName.Length: > 0 } cpu
            ? cpu.SensorName
            : Strings.DetailTemperature;
        return label + "  " + GaugeReadoutText.Temperature(TemperatureValue(sample, metric), TemperatureUnit);
    }

    internal string? FocusTemperatureDescription(MonitorSample? sample)
    {
        return HasFocusTemperature && sample is not null
            ? FocusTemperatureText(sample, _focusTemperatureMetric!.Value)
            : null;
    }

    internal Func<MonitorSample, string>? SampleDescription { get; set; }

    private string DescribeResourceSample(MonitorSample sample)
    {
        if (SampleDescription is { } describe) return describe(sample);
        return ChartType == ResourceChartType.Temperature
            ? DescribeTemperatureSample(sample)
            : ChartType == ResourceChartType.TopProcesses
                ? DescribeTopProcessesSample(sample)
                : DescribeSample(sample) +
              (FocusTemperatureDescription(sample) is { } temperature ? "\n" + temperature : "");
    }

    private string DescribeTemperatureSample(MonitorSample sample)
    {
        return sample.Timestamp.ToLocalTime().ToString("T") + "\n" +
               string.Join("\n", TemperatureSeries.Where(item => (VisibleMetrics & (1 << item.Resource)) != 0)
                   .Select(item =>
                       MetricName(item.Resource) + (item.Metric == CaptureMetric.CpuTemperature &&
                                                    sample.Resources.CpuTemperature is { } cpu
                           ? " · " + cpu.SensorName
                           : "") + ": " +
                       GaugeReadoutText.Temperature(TemperatureValue(sample, item.Metric), TemperatureUnit)));
    }
}
