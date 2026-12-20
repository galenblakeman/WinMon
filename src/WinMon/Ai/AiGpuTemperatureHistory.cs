using System.Diagnostics;
using System.Globalization;
using System.IO;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiGpuTemperatureHistory
{
    private sealed record Minute(DateTimeOffset Start, ResourceTrendValue Reading, bool Background);

    internal static async Task<(string? Context, string Status)> CaptureAsync(DateTimeOffset start, DateTimeOffset end,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends, CancellationToken token,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends, bool includeEnd)
    {
        var minutes = new Dictionary<DateTimeOffset, Minute>();
        var status = Strings.AiHistoryNoReadings;
        Add(trends, background: false, clipped: false);
        Add(FromSamples(samples, start, end, includeEnd), background: false, clipped: true);
        try
        {
            if (MissingTime() > 0.01 && readBackgroundTrends is not null)
                Add(await readBackgroundTrends(token).ConfigureAwait(false), background: true, clipped: false);
            if (MissingTime() > 0.01 && readBackgroundSamples is not null)
                Add(FromSamples(await readBackgroundSamples(token).ConfigureAwait(false), start, end, includeEnd),
                    background: true, clipped: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Trace.TraceWarning("Ask AI could not read background GPU temperature history: {0}", error.Message);
            status = Strings.AiHistoryBackgroundReadFailed;
        }
        token.ThrowIfCancellationRequested();
        if (minutes.Count == 0) return (null, status);

        return (Format(minutes.Values.OrderBy(minute => minute.Start).ToArray(), start, end, zone, MissingTime()), "");

        double MissingTime() =>
            Math.Max(0, (end - start).TotalSeconds - minutes.Values.Sum(minute => minute.Reading.ObservedSeconds));

        void Add(ResourceTrendArchive archive, bool background, bool clipped)
        {
            foreach (var bucket in archive.GetBuckets(end, end - start))
            {
                if (!clipped && (bucket.StartUtc < start || bucket.StartUtc.AddMinutes(1) > end)) continue;
                if (!bucket.Values.TryGetValue(ResourceTrendMetric.GpuTemperature, out var reading) ||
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

    private static ResourceTrendArchive FromSamples(IReadOnlyList<MonitorSample> samples, DateTimeOffset start,
        DateTimeOffset end, bool includeEnd)
    {
        var archive = new ResourceTrendArchive();
        foreach (var sample in samples)
        {
            if (sample.IsGap || sample.Timestamp <= start || sample.Timestamp > end ||
                !includeEnd && sample.Timestamp == end ||
                sample.Resources is not { GpuId.Length: > 0, GpuThermals: var thermals }) continue;
            archive.Add(sample with
            {
                TotalCpuPercent = null,
                IntervalSeconds = Math.Min(sample.IntervalSeconds, (sample.Timestamp - start).TotalSeconds),
                Resources = new ResourceSample
                {
                    GpuId = sample.Resources.GpuId, GpuName = sample.Resources.GpuName, GpuThermals = thermals
                }
            });
        }
        return archive;
    }

    private static string Format(Minute[] minutes, DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone, double missing)
    {
        var title = $"{Strings.History} · {Strings.GPU} · {Strings.DetailTemperature}";
        if (minutes.Any(minute => minute.Background)) title += $" · {Strings.BackgroundCollectionTitle}";
        var lines = new List<string>
        {
            title,
            Strings.Format(Strings.AiHistoryWindow, Stamp(start), Stamp(end)),
            Strings.Format(Strings.AiTemperatureHistoryCoverage, Duration((end - start).TotalSeconds - missing), Duration(missing))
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
            lines.Add($"{(string.IsNullOrWhiteSpace(name) ? Strings.GPU : name)} · {Summary(readings)}");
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

    private static string Duration(double seconds) => UsageText.Duration(TimeSpan.FromSeconds(seconds));
}
