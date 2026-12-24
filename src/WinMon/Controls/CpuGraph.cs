using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using MonCore.Monitoring;
using WinMon.Monitoring;
using WinMon.Preferences;

// ReSharper disable ConvertConditionalTernaryExpressionToSwitchExpression
// ReSharper disable ConvertIfStatementToSwitchStatement

namespace WinMon.Controls;

internal enum ChartMarkerPattern
{
    Triangle,
    Diamond,
    Square
}

/// <summary>An automatic capture on the chart's top edge, drawn at the sample that completed its rule.</summary>
/// <param name="Moment">Where it is drawn, in <see cref="CpuGraph.Moment"/> seconds.</param>
/// <param name="BrushKey">The resource color, so the marker matches that resource's trace.</param>
/// <param name="Tooltip">The text shown when the pointer hovers over the marker.</param>
/// <param name="Selected">Whether the selected sample is this capture's peak.</param>
/// <param name="Tag">The host's own capture record.</param>
/// <param name="Pattern">The shape used to draw the marker.</param>
internal sealed record ChartMarker(
    double Moment,
    string BrushKey,
    string Tooltip,
    bool Selected,
    object Tag,
    ChartMarkerPattern Pattern = ChartMarkerPattern.Triangle);

/// <summary>Draw time-based resource graphs and auto-scaled process sparklines.</summary>
public sealed partial class CpuGraph : FrameworkElement
{
    private IReadOnlyList<MonitorSample> _samples = [];
    private int _firstVisible;
    private ProcessUsage? _process;
    private ProcessSort _processSort;
    internal string? SparklineAccentKey { get; init; }
    private double?[]? _processValues;
    private MonitorSample? _selected;
    private double _end;
    private int _seconds = 120;
    private double _networkScale = 1_000_000;

    private double _selectionY = 0.5;

    // Every graph redraws each second. Reusing points, frozen pens and brushes, and shaped labels keeps
    // a redraw from allocating them again and from sending new resources to the render thread.
    private readonly List<Point> _segment = [];
    private readonly List<Point> _binned = [];
    private readonly List<double> _binLows = [];
    private Point[] _trace = [];

    // WPF rasterizes one long busy trace far slower than the same trace in pieces: the cost of a scanline grows
    // with every segment that crosses it. Those traces are drawn in strips about this wide.
    private const double StripWidth = 64;

    // Samples per DIP above which neighboring strokes merge into a solid block.
    private const double DenseSamplesPerDip = 1.25;

    // How far a stroke can reach past its points: half the pen thickness times the default miter limit of 10, rounded up.
    private const double StripReach = 16;

    // Total vertical movement, in chart heights, above which strips cost less than they save (measured).
    private const double StripTravel = 4;

    /// <summary>Points from which a busy trace is drawn in strips; tests raise it to compare with a trace drawn whole.</summary>
    internal int StripThreshold { get; init; } = 256;

    private readonly Dictionary<(Brush, double), Brush> _fills = [];
    private readonly Dictionary<(Brush, double, DashStyle?), Pen> _pens = [];
    private readonly Dictionary<(string, Brush, double), (Drawing Glyphs, double Width)> _labels = [];
    private readonly Dictionary<(string, double), double> _labelWidths = [];
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private const double LabelSize = 12;
    private const double HorizontalGuideThickness = 0.7;
    private const double VerticalGuideThickness = 0.5;
    private static readonly int[] MetricOrder = [0, 1, 2, 5, 3, 4];

    internal Rect PlotBounds => Plot();

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new FrameworkElementAutomationPeer(this);
    }

    internal Rect? LogicalProcessorPlotBounds(int processor)
    {
        foreach (var (index, cell) in LogicalProcessorCells(Plot(), LogicalProcessorCount()))
            if (index == processor)
                return LogicalProcessorGraph(cell);
        return null;
    }

    [MemberNotNullWhen(true, nameof(_selected))]
    internal bool SelectionInPlot => _selected is not null && _samples.Any(s => ReferenceEquals(s, _selected)) &&
                                     Moment(_selected) >= _end - _seconds;

    internal Point SelectionAnchor
    {
        get
        {
            var plot = Plot();
            return new Point(_selected is null ? plot.Right : Math.Clamp(X(_selected, plot), plot.Left, plot.Right),
                plot.Top + _selectionY * plot.Height);
        }
    }

    /// <summary>Get or set whether to draw percentage and time guides.</summary>
    public bool ShowGrid { get; set; }

    /// <summary>Keep the ends and midpoint labels in a narrow preview.</summary>
    internal bool UseSparseTimeLabels { get; set; }

    /// <summary>Full-view chart presentation; process and compact sparklines ignore this choice.</summary>
    public ResourceChartType ChartType { get; set; }

    /// <summary>Resource enlarged in the focus chart.</summary>
    public int FocusMetric { get; set; }

    /// <summary>Localized names for the six resource lanes.</summary>
    public string[] MetricLabels { get; set; } = [];

    /// <summary>Render one resource as an edge-to-edge filled chart in a compact metric tile.</summary>
    internal int? TileMetric { get; set; }

    /// <summary>Series visibility bit mask: CPU, memory, disk, network, GPU.</summary>
    public int VisibleMetrics { get; set; } = 31;

    /// <summary>The target's independently scaled CPU, GPU, and process I/O lanes in Small multiples.</summary>
    internal PopOutChartScales? PopOutScales { get; set; }

    /// <summary>Use line patterns as an additional resource cue for the colorblind palette.</summary>
    internal bool UseSeriesPatterns { get; set; }

    private PlotPicture? _picture;
    private Rect _pictureViewport;
    private ImageBrush? _pictureBrush;
    private Rect _labelBacking;
    private (Brush Surface, double Thickness, Pen Pen)? _outline;

    /// <summary>Optional picture behind the plot. Traces and labels gain a backing while it is set.</summary>
    internal PlotPicture? Picture
    {
        get => _picture;
        set
        {
            if (_picture is null && value is not null) LayoutUpdated += OnPictureLayoutUpdated;
            else if (_picture is not null && value is null) LayoutUpdated -= OnPictureLayoutUpdated;
            _picture = value;
            _pictureBrush = null;
            InvalidateVisual();
        }
    }

    private DateTimeOffset? _heldEndTime;
    internal bool IsDashboardChart { get; set; }

    /// <summary>Upper CPU percentage shown; process sparklines scale to their visible peak.</summary>
    public double ScaleMaximum { get; private set; } = 100;

    /// <summary>Notify the host when a sample is selected for historical inspection.</summary>
    public event EventHandler<MonitorSample>? SampleSelected;

    /// <summary>Notify the host when keyboard navigation requests the live view.</summary>
    public event EventHandler? LiveRequested;

    /// <summary>Automatic capture markers, oldest first; drawn only on the full resource chart.</summary>
    internal IReadOnlyList<ChartMarker> Markers { get; set; } = [];

    /// <summary>Notify the host when a marker is clicked or reached with Ctrl+Left or Ctrl+Right.</summary>
    internal event EventHandler<ChartMarker>? MarkerSelected;

    /// <summary>Replace the visible series and invalidate the drawing.</summary>
    /// <param name="history">Chronologically ordered snapshots.</param>
    /// <param name="windowSeconds">Visible time range in seconds.</param>
    /// <param name="selection">Selected historical time, if any.</param>
    /// <param name="identity">Optional process identity for a sparkline.</param>
    public void SetData(IReadOnlyList<MonitorSample> history, int windowSeconds, MonitorSample? selection,
        ProcessUsage? identity = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);
        var data = identity is null ? null : ProcessGraphData.Build(history, windowSeconds, [identity])[0];
        SetDataCore(history, windowSeconds, selection, identity, data);
    }

    internal void SetResourceData(IReadOnlyList<MonitorSample> history, int windowSeconds,
        MonitorSample? selection, MonitorSample? heldEnd)
    {
        if (heldEnd is not null && history.Count > 0 && Moment(history[^1]) > Moment(heldEnd))
        {
            // Restrict the chart to still-retained samples at or before the fixed right edge.
            var end = Moment(heldEnd);
            var first = 0;
            var last = history.Count;
            while (first < last)
            {
                var middle = first + (last - first) / 2;
                if (Moment(history[middle]) <= end) first = middle + 1;
                else last = middle;
            }

            history = history is MonitorSample[] samples
                ? new ArraySegment<MonitorSample>(samples, 0, first)
                : history.Take(first).ToArray();
        }

        SetDataCore(history, windowSeconds, selection, null, null, heldEnd);
    }

    internal void SetProcessData(ProcessGraphData data, int windowSeconds, ProcessUsage identity)
    {
        SetDataCore(data.Samples, windowSeconds, null, identity, data);
    }

    private void SetDataCore(IReadOnlyList<MonitorSample> history, int windowSeconds, MonitorSample? selection,
        ProcessUsage? identity, ProcessGraphData? data, MonitorSample? heldEnd = null)
    {
        _samples = data?.Samples ?? history;
        _processValues = data?.Values;
        _seconds = windowSeconds;
        _selected = selection;
        if (selection is not null) ToolTip = null;
        _process = identity;
        _processSort = data?.Sort ?? ProcessSort.Cpu;
        _heldEndTime = heldEnd?.Timestamp;
        _end = heldEnd is not null ? Moment(heldEnd) : history.Count > 0 ? Moment(history[^1]) : 0;
        ScaleMaximum = data?.ScaleMaximum ?? 100;
        UpdateTemperatureAxis();
        // Ranked with the data rather than on render, so the accessible name and tooltip read the same bands.
        if (ShowGrid && identity is null && TileMetric is null && ChartType == ResourceChartType.TopProcesses)
        {
            _firstVisible = FirstVisible();
            UpdateTopProcesses();
        }

        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualWidth < 2 || ActualHeight < 2) return;
        _firstVisible = FirstVisible();
        UpdateRenderScales();
        var plot = Plot();
        if (plot.Width < 2 || plot.Height < 2) return;
        _labelBacking = _picture is null ? Rect.Empty : plot;
        var accent = Resource("Accent", Brushes.LimeGreen);
        var line = Resource("Line", Brushes.DimGray);
        var muted = Resource("Muted", Brushes.Gray);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (TryDrawDedicatedChart(drawingContext, plot, accent, line, muted)) return;

        var alternative = ShowGrid && _process is null && TileMetric is null && ChartType != ResourceChartType.Overlay;
        if (ShowGrid)
            DrawGraphGuides(drawingContext, plot, line, muted, alternative);

        var network = Resource("NetworkAccent", accent);
        drawingContext.PushClip(new RectangleGeometry(alternative
            ? new Rect(0, plot.Top, ActualWidth, plot.Height)
            : plot));
        DrawVisibleSeries(drawingContext, plot, accent, line, muted, alternative);
        DrawSelection(drawingContext, plot, accent, muted, alternative);

        drawingContext.Pop();
        if (HasFocusTemperature)
            DrawFocusTemperatureGuides(drawingContext, FocusPlot(plot), FocusedResource(), accent, line, muted);
        DrawSelectedTimestamp(drawingContext, plot, line, muted);

        if (ShowGrid && _process is null) DrawMarkers(drawingContext, plot);

        DrawNetworkScaleLabel(drawingContext, plot, network, alternative);
    }

    /// <summary>Follow the window when a splitter or resize moves the chart between samples.</summary>
    private void OnPictureLayoutUpdated(object? sender, EventArgs e)
    {
        var viewport = PictureViewport();
        if (viewport == _pictureViewport) return;
        _pictureViewport = viewport;
        InvalidateVisual();
    }

    /// <summary>The whole picture's bounds in this chart's coordinates.</summary>
    private Rect PictureViewport()
    {
        var host = _picture!.Host;
        return new Rect(host.TranslatePoint(default, this), new Size(host.ActualWidth, host.ActualHeight));
    }

    private void DrawPlotSurface(DrawingContext dc, Rect plot)
    {
        dc.DrawRectangle(Resource("PlotSurface", Brushes.Transparent), null, plot);
        // A heatmap encodes its values as shades, which a picture would change.
        if (_picture is not { } picture || ChartType == ResourceChartType.Heatmap) return;
        _pictureViewport = PictureViewport();
        if (_pictureViewport.Width <= 0 || _pictureViewport.Height <= 0) return;
        if (_pictureBrush is null || _pictureBrush.Viewport != _pictureViewport)
        {
            _pictureBrush = new ImageBrush(picture.Image)
            {
                Stretch = Stretch.UniformToFill, ViewportUnits = BrushMappingMode.Absolute,
                Viewport = _pictureViewport, Opacity = picture.Opacity
            };
            _pictureBrush.Freeze();
        }

        dc.DrawRectangle(_pictureBrush, null, plot);
    }

    /// <summary>A plot-colored edge that keeps a trace visible over any picture.</summary>
    private Pen OutlinePen(double thickness)
    {
        var surface = Resource("PlotSurface", Brushes.Black);
        if (_outline is { } outline && ReferenceEquals(outline.Surface, surface) && outline.Thickness.Equals(thickness))
            return outline.Pen;
        // Round joins keep the wider stroke within StripReach.
        var pen = new Pen(CachedFill(surface, 0.85), thickness + 3) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        _outline = (surface, thickness, pen);
        return pen;
    }

    private void UpdateRenderScales()
    {
        if ((ShowGrid || TileMetric == 3) && _process is null)
            _networkScale = NetworkChartScale.Maximum(_samples.Skip(_firstVisible)
                .Where(s => Moment(s) >= _end - _seconds));
        if (ShowGrid && _process is null && TileMetric is null) UpdateFocusDetailScales();
    }

    /// <summary>
    /// Index of the first sample inside the time window. Render loops start here instead of rescanning the whole
    /// retained history for each series; they still skip any later out-of-window sample themselves.
    /// </summary>
    private int FirstVisible()
    {
        var start = _end - _seconds;
        var index = 0;
        while (index < _samples.Count && Moment(_samples[index]) < start) index++;
        return index;
    }

    private bool TryDrawDedicatedChart(DrawingContext drawingContext, Rect plot, Brush accent, Brush line, Brush muted)
    {
        if (!ShowGrid || _process is not null || TileMetric is not null) return false;
        if (ChartType == ResourceChartType.Temperature)
        {
            DrawTemperatures(drawingContext, plot, line, muted);
            return true;
        }

        if (ChartType == ResourceChartType.TopProcesses)
        {
            DrawTopProcesses(drawingContext, plot, accent, line, muted);
            return true;
        }

        if (ChartType != ResourceChartType.LogicalProcessors) return false;

        DrawPlotSurface(drawingContext, plot);
        var count = LogicalProcessorCount(_firstVisible);
        DrawLogicalProcessors(drawingContext, plot, accent, line, muted, count);
        if (SelectionInPlot) DrawLogicalProcessorSelection(drawingContext, plot, muted, count);
        DrawMarkers(drawingContext, plot);
        DrawSelectedTimestamp(drawingContext, plot, line, muted);
        return true;
    }

    private void DrawNetworkScaleLabel(DrawingContext drawingContext, Rect plot, Brush network, bool alternative)
    {
        // Link utilization is nearly always ~0%, so the network trace uses its own throughput scale.
        if (ShowGrid && _process is null && !alternative && (VisibleMetrics & 8) != 0)
            Label(drawingContext, Strings.Format(Strings.NetworkScale0, RateText.Format(_networkScale)),
                new Point(plot.Right - 4, plot.Top + 2), network, 1);
    }

    private void DrawVisibleSeries(DrawingContext drawingContext, Rect plot, Brush accent, Brush line, Brush muted,
        bool alternative)
    {
        if (TileMetric is { } tileMetric)
        {
            if ((uint)tileMetric < 6) DrawSeries(drawingContext, plot, MetricBrush(tileMetric, accent), tileMetric);
        }
        else if (_process is not null || !ShowGrid)
        {
            var key = _processSort switch
            {
                ProcessSort.Gpu or ProcessSort.GpuMemory => "GpuChartAccent", ProcessSort.Memory => "MemoryChartAccent",
                ProcessSort.Io => "DiskChartAccent", _ => "CpuChartAccent"
            };
            DrawSeries(drawingContext, plot, Resource(SparklineAccentKey ?? key, accent), 0);
        }
        else if (alternative)
        {
            DrawAlternative(drawingContext, plot, accent, line, muted);
        }
        else
        {
            // Paint every wash first so later series cannot tint an earlier trace. More than two washes stack into
            // a gray film over the plot, so busier overlays keep only the lines.
            if (!SystemParameters.HighContrast && BitOperations.PopCount((uint)(VisibleMetrics & 63)) <= 2)
                for (var metric = 0; metric < 6; metric++)
                    if ((VisibleMetrics & (1 << metric)) != 0)
                        DrawSeries(drawingContext, plot, MetricBrush(metric, accent), metric, true);
            // Every outline goes under every trace, so one resource's outline cannot hide another's line.
            if (_picture is not null)
                for (var metric = 0; metric < 6; metric++)
                    if ((VisibleMetrics & (1 << metric)) != 0)
                        DrawSeries(drawingContext, plot, MetricBrush(metric, accent), metric, outline: true);
            for (var metric = 0; metric < 6; metric++)
                if ((VisibleMetrics & (1 << metric)) != 0)
                    DrawSeries(drawingContext, plot, MetricBrush(metric, accent), metric, outline: false);
        }
    }

    private void DrawSelection(DrawingContext drawingContext, Rect plot, Brush accent, Brush muted, bool alternative)
    {
        if (SelectionInPlot)
        {
            var x = X(_selected, plot);
            drawingContext.DrawLine(CachedPen(muted, 1, DashStyles.Dash), new Point(x, plot.Top),
                new Point(x, plot.Bottom));
            if (alternative && ChartType != ResourceChartType.Heatmap && !_selected.IsGap)
                DrawAlternativeSelection(drawingContext, plot, x, _selected, accent);
            if (ShowGrid && _process is null && !alternative)
                for (var metric = 0; metric < 6; metric++)
                {
                    if ((VisibleMetrics & (1 << metric)) == 0 || _selected.IsGap) continue;
                    var value = SeriesValue(_selected, metric);
                    if (value is null) continue;
                    drawingContext.DrawEllipse(Resource("Raised", Brushes.Black),
                        CachedPen(MetricBrush(metric, accent), 2),
                        new Point(x, plot.Bottom - Math.Clamp(value.Value, 0, 100) / 100 * plot.Height), 3.5, 3.5);
                }
        }
    }

    private void DrawGraphGuides(DrawingContext drawingContext, Rect plot, Brush line, Brush muted, bool alternative)
    {
        DrawPlotSurface(drawingContext, plot);
        if (!alternative || ChartType == ResourceChartType.Focus)
            for (var i = 0; i <= 4; i++)
            {
                var height = alternative ? FocusPlot(plot).Height : plot.Height;
                var y = plot.Top + height * i / 4;
                drawingContext.DrawLine(CachedPen(line, HorizontalGuideThickness), new Point(plot.Left, y),
                    new Point(plot.Right, y));
                var focusNetwork = alternative && ChartType == ResourceChartType.Focus && FocusMetric == 3 &&
                                   (VisibleMetrics & 8) != 0;
                Label(drawingContext, focusNetwork
                        ? RateText.Format(_networkScale * (4 - i) / 4)
                        : Strings.Format(Strings.PercentInteger, 100 - i * 25),
                    new Point(alternative ? plot.Left - 8 : 0, Math.Max(0, y - 7)), muted,
                    alternative ? 1 : 0);
            }

        DrawGraphTimeGuides(drawingContext, plot, line, muted);
    }

    private void DrawGraphTimeGuides(DrawingContext drawingContext, Rect plot, Brush line, Brush muted)
    {
        for (var i = 0; i <= 4; i++)
        {
            var x = plot.Left + plot.Width * i / 4;
            drawingContext.DrawLine(CachedPen(line, VerticalGuideThickness), new Point(x, plot.Top),
                new Point(x, plot.Bottom));
            if (UseSparseTimeLabels && i is 1 or 3) continue;
            DrawTimeAxisTick(drawingContext, _seconds * (4 - i) / 4d, x, plot.Bottom, muted,
                i == 0 ? 0 : i == 4 ? 1 : 0.5);
        }
    }

    private void DrawTimeAxisTick(DrawingContext dc, double secondsFromEnd, double x, double bottom, Brush muted,
        double alignment, string? text = null)
    {
        if (IsDashboardChart && _heldEndTime is null && secondsFromEnd == 0) return;
        text ??= TimeAxisLabel(secondsFromEnd);
        Label(dc, text, new Point(x, bottom + 5), muted, alignment);
    }

    internal string TimeAxisLabel(double secondsFromEnd)
    {
        return _heldEndTime is { } heldEnd
            ? heldEnd.AddSeconds(-secondsFromEnd).ToString("T", CultureInfo.CurrentCulture)
            : secondsFromEnd == 0
                ? Strings.Now
                : secondsFromEnd == _seconds
                    ? Strings.Format(Strings.MinAgo, _seconds / 60d)
                    : Ago(secondsFromEnd);
    }

    private void DrawSelectedTimestamp(DrawingContext dc, Rect plot, Brush line, Brush muted)
    {
        // Frozen History already labels its axis with clock times and shows the selected time below it.
        // A second timestamp at the marker would overwrite the absolute axis ticks at either edge.
        if (_heldEndTime is not null && !IsDashboardChart) return;
        if (!ShowGrid || _process is not null || !SelectionInPlot) return;
        // Clamp the timestamp separately so its full text remains inside the chart at both ends.
        var text = $"{_selected.Timestamp:HH:mm:ss}";
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            LabelTypeface, LabelSize, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var x = Math.Clamp(X(_selected, plot) - formatted.Width / 2, plot.Left,
            Math.Max(plot.Left, plot.Right - formatted.Width));
        var y = IsDashboardChart ? plot.Bottom - formatted.Height - 4 : plot.Bottom + 4;
        dc.DrawRectangle(Resource("Raised", Brushes.Black), CachedPen(line, 1),
            new Rect(x - 2, y - 1, formatted.Width + 4, formatted.Height + 2));
        dc.DrawText(formatted, new Point(x, y));
    }

    private void DrawLogicalProcessors(DrawingContext dc, Rect plot, Brush accent, Brush line, Brush muted,
        int count)
    {
        if ((VisibleMetrics & 1) == 0) return;
        if (count == 0)
        {
            Label(dc, Strings.Unavailable, new Point(plot.Left + plot.Width / 2, plot.Top + plot.Height / 2), muted,
                0.5);
            return;
        }

        foreach (var (index, cell) in LogicalProcessorCells(plot, count))
        {
            dc.DrawRectangle(null, CachedPen(line, 0.6), cell);
            var title = Strings.Format(Strings.LogicalProcessorLabel, index);
            var dense = IsDenseLogicalProcessorCell(cell);
            Label(dc, title,
                new Point(cell.Left + 4, dense ? cell.Top + Math.Max(0, (cell.Height - 14) / 2) : cell.Top + 2),
                Resource("Text", Brushes.White));
            if (!dense)
            {
                var current = CurrentLogicalProcessorValue(index);
                Label(dc,
                    current is { } value
                        ? Strings.Format(Strings.PercentInteger, Math.Round(value))
                        : Strings.MissingReading,
                    new Point(cell.Right - 4, cell.Top + 2), Resource("Text", Brushes.White), 1);
            }

            var graph = LogicalProcessorGraph(cell);
            if (graph.Width < 2 || graph.Height < 2) continue;
            if (!dense)
            {
                for (var guide = 1; guide < 4; guide++)
                {
                    var y = graph.Top + graph.Height * guide / 4;
                    dc.DrawLine(CachedPen(line, 0.35), new Point(graph.Left, y), new Point(graph.Right, y));
                }

                for (var guide = 1; guide < 4; guide++)
                {
                    var x = graph.Left + graph.Width * guide / 4;
                    dc.DrawLine(CachedPen(line, 0.35), new Point(x, graph.Top), new Point(x, graph.Bottom));
                }
            }

            DrawLogicalProcessorSeries(dc, graph, Resource("CpuChartAccent", accent), index);
        }

        DrawTimeAxisTick(dc, _seconds, plot.Left, plot.Bottom, muted, 0);
        DrawTimeAxisTick(dc, _seconds / 2d, plot.Left + plot.Width / 2, plot.Bottom, muted, 0.5);
        DrawTimeAxisTick(dc, 0, plot.Right, plot.Bottom, muted, 1);
    }

    private void DrawLogicalProcessorSelection(DrawingContext dc, Rect plot, Brush muted, int count)
    {
        if ((VisibleMetrics & 1) == 0) return;
        foreach (var (_, cell) in LogicalProcessorCells(plot, count))
        {
            var graph = LogicalProcessorGraph(cell);
            if (graph.Width >= 2 && graph.Height >= 2)
            {
                var x = X(_selected!, graph);
                dc.DrawLine(CachedPen(muted, 0.8, DashStyles.Dash), new Point(x, graph.Top),
                    new Point(x, graph.Bottom));
            }
        }
    }

    private void DrawLogicalProcessorSeries(DrawingContext dc, Rect plot, Brush accent, int processor)
    {
        _segment.Clear();
        double? previous = null;
        for (var sampleIndex = _firstVisible; sampleIndex < _samples.Count; sampleIndex++)
        {
            var sample = _samples[sampleIndex];
            var moment = Moment(sample);
            if (moment < _end - _seconds) continue;
            var value = LogicalProcessorValue(sample, processor);
            if (sample.IsGap || value is null || (previous is not null && moment - previous.Value > 2.5))
            {
                DrawSegment(dc, _segment, plot.Bottom, accent, false, 0, false, !SystemParameters.HighContrast);
                _segment.Clear();
            }

            if (value is not null && !sample.IsGap)
                _segment.Add(new Point(X(sample, plot),
                    plot.Bottom - Math.Clamp(value.Value, 0, 100) / 100 * plot.Height));
            previous = moment;
        }

        DrawSegment(dc, _segment, plot.Bottom, accent, false, 0, false, !SystemParameters.HighContrast);
        _segment.Clear();
    }

    private int LogicalProcessorCount(int first = 0)
    {
        return _samples.Skip(first).Where(s => Moment(s) >= _end - _seconds)
            .Select(s => s.LogicalProcessorPercents?.Count ?? 0).DefaultIfEmpty().Max();
    }

    private double? CurrentLogicalProcessorValue(int processor)
    {
        return _selected is not null ? LogicalProcessorValue(_selected, processor)
            : _samples.Count == 0 ? null : LogicalProcessorValue(_samples[^1], processor);
    }

    private static double? LogicalProcessorValue(MonitorSample sample, int processor)
    {
        return !sample.IsGap && sample.LogicalProcessorPercents is { Count: > 0 } values && processor < values.Count
            ? values[processor]
            : null;
    }

    private Rect LogicalProcessorGraph(Rect cell)
    {
        if (IsDenseLogicalProcessorCell(cell))
        {
            var labelWidth = LabelWidth(Strings.Format(Strings.LogicalProcessorLabel, 63));
            return new Rect(cell.Left + labelWidth + 8, cell.Top + 2, Math.Max(0, cell.Width - labelWidth - 10),
                Math.Max(0, cell.Height - 4));
        }

        return new Rect(cell.Left + 3, cell.Top + 17, Math.Max(0, cell.Width - 6), Math.Max(0, cell.Height - 20));
    }

    private static bool IsDenseLogicalProcessorCell(Rect cell)
    {
        return cell.Height < 36;
    }

    private static string DescribeLogicalProcessorSample(MonitorSample sample, int processor)
    {
        var value = LogicalProcessorValue(sample, processor);
        return Strings.Format(Strings.LogicalProcessorLabel, processor) + " " +
               (value is { } number ? Strings.Format(Strings.PercentOneDecimal, number) : Strings.UnavailableLowercase);
    }

    private IEnumerable<(int Index, Rect Cell)> LogicalProcessorCells(Rect plot, int count)
    {
        var columns = LogicalProcessorColumns(count);
        var rows = (int)Math.Ceiling(count / (double)columns);
        var body = plot;
        var gap = (body.Height - 3 * (rows - 1)) / rows < 36 ? 0 : 3;
        var width = Math.Max(0, (body.Width - gap * (columns - 1)) / columns);
        var height = Math.Max(0, (body.Height - gap * (rows - 1)) / rows);
        for (var index = 0; index < count; index++)
        {
            var row = index / columns;
            var column = index % columns;
            yield return (index,
                new Rect(body.Left + column * (width + gap), body.Top + row * (height + gap), width, height));
        }
    }

    internal static int LogicalProcessorColumns(int count)
    {
        return count switch { <= 1 => 1, <= 4 => 2, <= 16 => 4, <= 36 => 6, _ => 8 };
    }

    private void DrawAlternative(DrawingContext dc, Rect plot, Brush accent, Brush line, Brush muted)
    {
        var metrics = MetricOrder.Where(i => (VisibleMetrics & (1 << i)) != 0).ToArray();
        if (metrics.Length == 0) return;
        if (ChartType == ResourceChartType.Focus)
        {
            var focus = FocusedResource();
            var main = FocusPlot(plot);
            if (focus == 3)
            {
                DrawFocusNetwork(dc, plot, main, MetricBrush(3, accent), MetricTextBrush(3, accent));
            }
            else if (focus == 1)
            {
                DrawMemoryFocus(dc, main, MetricBrush(1, accent), muted);
            }
            else
            {
                if (!SystemParameters.HighContrast)
                    DrawSeries(dc, main, MetricBrush(focus, accent), focus, true);
                // As in Overlay, every outline goes under every trace.
                if (_picture is not null)
                {
                    if (focus == 4) DrawSeries(dc, main, accent, GpuMemorySeries, outline: true);
                    DrawSeries(dc, main, accent, focus, outline: true);
                    if (HasFocusTemperature)
                        DrawTemperatureTrace(dc, main, accent, _focusTemperatureMetric!.Value, focus,
                            thickness: FocusTemperatureThickness, outline: true);
                }

                DrawFocusDetails(dc, plot, main, focus, MetricBrush(focus, accent), MetricTextBrush(focus, accent));
                DrawSeries(dc, main, MetricBrush(focus, accent), focus,
                    dashOverride: HasFocusTemperature ? DashStyles.Solid : null,
                    fillOpacity: focus == 0 ? CpuFocusBandOpacity : null, outline: false);
                if (HasFocusTemperature)
                    DrawTemperatureTrace(dc, main, FocusTemperatureBrush(accent), _focusTemperatureMetric!.Value,
                        focus, FocusTemperatureDash, FocusTemperatureThickness, outline: false);
                Label(dc, MetricName(focus), new Point(plot.Left + 5, plot.Top + 4), MetricTextBrush(focus, accent));
            }

            var others = metrics.Where(i => i != focus).ToArray();
            var details = FocusDetailLaneCount;
            if (details > 0) DrawDiskDetailLanes(dc, plot, others.Length, focus, accent, line, muted);
            for (var index = 0; index < others.Length; index++)
                DrawLane(dc, ContextLane(plot, index + details, others.Length), others[index], accent, line, muted,
                    false, true);
        }
        else
        {
            for (var index = 0; index < metrics.Length; index++)
            {
                var lane = Lane(plot, index, metrics.Length, 0, 1);
                DrawLane(dc, lane, metrics[index], accent, line, muted,
                    ChartType == ResourceChartType.Heatmap);
            }
        }
    }

    private static readonly (string Arrow, DashStyle Dash)[] NetworkLegend =
        [("↓", DashStyles.Solid), ("↑", DashStyles.Dash)];

    /// <summary>Draw receive solid and send dashed on the shared throughput scale, with an arrow legend.</summary>
    private void DrawFocusNetwork(DrawingContext dc, Rect plot, Rect main, Brush color, Brush text)
    {
        if (!SystemParameters.HighContrast)
            DrawSeries(dc, main, color, ReceiveSeries, true);
        DrawSolidAndDashed(dc, main, color, ReceiveSeries, color, SendSeries);
        var name = MetricName(3);
        Label(dc, name, new Point(plot.Left + 5, plot.Top + 4), text);
        var legend = new Point(plot.Left + 17 + LabelWidth(name), plot.Top + 4);
        foreach (var (arrow, dash) in NetworkLegend)
            LegendItem(dc, ref legend, plot.Right - 5, arrow, color, text, dash);
    }

    /// <summary>Draw two traces with both outlines underneath, so neither hides the other.</summary>
    private void DrawSolidAndDashed(DrawingContext dc, Rect plot, Brush solidColor, int solid, Brush dashedColor,
        int dashed)
    {
        if (_picture is not null)
        {
            DrawSeries(dc, plot, solidColor, solid, outline: true);
            DrawSeries(dc, plot, dashedColor, dashed, outline: true);
        }

        DrawSeries(dc, plot, solidColor, solid, dashOverride: DashStyles.Solid, outline: false);
        DrawSeries(dc, plot, dashedColor, dashed, dashOverride: DashStyles.Dash, outline: false);
    }

    private int FocusedResource()
    {
        if ((uint)FocusMetric < 6 && (VisibleMetrics & (1 << FocusMetric)) != 0) return FocusMetric;
        foreach (var metric in MetricOrder)
            if ((VisibleMetrics & (1 << metric)) != 0)
                return metric;
        return -1;
    }

    private Rect FocusPlot(Rect plot)
    {
        return BitOperations.PopCount((uint)(VisibleMetrics & 63)) > 1 || FocusesDisk
            ? new Rect(plot.Left, plot.Top, plot.Width, plot.Height * 0.55)
            : plot;
    }

    private void DrawAlternativeSelection(DrawingContext dc, Rect plot, double x, MonitorSample sample,
        Brush fallback)
    {
        var metrics = MetricOrder.Where(i => (VisibleMetrics & (1 << i)) != 0).ToArray();
        var focus = FocusedResource();
        if (HasFocusTemperature)
            DrawTemperatureSelection(dc, FocusPlot(plot),
                FocusTemperatureBrush(fallback), _focusTemperatureMetric!.Value, sample, x);
        var others = metrics.Where(i => i != focus).ToArray();
        if (FocusesNetworkDirections)
        {
            var main = FocusPlot(plot);
            foreach (var direction in (ReadOnlySpan<int>)[ReceiveSeries, SendSeries])
                if (SeriesValue(sample, direction) is { } rate)
                    dc.DrawEllipse(Resource("Raised", Brushes.Black), CachedPen(MetricBrush(3, fallback), 2),
                        new Point(x, main.Bottom - Math.Clamp(rate, 0, 100) / 100 * main.Height), 3.5, 3.5);
        }

        for (var index = 0; index < metrics.Length; index++)
        {
            var metric = metrics[index];
            if (metric == focus && FocusesNetworkDirections) continue;
            if (metric == 2 && PopOutScales is not null)
            {
                var ioLane = Lane(plot, index, metrics.Length, 0, 1);
                DrawProcessIoSelection(dc, ioLane, sample, x, MetricBrush(metric, fallback));
                continue;
            }
            var value = SeriesValue(sample, metric);
            if (value is null) continue;
            Rect lane;
            if (ChartType == ResourceChartType.Focus)
                lane = metric == focus
                    ? FocusPlot(plot)
                    : ContextLane(plot, Array.IndexOf(others, metric) + FocusDetailLaneCount, others.Length);
            else lane = Lane(plot, index, metrics.Length, 0, 1);
            if (ChartType != ResourceChartType.Focus || metric != focus)
                lane = new Rect(lane.Left, lane.Top + 3, lane.Width, Math.Max(1, lane.Height - 6));
            var maximum = SeriesMaximum(metric);
            var y = lane.Bottom - Math.Clamp(value.Value, 0, maximum) / maximum * lane.Height;
            dc.DrawEllipse(Resource("Raised", Brushes.Black), CachedPen(MetricBrush(metric, fallback), 2),
                new Point(x, y), 3.5, 3.5);
        }
    }

    private void DrawLane(DrawingContext dc, Rect lane, int metric, Brush accent, Brush line, Brush muted,
        bool heatmap, bool compact = false)
    {
        var color = MetricBrush(metric, accent);
        dc.DrawLine(CachedPen(line, 0.6), lane.TopLeft, lane.TopRight);
        Label(dc, MetricName(metric),
            new Point(lane.Left - 8, lane.Top + Math.Max(2, lane.Height / 2 - (compact ? 7 : 12))),
            MetricTextBrush(metric, accent), 1);
        if (!compact)
            Label(dc, LaneScale(metric), new Point(lane.Left - 8, lane.Top + Math.Max(14, lane.Height / 2 + 2)),
                muted, 1);
        var inset = new Rect(lane.Left, lane.Top + 3, lane.Width, Math.Max(1, lane.Height - 6));
        if (heatmap) DrawHeatmap(dc, inset, metric, color);
        else if (metric == 2 && PopOutScales is not null) DrawProcessIoLane(dc, inset, color, muted);
        else DrawSeries(dc, inset, color, metric);
    }

    /// <summary>The lane's range, such as "0–100%", so it does not read as the current value.</summary>
    private string LaneScale(int metric)
    {
        var maximum = metric switch
        {
            3 => RateText.Format(_networkScale),
            2 when PopOutScales is { } scales => RateText.Format(scales.IoBytesPerSecond * 8),
            0 when PopOutScales is { } scales => Strings.Format(Strings.PercentOneDecimal, scales.Cpu),
            4 when PopOutScales is { } scales => Strings.Format(Strings.PercentOneDecimal, scales.Gpu),
            _ => Strings.Format(Strings.PercentInteger, 100)
        };
        return Strings.Format(Strings.LaneScaleRange, maximum);
    }

    private void DrawProcessIoLane(DrawingContext dc, Rect lane, Brush color, Brush text)
    {
        DrawSolidAndDashed(dc, lane, color, ReadSeries, color, WriteSeries);

        var origin = new Point(lane.Left + 6, lane.Top);
        var right = lane.Right - 5;
        var legendWidth = 54 + LabelWidth(Strings.DetailRead) + LabelWidth(Strings.DetailWrite);
        if (origin.X + legendWidth > right) return;
        dc.DrawRectangle(Resource("PlotSurface", Brushes.Black), null,
            new Rect(origin.X - 3, origin.Y, legendWidth, 16));
        LegendItem(dc, ref origin, right, Strings.DetailRead, color, text, DashStyles.Solid);
        LegendItem(dc, ref origin, right, Strings.DetailWrite, color, text, DashStyles.Dash);
    }

    private void DrawProcessIoSelection(DrawingContext dc, Rect lane, MonitorSample sample, double x, Brush color)
    {
        var height = Math.Max(1, lane.Height - 6);
        var bottom = lane.Top + 3 + height;
        var maximum = SeriesMaximum(ReadSeries);
        foreach (var series in (ReadOnlySpan<int>)[ReadSeries, WriteSeries])
            if (SeriesValue(sample, series) is { } value)
                dc.DrawEllipse(Resource("Raised", Brushes.Black), CachedPen(color, 2),
                    new Point(x, bottom - Math.Clamp(value, 0, maximum) / maximum * height), 3.5, 3.5);
    }

    private double SeriesMaximum(int metric)
    {
        return PopOutScales is { } scales ? metric switch
        {
            0 => scales.Cpu,
            4 => scales.Gpu,
            ReadSeries or WriteSeries => scales.IoBytesPerSecond,
            _ => ScaleMaximum
        } : ScaleMaximum;
    }

    /// <summary>Shade each pixel column once, by its highest reading, so a shade means the same at every range.</summary>
    private void DrawHeatmap(DrawingContext dc, Rect lane, int metric, Brush color)
    {
        var (scale, offset) = PixelGrid();
        var pixel = 1 / scale;
        var half = lane.Width / _seconds / 2;
        double left = 0, right = 0;
        var intensity = -1;
        double? previous = null;
        ResourceSample? previousSource = null;
        for (var sampleIndex = _firstVisible; sampleIndex < _samples.Count; sampleIndex++)
        {
            var sample = _samples[sampleIndex];
            var moment = Moment(sample);
            // A sample past the newest one, from out-of-order history, would give a negative cell width.
            if (moment < _end - _seconds || moment > _end) continue;
            var sameSource = previousSource is null || SameSource(previousSource, sample.Resources, metric);
            previousSource = sample.Resources;
            if (sample.IsGap || !sameSource || SeriesValue(sample, metric) is not { } amount)
            {
                previous = null;
                continue;
            }

            var level = Math.Clamp((int)Math.Ceiling(amount / 100 * 12), 0, 12);
            var x = X(sample, lane);
            var cellLeft = Snap(Math.Clamp(x - half, lane.Left, lane.Right - pixel));
            var cellRight = Math.Min(lane.Right, Math.Max(cellLeft + pixel, Snap(x + half)));
            // Cells meet where a trace would join, so uneven sample times leave no hairline between them.
            if (previous is not null && moment - previous.Value <= 2.5) cellLeft = right;
            previous = moment;
            // The same pixel edge can round differently at fractional scaling, so allow a sliver.
            if (intensity >= 0 && cellRight <= right + pixel * 0.01)
            {
                // Another reading in the last column: keep the higher one.
                if (level <= intensity) continue;
                var column = Math.Max(left, right - pixel);
                Flush(column);
                (left, intensity) = (column, level);
                continue;
            }

            if (intensity >= 0) cellLeft = Math.Max(cellLeft, right);
            if (level == intensity && cellLeft == right)
            {
                right = cellRight;
                continue;
            }

            Flush(right);
            (left, right, intensity) = (cellLeft, cellRight, level);
        }

        Flush(right);

        double Snap(double position) => Math.Round((position + offset) * scale) / scale - offset;

        void Flush(double end)
        {
            if (intensity >= 0 && end > left)
                dc.DrawRectangle(CachedFill(color, 0.08 + intensity * 0.075), null,
                    new Rect(left, lane.Top, end - left, lane.Height));
        }
    }

    private static Rect Lane(Rect plot, int index, int count, double topFraction, double bottomFraction)
    {
        var height = plot.Height * (bottomFraction - topFraction) / count;
        return new Rect(plot.Left, plot.Top + plot.Height * topFraction + index * height, plot.Width, height);
    }

    private string MetricName(int metric)
    {
        return metric < MetricLabels.Length
            ? MetricLabels[metric]
            : metric switch
            {
                0 => Strings.CPU, 1 => Strings.Memory, 2 or 5 => Strings.Disk,
                3 => Strings.Network, _ => Strings.GPU
            };
    }

    private static string MetricBrushKey(int metric)
    {
        return metric switch
        {
            0 => "CpuAccent", 1 => "MemoryAccent", 2 => "DiskAccent", 3 => "NetworkAccent",
            4 => "GpuAccent", _ => "SecondaryDiskAccent"
        };
    }

    private static string ChartBrushKey(string key)
    {
        return key switch
        {
            "CpuAccent" => "CpuChartAccent", "MemoryAccent" => "MemoryChartAccent",
            "DiskAccent" => "DiskChartAccent", "NetworkAccent" => "NetworkChartAccent",
            "GpuAccent" => "GpuChartAccent", "SecondaryDiskAccent" => "SecondaryDiskChartAccent",
            _ => key
        };
    }

    private Brush MetricBrush(int metric, Brush fallback)
    {
        return Resource(ChartBrushKey(MetricBrushKey(metric)), fallback);
    }

    private Brush MetricTextBrush(int metric, Brush fallback)
    {
        return Resource(MetricBrushKey(metric), fallback);
    }

    private void DrawMarkers(DrawingContext drawingContext, Rect plot)
    {
        var surface = Resource("PlotSurface", Brushes.Black);
        var text = Resource("Text", Brushes.White);
        const double markerTop = 0;
        foreach (var marker in Markers)
        {
            if (MarkerX(marker, plot) is not { } x) continue;
            var shape = new StreamGeometry();
            using (var context = shape.Open())
            {
                switch (marker.Pattern)
                {
                    case ChartMarkerPattern.Diamond:
                        context.BeginFigure(new Point(x, markerTop), true, true);
                        context.LineTo(new Point(x + 5, markerTop + 5), true, false);
                        context.LineTo(new Point(x, plot.Top + 8), true, false);
                        context.LineTo(new Point(x - 5, markerTop + 5), true, false);
                        break;
                    case ChartMarkerPattern.Square:
                        context.BeginFigure(new Point(x - 4, markerTop), true, true);
                        context.LineTo(new Point(x + 4, markerTop), true, false);
                        context.LineTo(new Point(x + 4, plot.Top + 7), true, false);
                        context.LineTo(new Point(x - 4, plot.Top + 7), true, false);
                        break;
                    default:
                        context.BeginFigure(new Point(x - 6, markerTop), true, true);
                        context.LineTo(new Point(x + 6, markerTop), true, false);
                        context.LineTo(new Point(x, plot.Top + 3), true, false);
                        break;
                }
            }

            shape.Freeze();
            drawingContext.DrawGeometry(Resource(ChartBrushKey(marker.BrushKey), Brushes.LimeGreen),
                marker.Selected ? CachedPen(text, 2) : CachedPen(surface, 1), shape);
        }
    }

    /// <summary>Each shown resource's name and value at <paramref name="sample" />, for the accessible name.</summary>
    internal string ResourcesSummary(MonitorSample sample)
    {
        return string.Join(", ", MetricOrder.Where(metric => (VisibleMetrics & (1 << metric)) != 0)
            .Select(metric => MetricName(metric) + " " + (Reading(metric) ?? Strings.UnavailableLowercase)));

        string? Reading(int metric)
        {
            if (sample.IsGap) return null;
            if (metric == 3)
                return NetworkChartScale.BitsPerSecond(sample.Resources) is { } bits ? RateText.Format(bits) : null;
            return MetricValue(sample, metric) is { } percent
                ? Strings.Format(Strings.PercentInteger, Math.Round(percent))
                : null;
        }
    }

    private double? MarkerX(ChartMarker marker, Rect plot)
    {
        if (marker.Moment < _end - _seconds || marker.Moment > _end + 1) return null;
        return plot.Right - (_end - marker.Moment) / _seconds * plot.Width;
    }

    /// <summary>The marker under a point on the top edge, if any.</summary>
    internal ChartMarker? MarkerAt(Point point)
    {
        if (!ShowGrid || _process is not null || Markers.Count == 0) return null;
        var plot = Plot();
        if (point.Y > plot.Top + 6) return null;
        return Markers.Where(m => MarkerX(m, plot) is { } x && Math.Abs(x - point.X) <= 8)
            .MinBy(m => Math.Abs(MarkerX(m, plot)!.Value - point.X));
    }

    private static string Ago(double secondsAgo)
    {
        return secondsAgo < 120 ? Strings.Format(Strings.S, secondsAgo) : Strings.Format(Strings.Min, secondsAgo / 60);
    }

    // Focus: Network draws receive and send as their own traces; other views draw the busier direction (metric 3).
    private const int ReceiveSeries = 6;
    private const int SendSeries = 7;

    /// <summary>Readings use the series' own units, with dashboard network rates normalized to 0–100.</summary>
    private double? SeriesValue(MonitorSample sample, int metric)
    {
        return metric switch
        {
            ReadSeries when PopOutScales is not null => sample.Resources.DiskReadBytesPerSecond,
            WriteSeries when PopOutScales is not null => sample.Resources.DiskWriteBytesPerSecond,
            3 => NetworkChartScale.BitsPerSecond(sample.Resources) * 100 / _networkScale,
            ReceiveSeries => NetworkChartScale.BitsPerSecond(sample.Resources) is null
                ? null
                : sample.Resources.ReceiveBytesPerSecond * 800 / _networkScale,
            SendSeries => NetworkChartScale.BitsPerSecond(sample.Resources) is null
                ? null
                : sample.Resources.SendBytesPerSecond * 800 / _networkScale,
            < 6 => MetricValue(sample, metric),
            _ => DetailValue(sample, metric)
        };
    }

    private bool FocusesNetworkDirections => ChartType == ResourceChartType.Focus && FocusedResource() == 3;

    private void DrawSeries(DrawingContext drawingContext, Rect plot, Brush accent, int metric, bool fillOnly = false,
        DashStyle? dashOverride = null, double? fillOpacity = null, bool? outline = null)
    {
        _segment.Clear();
        var source = SeriesSource(metric);
        var maximum = SeriesMaximum(metric);
        double? previous = null;
        ResourceSample? previousSource = null;
        for (var sampleIndex = _firstVisible; sampleIndex < _samples.Count; sampleIndex++)
        {
            var sample = _samples[sampleIndex];
            if (Moment(sample) < _end - _seconds) continue;
            var value = _process is not null ? _processValues![sampleIndex] : SeriesValue(sample, metric);
            if (sample.IsGap || value is null || (previous is not null && Moment(sample) - previous.Value > 2.5) ||
                (previousSource is not null && !SameSource(previousSource, sample.Resources, source)))
            {
                DrawSegment(drawingContext, _segment, plot.Bottom, accent, ShowGrid, metric, fillOnly,
                    dashOverride: dashOverride, fillOpacity: fillOpacity, outline: outline);
                _segment.Clear();
            }

            if (value is not null && !sample.IsGap)
                _segment.Add(new Point(X(sample, plot),
                    plot.Bottom - Math.Clamp(value.Value, 0, maximum) / maximum * plot.Height));
            previous = Moment(sample);
            previousSource = sample.Resources;
        }

        DrawSegment(drawingContext, _segment, plot.Bottom, accent, ShowGrid, metric, fillOnly,
            dashOverride: dashOverride, fillOpacity: fillOpacity, outline: outline);
        _segment.Clear();
    }

    /// <summary>Whether two samples measured the same network link, volume or adapter, so their trace may join.</summary>
    private static bool SameSource(ResourceSample previous, ResourceSample current, int metric)
    {
        return metric switch
        {
            2 => previous.DiskName == current.DiskName,
            3 => previous.NetworkId == current.NetworkId && previous.LinkBitsPerSecond == current.LinkBitsPerSecond,
            4 => previous.GpuId == current.GpuId,
            5 => previous.SecondaryDiskName == current.SecondaryDiskName,
            _ => true
        };
    }

    internal static double? MetricValue(MonitorSample sample, int metric)
    {
        return metric switch
        {
            0 => sample.TotalCpuPercent,
            1 => sample.Resources.MemoryPercent,
            2 => sample.Resources.DiskActivePercent,
            3 => sample.Resources.NetworkPercent,
            4 => sample.Resources.GpuPercent,
            5 => sample.Resources.SecondaryDiskActivePercent,
            _ => null
        };
    }

    /// <inheritdoc/>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!ShowGrid) return;
        if (MarkerAt(e.GetPosition(this)) is { } marker)
        {
            ToolTip = marker.Tooltip;
            return;
        }

        if (_selected is not null)
        {
            ToolTip = ChartType == ResourceChartType.LogicalProcessors &&
                      LogicalProcessorAt(e.GetPosition(this)) is { } selected
                ? DescribeLogicalProcessorSample(_selected, selected.Index)
                : null;
            return;
        }

        ToolTip = HoverText(e.GetPosition(this));
    }

    private string HoverText(Point point)
    {
        if (ChartType != ResourceChartType.LogicalProcessors)
            return Nearest(point.X) is { } sample
                ? DescribeResourceSample(sample)
                : Strings.NoSampleInThisInterval;
        return (VisibleMetrics & 1) != 0 && LogicalProcessorAt(point) is { } processor &&
               Nearest(point.X, processor.Graph) is { } reading
            ? DescribeLogicalProcessorSample(reading, processor.Index)
            : Strings.NoSampleInThisInterval;
    }

    internal void RefreshLanguage()
    {
        if (ShowGrid) ToolTip = IsMouseOver && _selected is null ? HoverText(Mouse.GetPosition(this)) : null;

        _labels.Clear();
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (MarkerAt(e.GetPosition(this)) is { } marker)
        {
            ToolTip = null;
            MarkerSelected?.Invoke(this, marker);
            return;
        }

        SelectAt(e.GetPosition(this));
    }

    internal void SelectAt(Point point)
    {
        if (!ShowGrid || Nearest(point) is not { } sample) return;
        var plot = Plot();
        _selectionY = plot.Height > 0 ? Math.Clamp((point.Y - plot.Top) / plot.Height, 0, 1) : 0.5;
        ToolTip = null;
        SampleSelected?.Invoke(this, sample);
    }

    /// <summary>Select the newest recorded interval without depending on the pointer or chart size.</summary>
    internal void SelectLatest()
    {
        if (!ShowGrid || _samples.Count == 0) return;
        _selectionY = 0.5;
        ToolTip = null;
        SampleSelected?.Invoke(this, _samples[^1]);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!ShowGrid) return;
        if (e.Key == Key.End)
        {
            LiveRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Control)
        {
            var marker = AdjacentMarker(e.Key == Key.Left);
            if (marker is not null) MarkerSelected?.Invoke(this, marker);
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Left or Key.Right or Key.Home)) return;
        if (NavigateSample(e.Key)) e.Handled = true;
    }

    private bool NavigateSample(Key key)
    {
        var visible = _samples.Where(s => Moment(s) >= _end - _seconds).ToArray();
        if (visible.Length == 0) return false;
        var index = _selected is null
            ? visible.Length - 1
            : Array.FindIndex(visible, s => ReferenceEquals(s, _selected));
        index = key == Key.Home ? 0 : Math.Clamp(index + (key == Key.Left ? -1 : 1), 0, visible.Length - 1);
        SampleSelected?.Invoke(this, visible[index]);
        return true;
    }

    internal ChartMarker? AdjacentMarker(bool previous)
    {
        var current = Markers.FirstOrDefault(marker => marker.Selected)?.Moment ??
                      (_selected is null ? _end + 1 : Moment(_selected));
        return previous
            ? Markers.Where(marker => !marker.Selected && marker.Moment < current).MaxBy(marker => marker.Moment)
            : Markers.Where(marker => !marker.Selected && marker.Moment > current).MinBy(marker => marker.Moment);
    }

    private MonitorSample? Nearest(double x)
    {
        var plot = Plot();
        return Nearest(x, plot);
    }

    private MonitorSample? Nearest(Point point)
    {
        if (ChartType != ResourceChartType.LogicalProcessors) return Nearest(point.X);
        if ((VisibleMetrics & 1) == 0 || LogicalProcessorAt(point) is not { } processor) return null;
        return Nearest(point.X, processor.Graph);
    }

    private (int Index, Rect Graph)? LogicalProcessorAt(Point point)
    {
        var plot = Plot();
        foreach (var (index, cell) in LogicalProcessorCells(plot, LogicalProcessorCount()))
        {
            var graph = LogicalProcessorGraph(cell);
            if (graph.Contains(point)) return (index, graph);
        }

        return null;
    }

    private MonitorSample? Nearest(double x, Rect plot)
    {
        if (_samples.Count == 0 || plot.Width <= 0) return null;
        var target = _end - _seconds + Math.Clamp((x - plot.Left) / plot.Width, 0, 1) * _seconds;
        var nearest = _samples.MinBy(s => Math.Abs(Moment(s) - target));
        return nearest is not null && Math.Abs(Moment(nearest) - target) <= 2 ? nearest : null;
    }

    private Rect Plot()
    {
        if (!ShowGrid) return new Rect(0, 0, ActualWidth, ActualHeight);
        if (ChartType == ResourceChartType.Temperature)
            return new Rect(65, 28, Math.Max(0, ActualWidth - 72), Math.Max(0, ActualHeight - 53));
        if (ChartType == ResourceChartType.Overlay)
            return new Rect(39, 8, Math.Max(0, ActualWidth - 41), Math.Max(0, ActualHeight - 33));
        if (ChartType == ResourceChartType.TopProcesses) return TopProcessesPlot();
        if (ChartType == ResourceChartType.LogicalProcessors)
            return new Rect(2, 8, Math.Max(0, ActualWidth - 4), Math.Max(0, ActualHeight - 33));

        // Focus axis ticks are bare values; the other views label each lane with its range.
        var focus = ChartType == ResourceChartType.Focus;
        var labelWidth = LabelWidth(focus ? Strings.Format(Strings.PercentInteger, 100) : LaneScale(0));
        foreach (var metric in MetricOrder)
        {
            if ((VisibleMetrics & (1 << metric)) == 0) continue;
            labelWidth = Math.Max(labelWidth, LabelWidth(MetricName(metric)));
            if (metric == 3 || PopOutScales is not null)
                labelWidth = Math.Max(labelWidth,
                    LabelWidth(focus && metric == 3 ? RateText.Format(_networkScale) : LaneScale(metric)));
        }

        if (FocusesDisk)
            for (var lane = 0; lane < 2; lane++)
                labelWidth = Math.Max(labelWidth,
                    Math.Max(LabelWidth(DiskDetailLaneNames[lane]), LabelWidth(DiskDetailRange(lane))));

        var left = Math.Ceiling(labelWidth + 10);
        const double top = 8;
        var right = HasFocusTemperature ? FocusTemperatureAxisWidth() : 2;
        return new Rect(left, top, Math.Max(0, ActualWidth - left - right), Math.Max(0, ActualHeight - top - 25));
    }

    private double LabelWidth(string text)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_labelWidths.TryGetValue((text, pixelsPerDip), out var width)) return width;
        if (_labelWidths.Count >= 64) _labelWidths.Clear();
        width = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            LabelTypeface, LabelSize, Brushes.Black, pixelsPerDip).Width;
        _labelWidths[(text, pixelsPerDip)] = width;
        return width;
    }

    private double X(MonitorSample sample, Rect plot)
    {
        return plot.Right - (_end - Moment(sample)) / _seconds * plot.Width;
    }

    /// <summary>Map an observation to monotonic seconds for plotting; support wall-time-only imported fixtures.</summary>
    /// <param name="sample">Observation to position on the timeline.</param>
    /// <returns>Seconds on the observation clock.</returns>
    internal static double Moment(MonitorSample sample)
    {
        return ProcessRanking.Moment(sample);
    }

    private Brush Resource(string key, Brush fallback)
    {
        return TryFindResource(key) as Brush ?? fallback;
    }

    /// <summary>Draw a label at the requested anchor.</summary>
    /// <param name="dc">Drawing context for the label.</param>
    /// <param name="text">Text to draw.</param>
    /// <param name="origin">Anchor point for the label.</param>
    /// <param name="brush">Text foreground.</param>
    /// <param name="align">
    ///     Horizontal anchor: 0 places text right of the origin, 0.5 centers it and 1 ends it at the origin.
    /// </param>
    private void Label(DrawingContext dc, string text, Point origin, Brush brush, double align = 0)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // Axis labels rarely change, and shaping text is the costly part of drawing them. DrawText reshapes even a
        // cached FormattedText on every call, so keep the shaped glyphs as a frozen drawing instead.
        if (!_labels.TryGetValue((text, brush, pixelsPerDip), out var label))
        {
            if (_labels.Count >= (ChartType == ResourceChartType.LogicalProcessors ? 256 : 64)) _labels.Clear();
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                LabelTypeface, LabelSize, brush, pixelsPerDip);
            var glyphs = new DrawingGroup();
            using (var context = glyphs.Open())
            {
                context.DrawText(formatted, default);
            }

            glyphs.Freeze();
            label = _labels[(text, brush, pixelsPerDip)] = (glyphs, formatted.Width);
        }

        var offset = new TranslateTransform(origin.X - label.Width * align, origin.Y);
        offset.Freeze();
        // Labels inside the plot would otherwise sit directly on the picture.
        if (_picture is not null && _labelBacking.Contains(new Point(offset.X + label.Width / 2, origin.Y + 8)))
            dc.DrawRectangle(CachedFill(Resource("PlotSurface", Brushes.Black), 0.85), null,
                new Rect(offset.X - 2, origin.Y, label.Width + 4, 16));
        dc.PushTransform(offset);
        dc.DrawDrawing(label.Glyphs);
        dc.Pop();
    }

    /// <summary>A frozen pen reused across redraws; theme changes replace the brush and so the key.</summary>
    private Pen CachedPen(Brush brush, double thickness, DashStyle? dashStyle = null)
    {
        if (_pens.TryGetValue((brush, thickness, dashStyle), out var pen)) return pen;
        if (_pens.Count >= 64) _pens.Clear();
        // Freezing a pen freezes its brush; copy a theme brush rather than freeze the shared resource.
        pen = new Pen(brush.IsFrozen ? brush : brush.CloneCurrentValue(), thickness);
        if (dashStyle is not null) pen.DashStyle = dashStyle;
        pen.Freeze();
        return _pens[(brush, thickness, dashStyle)] = pen;
    }

    private Brush CachedFill(Brush brush, double opacity)
    {
        if (_fills.TryGetValue((brush, opacity), out var fill)) return fill;
        if (_fills.Count >= 64) _fills.Clear();
        fill = brush.Clone();
        fill.Opacity = opacity;
        fill.Freeze();
        return _fills[(brush, opacity)] = fill;
    }

    internal static string DescribeSample(MonitorSample sample)
    {
        var r = sample.Resources;
        var diskRate = r.DiskBytesPerSecond is { } disk ? Strings.Format(Strings.DiskRateSuffix, disk / 1_000_000) : "";
        var secondDisk = r.SecondaryDiskName.Length > 0
            ? Strings.Format(Strings.SecondaryDiskHistoryLine, r.SecondaryDiskName,
                Percent(r.SecondaryDiskActivePercent),
                r.SecondaryDiskBytesPerSecond is { } secondRate
                    ? Strings.Format(Strings.DiskRateSuffix, secondRate / 1_000_000)
                    : "")
            : "";
        var networkRate = r is { ReceiveBytesPerSecond: { } rx, SendBytesPerSecond: { } tx }
            ? "\n" + RateText.Pair(rx * 8, tx * 8)
            : "";
        var network = NetworkChartScale.BitsPerSecond(r) is { } bits ? RateText.Format(bits) : Strings.UnavailableLowercase;
        return Strings.Format(Strings.HistoricalIntervalCPUMemoryDiskNetworkOfLinkGPUClick, sample.Timestamp,
            Percent(sample.TotalCpuPercent), Percent(r.MemoryPercent), r.DiskName, Percent(r.DiskActivePercent),
            diskRate, secondDisk, r.NetworkName, network, Percent(r.NetworkPercent), networkRate, Percent(r.GpuPercent),
            r.GpuEngine);

        static string Percent(double? value)
        {
            return value is { } number
                ? Strings.Format(Strings.PercentOneDecimal, number)
                : Strings.UnavailableLowercase;
        }
    }

    private void DrawSegment(DrawingContext dc, List<Point> points, double baseline, Brush accent, bool overlay,
        int metric, bool fillOnly, bool allowFill = true, DashStyle? dashOverride = null, double? fillOpacity = null,
        double? thickness = null, bool? outline = null)
    {
        if (points.Count == 0) return;
        var outlined = _picture is not null && !fillOnly && outline != false;
        // Sparklines carry about two samples per pixel; averaging into 2px bins keeps a readable trace instead of a solid block.
        // Charts with a grid keep each bin's highest reading so a short spike stays visible: Logical processors always,
        // and resource traces once they are too dense to read. Temperature traces, which never fill, stay whole.
        var dense = overlay && allowFill && points[^1].X - points[0].X is > 2 and var span &&
                    points.Count > DenseSamplesPerDip * span;
        if ((!overlay && points.Count > 1) || dense) points = Bin(points, 2, _binned, ShowGrid);
        if (points.Count == 1)
        {
            if (outlined)
                dc.DrawEllipse(CachedFill(Resource("PlotSurface", Brushes.Black), 0.85), null, points[0], 3, 3);
            if (!fillOnly && outline != true) dc.DrawEllipse(accent, null, points[0], 1.5, 1.5);
            return;
        }

        // Faint washes add depth while keeping the grid and crossing traces readable.
        if (allowFill && outline != true && (!overlay || fillOnly) && (TileMetric is null || !SystemParameters.HighContrast))
            DrawSegmentArea(dc, points, baseline, accent, overlay, fillOpacity);

        if (fillOnly) return;
        if (dense && outline != true && !SystemParameters.HighContrast)
            DrawTrace(dc, points, null, CachedFill(accent, fillOpacity ?? 0.3), null, true);
        var width = thickness ?? (overlay ? 1.7 : 1.2);
        if (outlined) DrawTrace(dc, points, null, null, OutlinePen(width));
        if (outline == true) return;
        DrawTrace(dc, points, null, null, CachedPen(accent, width,
            dashOverride ?? SegmentDashStyle(overlay, metric)));
    }

    /// <summary>Draw a line through the points, or the area between them and a baseline or their bins' lowest readings.</summary>
    private void DrawTrace(DrawingContext dc, List<Point> points, double? baseline, Brush? fill, Pen? pen,
        bool band = false)
    {
        // PolyLineTo copies the points, so one buffer serves every trace. A band's lower edge follows, right to left.
        var length = band ? points.Count * 2 : points.Count;
        if (_trace.Length < length) _trace = new Point[Math.Max(length, _trace.Length * 2)];
        points.CopyTo(_trace);
        for (var index = 0; band && index < points.Count; index++)
            _trace[length - 1 - index] = new Point(points[index].X, _binLows[index]);
        // Each strip would restart a dash pattern.
        if (points.Count < StripThreshold || pen?.DashStyle.Dashes.Count > 0 || !IsBusy(points))
        {
            dc.DrawGeometry(fill, pen, TraceGeometry(0, points.Count - 1, baseline, band ? length : 0));
            return;
        }

        // Strip edges sit on device pixels. An edge inside a pixel would blend that column twice.
        var (scale, offset) = PixelGrid();
        var start = Math.Floor((points[0].X - StripReach + offset) * scale) / scale - offset;
        var width = Math.Round(StripWidth * scale) / scale;
        var end = points[^1].X + StripReach;
        int first = 0, last = 0;
        for (var strip = 0; start + strip * width < end; strip++)
        {
            // Points up to StripReach outside the strip can still paint inside it.
            var left = start + strip * width;
            while (first + 1 < points.Count && points[first + 1].X < left - StripReach) first++;
            while (last + 1 < points.Count && points[last].X <= left + width + StripReach) last++;
            if (first == last) continue;
            var clip = new RectangleGeometry(new Rect(left, -StripReach, width, ActualHeight + 2 * StripReach));
            clip.Freeze();
            dc.PushClip(clip);
            dc.DrawGeometry(fill, pen, TraceGeometry(first, last, baseline, band ? length : 0));
            dc.Pop();
        }
    }

    /// <summary>Device pixels per DIP, and this chart's left edge in its window.</summary>
    private (double Scale, double Offset) PixelGrid()
    {
        return (VisualTreeHelper.GetDpi(this).DpiScaleX,
            PresentationSource.FromVisual(this) is { RootVisual: { } root }
                ? TransformToAncestor(root).Transform(default).X
                : 0);
    }

    private bool IsBusy(List<Point> points)
    {
        var travel = 0d;
        for (var index = 1; index < points.Count; index++) travel += Math.Abs(points[index].Y - points[index - 1].Y);
        return travel > StripTravel * ActualHeight;
    }

    private StreamGeometry TraceGeometry(int first, int last, double? baseline, int bandLength)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (bandLength > 0)
            {
                context.BeginFigure(_trace[first], true, true);
                context.PolyLineTo(new ArraySegment<Point>(_trace, first + 1, last - first), true, false);
                context.PolyLineTo(new ArraySegment<Point>(_trace, bandLength - 1 - last, last - first + 1), true, false);
            }
            else if (baseline is { } y)
            {
                context.BeginFigure(new Point(_trace[first].X, y), true, true);
                context.PolyLineTo(new ArraySegment<Point>(_trace, first, last - first + 1), true, false);
                context.LineTo(new Point(_trace[last].X, y), true, false);
            }
            else
            {
                context.BeginFigure(_trace[first], false, false);
                context.PolyLineTo(new ArraySegment<Point>(_trace, first + 1, last - first), true, false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private void DrawSegmentArea(DrawingContext dc, List<Point> points, double baseline, Brush accent,
        bool overlay, double? fillOpacity)
    {
        DrawTrace(dc, points, baseline,
            CachedFill(accent, fillOpacity ?? (TileMetric is not null ? 0.23 : overlay ? 0.08 : 0.14)), null);
    }

    private DashStyle? SegmentDashStyle(bool overlay, int metric)
    {
        var overlayDash = overlay && metric == 5 ? DashStyles.Dash : null;
        if ((SystemParameters.HighContrast || UseSeriesPatterns) && (overlay || TileMetric is not null))
            return metric switch
            {
                1 => DashStyles.Dash, 2 => DashStyles.Dot, 3 => DashStyles.DashDot, 4 => DashStyles.DashDotDot,
                5 => LongDash, _ => DashStyles.Solid
            };
        return overlayDash;
    }

    private static readonly DashStyle LongDash = Frozen(new DashStyle([6d, 2d], 0));

    private static DashStyle Frozen(DashStyle style)
    {
        style.Freeze();
        return style;
    }

    private List<Point> Bin(List<Point> points, double width, List<Point> binned, bool highest)
    {
        binned.Clear();
        _binLows.Clear();
        for (var i = 0; i < points.Count;)
        {
            var bin = Math.Floor(points[i].X / width);
            double x = 0, y = 0, top = double.PositiveInfinity, bottom = 0;
            var count = 0;
            for (; i < points.Count && Math.Abs(Math.Floor(points[i].X / width) - bin) < 0.001; i++, count++)
            {
                x += points[i].X;
                y += points[i].Y;
                top = Math.Min(top, points[i].Y);
                bottom = Math.Max(bottom, points[i].Y);
            }

            binned.Add(new Point(x / count, highest ? top : y / count));
            if (highest) _binLows.Add(bottom);
        }

        return binned;
    }
}
