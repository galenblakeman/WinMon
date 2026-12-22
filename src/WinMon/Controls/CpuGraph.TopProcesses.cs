using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using MonCore.Monitoring;

namespace WinMon.Controls;

public sealed partial class CpuGraph
{
    /// <summary>The Processes sort the Top processes chart stacks; thread and handle counts fall back to CPU.</summary>
    internal ProcessSort TopProcessSort { get; set; }

    internal const int TopProcessCount = 5;

    // Band colors reuse the palette's resource colors, so custom palettes and patterns apply.
    private static readonly int[] TopProcessMetrics = [0, 1, 2, 3, 4];

    /// <summary>Group ID per color slot; a group keeps its slot while it stays in the top five.</summary>
    private readonly int[] _topSlots = [-1, -1, -1, -1, -1];

    private readonly Dictionary<string, int> _groupIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _groupNames = [];
    private readonly ConditionalWeakTable<MonitorSample, SampleGroups> _sampleGroups = new();
    private double[] _groupTotals = [];
    private int _otherGroups;
    private double _topScale = 1;

    // Reused per redraw: one X per 2px column and TopProcessCount + 2 cumulative heights for each.
    private readonly List<double> _topColumnX = [];
    private readonly List<double> _topStacks = [];
    private readonly List<int> _topRuns = [];
    private readonly double[] _topColumn = new double[TopProcessCount + 1];

    /// <summary>One sample's executable groups and their values for one sort.</summary>
    private sealed class SampleGroups(ProcessSort sort, int[] ids, double[] values)
    {
        internal readonly ProcessSort Sort = sort;
        internal readonly int[] Ids = ids;
        internal readonly double[] Values = values;
    }

    private ProcessSort TopSort => TopProcessSort is ProcessSort.Threads or ProcessSort.Handles
        ? ProcessSort.Cpu
        : TopProcessSort;

    /// <summary>The executable names in color-slot order; empty slots are null.</summary>
    internal string?[] TopProcessNames => [.. _topSlots.Select(id => id < 0 ? null : _groupNames[id])];

    /// <summary>A slot's value at <paramref name="sample" />, or the other groups' sum for slot <see cref="TopProcessCount" />.</summary>
    internal double TopProcessValue(MonitorSample sample, int slot)
    {
        if (sample.IsGap) return 0;
        var groups = Groups(sample);
        var total = 0d;
        for (var i = 0; i < groups.Ids.Length; i++)
        {
            var id = groups.Ids[i];
            if (slot < TopProcessCount ? id == _topSlots[slot] : Array.IndexOf(_topSlots, id) < 0)
                total += groups.Values[i];
        }

        return total;
    }

    /// <summary>Aggregate a sample by executable as the Processes list does: CPU and I/O add, GPU takes the busiest
    /// member and memory sums private bytes.</summary>
    private SampleGroups Groups(MonitorSample sample)
    {
        var sort = TopSort;
        if (_sampleGroups.TryGetValue(sample, out var cached) && cached.Sort == sort) return cached;
        var ids = new List<int>();
        var values = new List<double>();
        foreach (var process in sample.Processes)
        {
            if (TopValue(process, sort) is not { } value || value <= 0) continue;
            var key = ProcessRanking.GroupKey(process);
            if (!_groupIds.TryGetValue(key, out var id))
            {
                id = _groupIds[key] = _groupNames.Count;
                _groupNames.Add("");
            }

            // The friendly name arrives a moment after the process starts, so the newest sample's name wins.
            _groupNames[id] = GroupName(process);

            var index = ids.IndexOf(id);
            if (index < 0)
            {
                ids.Add(id);
                values.Add(value);
            }
            else
            {
                values[index] = sort == ProcessSort.Gpu ? Math.Max(values[index], value) : values[index] + value;
            }
        }

        var groups = new SampleGroups(sort, [.. ids], [.. values]);
        _sampleGroups.AddOrUpdate(sample, groups);
        return groups;
    }

    private static string GroupName(ProcessUsage process)
    {
        return !string.IsNullOrWhiteSpace(process.AppName) ? process.AppName
            : !string.IsNullOrWhiteSpace(process.ProductName) ? process.ProductName
            : process.Name;
    }

    private static double? TopValue(ProcessUsage process, ProcessSort sort)
    {
        var value = sort switch
        {
            ProcessSort.Memory => process.PrivateBytes,
            ProcessSort.Io => process.IoBytesPerSecond ??
                              (process.ReadIoBytesPerSecond is null && process.WriteIoBytesPerSecond is null
                                  ? null
                                  : (process.ReadIoBytesPerSecond ?? 0) + (process.WriteIoBytesPerSecond ?? 0)),
            ProcessSort.Gpu => process.GpuPercent,
            _ => process.ObservedCpuPercent
        };
        return value is { } measured && double.IsFinite(measured) ? measured : null;
    }

    /// <summary>Rank groups by their total across the visible window and keep each one's color while it stays.</summary>
    private void UpdateTopProcesses()
    {
        if (_groupTotals.Length < _groupNames.Count) Array.Resize(ref _groupTotals, _groupNames.Count * 2);
        Array.Clear(_groupTotals);
        for (var index = _firstVisible; index < _samples.Count; index++)
        {
            var sample = _samples[index];
            if (!InTemperatureWindow(sample) || sample.IsGap) continue;
            var groups = Groups(sample);
            // Groups() may add names, so grow before indexing.
            if (_groupTotals.Length < _groupNames.Count) Array.Resize(ref _groupTotals, _groupNames.Count * 2);
            for (var i = 0; i < groups.Ids.Length; i++) _groupTotals[groups.Ids[i]] += groups.Values[i];
        }

        Span<int> top = stackalloc int[TopProcessCount];
        top.Fill(-1);
        _otherGroups = 0;
        for (var id = 0; id < _groupNames.Count; id++)
        {
            if (_groupTotals[id] <= 0) continue;
            _otherGroups++;
            for (var rank = 0; rank < TopProcessCount; rank++)
            {
                if (top[rank] >= 0 && _groupTotals[top[rank]] >= _groupTotals[id]) continue;
                top[rank..^1].CopyTo(top[(rank + 1)..]);
                top[rank] = id;
                break;
            }
        }

        for (var slot = 0; slot < TopProcessCount; slot++)
            if (_topSlots[slot] >= 0 && !top.Contains(_topSlots[slot]))
                _topSlots[slot] = -1;
        foreach (var id in top)
        {
            if (id < 0 || Array.IndexOf(_topSlots, id) >= 0) continue;
            _topSlots[Array.IndexOf(_topSlots, -1)] = id;
        }

        foreach (var id in _topSlots)
            if (id >= 0)
                _otherGroups--;
    }

    /// <summary>The axis maximum of the last render.</summary>
    internal double TopProcessScale => _topScale;

    // Close steps keep the plot filled, and each divides into four short tick labels.
    private static readonly double[] TopScaleSteps = [1, 1.2, 1.6, 2, 2.4, 3.2, 4, 6, 8, 10];

    /// <summary>The next <see cref="TopScaleSteps" /> multiple of a power of ten, at most 100% for CPU.</summary>
    internal static double TopScale(double peak, ProcessSort sort)
    {
        if (peak <= 0 || !double.IsFinite(peak)) return sort is ProcessSort.Memory or ProcessSort.Io ? 1_000_000 : 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        var scale = TopScaleSteps.Select(step => step * magnitude).First(value => value >= peak);
        return sort == ProcessSort.Cpu ? Math.Min(scale, 100) : scale;
    }

    internal string TopProcessText(double value)
    {
        return TopSort switch
        {
            ProcessSort.Memory => UsageText.Bytes(value),
            ProcessSort.Io => Strings.Format(Strings.TablePerSecond, UsageText.Bytes(value)),
            _ => Strings.Format(Strings.PercentOneDecimal, value)
        };
    }

    private string TopAxisText(double value)
    {
        return TopSort switch
        {
            ProcessSort.Memory or ProcessSort.Io => TopProcessText(value),
            _ => value == Math.Floor(value)
                ? Strings.Format(Strings.PercentInteger, value)
                : Strings.Format(Strings.PercentOneDecimal, value)
        };
    }

    private string TopSortName => TopSort switch
    {
        ProcessSort.Memory => Strings.Memory,
        ProcessSort.Io => Strings.IO,
        ProcessSort.Gpu => Strings.GPU,
        _ => Strings.CPU
    };

    private string TopOtherName => Strings.Format(Strings.OtherProcesses, Math.Max(0, _otherGroups));

    private Rect TopProcessesPlot()
    {
        // Sized for the widest tick, not the current scale: the scale comes from columns laid out in this plot.
        var widest = TopSort is ProcessSort.Memory or ProcessSort.Io ? 1000.5 * 1024 * 1024 : 99.5;
        var left = Math.Ceiling(LabelWidth(TopAxisText(widest)) + 12);
        var top = TopLegend(null, Brushes.Transparent, Brushes.Transparent) == 2 ? 46 : 28;
        return new Rect(left, top, Math.Max(0, ActualWidth - left - 6), Math.Max(0, ActualHeight - top - 25));
    }

    /// <summary>Lay out the legend, wrapping to a second row at most, and draw it when <paramref name="dc" /> is given.</summary>
    /// <returns>The rows used.</returns>
    private int TopLegend(DrawingContext? dc, Brush accent, Brush muted)
    {
        var text = Resource("Text", Brushes.White);
        var right = ActualWidth - 4;
        var origin = new Point(4, 5);
        if (dc is not null) Label(dc, TopSortName, origin, text);
        origin.X += LabelWidth(TopSortName) + 14;
        var rows = 1;
        for (var slot = 0; slot <= TopProcessCount; slot++)
        {
            var other = slot == TopProcessCount;
            if (!other && _topSlots[slot] < 0) continue;
            var name = other ? TopOtherName : Shortened(_groupNames[_topSlots[slot]]);
            if (rows == 1 && origin.X + 22 + LabelWidth(name) > right)
            {
                origin = new Point(4, 23);
                rows = 2;
            }

            if (dc is null)
                origin.X += 32 + LabelWidth(name);
            else
                LegendItem(dc, ref origin, right, name, other ? muted : MetricBrush(TopProcessMetrics[slot], accent),
                    text, fill: other ? 0.4 : 0.75);
        }

        return rows;

        // Long descriptions such as "Microsoft Defender Antimalware Service" would crowd out the other entries.
        static string Shortened(string name) => name.Length <= 28 ? name : name[..27].TrimEnd() + "…";
    }

    private void DrawTopProcesses(DrawingContext dc, Rect plot, Brush accent, Brush line, Brush muted)
    {
        BuildTopColumns(plot);
        // Scale to the averaged heights drawn; a one-second peak would leave long ranges mostly empty.
        var peak = 0d;
        for (var top = TopProcessCount + 1; top < _topStacks.Count; top += TopProcessCount + 2)
            peak = Math.Max(peak, _topStacks[top]);
        _topScale = TopScale(peak, TopSort);

        dc.DrawRectangle(Resource("PlotSurface", Brushes.Transparent), null, plot);
        for (var i = 0; i <= 4; i++)
        {
            var y = plot.Top + plot.Height * i / 4;
            dc.DrawLine(CachedPen(line, HorizontalGuideThickness), new Point(plot.Left, y), new Point(plot.Right, y));
            Label(dc, TopAxisText(_topScale * (4 - i) / 4), new Point(plot.Left - 6, Math.Max(0, y - 7)), muted, 1);
        }

        DrawGraphTimeGuides(dc, plot, line, muted);
        TopLegend(dc, accent, muted);

        if (Array.TrueForAll(_topSlots, id => id < 0))
        {
            Label(dc, Strings.ChartTopProcessesEmpty, new Point(plot.Left + plot.Width / 2, plot.Top + plot.Height / 2 - 8),
                muted, 0.5);
        }
        else
        {
            dc.PushClip(new RectangleGeometry(plot));
            for (var layer = 0; layer <= TopProcessCount; layer++)
            {
                if (layer < TopProcessCount && _topSlots[layer] < 0) continue;
                var other = layer == TopProcessCount;
                var brush = other ? muted : MetricBrush(TopProcessMetrics[layer], accent);
                DrawTopBand(dc, plot, layer, brush, other ? 0.4 : 0.75,
                    other ? null : SegmentDashStyle(true, TopProcessMetrics[layer]));
            }

            dc.Pop();
        }

        if (SelectionInPlot)
        {
            var x = X(_selected, plot);
            dc.DrawLine(CachedPen(muted, 1, DashStyles.Dash), new Point(x, plot.Top), new Point(x, plot.Bottom));
        }

        DrawMarkers(dc, plot);
        DrawSelectedTimestamp(dc, plot, line, muted);
    }

    /// <summary>Average the visible samples into 2px columns of cumulative heights, split where the trace would break.</summary>
    private void BuildTopColumns(Rect plot)
    {
        _topColumnX.Clear();
        _topStacks.Clear();
        _topRuns.Clear();
        const int layers = TopProcessCount + 1;
        Array.Clear(_topColumn);
        double bin = double.NaN, xSum = 0;
        var count = 0;
        double? previous = null;
        for (var index = _firstVisible; index < _samples.Count; index++)
        {
            var sample = _samples[index];
            if (!InTemperatureWindow(sample)) continue;
            var moment = Moment(sample);
            if (sample.IsGap || (previous is not null && moment - previous.Value > 2.5))
            {
                Flush();
                _topRuns.Add(_topColumnX.Count);
                previous = sample.IsGap ? null : moment;
                if (sample.IsGap) continue;
            }

            previous = moment;
            var x = X(sample, plot);
            if (Math.Floor(x / 2) != bin)
            {
                Flush();
                bin = Math.Floor(x / 2);
            }

            var groups = Groups(sample);
            for (var i = 0; i < groups.Ids.Length; i++)
            {
                var slot = Array.IndexOf(_topSlots, groups.Ids[i]);
                _topColumn[slot < 0 ? TopProcessCount : slot] += groups.Values[i];
            }

            xSum += x;
            count++;
        }

        Flush();
        _topRuns.Add(_topColumnX.Count);

        void Flush()
        {
            if (count == 0) return;
            _topColumnX.Add(xSum / count);
            var stacked = 0d;
            _topStacks.Add(0);
            for (var layer = 0; layer < layers; layer++)
            {
                stacked += _topColumn[layer] / count;
                _topStacks.Add(stacked);
            }

            Array.Clear(_topColumn);
            xSum = 0;
            count = 0;
            bin = double.NaN;
        }
    }

    private double TopY(Rect plot, double value)
    {
        return plot.Bottom - Math.Clamp(value / _topScale, 0, 1) * plot.Height;
    }

    private void DrawTopBand(DrawingContext dc, Rect plot, int layer, Brush brush, double opacity, DashStyle? dash)
    {
        const int stride = TopProcessCount + 2;
        var start = 0;
        foreach (var end in _topRuns)
        {
            var columns = end - start;
            if (columns > 0)
            {
                // The upper edge left to right, then the lower edge back; PolyLineTo copies the shared buffer.
                if (_trace.Length < columns * 2) _trace = new Point[Math.Max(columns * 2, _trace.Length * 2)];
                for (var column = 0; column < columns; column++)
                {
                    var offset = (start + column) * stride + layer;
                    var x = _topColumnX[start + column];
                    _trace[column] = new Point(x, TopY(plot, _topStacks[offset + 1]));
                    _trace[columns * 2 - 1 - column] = new Point(x, TopY(plot, _topStacks[offset]));
                }

                var band = new StreamGeometry();
                using (var context = band.Open())
                {
                    context.BeginFigure(_trace[0], true, true);
                    context.PolyLineTo(new ArraySegment<Point>(_trace, 1, columns * 2 - 1), true, false);
                }

                band.Freeze();
                dc.DrawGeometry(CachedFill(brush, opacity), null, band);
                if (columns > 1)
                {
                    var edge = new StreamGeometry();
                    using (var context = edge.Open())
                    {
                        context.BeginFigure(_trace[0], false, false);
                        context.PolyLineTo(new ArraySegment<Point>(_trace, 1, columns - 1), true, false);
                    }

                    edge.Freeze();
                    dc.DrawGeometry(null, CachedPen(brush, 1.2, dash), edge);
                }
            }

            start = end;
        }
    }

    /// <summary>The time and each band's value, for the tooltip.</summary>
    private string DescribeTopProcessesSample(MonitorSample sample)
    {
        return sample.Timestamp.ToLocalTime().ToString("T", CultureInfo.CurrentCulture) + "\n" +
               TopProcessesSummary(sample, "\n");
    }

    /// <summary>Each visible band's name and value at <paramref name="sample" />, joined by <paramref name="separator" />.</summary>
    internal string TopProcessesSummary(MonitorSample sample, string separator = ", ")
    {
        var parts = new List<string>();
        for (var slot = 0; slot < TopProcessCount; slot++)
            if (_topSlots[slot] >= 0)
                parts.Add(_groupNames[_topSlots[slot]] + ": " + TopProcessText(TopProcessValue(sample, slot)));
        parts.Add(TopOtherName + ": " + TopProcessText(TopProcessValue(sample, TopProcessCount)));
        return string.Join(separator, parts);
    }
}
