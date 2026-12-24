using System.Diagnostics;
using System.Globalization;
using System.IO;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiHistorySkill
{
    internal const string AnswerGuidance =
        "Give a short summary of the recorded readings. Copy the recorded coverage bounds and peak times exactly. " +
        "State the requested window, and the recorded and missing durations when the reading lists them. " +
        "Report an average only when the reading labels one. " +
        "When the reading lists a change across periods or gaps, report them. " +
        "Discuss only the metric in the reading. " +
        "For each listed peak, report its time and value, and include leading processes when the snapshot lists them. " +
        "Rolling peaks list up to five separate spikes, highest first. A spike's span is the run of recorded minutes " +
        "at or above halfway between the window's median minute peak and that spike's peak, to the minute. " +
        "Report unavailable process readings and keep process I/O separate from activity on the selected disk. " +
        "Distinguish process activity from a cause. Do not add unrecorded events or infer missing readings.";

    private static readonly TimeSpan Radius = TimeSpan.FromMinutes(2);
    private const int SpikeLimit = 5;

    internal static bool TryReadTime(string? input, out DateOnly? date, out TimeOnly clock, out bool yesterday)
    {
        date = null;
        yesterday = false;
        clock = default;
        if (input is null) return false;
        // Models sometimes add seconds or use a space instead of T.
        if (DateTime.TryParseExact(input, ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dated))
        {
            date = DateOnly.FromDateTime(dated);
            clock = TimeOnly.FromDateTime(dated);
            return true;
        }

        yesterday = input.StartsWith("yesterday ", StringComparison.Ordinal);
        return TimeOnly.TryParseExact(yesterday ? input["yesterday ".Length..] : input, ["HH:mm", "HH:mm:ss"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out clock);
    }

    internal static async Task<(string? Context, string Status)> CaptureAsync(string? input, DateTimeOffset now,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends,
        CancellationToken token = default,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples = null,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends = null,
        int? lookbackMinutes = null, AiSkillMetric peakMetric = AiSkillMetric.Cpu,
        DateTimeOffset? intervalStart = null, DateTimeOffset? intervalEnd = null, Action<AiReplyChart>? addChart = null,
        Action<AiLead>? addLead = null)
    {
        token.ThrowIfCancellationRequested();
        if (intervalStart is { } first && intervalEnd is { } last && first < last)
            return await CaptureRollingPeaksAsync(first, last, zone, samples, trends, peakMetric,
                token, readBackgroundSamples, readBackgroundTrends, includeEnd: false, addChart: addChart, addLead: addLead).ConfigureAwait(false);
        if (lookbackMinutes is { } minutes)
            return await CaptureRollingPeaksAsync(now.AddMinutes(-minutes), now, zone, samples, trends, peakMetric,
                token, readBackgroundSamples, readBackgroundTrends, addChart: addChart, addLead: addLead).ConfigureAwait(false);
        if (!TryResolveCenter(input, now, zone, out var center)) return (null, Strings.AiHistoryTimeInvalid);
        if (center > now) return (null, Strings.AiHistoryNoReadings);
        var start = center - Radius;
        var requestedEnd = center + Radius;
        var end = requestedEnd <= now ? requestedEnd : now;
        if (peakMetric is not (AiSkillMetric.Cpu or AiSkillMetric.Memory or AiSkillMetric.Io or AiSkillMetric.SecondaryIo))
            return await CaptureRollingPeaksAsync(start, end, zone, samples, trends, peakMetric,
                token, readBackgroundSamples, readBackgroundTrends, addChart: addChart, addLead: addLead).ConfigureAwait(false);

        var metrics = Metrics();

        var heading = Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(requestedEnd, zone));
        var recent = DescribeRecent(samples, start, center, end, metrics, zone, chart: addChart is not null);
        if (recent is { CoversTime: true }) return FormatContext(recent, heading, addChart, addLead);
        var desktopTrends = DescribeTrends(trends, start, center, end, metrics, zone, chart: addChart is not null);
        if (desktopTrends is { CoversTime: true }) return FormatContext(desktopTrends, heading, addChart, addLead);

        var recorded = recent ?? desktopTrends;
        var status = Strings.AiHistoryNoReadings;
        recorded = await ReadBackgroundHistoryAsync().ConfigureAwait(false);
        if (recorded is { CoversTime: true }) return FormatContext(recorded, heading, addChart, addLead);
        token.ThrowIfCancellationRequested();
        return recorded is null ? (null, status) : FormatContext(recorded, heading, addChart, addLead);

        async Task<HistoryEvidence?> ReadBackgroundHistoryAsync()
        {
            try
            {
                if (readBackgroundSamples is not null && end > now.AddSeconds(-RecentResourceHistory.RetentionSeconds))
                {
                    var backgroundSamples = await readBackgroundSamples(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var backgroundRecent = DescribeRecent(backgroundSamples, start, center, end, metrics, zone,
                        background: true, chart: addChart is not null);
                    if (backgroundRecent is { CoversTime: true }) return backgroundRecent;
                    recorded ??= backgroundRecent;
                }

                if (readBackgroundTrends is not null)
                {
                    var archive = await readBackgroundTrends(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var backgroundTrends = DescribeTrends(archive, start, center, end, metrics, zone,
                        background: true, chart: addChart is not null);
                    if (backgroundTrends is { CoversTime: true }) return backgroundTrends;
                    recorded ??= backgroundTrends;
                }
            }
            catch (Exception error) when (AiText.IsHistoryReadFailure(error))
            {
                Trace.TraceWarning("Ask AI could not read background history: {0}", error.Message);
                status = Strings.AiHistoryBackgroundReadFailed;
            }
            return recorded;
        }
    }

    private static (string, string) FormatContext(HistoryEvidence evidence, string heading,
        Action<AiReplyChart>? addChart, Action<AiLead>? addLead)
    {
        if (evidence.Chart is { } chart) addChart?.Invoke(chart);
        if (evidence.Lead is { } lead) addLead?.Invoke(lead);
        var title = evidence.Background ? $"{Strings.History} · {Strings.BackgroundCollectionTitle}" : Strings.History;
        return ($"{title}\n{heading}\n{evidence.Text}", "");
    }

    private static async Task<(string? Context, string Status)> CaptureRollingPeaksAsync(
        DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples,
        ResourceTrendArchive trends, AiSkillMetric peakMetric, CancellationToken token,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends, bool includeEnd = true,
        Action<AiReplyChart>? addChart = null, Action<AiLead>? addLead = null)
    {
        if (peakMetric is AiSkillMetric.CpuTemperature or AiSkillMetric.GpuTemperature)
        {
            var temperature = peakMetric == AiSkillMetric.CpuTemperature
                ? ResourceTrendMetric.CpuTemperature : ResourceTrendMetric.GpuTemperature;
            return await AiTemperatureHistory.CaptureAsync(start, end, zone, samples, trends, temperature, token,
                readBackgroundSamples, readBackgroundTrends, includeEnd, addChart, addLead).ConfigureAwait(false);
        }

        var metric = PeakMetric(peakMetric);
        var peaks = new Dictionary<DateTimeOffset, RollingPeak>();
        var chartMetric = ChartMetric(metric);
        var chartRequested = addChart is not null && chartMetric is not null;
        var isDiskLatency = CaptureRules.IsDiskLatency(metric.Recent);
        var deviceChart = isDiskLatency || metric.Recent is CaptureMetric.Gpu or CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk;
        var coverage = new Dictionary<DateTimeOffset, ResourceTrendValue>();
        var hasDesktopChart = false;
        var hasBackgroundChart = false;
        AddSamples(samples, background: false);
        AddTrends(trends, background: false);
        var status = Strings.AiHistoryNoReadings;
        if (MissingSeconds() > 0.01 || peaks.Count == 0)
        {
            try
            {
                if (readBackgroundTrends is not null)
                    AddTrends(await readBackgroundTrends(token).ConfigureAwait(false), background: true);
                if (readBackgroundSamples is not null && (MissingSeconds() > 0.01 || peaks.Count == 0))
                    AddSamples(await readBackgroundSamples(token).ConfigureAwait(false), background: true);
            }
            catch (Exception error) when (AiText.IsHistoryReadFailure(error))
            {
                Trace.TraceWarning("Ask AI could not read background history: {0}", error.Message);
                status = Strings.AiHistoryBackgroundReadFailed;
            }
        }
        token.ThrowIfCancellationRequested();
        var coverageLine = FormatDurationCoverage(end - start, MissingSeconds());
        if (peaks.Count == 0)
            return (null,
                $"{Strings.History} · {metric.Label}\n\n{Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(end, zone))}" +
                $"\n\n{coverageLine}\n\n{status}");

        if (addChart is not null && chartMetric is { } plotted &&
            BuildTimelineChart(plotted, start, end, zone, coverage.Values.Sum(minute => minute.ObservedSeconds), hasDesktopChart, hasBackgroundChart,
                RollingChartPoints(peaks, deviceChart)) is { } chart)
            addChart(chart);
        // Readings from different devices do not share one average. A minute covering a device change has none.
        var seconds = coverage.Values.Sum(minute => minute.ObservedSeconds);
        double? average = seconds > 0 && coverage.Values.All(minute => minute.Average is not null) && coverage.Values.Select(minute => minute.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            ? coverage.Values.Sum(minute => minute.WeightedSum) / seconds : null;
        return (FormatRollingPeaks(peaks, start, end, zone, metric, average, coverageLine, addLead), "");

        void AddSamples(IReadOnlyList<MonitorSample> source, bool background)
        {
            var sampleCoverage = new ResourceTrendArchive();
            foreach (var sample in source)
            {
                if (sample.IsGap || !InRange(sample.Timestamp) ||
                    metric.Value(sample) is not { } value || !ValidValue(value))
                    continue;
                var device = metric.Recent switch
                {
                    CaptureMetric.Gpu or CaptureMetric.GpuThermalLimited => sample.Resources.GpuName,
                    CaptureMetric.Network => sample.Resources.NetworkName,
                    CaptureMetric.PrimaryDisk or CaptureMetric.PrimaryDiskLatency or CaptureMetric.PrimaryDiskTemperature => sample.Resources.DiskName,
                    CaptureMetric.SecondaryDisk or CaptureMetric.SecondaryDiskLatency or CaptureMetric.SecondaryDiskTemperature => sample.Resources.SecondaryDiskName,
                    _ => ""
                };
                Keep(RollingUsageArchive.CompletedMinuteEnd(sample.Timestamp),
                    new(value, sample.Timestamp, device, background ? null : sample, background,
                        ThermalMetrics.IsThermal(metric.Recent) ? ThermalMetrics.Identity(metric.Recent, sample.Resources) :
                        metric.Recent == CaptureMetric.Gpu ? sample.Resources.GpuId :
                        metric.Recent == CaptureMetric.Network ? sample.Resources.NetworkId : device));
                if (sample.Timestamp > start)
                    sampleCoverage.Add(metric.Recent == CaptureMetric.Cpu ? CpuOnly(sample, start) :
                        sample with
                        {
                            TotalCpuPercent = null,
                            IntervalSeconds = Math.Min(sample.IntervalSeconds, (sample.Timestamp - start).TotalSeconds),
                            Resources = CoverageResources(sample.Resources, metric.Recent)
                        });
            }
            foreach (var bucket in sampleCoverage.GetBuckets(end, end - start))
                if (bucket.Values.TryGetValue(metric.Archived, out var reading))
                    KeepCoverage(bucket.StartUtc, reading);
        }

        void AddTrends(ResourceTrendArchive archive, bool background)
        {
            foreach (var bucket in archive.GetBuckets(end, end - start))
            {
                if (!bucket.Values.TryGetValue(metric.Archived, out var reading) ||
                    reading.Average is null || !ValidValue(reading.Maximum)) continue;
                DateTimeOffset? at = reading.PeakUtcTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
                if (at is { } recordedAt ? !InRange(recordedAt) :
                    bucket.StartUtc < start || bucket.StartUtc.AddMinutes(1) > end) continue;
                if (bucket.StartUtc >= start && bucket.StartUtc.AddMinutes(1) <= end)
                    KeepCoverage(bucket.StartUtc, reading);
                var minute = at is { } knownTime ? RollingUsageArchive.CompletedMinuteEnd(knownTime) : bucket.StartUtc;
                Keep(minute, new(reading.Maximum, at, reading.DeviceLabel, null, background, reading.DeviceId, reading.IsBreak));
            }
        }

        // Minute archives report duration without its exact placement. Overlapping sources may describe the same samples.
        void KeepCoverage(DateTimeOffset minute, ResourceTrendValue reading)
        {
            if (!coverage.TryGetValue(minute, out var kept) || reading.ObservedSeconds > kept.ObservedSeconds)
                coverage[minute] = reading;
        }

        double MissingSeconds() => Math.Max(0, (end - start).TotalSeconds - coverage.Values.Sum(minute => minute.ObservedSeconds));

        void Keep(DateTimeOffset minute, RollingPeak candidate)
        {
            if (chartRequested)
            {
                hasDesktopChart |= !candidate.Background;
                hasBackgroundChart |= candidate.Background;
            }
            if (!peaks.TryGetValue(minute, out var previous) || candidate.Value > previous.Value ||
                candidate.Value == previous.Value && candidate.At is not null &&
                (previous.At is null || candidate.At > previous.At))
                peaks[minute] = candidate with { StartsSegment = candidate.StartsSegment || previous?.StartsSegment == true };
            else if (candidate.StartsSegment)
                peaks[minute] = previous with { StartsSegment = true };
        }

        bool InRange(DateTimeOffset time) => time >= start && (time < end || includeEnd && time == end);

        bool ValidValue(double value) => double.IsFinite(value) &&
            value >= 0 && (metric.Unit.Length > 0 || metric.Recent == CaptureMetric.CommitUtilizationPercent || value <= 100);
    }

    private static Metric PeakMetric(AiSkillMetric peakMetric) => peakMetric switch
    {
        AiSkillMetric.Memory => new Metric(Strings.Memory, CaptureMetric.Memory, ResourceTrendMetric.MemoryPercent),
        AiSkillMetric.Gpu => new Metric(Strings.AiReadingsGpuEngine, CaptureMetric.Gpu, ResourceTrendMetric.Gpu),
        AiSkillMetric.Io => new Metric(Strings.Disk, CaptureMetric.PrimaryDisk, ResourceTrendMetric.PrimaryDiskActive),
        AiSkillMetric.SecondaryIo => new Metric(Strings.FlightRecorderTrendSecondaryDisk, CaptureMetric.SecondaryDisk,
            ResourceTrendMetric.SecondaryDiskActive),
        AiSkillMetric.DiskLatency => new Metric($"{Strings.FlightRecorderTrendPrimaryDisk} · {Strings.DetailAverageResponse}",
            CaptureMetric.PrimaryDiskLatency, ResourceTrendMetric.PrimaryDiskLatency, "ms"),
        AiSkillMetric.SecondaryDiskLatency => new Metric($"{Strings.FlightRecorderTrendSecondaryDisk} · {Strings.DetailAverageResponse}",
            CaptureMetric.SecondaryDiskLatency, ResourceTrendMetric.SecondaryDiskLatency, "ms"),
        AiSkillMetric.Paging => new Metric(Strings.DetailPagingReads, CaptureMetric.PagingReadsPerSecond,
            ResourceTrendMetric.PagingReadsPerSecond, Strings.CaptureReadsPerSecond),
        AiSkillMetric.Commit => new Metric(Strings.DetailCommittedLimit, CaptureMetric.CommitUtilizationPercent,
            ResourceTrendMetric.CommitUtilizationPercent),
        AiSkillMetric.PrimaryDiskTemperature => new Metric(
            CaptureReportText.MetricName(CaptureMetric.PrimaryDiskTemperature, new()), CaptureMetric.PrimaryDiskTemperature,
            ResourceTrendMetric.PrimaryDiskTemperature, "°C"),
        AiSkillMetric.SecondaryDiskTemperature => new Metric(
            CaptureReportText.MetricName(CaptureMetric.SecondaryDiskTemperature, new()), CaptureMetric.SecondaryDiskTemperature,
            ResourceTrendMetric.SecondaryDiskTemperature, "°C"),
        AiSkillMetric.CpuPerformanceLimited => new Metric(
            CaptureReportText.MetricName(CaptureMetric.CpuPerformanceLimited, new()), CaptureMetric.CpuPerformanceLimited,
            ResourceTrendMetric.CpuPerformanceLimited),
        AiSkillMetric.GpuThermalLimited => new Metric(
            CaptureReportText.MetricName(CaptureMetric.GpuThermalLimited, new()), CaptureMetric.GpuThermalLimited,
            ResourceTrendMetric.GpuThermalLimited),
        AiSkillMetric.NetworkReceive => new Metric(Strings.FlightRecorderTrendReceive, CaptureMetric.Network,
            ResourceTrendMetric.Receive, ByteRate),
        AiSkillMetric.NetworkSend => new Metric(Strings.FlightRecorderTrendSend, CaptureMetric.Network,
            ResourceTrendMetric.Send, ByteRate),
        AiSkillMetric.DiskRead => new Metric($"{Strings.FlightRecorderTrendPrimaryDisk} · {Strings.DetailRead}", CaptureMetric.PrimaryDisk,
            ResourceTrendMetric.PrimaryDiskRead, ByteRate),
        AiSkillMetric.DiskWrite => new Metric($"{Strings.FlightRecorderTrendPrimaryDisk} · {Strings.DetailWrite}", CaptureMetric.PrimaryDisk,
            ResourceTrendMetric.PrimaryDiskWrite, ByteRate),
        AiSkillMetric.SecondaryDiskRead => new Metric($"{Strings.FlightRecorderTrendSecondaryDisk} · {Strings.DetailRead}", CaptureMetric.SecondaryDisk,
            ResourceTrendMetric.SecondaryDiskRead, ByteRate),
        AiSkillMetric.SecondaryDiskWrite => new Metric($"{Strings.FlightRecorderTrendSecondaryDisk} · {Strings.DetailWrite}", CaptureMetric.SecondaryDisk,
            ResourceTrendMetric.SecondaryDiskWrite, ByteRate),
        _ => new Metric(Strings.CPU, CaptureMetric.Cpu, ResourceTrendMetric.Cpu)
    };

    private static AiChartMetric? ChartMetric(Metric metric) => metric.Unit == ByteRate ? null : metric.Recent switch
    {
        CaptureMetric.Cpu => AiChartMetric.CpuHistory,
        CaptureMetric.PrimaryDiskLatency => AiChartMetric.PrimaryDiskLatency,
        CaptureMetric.SecondaryDiskLatency => AiChartMetric.SecondaryDiskLatency,
        CaptureMetric.PagingReadsPerSecond => AiChartMetric.PagingReads,
        CaptureMetric.CommitUtilizationPercent => AiChartMetric.CommitUtilization,
        CaptureMetric.Gpu => AiChartMetric.GpuUtilization,
        CaptureMetric.PrimaryDisk => AiChartMetric.PrimaryDiskActivity,
        CaptureMetric.SecondaryDisk => AiChartMetric.SecondaryDiskActivity,
        _ => null
    };

    private static ResourceSample CoverageResources(ResourceSample resources, CaptureMetric metric) => metric switch
    {
        CaptureMetric.Memory => new() { TotalMemoryBytes = resources.TotalMemoryBytes, UsedMemoryBytes = resources.UsedMemoryBytes },
        CaptureMetric.Gpu => new() { GpuId = resources.GpuId, GpuName = resources.GpuName, GpuPercent = resources.GpuPercent },
        CaptureMetric.PrimaryDisk => new()
        {
            DiskName = resources.DiskName, DiskActivePercent = resources.DiskActivePercent,
            DiskReadBytesPerSecond = resources.DiskReadBytesPerSecond, DiskWriteBytesPerSecond = resources.DiskWriteBytesPerSecond
        },
        CaptureMetric.PrimaryDiskLatency => new() { DiskName = resources.DiskName, DiskResponseSeconds = resources.DiskResponseSeconds },
        CaptureMetric.SecondaryDisk => new()
        {
            SecondaryDiskName = resources.SecondaryDiskName, SecondaryDiskActivePercent = resources.SecondaryDiskActivePercent,
            SecondaryDiskReadBytesPerSecond = resources.SecondaryDiskReadBytesPerSecond,
            SecondaryDiskWriteBytesPerSecond = resources.SecondaryDiskWriteBytesPerSecond
        },
        CaptureMetric.SecondaryDiskLatency => new()
        {
            SecondaryDiskName = resources.SecondaryDiskName, SecondaryDiskResponseSeconds = resources.SecondaryDiskResponseSeconds
        },
        CaptureMetric.PagingReadsPerSecond => new() { PagingReadsPerSecond = resources.PagingReadsPerSecond },
        CaptureMetric.Network => new()
        {
            NetworkId = resources.NetworkId, NetworkName = resources.NetworkName,
            ReceiveBytesPerSecond = resources.ReceiveBytesPerSecond, SendBytesPerSecond = resources.SendBytesPerSecond
        },
        CaptureMetric.CommitUtilizationPercent => new()
        {
            CommittedBytes = resources.CommittedBytes, CommitLimitBytes = resources.CommitLimitBytes
        },
        _ when ThermalMetrics.IsThermal(metric) => resources,
        _ => new()
    };

    private static IEnumerable<AiChartPoint> RollingChartPoints(Dictionary<DateTimeOffset, RollingPeak> peaks, bool deviceChart)
    {
        string? previousDevice = null;
        foreach (var (minute, peak) in peaks.OrderBy(pair => pair.Key))
        {
            var label = deviceChart && peak.Device.Length > 0 ? AiSkillData.PublicName(peak.Device) : null;
            var device = deviceChart ? peak.DeviceId : null;
            yield return new(peak.Value, minute, label, StartsSegment: peak.StartsSegment ||
                !string.Equals(previousDevice, device, StringComparison.OrdinalIgnoreCase));
            previousDevice = device;
        }
    }

    private static string FormatRollingPeaks(Dictionary<DateTimeOffset, RollingPeak> peaks, DateTimeOffset start,
        DateTimeOffset end, TimeZoneInfo zone, Metric metric, double? average, string? coverage, Action<AiLead>? addLead)
    {
        var first = peaks.Keys.Min();
        var last = peaks.Keys.Max().AddMinutes(1);
        var title = peaks.Values.Any(peak => peak.Background) ? $"{Strings.History} · {Strings.BackgroundCollectionTitle}" : Strings.History;
        var lines = new List<string>
        {
            title,
            Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(end, zone)),
            Strings.Format(Strings.AiHistoryTrendCoverage, Stamp(first > start ? first : start, zone),
                Stamp(last < end ? last : end, zone), peaks.Count)
        };
        if (coverage is not null) lines.Add(coverage);
        if (metric.Recent is CaptureMetric.CpuPerformanceLimited or CaptureMetric.GpuThermalLimited)
        {
            var peak = peaks.MaxBy(pair => pair.Value.Value);
            lines.Add($"{metric.Label} · {CaptureReportText.Value(metric.Recent, peak.Value.Value)} " +
                $"({Stamp(peak.Value.At ?? peak.Key, zone)})");
            if (peak.Value.Value > 0) addLead?.Invoke(new(peak.Value.At ?? peak.Key, metric.Recent, null));
            return string.Join("\n", lines);
        }
        if (metric.Recent is CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk || CaptureRules.IsDiskLatency(metric.Recent))
            lines.Add(Strings.ReadWriteIOIncludesFileNetworkAndDeviceOperations);
        // Without a labelled average, models present one of the peaks as the average.
        if (average is { } mean)
            lines.Add($"{metric.Label} · {Strings.Format(Strings.AiHistoryMetric, Format(metric, mean), Format(metric, peaks.Values.Max(peak => peak.Value)))}");
        AiLead? lead = null;
        foreach (var spike in Spikes(peaks))
        {
            var (minute, peak) = (spike.Top, peaks[spike.Top]);
            var at = peak.At is { } timestamp
                ? Stamp(timestamp, zone)
                : $"{Stamp(minute, zone)} – {Stamp(minute.AddMinutes(1), zone)}";
            var device = string.IsNullOrWhiteSpace(peak.Device) ? "" : $" · {AiSkillData.PublicName(peak.Device)}";
            lines.Add($"{metric.Label}{device} · {Strings.Format(Strings.GaugePeakValue, Format(metric, peak.Value))} ({at})");
            var spikeEnd = spike.Last.AddMinutes(1);
            lines.Add(Strings.Format(Strings.AiHistorySpikeSpan, Stamp(spike.First, zone), Stamp(spikeEnd, zone),
                UsageText.Duration(spikeEnd - spike.First), Format(metric, spike.Threshold)));
            var leader = metric.Recent is CaptureMetric.Cpu or CaptureMetric.Memory or CaptureMetric.Gpu or CaptureMetric.PrimaryDisk
                    or CaptureMetric.SecondaryDisk ||
                CaptureRules.IsDiskLatency(metric.Recent)
                ? AddPeakProcesses(lines, peak.Sample, metric.Recent, at, showMissing: true) : null;
            lead ??= new(peak.At ?? minute, metric.Recent, leader);
        }
        if (lead is not null) addLead?.Invoke(lead);
        return string.Join("\n", lines);
    }

    /// <summary>Separate spikes, highest first. Each grows from a local peak through adjacent minutes at or above
    /// halfway between the median minute peak and its own peak, so a slow shoulder is not reported as another spike.</summary>
    private static List<(DateTimeOffset Top, DateTimeOffset First, DateTimeOffset Last, double Threshold)> Spikes(
        Dictionary<DateTimeOffset, RollingPeak> peaks)
    {
        var ordered = peaks.OrderBy(entry => entry.Key).ToArray();
        var sorted = ordered.Select(entry => entry.Value.Value).Order().ToArray();
        var median = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2]
            : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        bool Joined(int left, int right) => ordered[right].Key - ordered[left].Key == TimeSpan.FromMinutes(1) &&
            !ordered[right].Value.StartsSegment &&
            string.Equals(ordered[left].Value.DeviceId, ordered[right].Value.DeviceId, StringComparison.OrdinalIgnoreCase);
        double Value(int index) => ordered[index].Value.Value;

        var claimed = new bool[ordered.Length];
        var spikes = new List<(DateTimeOffset, DateTimeOffset, DateTimeOffset, double)>();
        foreach (var top in Enumerable.Range(0, ordered.Length)
                     .OrderByDescending(Value).ThenByDescending(index => ordered[index].Key))
        {
            if (spikes.Count == SpikeLimit) break;
            if (claimed[top] || top > 0 && Joined(top - 1, top) && Value(top - 1) > Value(top) ||
                top + 1 < ordered.Length && Joined(top, top + 1) && Value(top + 1) > Value(top))
                continue;
            var threshold = median + (Value(top) - median) / 2;
            var first = top;
            while (first > 0 && !claimed[first - 1] && Joined(first - 1, first) && Value(first - 1) >= threshold) first--;
            var last = top;
            while (last + 1 < ordered.Length && !claimed[last + 1] && Joined(last, last + 1) && Value(last + 1) >= threshold) last++;
            for (var index = first; index <= last; index++) claimed[index] = true;
            spikes.Add((ordered[top].Key, ordered[first].Key, ordered[last].Key, threshold));
        }
        return spikes;
    }

    internal static string FormatDurationCoverage(TimeSpan window, double missingSeconds) =>
        Strings.Format(Strings.AiHistoryDurationCoverage, UsageText.Duration(window - TimeSpan.FromSeconds(missingSeconds)),
            UsageText.Duration(TimeSpan.FromSeconds(missingSeconds)));

    internal static async Task<(string? Context, string Status)> CaptureLastDayAsync(DateTimeOffset now,
        TimeZoneInfo zone, IReadOnlyList<MonitorSample> samples, ResourceTrendArchive trends, CancellationToken token,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends = null, Action<AiReplyChart>? addChart = null,
        Action<AiLead>? addLead = null)
    {
        token.ThrowIfCancellationRequested();
        var end = RollingUsageArchive.CompletedMinuteEnd(now);
        var start = end.AddHours(-24);
        var metrics = Metrics();
        var buckets = trends.GetBuckets(end, end - start);
        var hasDesktopTrends = buckets.Count > 0;
        var usedBackground = false;
        var status = Strings.AiHistoryNoReadings;
        if (readBackgroundTrends is not null)
        {
            try
            {
                var archive = await readBackgroundTrends(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                buckets = SupplementTrendBuckets(buckets, archive.GetBuckets(end, end - start), metrics, ref usedBackground);
            }
            catch (Exception error) when (AiText.IsHistoryReadFailure(error))
            {
                Trace.TraceWarning("Ask AI could not read background history: {0}", error.Message);
                status = Strings.AiHistoryBackgroundReadFailed;
            }
        }

        token.ThrowIfCancellationRequested();
        var evidence = DescribeTrends(buckets, start, null, end, metrics, zone, usedBackground,
                           chart: addChart is not null, mixed: usedBackground && hasDesktopTrends) ??
                       DescribeRecent(samples, start, end, end, metrics, zone, chart: addChart is not null);
        if (evidence is null) return (null, status);
        return FormatContext(evidence, Strings.Format(Strings.AiHistoryWindow, Stamp(start, zone), Stamp(end, zone)),
            addChart, addLead);
    }

    private static IReadOnlyList<ResourceTrendBucket> SupplementTrendBuckets(IReadOnlyList<ResourceTrendBucket> buckets,
        IReadOnlyList<ResourceTrendBucket> background, Metric[] metrics, ref bool usedBackground)
    {
        var merged = buckets.ToDictionary(bucket => bucket.StartUtc);
        foreach (var bucket in background)
        {
            var values = merged.GetValueOrDefault(bucket.StartUtc)?.Values.ToDictionary() ?? [];
            foreach (var metric in metrics)
            {
                if (values.GetValueOrDefault(metric.Archived)?.Average is not null ||
                    bucket.Values.GetValueOrDefault(metric.Archived) is not { Average: not null } value)
                    continue;
                values[metric.Archived] = value;
                usedBackground = true;
            }
            if (values.Count > 0) merged[bucket.StartUtc] = new(bucket.StartUtc, values);
        }
        return usedBackground ? merged.Values.OrderBy(bucket => bucket.StartUtc).ToArray() : buckets;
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
        new(Strings.FlightRecorderTrendSecondaryDisk, CaptureMetric.SecondaryDisk, ResourceTrendMetric.SecondaryDiskActive),
        new(Strings.DetailCpuTemperature, CaptureMetric.CpuTemperature, ResourceTrendMetric.CpuTemperature, "°C"),
        new($"{Strings.GPU} · {Strings.DetailTemperature}", CaptureMetric.GpuTemperature, ResourceTrendMetric.GpuTemperature, "°C"),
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
        DateTimeOffset center, DateTimeOffset end, Metric[] metrics, TimeZoneInfo zone, bool background = false,
        bool chart = false)
    {
        var window = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp <= end)
            .OrderBy(sample => sample.Timestamp).ToArray();
        var observed = window.Where(sample => !sample.IsGap).ToArray();
        if (observed.Length == 0) return null;
        var lines = new List<string>();
        AiLead? lead = null;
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
            var leader = metric.Recent == CaptureMetric.Cpu && !background
                ? AddPeakProcesses(lines, peak, CaptureMetric.Cpu, at) : null;
            lead ??= new(peak.Timestamp, metric.Recent, leader);
        }

        if (lines.Count == 0) return null;
        var coverage = Strings.Format(Strings.AiHistoryCoverage, Stamp(observed[0].Timestamp, zone),
            Stamp(observed[^1].Timestamp, zone), observed.Length, window.Length - observed.Length);
        lines.Insert(0, coverage);
        var coversTime = observed.Any(sample => Math.Abs((sample.Timestamp - center).TotalSeconds) <= 3 &&
            metrics.Any(metric => CaptureRules.Value(metric.Recent, sample) is { } value && double.IsFinite(value)));
        var cpuChart = chart ? ChartRecentCpu(observed, start, end, zone, background) : null;
        return new(string.Join("\n", lines), coversTime, background, cpuChart, lead);
    }

    private static string? AddPeakProcesses(List<string> lines, MonitorSample? peak, CaptureMetric metric,
        string at, bool showMissing = false)
    {
        var leaders = peak is not { ResourceOnly: false } ? [] : IncidentTimeline.ProcessReadings(peak, metric)
            .Where(row => row.Value is > 0 and < double.PositiveInfinity &&
                (metric is not (CaptureMetric.Cpu or CaptureMetric.Gpu) || row.Value <= 100) &&
                (metric != CaptureMetric.Gpu || peak.Resources.GpuId.Length == 0 || row.Process.GpuId == peak.Resources.GpuId))
            .Take(3).ToArray();
        var apps = leaders.Select(row =>
            {
                var process = row.Process;
                var name = AiSkillData.ProcessName(process);
                var reading = metric switch
                {
                    CaptureMetric.Memory => UsageText.Bytes(row.Value!.Value),
                    CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.PrimaryDiskLatency
                        or CaptureMetric.SecondaryDiskLatency =>
                        UsageText.Bytes(row.Value!.Value) + "/s",
                    _ => Strings.Format(Strings.PercentOneDecimal, row.Value)
                };
                return $"{AiSkillData.PublicName(name)} · {reading}";
            }).ToArray();
        if (apps.Length == 0 && !showMissing) return null;
        var heading = metric == CaptureMetric.Cpu ? Strings.Format(Strings.AiHistoryCpuApps, at) : $"{Strings.ProcessesTab} · {at}";
        // On its own line, models read past "Unavailable" and credit a later spike's process.
        lines.Add(apps.Length == 0 ? $"{heading} · {Strings.Unavailable}" : heading);
        lines.AddRange(apps);
        return leaders.Length > 0 ? leaders[0].Process.Name : null;
    }

    internal static string? DescribeSlowdownTrends(ResourceTrendArchive archive, DateTimeOffset start,
        DateTimeOffset end, TimeZoneInfo zone, Action<AiLead>? addLead = null)
    {
        var buckets = archive.GetBuckets(end, end - start)
            .Where(bucket => bucket.StartUtc >= start && bucket.StartUtc.AddMinutes(1) <= end).ToArray();
        var evidence = DescribeTrends(buckets, start, null, end, Metrics(), zone, background: false);
        if (evidence?.Lead is { } lead) addLead?.Invoke(lead);
        return evidence?.Text;
    }

    private static HistoryEvidence? DescribeTrends(ResourceTrendArchive archive, DateTimeOffset start,
        DateTimeOffset? center, DateTimeOffset end, Metric[] metrics, TimeZoneInfo zone, bool background = false,
        bool chart = false) =>
        DescribeTrends(archive.GetBuckets(end, end - start), start, center, end, metrics, zone, background, chart);

    private static HistoryEvidence? DescribeTrends(IReadOnlyList<ResourceTrendBucket> buckets,
        DateTimeOffset start, DateTimeOffset? center, DateTimeOffset end, Metric[] metrics, TimeZoneInfo zone,
        bool background, bool chart = false, bool mixed = false)
    {
        var lines = new List<string>();
        var coversTime = false;
        AiLead? lead = null;
        foreach (var metric in metrics)
        {
            var values = buckets.Select(bucket => bucket.Values.GetValueOrDefault(metric.Archived))
                .OfType<ResourceTrendValue>().Where(value => value.Average is { } average && double.IsFinite(average))
                .ToArray();
            if (values.Length == 0 || values.Select(value => value.DeviceId).Distinct(StringComparer.Ordinal).Skip(1).Any())
                continue;
            var seconds = values.Sum(value => value.ObservedSeconds);
            var average = values.Sum(value => value.WeightedSum) / seconds;
            var highest = values.MaxBy(value => value.Maximum)!;
            var peak = highest.Maximum;
            if (highest.PeakUtcTicks is { } ticks) lead ??= new(new DateTimeOffset(ticks, TimeSpan.Zero), metric.Recent, null);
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
        var cpuChart = chart ? ChartTrendCpu(buckets, start, end, zone, !background || mixed, background) : null;
        return new(string.Join("\n", lines), coversTime, background, cpuChart, lead);
    }

    private static MonitorSample CpuOnly(MonitorSample sample, DateTimeOffset start) => sample with
    {
        IntervalSeconds = Math.Min(sample.IntervalSeconds, (sample.Timestamp - start).TotalSeconds),
        Resources = new ResourceSample()
    };

    private static AiReplyChart? ChartRecentCpu(MonitorSample[] samples, DateTimeOffset start,
        DateTimeOffset end, TimeZoneInfo zone, bool background)
    {
        if (end <= start) return null;
        var archive = new ResourceTrendArchive();
        var peaks = samples.Where(sample => sample.TotalCpuPercent is >= 0 and <= 100)
            .GroupBy(sample => RollingUsageArchive.CompletedMinuteEnd(sample.Timestamp)).ToArray();
        foreach (var sample in samples)
            if (sample.Timestamp > start && sample.TotalCpuPercent is >= 0 and <= 100)
                archive.Add(CpuOnly(sample, start));
        var seconds = archive.GetBuckets(end, end - start)
            .Sum(bucket => bucket.Values.GetValueOrDefault(ResourceTrendMetric.Cpu)?.ObservedSeconds ?? 0);
        return BuildCpuChart(start, end, zone, seconds, !background, background,
            peaks.Select(minute => (minute.Key, minute.Max(sample => sample.TotalCpuPercent!.Value))));
    }

    private static AiReplyChart? ChartTrendCpu(IReadOnlyList<ResourceTrendBucket> buckets, DateTimeOffset start,
        DateTimeOffset end, TimeZoneInfo zone, bool desktop, bool background)
    {
        var readings = buckets.Select(bucket => (bucket.StartUtc, Cpu: bucket.Values.GetValueOrDefault(ResourceTrendMetric.Cpu)))
            .Where(reading => reading.Cpu is { Average: not null })
            .Select(reading => (reading.StartUtc, Cpu: reading.Cpu!)).ToArray();
        var seconds = readings.Sum(reading => Math.Max(0, reading.Cpu.ObservedSeconds -
            Math.Max(0, (start - reading.StartUtc).TotalSeconds) -
            Math.Max(0, (reading.StartUtc.AddMinutes(1) - end).TotalSeconds)));
        return BuildCpuChart(start, end, zone, seconds, desktop, background,
            readings.Where(reading => reading.Cpu.PeakUtcTicks is { } ticks
                ? ticks >= start.UtcTicks && ticks <= end.UtcTicks
                : reading.StartUtc >= start && reading.StartUtc.AddMinutes(1) <= end)
            .Select(reading => (reading.StartUtc, reading.Cpu.Maximum)));
    }

    private static AiReplyChart? BuildCpuChart(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone,
        double seconds, bool desktop, bool background, IEnumerable<(DateTimeOffset Minute, double Peak)> readings) =>
        BuildTimelineChart(AiChartMetric.CpuHistory, start, end, zone, seconds, desktop, background,
            readings.Select(reading => new AiChartPoint(reading.Peak, reading.Minute)));

    internal static AiReplyChart? BuildTimelineChart(AiChartMetric metric, DateTimeOffset start, DateTimeOffset end,
        TimeZoneInfo zone, double seconds, bool desktop, bool background, IEnumerable<AiChartPoint> readings)
    {
        var source = desktop && background ? $"{Strings.BackgroundCollectionDesktop} · {Strings.BackgroundCollectionTitle}" :
            background ? Strings.BackgroundCollectionTitle : Strings.BackgroundCollectionDesktop;
        var localStart = TimeZoneInfo.ConvertTime(start, zone);
        var localEnd = TimeZoneInfo.ConvertTime(end, zone);
        var sameDay = localStart.Date == localEnd.Date && localStart.Offset == localEnd.Offset;
        var first = sameDay ? localStart.ToString("g") : Stamp(start, zone);
        var last = sameDay ? localEnd.ToString("t") : Stamp(end, zone);
        var coverage = $"{source}\n{Strings.Format(Strings.AiHistoryWindow, first, last)}\n" +
            FormatDurationCoverage(end - start, Math.Max(0, (end - start).TotalSeconds - seconds));
        return AiReplyChart.Timeline(metric, start, end, coverage, readings);
    }

    internal static string Stamp(DateTimeOffset value, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(value, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string Format(Metric metric, double value) => metric.Unit.Length == 0
        ? Strings.Format(Strings.PercentOneDecimal, value)
        : metric.Unit == ByteRate ? UsageText.Bytes(value) + "/s"
        : $"{value:0.0} {metric.Unit}";

    private const string ByteRate = "B/s";

    private sealed record Metric(string Label, CaptureMetric Recent, ResourceTrendMetric Archived, string Unit = "")
    {
        // Network and disk throughput report each direction in bytes, as the trend archive does, not the capture metric's unit.
        internal double? Value(MonitorSample sample) => Archived switch
        {
            ResourceTrendMetric.Receive => sample.Resources.ReceiveBytesPerSecond,
            ResourceTrendMetric.Send => sample.Resources.SendBytesPerSecond,
            ResourceTrendMetric.PrimaryDiskRead => sample.Resources.DiskReadBytesPerSecond,
            ResourceTrendMetric.PrimaryDiskWrite => sample.Resources.DiskWriteBytesPerSecond,
            ResourceTrendMetric.SecondaryDiskRead => sample.Resources.SecondaryDiskReadBytesPerSecond,
            ResourceTrendMetric.SecondaryDiskWrite => sample.Resources.SecondaryDiskWriteBytesPerSecond,
            _ => CaptureRules.Value(Recent, sample)
        };
    }
    private sealed record RollingPeak(double Value, DateTimeOffset? At, string Device, MonitorSample? Sample, bool Background,
        string DeviceId, bool StartsSegment = false);
    private sealed record HistoryEvidence(string Text, bool CoversTime, bool Background, AiReplyChart? Chart,
        AiLead? Lead);
}
