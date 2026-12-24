using System.Windows;
using System.Windows.Media;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>One observation in a history gauge; a null level breaks the chart.</summary>
/// <param name="Seconds">Position on any clock that stays fixed between updates, so bars keep their samples.</param>
/// <param name="Level">The reading as a fraction of the scale.</param>
public readonly record struct GaugePoint(double Seconds, double? Level);

/// <summary>Draws a resource's live level and recent peak in one <see cref="GaugeStyle"/>.</summary>
/// <remarks>
/// The marks live in a retained drawing that is reopened only when a mark moves by half a pixel or more, so a
/// steady reading costs no drawing and no layout. History styles move with time, so every update redraws them.
/// The recent peak is drawn as a dark line.
/// </remarks>
public sealed class MetricGauge : FrameworkElement
{
    private const int Segments = 10;

    public static readonly DependencyProperty FillProperty = Register(nameof(Fill));
    public static readonly DependencyProperty TrackProperty = Register(nameof(Track));
    public static readonly DependencyProperty OutlineProperty = Register(nameof(Outline));
    public static readonly DependencyProperty MarkProperty = Register(nameof(Mark));

    private readonly DrawingGroup _drawing = new();
    private GaugeStyle _kind;
    private double? _level;
    private double _peak;
    private double _drawnLevel = double.NaN;
    private double _drawnPeak = double.NaN;
    private Pen? _fillPen;
    private Pen? _trackPen;
    private Pen? _markPen;
    private Pen? _borderPen;
    private Pen? _needlePen;
    private Geometry? _track;
    private Geometry[] _segments = [];
    private IReadOnlyList<GaugePoint> _history = [];
    private double _windowSeconds;
    private Pen? _tracePen;
    private Pen? _gridPen;
    private Brush? _areaFill;
    private Brush? _olderFill;

    /// <summary>The resource color.</summary>
    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>The empty part of the left bar.</summary>
    public Brush Track
    {
        get => (Brush)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    /// <summary>The left bar's border, and the empty part of every other style.</summary>
    public Brush Outline
    {
        get => (Brush)GetValue(OutlineProperty);
        set => SetValue(OutlineProperty, value);
    }

    /// <summary>The recent peak line.</summary>
    public Brush Mark
    {
        get => (Brush)GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    public GaugeStyle Kind
    {
        // Keep the public gauge setting readable for control consumers.
        // ReSharper disable once UnusedMember.Global
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            Rebuild();
        }
    }

    /// <summary>The level drawn, as a fraction of the scale, or <see langword="null"/> when nothing is drawn.</summary>
    internal double? Level => _level;

    internal double Peak => _peak;

    internal IReadOnlyList<GaugePoint> History => _history;

    /// <summary>Show a level and peak as fractions of the scale, or no marks when the reading is unavailable.</summary>
    /// <param name="level">The live level.</param>
    /// <param name="peak">The highest level in the peak window.</param>
    /// <param name="history">The window's observations, oldest first; only history styles draw them.</param>
    /// <param name="windowSeconds">The time the history spans.</param>
    public void Show(double? level, double peak, IReadOnlyList<GaugePoint>? history = null, double windowSeconds = 0)
    {
        _history = history ?? [];
        _windowSeconds = windowSeconds;
        if (_kind.IsHistory())
        {
            _level = level;
            _peak = peak;
            Redraw();
            return;
        }

        if (_kind == GaugeStyle.None)
        {
            _level = level;
            _peak = peak;
            return;
        }

        if (level is { } value)
        {
            // Changes smaller than half a pixel along the gauge would not change a drawn pixel.
            var step = 0.5 / Math.Max(1, Length());
            // Segmented styles light whole segments, so a small change can still cross a segment's boundary.
            if (Math.Abs(value - _drawnLevel) < step && Math.Abs(peak - _drawnPeak) < step &&
                (_kind is not (GaugeStyle.SegmentedArc or GaugeStyle.SegmentedBar) || Lit(value) == Lit(_drawnLevel)))
                return;
        }
        else if (_level is null)
        {
            return;
        }

        _level = level;
        _peak = peak;
        Redraw();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawDrawing(_drawing);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Rebuild();
    }

    private static DependencyProperty Register(string name)
    {
        return DependencyProperty.Register(name, typeof(Brush), typeof(MetricGauge),
            new PropertyMetadata(Brushes.Transparent, (sender, _) => ((MetricGauge)sender).Rebuild()));
    }

    private bool IsArc => _kind.IsArc();

    private const double Hub = 4;

    private double Thickness => _kind switch
    {
        GaugeStyle.Needle => 6,
        _ => 8
    };

    /// <summary>How much wider than tall the bowl and segmented arc may be, so a rate and its unit fit inside.</summary>
    internal const double BowlWidening = 1.2;

    /// <summary>The arc's center and radii: the needle's largest half circle, or a nearly round one holding the value.</summary>
    internal (Point Center, double RadiusX, double RadiusY) ArcBounds()
    {
        var size = RenderSize;
        var half = Thickness / 2;
        // The needle's hub hangs below the center.
        var center = new Point(size.Width / 2, size.Height - (_kind == GaugeStyle.Needle ? Hub : 0));
        var across = Math.Max(1, size.Width / 2 - half - 1);
        var up = Math.Max(1, center.Y - half - 1);
        // Fit a half circle when width is limiting. With room, bowls widen slightly to fit a rate and its unit.
        var radius = Math.Min(across, up);
        return _kind != GaugeStyle.Needle
            ? (center, Math.Min(across, radius * BowlWidening), radius)
            : (center, radius, radius);
    }

    private double Length()
    {
        if (IsArc)
        {
            var (_, radiusX, radiusY) = ArcBounds();
            return Math.PI * (radiusX + radiusY) / 2;
        }

        return _kind == GaugeStyle.LeftBar ? RenderSize.Height : RenderSize.Width;
    }

    /// <summary>Recreate the pens and the fixed geometry after a style, size or brush change, then redraw.</summary>
    private void Rebuild()
    {
        _fillPen = Frozen(new Pen(Fill, Thickness));
        _trackPen = Frozen(new Pen(Outline, Thickness));
        _markPen = Frozen(new Pen(Mark, 2));
        _borderPen = Frozen(new Pen(Outline, 1));
        _needlePen = Frozen(new Pen(Fill, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        _track = null;
        _segments = [];
        if (_kind.IsHistory())
        {
            // The backdrop's trace can run behind the value, so it is fainter there.
            _tracePen = Frozen(new Pen(_kind == GaugeStyle.HistoryBackdrop ? Faded(Fill, 0.5) : Fill, 1.5)
                { LineJoin = PenLineJoin.Round });
            _gridPen = Frozen(new Pen(Outline, 1) { DashStyle = new DashStyle([2, 3], 0) });
            _areaFill = Faded(Fill, 0.24);
            _olderFill = Faded(Fill, 0.5);
        }

        if (IsArc && RenderSize is { Width: > 0, Height: > 0 })
        {
            var (center, radiusX, radiusY) = ArcBounds();
            if (_kind == GaugeStyle.SegmentedArc)
            {
                // Gaps of about two pixels at any radius.
                var gap = 1 / (Math.PI * radiusX);
                _segments =
                [
                    .. Enumerable.Range(0, Segments).Select(i =>
                        Arc(center, radiusX, radiusY, (double)i / Segments + gap, (i + 1d) / Segments - gap))
                ];
            }
            else
            {
                _track = Arc(center, radiusX, radiusY, 0, 1);
            }
        }

        Redraw();
    }

    private void Redraw()
    {
        using var dc = _drawing.Open();
        var size = RenderSize;
        if (_level is not { } level || _kind == GaugeStyle.None || size.Width <= 0 || size.Height <= 0)
        {
            _drawnLevel = double.NaN;
            _drawnPeak = double.NaN;
            return;
        }

        _drawnLevel = level;
        _drawnPeak = _peak;
        switch (_kind)
        {
            case GaugeStyle.LeftBar:
                DrawRail(dc, size, level);
                break;
            case GaugeStyle.BottomBar:
                DrawBar(dc, size, level);
                break;
            case GaugeStyle.SegmentedBar:
                DrawSegmentedBar(dc, size, level);
                break;
            case GaugeStyle.HistoryLine or GaugeStyle.HistoryBackdrop:
                DrawHistoryLine(dc, size);
                break;
            case GaugeStyle.HistoryBars:
                DrawHistoryBars(dc, size);
                break;
            default:
                DrawArc(dc, level);
                break;
        }
    }

    private void DrawRail(DrawingContext dc, Size size, double level)
    {
        var frame = new Rect(size);
        dc.DrawRectangle(Track, _borderPen, frame);
        var inner = new Rect(frame.X + 1, frame.Y + 2, Math.Max(0, frame.Width - 2), Math.Max(0, frame.Height - 4));
        var height = inner.Height * level;
        dc.DrawRectangle(Fill, null, new Rect(inner.X, inner.Bottom - height, inner.Width, height));
        var y = inner.Bottom - inner.Height * _peak;
        dc.DrawLine(_markPen, new Point(frame.Left, y), new Point(frame.Right, y));
    }

    private void DrawBar(DrawingContext dc, Size size, double level)
    {
        var bar = new Rect(0, (size.Height - 5) / 2, size.Width, 5);
        dc.DrawRoundedRectangle(Outline, null, bar, 2.5, 2.5);
        if (level > 0)
            dc.DrawRoundedRectangle(Fill, null, bar with { Width = Math.Max(bar.Height, bar.Width * level) }, 2.5,
                2.5);
        DrawTick(dc, size);
    }

    private void DrawSegmentedBar(DrawingContext dc, Size size, double level)
    {
        const double gap = 2;
        var width = (size.Width - gap * (Segments - 1)) / Segments;
        var lit = Lit(level);
        var top = (size.Height - 6) / 2;
        for (var i = 0; i < Segments; i++)
            dc.DrawRectangle(i < lit ? Fill : Outline, null, new Rect(i * (width + gap), top, width, 6));
        DrawTick(dc, size);
    }

    private static int Lit(double level)
    {
        return (int)Math.Round(level * Segments);
    }

    private void DrawTick(DrawingContext dc, Size size)
    {
        var x = Math.Clamp(size.Width * _peak, 1, size.Width - 1);
        dc.DrawLine(_markPen, new Point(x, 0), new Point(x, size.Height));
    }

    /// <summary>Room above full scale for the peak mark.</summary>
    private const double HistoryTop = 3;

    private void DrawHistoryLine(DrawingContext dc, Size size)
    {
        var bottom = size.Height - 1;
        if (_kind == GaugeStyle.HistoryLine)
        {
            DrawScale(dc, size);
            var middle = Math.Round((HistoryTop + bottom) / 2) + 0.5;
            dc.DrawLine(_gridPen, new Point(0, middle), new Point(size.Width, middle));
        }

        if (_history.Count == 0 || _windowSeconds <= 0) return;
        var now = _history[^1].Seconds;
        // The end dot stays inside the plot.
        var right = Math.Max(1, size.Width - 3);
        var trace = new StreamGeometry();
        var area = new StreamGeometry();
        Point? peak = null;
        var highest = double.NegativeInfinity;
        using (var line = trace.Open())
        using (var fill = area.Open())
        {
            Point? previous = null;
            foreach (var point in _history)
            {
                if (point.Level is not { } level)
                {
                    EndArea();
                    continue;
                }

                var at = new Point(right * (1 - (now - point.Seconds) / _windowSeconds),
                    bottom - (bottom - HistoryTop) * level);
                if (previous is null)
                {
                    line.BeginFigure(at, false, false);
                    fill.BeginFigure(at with { Y = bottom }, true, true);
                }
                else
                {
                    line.LineTo(at, true, true);
                }

                fill.LineTo(at, false, false);
                previous = at;
                // The most recent of equal peaks, as the peak label uses.
                if (level < highest) continue;
                highest = level;
                peak = at;
            }

            EndArea();

            void EndArea()
            {
                if (previous is { } last) fill.LineTo(last with { Y = bottom }, false, false);
                previous = null;
            }
        }

        trace.Freeze();
        area.Freeze();
        dc.DrawGeometry(_areaFill, null, area);
        dc.DrawGeometry(null, _tracePen, trace);
        if (peak is { } mark)
        {
            var top = Math.Max(0, mark.Y - 3);
            dc.DrawLine(_markPen, mark with { Y = top }, mark with { Y = top + 7 });
        }

        if (_history[^1].Level is { } latest)
            dc.DrawEllipse(Fill, null, new Point(right, bottom - (bottom - HistoryTop) * latest), 2.5, 2.5);
    }

    private void DrawHistoryBars(DrawingContext dc, Size size)
    {
        DrawScale(dc, size);
        if (_history.Count == 0 || _windowSeconds <= 0) return;
        var intervals = size.Width < 92 ? 12 : 24;
        var (bars, peak) = Bars(_history, _windowSeconds, intervals);
        var bottom = size.Height - 1;
        var pitch = size.Width / bars.Length;
        for (var i = 0; i < bars.Length; i++)
        {
            if (bars[i] is not { } level) continue;
            var left = Math.Round(i * pitch);
            var width = Math.Max(1, Math.Round((i + 1) * pitch) - left - 2);
            var height = Math.Max(2, (bottom - HistoryTop) * level);
            dc.DrawRectangle(i == intervals ? Fill : _olderFill, null,
                new Rect(left, bottom - height, width, height));
            if (i == peak) dc.DrawRectangle(Mark, null, new Rect(left, bottom - height - 2, width, 2));
        }
    }

    /// <summary>The highest level in each interval, oldest first, and the index of the most recent highest bar.</summary>
    /// <remarks>
    /// Bars cover fixed clock intervals, so a sample stays in its bar as time passes. The extra bar holds the oldest
    /// part of the window while the newest one fills.
    /// </remarks>
    internal static (double?[] Levels, int Peak) Bars(IReadOnlyList<GaugePoint> history, double windowSeconds,
        int intervals)
    {
        var bars = new double?[intervals + 1];
        var peak = -1;
        var seconds = windowSeconds / intervals;
        var newest = Math.Floor(history[^1].Seconds / seconds);
        foreach (var point in history)
        {
            var bar = intervals - (int)(newest - Math.Floor(point.Seconds / seconds));
            if (point.Level is not { } level || bar < 0 || bar > intervals) continue;
            bars[bar] = Math.Max(bars[bar] ?? 0, level);
            if (peak < 0 || level >= bars[peak]) peak = bar;
        }

        return (bars, peak);
    }

    /// <summary>A dashed line at full scale and a baseline.</summary>
    private void DrawScale(DrawingContext dc, Size size)
    {
        dc.DrawLine(_gridPen, new Point(0, HistoryTop + 0.5), new Point(size.Width, HistoryTop + 0.5));
        dc.DrawLine(_borderPen, new Point(0, size.Height - 0.5), new Point(size.Width, size.Height - 0.5));
    }

    private void DrawArc(DrawingContext dc, double level)
    {
        var (center, radiusX, radiusY) = ArcBounds();
        var half = Thickness / 2;
        if (_kind == GaugeStyle.SegmentedArc)
        {
            var lit = Lit(level);
            for (var i = 0; i < _segments.Length; i++)
                dc.DrawGeometry(null, i < lit ? _fillPen : _trackPen, _segments[i]);
        }
        else
        {
            dc.DrawGeometry(null, _trackPen, _track);
            if (level > 0) dc.DrawGeometry(null, _fillPen, Arc(center, radiusX, radiusY, 0, level));
        }

        dc.DrawLine(_markPen, ArcPoint(center, radiusX - half - 2, radiusY - half - 2, _peak),
            ArcPoint(center, radiusX + half + 1, radiusY + half + 1, _peak));
        if (_kind != GaugeStyle.Needle) return;
        dc.DrawLine(_needlePen, center, ArcPoint(center, radiusX - half - 1, radiusY - half - 1, level));
        dc.DrawEllipse(Fill, null, center, Hub, Hub);
    }

    /// <summary>The point at <paramref name="fraction"/> of the way from the left end of a half arc to its right end.</summary>
    private static Point ArcPoint(Point center, double radiusX, double radiusY, double fraction)
    {
        var angle = Math.PI * (1 - fraction);
        return new Point(center.X + radiusX * Math.Cos(angle), center.Y - radiusY * Math.Sin(angle));
    }

    private static StreamGeometry Arc(Point center, double radiusX, double radiusY, double from, double to)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(ArcPoint(center, radiusX, radiusY, from), false, false);
            context.ArcTo(ArcPoint(center, radiusX, radiusY, to), new Size(radiusX, radiusY), 0, false,
                SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Brush Faded(Brush brush, double opacity)
    {
        var faded = brush.CloneCurrentValue();
        faded.Opacity = opacity;
        faded.Freeze();
        return faded;
    }

    private static Pen Frozen(Pen pen)
    {
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }
}
