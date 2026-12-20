using System.Diagnostics;
using System.Globalization;
using System.IO;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiTemperatureHistory
{
    private sealed record Minute(DateTimeOffset Start, ResourceTrendValue Reading, bool Background);

    internal static async Task<(string? Context, string Status)> CaptureAsync(DateTimeOffset start, DateTimeOffset end,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends, ResourceTrendMetric metric,
        CancellationToken token,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends, bool includeEnd,
        Action<AiReplyChart>? addChart, Action<AiLead>? addLead)
    {
        var cpu = metric == ResourceTrendMetric.CpuTemperature;
        var device = cpu ? Strings.CPU : Strings.GPU;
        var title = cpu ? $"{Strings.History} · {Strings.DetailCpuTemperature}"
            : $"{Strings.History} · {Strings.GPU} · {Strings.DetailTemperature}";
        var minutes = new Dictionary<DateTimeOffset, Minute>();
        var status = Strings.AiHistoryNoReadings;
        Add(trends, background: false, clipped: false);
        Add(FromSamples(samples, start, end, includeEnd, cpu), background: false, clipped: true);
        try
        {
            if (MissingTime() > 0.01 && readBackgroundTrends is not null)
                Add(await readBackgroundTrends(token).ConfigureAwait(false), background: true, clipped: false);
            if (MissingTime() > 0.01 && readBackgroundSamples is not null)
                Add(FromSamples(await readBackgroundSamples(token).ConfigureAwait(false), start, end, includeEnd, cpu),
                    background: true, clipped: true);
        }
        catch (Exception error) when (AiText.IsHistoryReadFailure(error))
        {
            Trace.TraceWarning("Ask AI could not read background temperature history: {0}", error.Message);
            status = Strings.AiHistoryBackgroundReadFailed;
        }
        token.ThrowIfCancellationRequested();
        if (minutes.Count == 0)
        {
            var window = end - start;
            return (null, $"{title}\n\n{Window(start, end, zone)}\n\n" +
                $"{AiHistorySkill.FormatDurationCoverage(window, window.TotalSeconds)}\n\n{status}");
        }

        var ordered = minutes.Values.OrderBy(minute => minute.Start).ToArray();
        if (addChart is not null)
        {
            var chartMetric = cpu ? AiChartMetric.CpuTemperature : AiChartMetric.GpuTemperature;
            var chart = AiHistorySkill.BuildTimelineChart(chartMetric, start, end, zone,
                ordered.Sum(minute => minute.Reading.ObservedSeconds), ordered.Any(minute => !minute.Background),
                ordered.Any(minute => minute.Background), ChartPoints(ordered, device));
            if (chart is not null) addChart(chart);
        }
        var hottest = ordered.MaxBy(minute => minute.Reading.Maximum)!;
        addLead?.Invoke(new(hottest.Reading.PeakUtcTicks is { } peak ? new DateTimeOffset(peak, TimeSpan.Zero) : hottest.Start,
            cpu ? CaptureMetric.CpuTemperature : CaptureMetric.GpuTemperature, null));
        return (Format(ordered, start, end, zone, title, device, MissingTime()), "");

        double MissingTime() =>
            Math.Max(0, (end - start).TotalSeconds - minutes.Values.Sum(minute => minute.Reading.ObservedSeconds));

        void Add(ResourceTrendArchive archive, bool background, bool clipped)
        {
            foreach (var bucket in archive.GetBuckets(end, end - start))
            {
                if (!clipped && (bucket.StartUtc < start || bucket.StartUtc.AddMinutes(1) > end)) continue;
                if (!bucket.Values.TryGetValue(metric, out var reading) ||
                    reading.Average is null) continue;
                if (reading.PeakUtcTicks is { } ticks &&
                    (ticks < start.UtcTicks || ticks > end.UtcTicks || !includeEnd && ticks == end.UtcTicks)) continue;
                // Raw and archived readings can cover the same minute. Keep one estimate of its coverage.
                if (minutes.TryGetValue(bucket.StartUtc, out var previous) &&
                    (reading.ObservedSeconds < previous.Reading.ObservedSeconds ||
                     reading.ObservedSeconds == previous.Reading.ObservedSeconds &&
                     (background || !previous.Background)))
                    continue;
                minutes[bucket.StartUtc] = new(bucket.StartUtc, reading, background);
            }
        }
    }

    private static IEnumerable<AiChartPoint> ChartPoints(Minute[] minutes, string device)
    {
        string? previousSensor = null;
        foreach (var minute in minutes)
        {
            var name = AiSkillData.PublicName(minute.Reading.DeviceLabel);
            yield return new(minute.Reading.Maximum, minute.Start, string.IsNullOrWhiteSpace(name) ? device : name,
                StartsSegment: !string.Equals(previousSensor, minute.Reading.DeviceId, StringComparison.Ordinal));
            previousSensor = minute.Reading.DeviceId;
        }
    }

    private static ResourceTrendArchive FromSamples(IReadOnlyList<MonitorSample> samples, DateTimeOffset start,
        DateTimeOffset end, bool includeEnd, bool cpu)
    {
        var archive = new ResourceTrendArchive();
        foreach (var sample in samples)
        {
            if (sample.IsGap || sample.Timestamp <= start || sample.Timestamp > end ||
                !includeEnd && sample.Timestamp == end) continue;
            var resources = sample.Resources;
            if (cpu ? resources.CpuTemperature is null : string.IsNullOrEmpty(resources.GpuId)) continue;
            archive.Add(sample with
            {
                TotalCpuPercent = null,
                IntervalSeconds = Math.Min(sample.IntervalSeconds, (sample.Timestamp - start).TotalSeconds),
                Resources = cpu
                    ? new ResourceSample { CpuTemperature = resources.CpuTemperature }
                    : new ResourceSample { GpuId = resources.GpuId, GpuName = resources.GpuName, GpuThermals = resources.GpuThermals }
            });
        }
        return archive;
    }

    private static string Format(Minute[] minutes, DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone,
        string title, string device, double missing)
    {
        if (minutes.Any(minute => minute.Background)) title += $" · {Strings.BackgroundCollectionTitle}";
        var lines = new List<string>
        {
            title,
            Window(start, end, zone),
            AiHistorySkill.FormatDurationCoverage(end - start, missing)
        };
        var gaps = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        var coveredUntil = start;
        foreach (var minute in minutes)
        {
            if (minute.Start > coveredUntil) gaps.Add((coveredUntil, minute.Start));
            coveredUntil = minute.Start.AddMinutes(1);
        }
        if (coveredUntil < end) gaps.Add((coveredUntil, end));
        if (gaps.Count > 0)
        {
            lines.Add(Strings.Format(Strings.AiTemperatureHistoryGaps, gaps.Count));
            foreach (var gap in gaps.OrderByDescending(gap => gap.End - gap.Start).Take(4).OrderBy(gap => gap.Start))
                lines.Add($"{Stamp(gap.Start)} – {Stamp(gap.End)}");
        }

        var firstMinute = RollingUsageArchive.CompletedMinuteEnd(start);
        const int blockCount = 4;
        var blockMinutes = Math.Max(1, Math.Ceiling((end - start).TotalMinutes / blockCount));
        foreach (var sensor in minutes.GroupBy(minute => minute.Reading.DeviceId, StringComparer.Ordinal))
        {
            var readings = sensor.ToArray();
            var name = AiSkillData.PublicName(readings[^1].Reading.DeviceLabel);
            lines.Add("");
            lines.Add($"{(string.IsNullOrWhiteSpace(name) ? device : name)} · {Summary(readings)}");
            foreach (var block in readings.GroupBy(minute =>
                         Math.Min(blockCount - 1, (int)((minute.Start - firstMinute).TotalMinutes / blockMinutes))))
            {
                var blockStart = firstMinute.AddMinutes(block.Key * blockMinutes);
                var blockEnd = block.Key == blockCount - 1 ? end : blockStart.AddMinutes(blockMinutes);
                lines.Add($"{Stamp(blockStart < start ? start : blockStart)} – {Stamp(blockEnd > end ? end : blockEnd)} · {Summary(block)}");
            }

            foreach (var peak in readings.OrderByDescending(minute => minute.Reading.Maximum)
                         .ThenByDescending(minute => minute.Reading.PeakUtcTicks ?? minute.Start.UtcTicks)
                         .DistinctBy(minute => (minute.Reading.PeakUtcTicks, minute.Reading.PeakUtcTicks is null ? minute.Start : default))
                         .Take(3))
            {
                var at = peak.Reading.PeakUtcTicks is { } ticks
                    ? Stamp(new DateTimeOffset(ticks, TimeSpan.Zero))
                    : $"{Stamp(peak.Start < start ? start : peak.Start)} – " +
                      Stamp(peak.Start.AddMinutes(1) > end ? end : peak.Start.AddMinutes(1));
                lines.Add($"{Temperature(peak.Reading.Maximum)} · {at}");
            }
        }
        return string.Join("\n", lines);

        string Stamp(DateTimeOffset instant) => AiHistorySkill.Stamp(instant, zone);
    }

    private static string Summary(IEnumerable<Minute> minutes)
    {
        var readings = minutes.Select(minute => minute.Reading).ToArray();
        return Strings.Format(Strings.AiHistoryMetric,
            Temperature(readings.Sum(reading => reading.WeightedSum) / readings.Sum(reading => reading.ObservedSeconds)),
            Temperature(readings.Max(reading => reading.Maximum)));
    }

    private static string Temperature(double value) => $"{value.ToString("0.0", CultureInfo.CurrentCulture)} °C";

    private static string Window(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone) =>
        Strings.Format(Strings.AiHistoryWindow, AiHistorySkill.Stamp(start, zone), AiHistorySkill.Stamp(end, zone));
}
