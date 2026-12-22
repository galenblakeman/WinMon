using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>Draws a bounded, minute-aggregated resource trend without filling collection gaps.</summary>
internal sealed class ResourceTrendGraph : FrameworkElement
{
    private IReadOnlyList<ResourceTrendBucket> _buckets = [];
    private ResourceTrendMetric _metric;
    private DateTimeOffset _start;
    private DateTimeOffset _end;
    private int _selected = -1;
    internal TemperatureUnit TemperatureUnit { get; set; }
    internal ResourceTrendMetric? SelectedPeakMetric { get; private set; }

    internal event EventHandler<ResourceTrendBucket>? BucketSelected;

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new FrameworkElementAutomationPeer(this);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    internal void SetData(IReadOnlyList<ResourceTrendBucket> buckets, ResourceTrendMetric metric,
        DateTimeOffset start, DateTimeOffset end, ResourceTrendBucket? selection)
    {
        var selectedMinute = _selected >= 0 ? _buckets[_selected].StartUtc : (DateTimeOffset?)null;
        if (metric != _metric || selectedMinute != selection?.StartUtc) SelectedPeakMetric = null;
        _buckets = buckets;
        _metric = metric;
        _start = start;
        _end = end > start ? end : start.AddMinutes(1);
        _selected = selection is null ? -1 : IndexOf(selection);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var bounds = PlotBounds();
        if (bounds.Width < 2 || bounds.Height < 2) return;
        var line = Resource("Line", Brushes.DimGray);
        var muted = Resource("Muted", Brushes.Gray);
        var accent = Resource("Accent", Brushes.DodgerBlue);
        DrawTimeGuides(drawing, bounds, line, muted);
        if (_buckets.Count == 0)
        {
            DrawKeyboardFocus(drawing);
            return;
        }

        var values = _buckets.Select(bucket => (Bucket: bucket, Value: Value(bucket)))
            .Where(pair => pair.Value?.Average is not null).ToArray();
        var secondaryValues = _metric == ResourceTrendMetric.Receive
            ? _buckets.Select(bucket => (Bucket: bucket, Value: Value(bucket, ResourceTrendMetric.Send)))
                .Where(pair => pair.Value?.Average is not null).ToArray()
            : [];
        if (values.Length == 0 && secondaryValues.Length == 0)
        {
            if (_metric == ResourceTrendMetric.Receive) DrawProbeTimeouts(drawing, bounds);
            DrawKeyboardFocus(drawing);
            return;
        }

        var maximum = values.Concat(secondaryValues).Max(pair => PlotMaximum(pair.Value!));
        maximum = Math.Max(1, maximum);
        DrawValueAxis(drawing, bounds, maximum, muted);

        var width = Math.Max(1, (int)Math.Floor(bounds.Width));
        DrawPrimarySeries(drawing, values, bounds, width, maximum, accent);
        if (secondaryValues.Length > 0)
            DrawBinnedLine(drawing, secondaryValues, bounds, width, maximum,
                Resource("NetworkAccent", Brushes.MediumPurple));
        if (_metric == ResourceTrendMetric.Receive) DrawProbeTimeouts(drawing, bounds);
        DrawSelection(drawing, bounds, width, muted);
        DrawKeyboardFocus(drawing);
    }

    private void DrawValueAxis(DrawingContext drawing, Rect bounds, double maximum, Brush muted)
    {
        for (var i = 0; i <= 4; i++)
        {
            var y = bounds.Top + bounds.Height * i / 4;
            Label(drawing, FormatValue(maximum * (4 - i) / 4), new Point(0, Math.Max(0, y - 7)), muted);
        }
    }

    private void DrawSelection(DrawingContext drawing, Rect bounds, int width, Brush muted)
    {
        if (_selected < 0 || _selected >= _buckets.Count) return;
        var x = bounds.Left + Column(_buckets[_selected].StartUtc, bounds, width);
        var selectionPen = new Pen(muted, 1) { DashStyle = DashStyles.Dash };
        drawing.DrawLine(selectionPen, new Point(x, bounds.Top), new Point(x, bounds.Bottom));
    }

    private void DrawProbeTimeouts(DrawingContext drawing, Rect bounds)
    {
        var brush = Resource("NetworkAccent", Brushes.MediumPurple);
        var width = Math.Max(1, (int)Math.Floor(bounds.Width));
        // Draw at most one mark per pixel when a long range has many timeouts.
        var lastColumn = -1;
        foreach (var bucket in _buckets)
        {
            if (bucket.NetworkProbes?.Any(probe => probe.Timeouts > 0) != true) continue;
            var column = Column(bucket.StartUtc, bounds, width);
            if (column == lastColumn) continue;
            lastColumn = column;
            drawing.DrawRectangle(brush, null, new Rect(bounds.Left + column, bounds.Top, 1, 4));
        }
    }

    private void DrawTimeGuides(DrawingContext drawing, Rect bounds, Brush line, Brush muted)
    {
        drawing.DrawRectangle(Resource("PlotSurface", Brushes.Transparent), null, bounds);
        for (var i = 0; i <= 4; i++)
        {
            var y = bounds.Top + bounds.Height * i / 4;
            drawing.DrawLine(new Pen(line, .6), new Point(bounds.Left, y), new Point(bounds.Right, y));
        }

        Label(drawing, _start.ToLocalTime().ToString("g"), new Point(bounds.Left, bounds.Bottom + 5), muted);
        Label(drawing, _end.ToLocalTime().ToString("g"), new Point(bounds.Right, bounds.Bottom + 5), muted, 1);
    }

    private void DrawKeyboardFocus(DrawingContext drawing)
    {
        if (!IsKeyboardFocused) return;
        drawing.DrawRectangle(null, new Pen(Resource("Text", Brushes.White), 1), new Rect(0.5, 0.5,
            Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
    }

    private void DrawPrimarySeries(DrawingContext drawing,
        (ResourceTrendBucket Bucket, ResourceTrendValue? Value)[] values,
        Rect bounds, int width, double maximum, Brush accent)
    {
        var columns = BinColumns(values, bounds, width);
        DrawRangeColumns(drawing, columns, bounds, maximum, accent);
        drawing.DrawGeometry(null, new Pen(accent, 1.5), BuildLine(columns, bounds, maximum));
    }

    private static StreamGeometry BuildLine(TrendColumn?[] columns, Rect bounds, double maximum)
    {
        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            var open = false;
            for (var x = 0; x < columns.Length; x++)
            {
                if (columns[x] is not { } column) continue;
                if (column.GapWithinColumn)
                {
                    open = false;
                    continue;
                }

                var point = new Point(bounds.Left + x, Y(column.Average, maximum, bounds));
                if (!open || column.BreaksBefore) context.BeginFigure(point, false, false);
                else context.LineTo(point, true, false);
                open = true;
            }
        }

        if (line.CanFreeze) line.Freeze();
        return line;
    }

    private static void DrawPeak(DrawingContext drawing, TrendColumn column, int x, Rect bounds, double maximum,
        Brush brush)
    {
        if (column.Peak is { } peak && (column.GapWithinColumn || peak > column.Average))
            drawing.DrawRectangle(brush, null, new Rect(bounds.Left + x, Y(peak, maximum, bounds), 1, 2));
    }

    private static void DrawRangeColumns(DrawingContext drawing, TrendColumn?[] columns, Rect bounds, double maximum,
        Brush accent)
    {
        var wash = SystemParameters.HighContrast
            ? null
            : new SolidColorBrush(Color.FromArgb(56,
                accent is SolidColorBrush solid ? solid.Color.R : (byte)30,
                accent is SolidColorBrush colored ? colored.Color.G : (byte)144,
                accent is SolidColorBrush blue ? blue.Color.B : (byte)255));
        if (wash is { CanFreeze: true }) wash.Freeze();
        for (var x = 0; x < columns.Length; x++)
        {
            if (columns[x] is not { } column) continue;
            DrawPeak(drawing, column, x, bounds, maximum, accent);
            if (column.GapWithinColumn) continue;
            var top = Y(column.Max, maximum, bounds);
            var bottom = Y(column.Min, maximum, bounds);
            drawing.DrawRectangle(wash, null, new Rect(bounds.Left + x, top, 1, Math.Max(1, bottom - top)));
            if (wash is null)
                drawing.DrawLine(new Pen(accent, 1), new Point(bounds.Left + x, top),
                    new Point(bounds.Left + x, bottom));
            if (column.Partial)
            {
                var partial = new Pen(accent, 1) { DashStyle = DashStyles.Dot };
                drawing.DrawLine(partial, new Point(bounds.Left + x, top), new Point(bounds.Left + x, bottom));
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        SelectAt(e.GetPosition(this));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_buckets.Count == 0 || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        var index = e.Key switch
        {
            Key.Home => 0,
            Key.End => _buckets.Count - 1,
            Key.Left => Math.Max(0, _selected < 0 ? _buckets.Count - 1 : _selected - 1),
            _ => Math.Min(_buckets.Count - 1, _selected < 0 ? 0 : _selected + 1)
        };
        Select(index);
        e.Handled = true;
    }

    internal void Select(int index)
    {
        SelectBucket(index, null);
    }

    private void SelectBucket(int index, ResourceTrendMetric? peakMetric)
    {
        if (_buckets.Count == 0) return;
        _selected = Math.Clamp(index, 0, _buckets.Count - 1);
        SelectedPeakMetric = peakMetric;
        InvalidateVisual();
        BucketSelected?.Invoke(this, _buckets[_selected]);
    }

    internal Rect PlotBounds()
    {
        var rail = ResourceTrendArchive.IsDiskLatency(_metric) ? 72 :
            ResourceTrendArchive.IsTemperature(_metric) ||
            _metric is ResourceTrendMetric.PagingReadsPerSecond or ResourceTrendMetric.Receive
                or ResourceTrendMetric.CpuFanRpm ? 64 : 34;
        return new Rect(rail, 8, Math.Max(0, ActualWidth - rail - 8), Math.Max(0, ActualHeight - 30));
    }

    internal void SelectAt(Point point)
    {
        if (_buckets.Count == 0) return;
        var bounds = PlotBounds();
        if (bounds.Width > 1 && bounds.Contains(point) && PeakNear(point, bounds) is { } peak)
        {
            SelectBucket(peak.Index, peak.Metric);
            return;
        }

        var fraction = Math.Clamp((point.X - bounds.Left) / Math.Max(1, bounds.Width), 0, 1);
        var time = _start + TimeSpan.FromTicks((long)((_end - _start).Ticks * fraction));
        Select(_buckets.Select((bucket, index) => (bucket, index))
            .MinBy(item => Math.Abs((item.bucket.StartUtc - time).Ticks)).index);
    }

    private (int Index, ResourceTrendMetric Metric)? PeakNear(Point point, Rect bounds)
    {
        var width = (int)Math.Floor(bounds.Width);
        var maximum = 1d;
        var series = _metric == ResourceTrendMetric.Receive ? new[] { _metric, ResourceTrendMetric.Send } : [_metric];
        foreach (var bucket in _buckets)
        foreach (var metric in series)
            if (Value(bucket, metric) is { Average: not null } value)
                maximum = Math.Max(maximum, PlotMaximum(value));

        (int Index, ResourceTrendMetric Metric)? selected = null;
        var closest = 4d;
        for (var index = 0; index < _buckets.Count; index++)
        {
            var bucket = _buckets[index];
            var dx = Math.Abs(bounds.Left + Column(bucket.StartUtc, bounds, width) - point.X);
            if (dx > 2) continue;
            foreach (var metric in series)
            {
                if (Value(bucket, metric) is not { Average: { } average, PeakUtcTicks: not null } value ||
                    value.Maximum <= average)
                    continue;
                var distance = dx + Math.Abs(Y(value.Maximum, maximum, bounds) - point.Y);
                if (distance >= closest) continue;
                closest = distance;
                selected = (index, metric);
            }
        }

        return selected;
    }

    private void DrawBinnedLine(DrawingContext drawing,
        (ResourceTrendBucket Bucket, ResourceTrendValue? Value)[] values,
        Rect bounds, int width, double maximum, Brush brush)
    {
        var columns = BinColumns(values, bounds, width);
        for (var x = 0; x < columns.Length; x++)
            if (columns[x] is { } column)
                DrawPeak(drawing, column, x, bounds, maximum, brush);
        var pen = new Pen(brush, 1.2) { DashStyle = DashStyles.Dot };
        drawing.DrawGeometry(null, pen, BuildLine(columns, bounds, maximum));
    }

    private TrendColumn?[] BinColumns((ResourceTrendBucket Bucket, ResourceTrendValue? Value)[] values, Rect bounds,
        int width)
    {
        var columns = new TrendColumn?[width + 1];
        ResourceTrendBucket? previous = null;
        foreach (var (bucket, value) in values)
        {
            var column = Column(bucket.StartUtc, bounds, width);
            var breaks = value!.IsBreak ||
                         (previous is not null && bucket.StartUtc - previous.StartUtc > TimeSpan.FromMinutes(1));
            columns[column] = columns[column]?.Add(value, breaks) ?? TrendColumn.From(value, breaks);
            previous = bucket;
        }

        return columns;
    }

    private ResourceTrendValue? Value(ResourceTrendBucket bucket)
    {
        return Value(bucket, _metric);
    }

    private static ResourceTrendValue? Value(ResourceTrendBucket bucket, ResourceTrendMetric metric)
    {
        return bucket.Values.TryGetValue(metric, out var value) ? value : null;
    }

    private int IndexOf(ResourceTrendBucket bucket)
    {
        for (var index = 0; index < _buckets.Count; index++)
            if (ReferenceEquals(_buckets[index], bucket) || _buckets[index] == bucket)
                return index;
        return -1;
    }

    private int Column(DateTimeOffset time, Rect bounds, int width)
    {
        return Math.Clamp((int)((time - _start).TotalSeconds / (_end - _start).TotalSeconds * width), 0, width);
    }

    private static double Y(double value, double maximum, Rect bounds)
    {
        return bounds.Bottom - Math.Clamp(value / maximum, 0, 1) * bounds.Height;
    }

    private Brush Resource(string key, Brush fallback)
    {
        return TryFindResource(key) as Brush ?? fallback;
    }

    private string FormatValue(double value)
    {
        // An on/off axis labels only its two ends.
        return _metric is ResourceTrendMetric.CpuPerformanceLimited or ResourceTrendMetric.GpuThermalLimited &&
               value is not (0 or 1)
            ? ""
            : FormatValue(_metric, value, TemperatureUnit, "F0");
    }

    internal static string FormatValue(ResourceTrendMetric metric, double value, TemperatureUnit unit,
        string percentFormat)
    {
        return ResourceTrendArchive.IsTemperature(metric)
            ? GaugeReadoutText.Temperature(value, unit)
            : metric is ResourceTrendMetric.CpuPerformanceLimited or ResourceTrendMetric.GpuThermalLimited
                ? value > 0 ? Strings.SettingsOn : Strings.SettingsOff
                : metric switch
                {
                    ResourceTrendMetric.MemoryBytes => TableMetricText.Memory((ulong)value),
                    ResourceTrendMetric.PagingReadsPerSecond => SnapshotText.PerSecond(value),
                    ResourceTrendMetric.CpuFanRpm => Strings.Format(Strings.TemperatureFanRpmValue, value),
                    ResourceTrendMetric.PrimaryDiskLatency or ResourceTrendMetric.SecondaryDiskLatency =>
                        CaptureReportText.Latency(value),
                    ResourceTrendMetric.Receive or ResourceTrendMetric.Send or ResourceTrendMetric.PrimaryDiskRead or
                        ResourceTrendMetric.PrimaryDiskWrite or ResourceTrendMetric.SecondaryDiskRead
                        or ResourceTrendMetric.SecondaryDiskWrite => TableMetricText.IoRate(value),
                    _ => value.ToString(percentFormat, CultureInfo.CurrentCulture) + "%"
                };
    }

    private void Label(DrawingContext drawing, string text, Point point, Brush brush, double alignment = 0)
    {
        var glyph = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawing.DrawText(glyph, new Point(point.X - glyph.Width * alignment, point.Y));
    }

    private static double PlotMaximum(ResourceTrendValue value)
    {
        return value.PeakUtcTicks.HasValue ? value.Maximum : value.Average!.Value;
    }

    private readonly record struct TrendColumn(
        double WeightedSum,
        double Seconds,
        double Min,
        double Max,
        bool BreaksBefore,
        double? Peak,
        bool GapWithinColumn = false,
        bool Partial = false)
    {
        internal double Average => WeightedSum / Seconds;

        internal static TrendColumn From(ResourceTrendValue value, bool breaksBefore)
        {
            return new TrendColumn(value.WeightedSum,
                value.ObservedSeconds, value.Average!.Value, PlotMaximum(value), breaksBefore,
                value.PeakUtcTicks.HasValue ? value.Maximum : null,
                Partial: value.ObservedSeconds < 59.999);
        }

        internal TrendColumn Add(ResourceTrendValue value, bool breaksBefore)
        {
            return new TrendColumn(WeightedSum + value.WeightedSum,
                Seconds + value.ObservedSeconds, Math.Min(Min, value.Average!.Value), Math.Max(Max, PlotMaximum(value)),
                BreaksBefore || breaksBefore, value.PeakUtcTicks.HasValue ? Math.Max(Peak ?? 0, value.Maximum) : Peak,
                GapWithinColumn || breaksBefore,
                Partial || value.ObservedSeconds < 59.999);
        }
    }
}
