using MonCore.Monitoring;
using Spectre.Console;
using Spectre.Console.Rendering;
using WinMon.Controls;
using WinMon.Monitoring;
using static WinMon.Cli.SnapshotReport;

namespace WinMon.Cli;

internal static class TerminalCharts
{
    internal const int HistorySeconds = 60;
    private const int GaugeMinHeight = 24;

    internal static bool Wide(int width, int height)
    {
        return width >= 120 && height >= GaugeMinHeight;
    }

    internal static int SummaryHeight(int width, int height)
    {
        return Wide(width, height) ? 7 : height >= GaugeMinHeight ? 5 : 3;
    }

    internal static int PageSize(int width, int height, TerminalTab tab)
    {
        return Math.Max(1,
            height - 16 - (SummaryHeight(width, height) - 3));
    }

    internal static string Gauge(double? value, int width, bool unicode)
    {
        if (value is not { } number || !double.IsFinite(number)) return TerminalText.Fit(Strings.Unavailable, width);
        var filled = (int)Math.Floor(Math.Clamp(number, 0, 100) / 100 * width);
        return new string(unicode ? '█' : '#', filled) + new string(unicode ? '░' : '-', width - filled);
    }

    internal static string Sparkline(IReadOnlyList<MonitorSample> samples, IReadOnlyList<double?> values,
        double maximum, int width, bool unicode, double minimum = 0)
    {
        var result = new char[width];
        Array.Fill(result, ' ');
        if (samples.Count == 0 || maximum <= minimum || !double.IsFinite(maximum)) return new string(result);
        CollectSparklineBuckets(samples, values, width, out var sums, out var counts, out var gaps);
        RenderSparkline(result, sums, counts, gaps, maximum, minimum, unicode);
        return new string(result);
    }

    private static void CollectSparklineBuckets(IReadOnlyList<MonitorSample> samples,
        IReadOnlyList<double?> values, int width, out double[] sums, out int[] counts, out bool[] gaps)
    {
        var end = ProcessRanking.Moment(samples[^1]);
        sums = new double[width];
        counts = new int[width];
        gaps = new bool[width];
        double? previous = null;
        var previousBucket = -1;
        for (var i = 0; i < samples.Count; i++)
        {
            var moment = ProcessRanking.Moment(samples[i]);
            if (moment < end - HistorySeconds || moment > end) continue;
            var bucket = Math.Min(width - 1, (int)((moment - end + HistorySeconds) / HistorySeconds * width));
            if (previous is { } prior && moment - prior > 2.5)
                for (var j = previousBucket + 1; j < bucket; j++)
                    gaps[j] = true;
            if (samples[i].IsGap || values[i] is not { } value || !double.IsFinite(value))
            {
                gaps[bucket] = true;
            }
            else
            {
                sums[bucket] += Math.Max(0, value);
                counts[bucket]++;
            }

            previous = moment;
            previousBucket = bucket;
        }
    }

    private static void RenderSparkline(char[] result, double[] sums, int[] counts, bool[] gaps,
        double maximum, double minimum, bool unicode)
    {
        for (var i = 0; i < result.Length; i++)
        {
            if (gaps[i] || counts[i] == 0) continue;
            var average = sums[i] / counts[i];
            var level = average == 0
                ? 0
                : (int)Math.Clamp(Math.Round((average - minimum) / (maximum - minimum) * 8), 1, 8);
            result[i] = (unicode ? "─▁▂▃▄▅▆▇█" : "_.:-=+*#@")[level];
        }
    }

    internal static IRenderable Summary(MonitorSample sample, IReadOnlyList<MonitorSample> history,
        int width, int height, bool unicode)
    {
        var r = sample.Resources;
        var separator = unicode ? " · " : " | ";
        var disk = $"{Strings.Disk} {SafeText(r.DiskName)} {Percent(r.DiskActivePercent)}{separator}" +
                   $"{Strings.ReadWriteIO} {Rate(r.DiskReadBytesPerSecond)} / {Rate(r.DiskWriteBytesPerSecond)}";
        var network =
            $"{Strings.Network} {SafeText(r.NetworkName)} RX {NetworkRate(r.ReceiveBytesPerSecond)} / TX {NetworkRate(r.SendBytesPerSecond)}";
        var memory = $"{Strings.Memory} {GaugeReadoutText.Memory(r.UsedMemoryBytes, r.TotalMemoryBytes)}";
        var download = DirectionRate(r.ReceiveBytesPerSecond, unicode ? "↓" : "RX ");
        if (height < GaugeMinHeight) return ShortSummary(sample, width, separator, disk, network, memory, download);
        var visible = history.Where(s => ProcessRanking.Moment(s) >= ProcessRanking.Moment(sample) - HistorySeconds)
            .ToArray();
        var networkScale = NetworkChartScale.Maximum(visible.Where(s => SameAdapter(s.Resources, r)));
        var networkLevel = DownloadLevel(r.ReceiveBytesPerSecond, networkScale);
        if (!Wide(width, height)) return CompactSummary(sample, width, unicode, r, networkLevel, download);

        return WideSummary(sample, visible, width, unicode, r, networkScale, networkLevel, download);
    }

    private static IRenderable ShortSummary(MonitorSample sample, int width, string separator, string disk,
        string network,
        string memory, string download)
    {
        return new Rows(Line(width, ($"{Strings.CPU} {Percent(sample.TotalCpuPercent)}", TerminalChrome.Cpu),
                (separator, null), (memory, TerminalChrome.Memory), (separator, null),
                ($"{Strings.Network} {download}", TerminalChrome.Network),
                (separator, null), ($"{Strings.GPU} {Percent(sample.Resources.GpuPercent)}", TerminalChrome.Gpu)),
            Line(width, (disk, TerminalChrome.Disk)), Line(width, (network, TerminalChrome.Network)));
    }

    private static IRenderable CompactSummary(MonitorSample sample, int width, bool unicode, ResourceSample resources,
        double? networkLevel, string download)
    {
        var diskLabel = $"{Strings.Disk} {SafeText(resources.DiskName)}";
        var labelWidth = Math.Min(16, new[] { Strings.CPU, Strings.Memory, diskLabel, Strings.Network, Strings.GPU }
            .Max(label => new Segment(label).CellCount()));
        return new Rows(
            CompactRow(Strings.CPU, sample.TotalCpuPercent, GaugeReadoutText.CpuClock(resources.CpuClockMhz),
                TerminalChrome.Cpu, null, width, labelWidth, unicode),
            CompactRow(Strings.Memory, resources.MemoryPercent,
                GaugeReadoutText.Memory(resources.UsedMemoryBytes, resources.TotalMemoryBytes), TerminalChrome.Memory,
                null, width, labelWidth, unicode),
            CompactRow(diskLabel, resources.DiskActivePercent,
                $"{Strings.ReadWriteIO} {Rate(resources.DiskReadBytesPerSecond)} / {Rate(resources.DiskWriteBytesPerSecond)}",
                TerminalChrome.Disk, null, width, labelWidth, unicode),
            CompactRow(Strings.Network, networkLevel,
                $"{DirectionRate(resources.SendBytesPerSecond, unicode ? "↑" : "TX ")} {SafeText(resources.NetworkName)}",
                TerminalChrome.Network, download, width, labelWidth, unicode),
            CompactRow(Strings.GPU, resources.GpuPercent,
                GaugeReadoutText.GpuMemory(resources.GpuMemoryUsedBytes, resources.GpuMemoryTotalBytes),
                TerminalChrome.Gpu, null, width, labelWidth, unicode));
    }

    private static IRenderable CompactRow(string label, double? value, string details, Style style, string? display,
        int width, int labelWidth, bool unicode)
    {
        return Line(width,
            ($"{Pad(label, labelWidth)} [{Gauge(value, 10, unicode)}] {display ?? Pad(Percent(value), 6)} {details}",
                style));
    }

    private static IRenderable WideSummary(MonitorSample sample, MonitorSample[] visible, int width, bool unicode,
        ResourceSample r, double networkScale, double? networkLevel, string download)
    {
        // Memory barely moves on a 0-100 scale, so its history zooms to the range it covered.
        var memoryRange = visible.Select(s => s.Resources.MemoryPercent).OfType<double>().Where(double.IsFinite)
            .ToArray();
        var memoryLow = memoryRange.Length == 0 ? 0 : Math.Min(95, Math.Floor(memoryRange.Min()));
        var memoryHigh = memoryRange.Length == 0
            ? 100
            : Math.Min(100, Math.Max(memoryLow + 5, Math.Ceiling(memoryRange.Max())));
        var panelWidth = (width - 4) / 5;
        var inner = panelWidth - 2;
        var labels = new[]
        {
            Strings.CPU, Strings.Memory, Strings.Format(Strings.DiskLabel, SafeText(r.DiskName)), Strings.Network,
            Strings.GPU
        };
        var current = new[]
            { sample.TotalCpuPercent, r.MemoryPercent, r.DiskActivePercent, networkLevel, r.GpuPercent };
        var values = new[]
            { Percent(current[0]), Percent(current[1]), Percent(current[2]), download, Percent(current[4]) };
        var details = new[]
        {
            GaugeReadoutText.CpuClock(r.CpuClockMhz), GaugeReadoutText.Memory(r.UsedMemoryBytes, r.TotalMemoryBytes),
            GaugeReadoutText.DiskRate(r.DiskBytesPerSecond), DirectionRate(r.SendBytesPerSecond, unicode ? "↑" : "TX "),
            GaugeReadoutText.GpuMemory(r.GpuMemoryUsedBytes, r.GpuMemoryTotalBytes)
        };
        var cells = new string[5][];
        Span<int> labelWidths = stackalloc int[5];
        for (var i = 0; i < cells.Length; i++)
        {
            var series = MetricSeries(visible, i, r, networkScale);
            labels[i] = TerminalText.Fit(labels[i], inner - 2);
            labelWidths[i] = labels[i].Length;
            cells[i] =
            [
                (unicode ? "╭" : "+") + Pad(" " + labels[i] + " ", inner, unicode ? '─' : '-') + (unicode ? "╮" : "+"),
                Box(values[i]), Box(Gauge(current[i], inner - 2, unicode)),
                Box(details[i]),
                Box(i == 1
                    ? Sparkline(visible, series, memoryHigh, inner - 2, unicode, memoryLow)
                    : Sparkline(visible, series, 100, inner - 2, unicode)),
                Box(i == 3 ? Strings.Format(Strings.CliRateHistory, HistorySeconds, RateText.Short(networkScale)) :
                    i == 1 ? Strings.Format(Strings.CliScaledHistory, HistorySeconds, memoryLow, memoryHigh) :
                    Strings.Format(Strings.CliResourceHistory, HistorySeconds)),
                (unicode ? "╰" : "+") + new string(unicode ? '─' : '-', inner) + (unicode ? "╯" : "+")
            ];
        }

        return ComposePanels(width, cells, labelWidths);

        string Box(string text)
        {
            return (unicode ? "│ " : "| ") + Pad(text, inner - 2) + (unicode ? " │" : " |");
        }
    }

    private static double?[] MetricSeries(MonitorSample[] samples, int metric, ResourceSample current,
        double networkScale)
    {
        var values = new double?[samples.Length];
        for (var i = 0; i < samples.Length; i++)
            values[i] = HistoryValue(samples[i], metric, current, networkScale);
        return values;
    }

    private static double? HistoryValue(MonitorSample sample, int metric, ResourceSample current, double networkScale)
    {
        return metric switch
        {
            0 => sample.TotalCpuPercent,
            1 => sample.Resources.MemoryPercent,
            2 => sample.Resources.DiskName == current.DiskName ? sample.Resources.DiskActivePercent : null,
            3 => SameAdapter(sample.Resources, current)
                ? DownloadLevel(sample.Resources.ReceiveBytesPerSecond, networkScale)
                : null,
            _ => sample.Resources.GpuPercent
        };
    }

    private static bool SameAdapter(ResourceSample first, ResourceSample second)
    {
        return first.NetworkId == second.NetworkId && first.NetworkName == second.NetworkName;
    }

    private static double? DownloadLevel(double? bytes, double maximum)
    {
        return bytes is >= 0 && double.IsFinite(bytes.Value) ? bytes.Value / (maximum / 800) : null;
    }

    private static string DirectionRate(double? bytes, string direction)
    {
        return bytes is >= 0 && double.IsFinite(bytes.Value) ? direction + NetworkRate(bytes) : Strings.MissingReading;
    }

    private static Paragraph Line(int width, params (string Text, Style? Style)[] parts)
    {
        var clean = parts.Select(part => part with { Text = SafeText(part.Text) }).ToArray();
        var text = TerminalText.Fit(string.Concat(clean.Select(part => part.Text)), width);
        var result = new Paragraph();
        var offset = 0;
        foreach (var part in clean)
        {
            if (offset == text.Length) break;
            var length = Math.Min(part.Text.Length, text.Length - offset);
            result.Append(text.Substring(offset, length), part.Style);
            offset += length;
        }

        return result;
    }

    private static string Pad(string text, int width, char padding = ' ')
    {
        var clipped = TerminalText.Fit(text, width);
        return clipped + new string(padding, Math.Max(0, width - new Segment(clipped).CellCount()));
    }

    private static IRenderable ComposePanels(int width, string[][] cells, ReadOnlySpan<int> labelWidths)
    {
        var styles = new[]
        {
            TerminalChrome.Cpu, TerminalChrome.Memory, TerminalChrome.Disk, TerminalChrome.Network, TerminalChrome.Gpu
        };
        var lines = new List<IRenderable>();
        for (var line = 0; line < 7; line++)
        {
            var parts = new List<(string, Style?)>();
            for (var i = 0; i < cells.Length; i++)
            {
                if (i > 0) parts.Add((" ", null));
                var cell = cells[i][line];
                if (line == 0)
                {
                    parts.Add((cell[..2], null));
                    parts.Add((cell.Substring(2, labelWidths[i]), styles[i]));
                    parts.Add((cell[(2 + labelWidths[i])..], null));
                    continue;
                }

                parts.Add((cell[..1], null));
                parts.Add((cell[1..^1], line is 1 or 2 or 4 ? styles[i] : (Style?)null));
                parts.Add((cell[^1..], null));
            }

            lines.Add(Line(width, parts.ToArray()));
        }

        return new Rows(lines);
    }
}