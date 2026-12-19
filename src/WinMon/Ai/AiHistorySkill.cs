using System.Diagnostics;
using System.Globalization;
using System.IO;
using MonCore.Monitoring;

namespace WinMon.Ai;

internal static class AiHistorySkill
{
    internal const string AnswerGuidance =
        "Give a short summary of the recorded readings. Copy the recorded coverage bounds and peak times exactly. " +
        "If top CPU processes are listed, name the leading process and its CPU reading. " +
        "Distinguish process activity from a cause. Do not add unrecorded events or infer missing readings.";

    private static readonly TimeSpan Radius = TimeSpan.FromMinutes(2);

    internal static bool TryReadTime(string? input, out DateOnly? date, out TimeOnly clock, out bool yesterday)
    {
        date = null;
        yesterday = false;
        clock = default;
        if (input is null) return false;
        if (DateTime.TryParseExact(input, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dated))
        {
            date = DateOnly.FromDateTime(dated);
            clock = TimeOnly.FromDateTime(dated);
            return true;
        }

        yesterday = input.StartsWith("yesterday ", StringComparison.Ordinal);
        return TimeOnly.TryParseExact(yesterday ? input["yesterday ".Length..] : input, "HH:mm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out clock);
    }

    internal static async Task<(string? Context, string Status)> CaptureAsync(string? input, DateTimeOffset now,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends,
        CancellationToken token = default,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples = null,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends = null)
    {
        token.ThrowIfCancellationRequested();
        if (!TryResolveCenter(input, now, zone, out var center)) return (null, Strings.AiHistoryTimeInvalid);
        if (center > now) return (null, Strings.AiHistoryNoReadings);
        var start = center - Radius;
        var requestedEnd = center + Radius;
        var end = requestedEnd <= now ? requestedEnd : now;

        var metrics = Metrics();

        var heading = Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(requestedEnd, zone));
        var recent = DescribeRecent(samples, start, center, end, metrics, zone);
        if (recent is { CoversTime: true }) return FormatContext(recent);
        var desktopTrends = DescribeTrends(trends, start, center, end, metrics, zone);
        if (desktopTrends is { CoversTime: true }) return FormatContext(desktopTrends);

        var recorded = recent ?? desktopTrends;
        var status = Strings.AiHistoryNoReadings;
        try
        {
            if (readBackgroundSamples is not null && end > now.AddSeconds(-RecentResourceHistory.RetentionSeconds))
            {
                var backgroundSamples = await readBackgroundSamples(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var backgroundRecent = DescribeRecent(backgroundSamples, start, center, end, metrics, zone, background: true);
                if (backgroundRecent is { CoversTime: true }) return FormatContext(backgroundRecent);
                recorded ??= backgroundRecent;
            }

            if (readBackgroundTrends is not null)
            {
                var archive = await readBackgroundTrends(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var backgroundTrends = DescribeTrends(archive, start, center, end, metrics, zone, background: true);
                if (backgroundTrends is { CoversTime: true }) return FormatContext(backgroundTrends);
                recorded ??= backgroundTrends;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException)
        {
            Trace.TraceWarning("Ask AI could not read background history: {0}", error.Message);
            status = Strings.AiHistoryBackgroundReadFailed;
        }

        token.ThrowIfCancellationRequested();
        return recorded is null ? (null, status) : FormatContext(recorded);

        (string, string) FormatContext(HistoryEvidence evidence)
        {
            var title = evidence.Background ? $"{Strings.History} · {Strings.BackgroundCollectionTitle}" : Strings.History;
            return ($"{title}\n{heading}\n{evidence.Text}", "");
        }
    }

    internal static async Task<(string? Context, string Status)> CaptureLastDayAsync(DateTimeOffset now,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends, CancellationToken token,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends = null)
    {
        token.ThrowIfCancellationRequested();
        var end = RollingUsageArchive.CompletedMinuteEnd(now);
        var start = end.AddHours(-24);
        var metrics = Metrics();
        var evidence = DescribeTrends(trends, start, null, end, metrics, zone);
        var recent = evidence is null ? DescribeRecent(samples, start, end, end, metrics, zone) : null;
        var status = Strings.AiHistoryNoReadings;
        if (readBackgroundTrends is not null && (evidence?.RecordedMinutes ?? 0) < 24 * 60)
        {
            try
            {
                var archive = await readBackgroundTrends(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var background = DescribeTrends(archive, start, null, end, metrics, zone, background: true);
                if (background is not null && background.RecordedMinutes > (evidence?.RecordedMinutes ?? 0))
                    evidence = background;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                          or ArgumentException)
            {
                Trace.TraceWarning("Ask AI could not read background history: {0}", error.Message);
                status = Strings.AiHistoryBackgroundReadFailed;
            }
        }

        token.ThrowIfCancellationRequested();
        evidence ??= recent;
        if (evidence is null) return (null, status);
        var title = evidence.Background ? $"{Strings.History} · {Strings.BackgroundCollectionTitle}" : Strings.History;
        var heading = Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(end, zone));
        return ($"{title}\n{heading}\n{evidence.Text}", "");
    }

    private static Metric[] Metrics() =>
    [
        new(Strings.CPU, CaptureMetric.Cpu, ResourceTrendMetric.Cpu),
        new(Strings.Memory, CaptureMetric.Memory, ResourceTrendMetric.MemoryPercent),
        new(Strings.DetailCommittedLimit, CaptureMetric.CommitUtilizationPercent, ResourceTrendMetric.CommitUtilizationPercent),
        new(Strings.DetailPagingReads, CaptureMetric.PagingReadsPerSecond, ResourceTrendMetric.PagingReadsPerSecond,
            Strings.CaptureReadsPerSecond),
        new(Strings.Disk, CaptureMetric.PrimaryDisk, ResourceTrendMetric.PrimaryDiskActive),
        new($"{Strings.Disk} · {Strings.GaugeDetailsLatency}", CaptureMetric.PrimaryDiskLatency,
            ResourceTrendMetric.PrimaryDiskLatency, "ms"),
        new(Strings.DetailCpuTemperature, CaptureMetric.CpuTemperature, ResourceTrendMetric.CpuTemperature, "°C"),
        new(Strings.GPU, CaptureMetric.Gpu, ResourceTrendMetric.Gpu)
    ];

    internal static bool TryResolveCenter(string? input, DateTimeOffset now, TimeZoneInfo zone, out DateTimeOffset center)
    {
        center = default;
        if (!TryReadTime(input, out var date, out var clock, out var yesterday)) return false;
        var localDate = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime)
            .AddDays(yesterday ? -1 : 0);
        var wallTime = localDate.ToDateTime(clock);
        if (localDate == DateOnly.MinValue || localDate == DateOnly.MaxValue ||
            zone.IsInvalidTime(wallTime) || zone.IsAmbiguousTime(wallTime)) return false;
        center = new DateTimeOffset(wallTime, zone.GetUtcOffset(wallTime));
        return true;
    }

    private static HistoryEvidence? DescribeRecent(IReadOnlyList<MonitorSample> samples, DateTimeOffset start,
        DateTimeOffset center, DateTimeOffset end, Metric[] metrics, TimeZoneInfo zone, bool background = false)
    {
        var window = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp <= end)
            .OrderBy(sample => sample.Timestamp).ToArray();
        var observed = window.Where(sample => !sample.IsGap).ToArray();
        if (observed.Length == 0) return null;
        var lines = new List<string>();
        foreach (var metric in metrics)
        {
            var peak = IncidentTimeline.Peak(observed, metric.Recent);
            if (peak is null) continue;
            var values = observed.Select(sample => CaptureRules.Value(metric.Recent, sample))
                .OfType<double>().Where(double.IsFinite);
            var average = values.Average();
            var high = Format(metric, CaptureRules.Value(metric.Recent, peak)!.Value);
            var at = Stamp(peak.Timestamp, zone);
            lines.Add($"{metric.Label} · {Strings.Format(Strings.AiHistoryMetric, Format(metric, average), high)} ({at})");
            if (metric.Recent == CaptureMetric.Cpu && !background && !peak.ResourceOnly)
            {
                var apps = IncidentTimeline.ProcessReadings(peak, CaptureMetric.Cpu)
                    .Where(row => row.Value is > 0 and <= 100).Take(3).Select(row =>
                    {
                        var process = row.Process;
                        var name = string.IsNullOrWhiteSpace(process.AppName) ? process.Name : process.AppName;
                        return $"{AiSkillData.PublicName(name)} · {Strings.Format(Strings.PercentOneDecimal, row.Value)}";
                    }).ToArray();
                if (apps.Length > 0)
                {
                    lines.Add(Strings.Format(Strings.AiHistoryCpuApps, at));
                    lines.AddRange(apps);
                }
            }
        }

        if (lines.Count == 0) return null;
        var coverage = Strings.Format(Strings.AiHistoryCoverage, Stamp(observed[0].Timestamp, zone),
            Stamp(observed[^1].Timestamp, zone), observed.Length, window.Length - observed.Length);
        lines.Insert(0, coverage);
        var coversTime = observed.Any(sample => Math.Abs((sample.Timestamp - center).TotalSeconds) <= 3 &&
            metrics.Any(metric => CaptureRules.Value(metric.Recent, sample) is { } value && double.IsFinite(value)));
        return new(string.Join("\n", lines), coversTime, background);
    }

    private static HistoryEvidence? DescribeTrends(ResourceTrendArchive archive, DateTimeOffset start,
        DateTimeOffset? center, DateTimeOffset end, Metric[] metrics, TimeZoneInfo zone, bool background = false)
    {
        var buckets = archive.GetBuckets(end, end - start);
        var lines = new List<string>();
        var coversTime = false;
        foreach (var metric in metrics)
        {
            var values = buckets.Select(bucket => bucket.Values.GetValueOrDefault(metric.Archived))
                .OfType<ResourceTrendValue>().Where(value => value.Average is { } average && double.IsFinite(average))
                .ToArray();
            if (values.Length == 0 || values.Select(value => value.DeviceId).Distinct(StringComparer.Ordinal).Skip(1).Any())
                continue;
            var seconds = values.Sum(value => value.ObservedSeconds);
            var average = values.Sum(value => value.WeightedSum) / seconds;
            var peak = values.Max(value => value.Maximum);
            lines.Add($"{metric.Label} · {Strings.Format(Strings.AiHistoryMetric, Format(metric, average), Format(metric, peak))} " +
                      $"· {Strings.Format(Strings.ConnectionsTrafficCoverage, seconds)}");
            coversTime |= center is { } instant && buckets.Any(bucket => bucket.StartUtc <= instant &&
                bucket.StartUtc.AddMinutes(1) > instant &&
                bucket.Values.GetValueOrDefault(metric.Archived)?.Average is { } value && double.IsFinite(value));
        }

        if (lines.Count == 0) return null;
        var lastEnd = buckets[^1].StartUtc.AddMinutes(1);
        lines.Insert(0, Strings.Format(Strings.AiHistoryTrendCoverage, Stamp(buckets[0].StartUtc, zone),
            Stamp(lastEnd < end ? lastEnd : end, zone), buckets.Count));
        var recordedMinutes = buckets.Count(bucket => metrics.Any(metric =>
            bucket.Values.GetValueOrDefault(metric.Archived)?.Average is { } average && double.IsFinite(average)));
        return new(string.Join("\n", lines), coversTime, background, recordedMinutes);
    }

    private static string Stamp(DateTimeOffset value, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(value, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string Format(Metric metric, double value) => metric.Unit.Length == 0
        ? Strings.Format(Strings.PercentOneDecimal, value)
        : $"{value:0.0} {metric.Unit}";

    private sealed record Metric(string Label, CaptureMetric Recent, ResourceTrendMetric Archived, string Unit = "");
    private sealed record HistoryEvidence(string Text, bool CoversTime, bool Background, int RecordedMinutes = 0);
}
