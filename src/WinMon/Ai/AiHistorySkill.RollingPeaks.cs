using MonCore.Monitoring;

namespace WinMon.Ai;

internal static partial class AiHistorySkill
{
    /// <summary>Merges samples and minute archives into one peak and one coverage reading for each minute.</summary>
    private sealed class RollingPeaks(Metric metric, DateTimeOffset start, DateTimeOffset end, bool includeEnd)
    {
        private readonly Dictionary<DateTimeOffset, ResourceTrendValue> _coverage = [];

        internal Dictionary<DateTimeOffset, RollingPeak> Peaks { get; } = [];
        internal bool HasDesktop { get; private set; }
        internal bool HasBackground { get; private set; }
        internal double ObservedSeconds => _coverage.Values.Sum(minute => minute.ObservedSeconds);
        internal double MissingSeconds => Math.Max(0, (end - start).TotalSeconds - ObservedSeconds);
        internal bool Incomplete => MissingSeconds > 0.01 || Peaks.Count == 0;

        /// <summary>Readings from different devices do not share one average. A minute covering a device change has none.</summary>
        internal double? Average
        {
            get
            {
                var seconds = ObservedSeconds;
                return seconds > 0 && _coverage.Values.All(minute => minute.Average is not null) &&
                       _coverage.Values.Select(minute => minute.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                    ? _coverage.Values.Sum(minute => minute.WeightedSum) / seconds : null;
            }
        }

        internal void Add(IReadOnlyList<MonitorSample> source, bool background)
        {
            var sampleCoverage = new ResourceTrendArchive();
            foreach (var sample in source)
            {
                if (sample.IsGap || !InRange(sample.Timestamp) ||
                    metric.Value(sample) is not { } value || !ValidValue(value))
                    continue;
                Keep(RollingUsageArchive.CompletedMinuteEnd(sample.Timestamp),
                    new(value, sample.Timestamp, DeviceName(sample.Resources), background ? null : sample, background,
                        DeviceId(sample.Resources)));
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

        internal void Add(ResourceTrendArchive archive, bool background)
        {
            foreach (var bucket in archive.GetBuckets(end, end - start))
            {
                if (!bucket.Values.TryGetValue(metric.Archived, out var reading) ||
                    reading.Average is null || !ValidValue(reading.Maximum)) continue;
                DateTimeOffset? at = reading.PeakUtcTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
                var wholeMinute = bucket.StartUtc >= start && bucket.StartUtc.AddMinutes(1) <= end;
                if (at is { } recordedAt ? !InRange(recordedAt) : !wholeMinute) continue;
                if (wholeMinute) KeepCoverage(bucket.StartUtc, reading);
                var minute = at is { } knownTime ? RollingUsageArchive.CompletedMinuteEnd(knownTime) : bucket.StartUtc;
                Keep(minute, new(reading.Maximum, at, reading.DeviceLabel, null, background, reading.DeviceId, reading.IsBreak));
            }
        }

        // Minute archives report duration without its exact placement. Overlapping sources may describe the same samples.
        private void KeepCoverage(DateTimeOffset minute, ResourceTrendValue reading)
        {
            if (!_coverage.TryGetValue(minute, out var kept) || reading.ObservedSeconds > kept.ObservedSeconds)
                _coverage[minute] = reading;
        }

        private void Keep(DateTimeOffset minute, RollingPeak candidate)
        {
            HasDesktop |= !candidate.Background;
            HasBackground |= candidate.Background;
            if (!Peaks.TryGetValue(minute, out var previous) || candidate.Value > previous.Value ||
                candidate.Value == previous.Value && candidate.At is not null &&
                (previous.At is null || candidate.At > previous.At))
                Peaks[minute] = candidate with { StartsSegment = candidate.StartsSegment || previous?.StartsSegment == true };
            else if (candidate.StartsSegment)
                Peaks[minute] = previous with { StartsSegment = true };
        }

        private string DeviceName(ResourceSample resources) => metric.Recent switch
        {
            CaptureMetric.Gpu or CaptureMetric.GpuThermalLimited => resources.GpuName,
            CaptureMetric.Network => resources.NetworkName,
            CaptureMetric.PrimaryDisk or CaptureMetric.PrimaryDiskLatency or CaptureMetric.PrimaryDiskTemperature => resources.DiskName,
            CaptureMetric.SecondaryDisk or CaptureMetric.SecondaryDiskLatency or CaptureMetric.SecondaryDiskTemperature => resources.SecondaryDiskName,
            _ => ""
        };

        private string DeviceId(ResourceSample resources) => metric.Recent switch
        {
            var recent when ThermalMetrics.IsThermal(recent) => ThermalMetrics.Identity(recent, resources),
            CaptureMetric.Gpu => resources.GpuId,
            CaptureMetric.Network => resources.NetworkId,
            _ => DeviceName(resources)
        };

        private bool InRange(DateTimeOffset time) => time >= start && (time < end || includeEnd && time == end);

        private bool ValidValue(double value) => double.IsFinite(value) &&
            value >= 0 && (metric.Unit.Length > 0 || metric.Recent == CaptureMetric.CommitUtilizationPercent || value <= 100);
    }
}
