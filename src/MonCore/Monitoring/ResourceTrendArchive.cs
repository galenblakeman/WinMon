using System.Diagnostics;
using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Metrics retained as minute averages and observed peaks for the longer resource trend.</summary>
public enum ResourceTrendMetric
{
    Cpu,
    MemoryBytes,
    MemoryPercent,
    PrimaryDiskActive,
    PrimaryDiskRead,
    PrimaryDiskWrite,
    SecondaryDiskActive,
    SecondaryDiskRead,
    SecondaryDiskWrite,
    Receive,
    Send,
    Gpu,
    CpuTemperature,
    GpuTemperature,
    PrimaryDiskTemperature,
    SecondaryDiskTemperature,
    CpuPerformanceLimited,
    GpuThermalLimited,
    PrimaryDiskLatency,
    SecondaryDiskLatency,
    CommitUtilizationPercent,
    PagingReadsPerSecond,
    CpuFanRpm
}

/// <summary>Why a minute cannot be connected to the preceding resource trend point.</summary>
public enum ResourceTrendBreak
{
    None,
    ResourceChanged,
    ClockChanged,
    CollectionRestart
}

/// <summary>One weighted value in a UTC minute bucket. An ambiguous value must not be plotted.</summary>
public sealed record ResourceTrendValue(
    double WeightedSum,
    double ObservedSeconds,
    double Minimum,
    double Maximum,
    string Device,
    ResourceTrendBreak Break)
{
    public string DeviceId { get; init; } = "";
    public string DeviceLabel { get; init; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? PeakUtcTicks { get; init; }

    [JsonIgnore]
    public double? Average => Break is not (ResourceTrendBreak.ResourceChanged or ResourceTrendBreak.ClockChanged) &&
                              ObservedSeconds > 0
        ? WeightedSum / ObservedSeconds
        : null;

    [JsonIgnore] public bool IsBreak => Break != ResourceTrendBreak.None;
}

/// <summary>One UTC-aligned minute of independently available resource measurements.</summary>
public sealed record ResourceTrendBucket(
    DateTimeOffset StartUtc,
    IReadOnlyDictionary<ResourceTrendMetric, ResourceTrendValue> Values)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetworkProbeMinute[]? NetworkProbes { get; init; }
}

/// <summary>Serializable bounded state for <see cref="ResourceTrendArchive"/>.</summary>
public sealed record ResourceTrendArchiveState(int SchemaVersion, DateTimeOffset EndUtc, ResourceTrendBucket[] Buckets);

/// <summary>
/// Seven elapsed days of local, process-free resource observations. Samples are split at UTC minute boundaries,
/// so callers can render honest weighted minute averages without retaining per-process history.
/// </summary>
public sealed class ResourceTrendArchive
{
    public const int RetainedMinutes = 7 * 24 * 60 + 1;
    public const long MaximumFileBytes = 16 * 1024 * 1024;
    public const long MaximumDecodedBytes = 64 * 1024 * 1024;
    private const int MaximumDeviceLength = 256;
    private const double RetentionSeconds = (RetainedMinutes - 1) * 60d;
    private const double ClockConfirmationSeconds = 60;
    private const double MaximumReading = 1e20;
    private const double MaximumFanRpm = 30000;
    private static readonly int MetricCount = Enum.GetValues<ResourceTrendMetric>().Length;
    private readonly SortedDictionary<long, MutableBucket> _buckets = [];
    private readonly Dictionary<ResourceTrendMetric, string> _lastDevices = [];
    private readonly List<DeviceInfo> _devices = [new("", "")];
    private readonly Dictionary<string, int> _deviceIndexes = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastIntervalEnd;
    private DateTimeOffset? _latestUtc;
    private DateTimeOffset? _clockChangeUntil;
    private long _lastMonotonicTimestamp;
    private (DateTimeOffset End, long Stamp)? _unconfirmedClock;
    private DateTimeOffset? _savedEnd;
    private bool _breakNext;

    /// <summary>Starts a new trend segment after collection was stopped or its baseline was intentionally discarded.</summary>
    public void BreakContinuity()
    {
        _lastIntervalEnd = null;
        _lastMonotonicTimestamp = 0;
        _clockChangeUntil = null;
        _unconfirmedClock = null;
        _lastDevices.Clear();
        _breakNext = true;
    }

    /// <summary>Add a live full sample. Gaps, invalid intervals and overlapping intervals are not inferred.</summary>
    public void Add(MonitorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.IsGap || !double.IsFinite(sample.IntervalSeconds) || sample.IntervalSeconds is <= 0 or > 5) return;
        DateTimeOffset end;
        DateTimeOffset start;
        try
        {
            end = sample.Timestamp.ToUniversalTime();
            start = end.AddSeconds(-sample.IntervalSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }

        // A clock behind a restored archive cannot be trusted over it: wait instead of deleting saved minutes.
        if (_savedEnd is { } savedEnd)
        {
            if (end <= savedEnd) return;
            _savedEnd = null;
        }

        if (!TryAdvanceClock(sample, start, end, out var clockChanged)) return;
        AccumulateInterval(sample, start, end, clockChanged);
        if (!clockChanged && sample.Resources.NetworkProbe is { } probe && probe.IsValid())
        {
            // A completed probe belongs to one minute and must never be split across minute boundaries.
            var tick = end.UtcTicks - 1;
            var key = tick - tick % TimeSpan.TicksPerMinute;
            if (!_buckets.TryGetValue(key, out var bucket))
                _buckets.Add(key, bucket = new MutableBucket(new DateTimeOffset(key, TimeSpan.Zero)));
            bucket.AddProbe(probe);
        }

        _breakNext = false;
        Prune(end, clockChanged);
    }

    private bool TryAdvanceClock(MonitorSample sample, DateTimeOffset start, DateTimeOffset end, out bool clockChanged)
    {
        clockChanged = false;
        if (!TryMeasureElapsed(sample, out var hasMonotonicInterval, out var elapsed)) return false;
        var clockError = hasMonotonicInterval ? (end - _lastIntervalEnd!.Value).TotalSeconds - elapsed : 0;
        if (hasMonotonicInterval && !ConfirmArchiveClock(end, sample.MonotonicTimestamp, clockError)) return false;
        clockChanged = ObserveClockChange(end, clockError);
        // Wall time and QPC are read separately, so normal timestamp jitter is not an overlapping capture.
        if (!hasMonotonicInterval && _lastIntervalEnd is { } prior && start < prior && !clockChanged) return false;
        RememberClock(sample.MonotonicTimestamp, end, clockChanged);
        return true;
    }

    private bool ConfirmArchiveClock(DateTimeOffset end, long stamp, double error)
    {
        // Defer clock steps that would prematurely age out retained buckets or rewind a full retention window.
        if (Math.Abs(error) <= 5)
        {
            _unconfirmedClock = null;
            return true;
        }

        if (_unconfirmedClock is null && error > -RetentionSeconds &&
            !(error > 0 && _buckets.Count > 0 &&
              (end - _buckets.First().Value.StartUtc).TotalSeconds >= RetentionSeconds + 60)) return true;

        if (_unconfirmedClock is { } candidate)
        {
            var candidateElapsed = Stopwatch.GetElapsedTime(candidate.Stamp, stamp).TotalSeconds;
            if (Math.Abs((end - candidate.End).TotalSeconds - candidateElapsed) <= 5)
            {
                if (candidateElapsed < ClockConfirmationSeconds) return false;
                _unconfirmedClock = null;
                return true;
            }
        }

        _unconfirmedClock = (end, stamp);
        return false;
    }

    private bool TryMeasureElapsed(MonitorSample sample, out bool hasMonotonicInterval, out double elapsed)
    {
        hasMonotonicInterval = _lastMonotonicTimestamp > 0 && sample.MonotonicTimestamp > 0;
        elapsed = hasMonotonicInterval
            ? (sample.MonotonicTimestamp - _lastMonotonicTimestamp) / (double)Stopwatch.Frequency
            : 0;
        return !hasMonotonicInterval || (elapsed > 0 && sample.IntervalSeconds <= elapsed + 1d / Stopwatch.Frequency);
    }

    private void RememberClock(long monotonicTimestamp, DateTimeOffset end, bool clockChanged)
    {
        _lastIntervalEnd = end;
        _latestUtc = end;
        _lastMonotonicTimestamp = monotonicTimestamp;
        if (_clockChangeUntil is { } recoveredUntil && end > recoveredUntil) _clockChangeUntil = null;
        if (clockChanged) _lastDevices.Clear();
    }

    private bool ObserveClockChange(DateTimeOffset end, double error)
    {
        var clockChanged = Math.Abs(error) > 5;
        if (clockChanged) _clockChangeUntil = error <= -RetentionSeconds ? null : _lastIntervalEnd;
        if (_clockChangeUntil is { } changedUntil && end <= changedUntil) clockChanged = true;
        return clockChanged;
    }

    private void AccumulateInterval(MonitorSample sample, DateTimeOffset start, DateTimeOffset end, bool clockChanged)
    {
        var resources = sample.Resources;
        var values = Values(sample, resources);
        while (start < end)
        {
            var minute =
                new DateTimeOffset(start.UtcDateTime.AddTicks(-(start.UtcDateTime.Ticks % TimeSpan.TicksPerMinute)));
            DateTimeOffset nextMinute;
            try
            {
                nextMinute = minute.AddMinutes(1);
            }
            catch (ArgumentOutOfRangeException)
            {
                nextMinute = end;
            }

            var until = nextMinute < end ? nextMinute : end;
            var seconds = (until - start).TotalSeconds;
            if (seconds <= 0) break;
            var key = minute.UtcTicks;
            if (!_buckets.TryGetValue(key, out var bucket)) _buckets.Add(key, bucket = new MutableBucket(minute));
            AccumulateMinute(bucket, values, seconds, end.UtcTicks);
            MarkContinuityBreaks(bucket, clockChanged);
            start = until;
        }
    }

    private void AccumulateMinute(MutableBucket bucket,
        IEnumerable<(ResourceTrendMetric Metric, double? Value, string DeviceId, string DeviceLabel)> values,
        double seconds, long observedAt)
    {
        foreach (var value in values)
        {
            var trackDevice = TracksDevice(value.Metric, value.Value, value.DeviceId);
            var changed = trackDevice && _lastDevices.TryGetValue(value.Metric, out var priorDevice) &&
                          !StringComparer.Ordinal.Equals(priorDevice, value.DeviceId);
            bucket.Add(value.Metric, value.Value, InternDevice(value.DeviceId, value.DeviceLabel), seconds, observedAt);
            if (changed) bucket.MarkMetricBreak(value.Metric, ResourceTrendBreak.ResourceChanged);
            if (trackDevice) _lastDevices[value.Metric] = value.DeviceId;
        }
    }

    private void MarkContinuityBreaks(MutableBucket bucket, bool clockChanged)
    {
        if (_breakNext) bucket.MarkBreak(ResourceTrendBreak.CollectionRestart);
        if (clockChanged) bucket.MarkBreak(ResourceTrendBreak.ClockChanged);
    }

    // Device continuity deliberately remembers finite positive out-of-range readings that buckets reject.
    private static bool TracksDevice(ResourceTrendMetric metric, double? value, string deviceId)
    {
        return NeedsDevice(metric) && value is { } reading && double.IsFinite(reading) && reading >= 0 &&
               !string.IsNullOrWhiteSpace(deviceId);
    }

    private static bool ValidLiveReading(ResourceTrendMetric metric, double reading)
    {
        return double.IsFinite(reading) && reading >= 0 && reading <= MaximumForMetric(metric) &&
               (!IsTemperature(metric) || ThermalHistory.IsTemperature(reading));
    }

    private static double MaximumForMetric(ResourceTrendMetric metric)
    {
        return metric is ResourceTrendMetric.CpuPerformanceLimited or ResourceTrendMetric.GpuThermalLimited ? 1 :
            metric == ResourceTrendMetric.CpuFanRpm ? MaximumFanRpm :
            IsPercentage(metric) ? 100 : MaximumReading;
    }

    private static bool IsPercentage(ResourceTrendMetric metric)
    {
        return metric is ResourceTrendMetric.Cpu or
            ResourceTrendMetric.MemoryPercent or ResourceTrendMetric.PrimaryDiskActive
            or ResourceTrendMetric.SecondaryDiskActive or ResourceTrendMetric.Gpu;
    }

    /// <summary>Returns an immutable, ordered snapshot safe to serialize or render off the sampling path.</summary>
    public ResourceTrendArchiveState Snapshot(DateTimeOffset? endUtc = null)
    {
        var end = (endUtc ?? _latestUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return new ResourceTrendArchiveState(4, end, FindBuckets(end.UtcTicks - 7 * TimeSpan.TicksPerDay, end));
    }

    /// <summary>Gets retained UTC minute buckets intersecting the requested elapsed range.</summary>
    public IReadOnlyList<ResourceTrendBucket> GetBuckets(DateTimeOffset endUtc, TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var end = endUtc.ToUniversalTime();
        var start = end - duration;
        return FindBuckets(start.UtcTicks, end);
    }

    /// <summary>Gets the retained minute that contains a time.</summary>
    public ResourceTrendBucket? FindBucket(DateTimeOffset time) =>
        _buckets.TryGetValue(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMinute, out var bucket)
            ? bucket.Freeze(_devices) : null;

    private ResourceTrendBucket[] FindBuckets(long startTicks, DateTimeOffset end)
    {
        return _buckets.Values.Where(bucket => bucket.StartUtc < end &&
                                               bucket.StartUtc.UtcTicks > startTicks - TimeSpan.TicksPerMinute)
            .Select(bucket => bucket.Freeze(_devices)).ToArray();
    }

    public static ResourceTrendArchive Restore(ResourceTrendArchiveState state)
    {
        Validate(state);
        var archive = new ResourceTrendArchive();
        archive._latestUtc = state.EndUtc;
        foreach (var item in state.Buckets)
        {
            var bucket = new MutableBucket(item.StartUtc);
            foreach (var value in item.Values)
                bucket.Restore(value.Key, value.Value,
                    archive.InternDevice(value.Value.DeviceId, value.Value.DeviceLabel));
            bucket.RestoreProbes(item.NetworkProbes);
            archive._buckets.Add(item.StartUtc.UtcTicks, bucket);
        }

        archive.BreakContinuity();
        archive._savedEnd = state.EndUtc;
        return archive;
    }

    public static async Task<ResourceTrendArchive> LoadAsync(string path, CancellationToken token = default)
    {
        if (!File.Exists(path)) return new ResourceTrendArchive();
        return Restore(await ReadStateAsync(path, token).ConfigureAwait(false));
    }

    /// <summary>Read validated query data without constructing a mutable recorder for every minute.</summary>
    public static async Task<ResourceTrendBucket[]> ReadBucketsAsync(string path, CancellationToken token = default)
    {
        var state = await ReadStateAsync(path, token).ConfigureAwait(false);
        Validate(state);
        var lower = state.EndUtc.UtcTicks - RetainedMinutes * TimeSpan.TicksPerMinute;
        return state.Buckets.Where(b => b.StartUtc < state.EndUtc && b.StartUtc.UtcTicks > lower).ToArray();
    }

    // The built-in collection reader can yield between buckets. An array converter needs the entire
    // decompressed week in one pooled buffer before its Read method can run.
    private sealed record QueryArchive(int SchemaVersion, DateTimeOffset EndUtc, QueryBuckets? Buckets);

    private sealed class QueryBuckets : Collection<ResourceTrendBucket>
    {
        protected override void InsertItem(int index, ResourceTrendBucket item)
        {
            if (Count >= RetainedMinutes) throw new JsonException("Archive array exceeds its item limit.");
            base.InsertItem(index, item);
        }
    }

    private static async Task<ResourceTrendArchiveState> ReadStateAsync(string path, CancellationToken token)
    {
        var input = await GzipJson.LoadAsync<QueryArchive>(path, "resource trend archive",
            MaximumFileBytes, MaximumDecodedBytes, token).ConfigureAwait(false);
        return new ResourceTrendArchiveState(input.SchemaVersion, input.EndUtc,
            input.Buckets?.ToArray() ?? throw new InvalidDataException("Missing trend buckets."));
    }

    public static Task SaveAsync(string path, ResourceTrendArchiveState state, CancellationToken token = default) =>
        SaveAsync(path, state, CompressionLevel.SmallestSize, token);

    /// <summary>Save with a caller-selected compression cost, retaining the same format and size limits.</summary>
    public static async Task SaveAsync(string path, ResourceTrendArchiveState state, CompressionLevel compressionLevel,
        CancellationToken token = default)
    {
        Validate(state);
        token.ThrowIfCancellationRequested();
        await AtomicFile.WriteAsync(path, async output =>
        {
            using var encoded = new BoundedStream(output, MaximumFileBytes, "Resource trend archive is too large.");
            await using (var compressed = new GZipStream(encoded, compressionLevel, true))
            using (var decoded = new BoundedStream(compressed, MaximumDecodedBytes,
                       "Resource trend archive expands too large."))
                await ResourceTrendJson.WriteAsync(decoded, state, token).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    private void Prune(DateTimeOffset now, bool clockChanged)
    {
        var oldest = now.UtcDateTime.AddDays(-7).Ticks;
        while (_buckets.Count > 0 && _buckets.First().Key <= oldest - TimeSpan.TicksPerMinute)
            _buckets.Remove(_buckets.First().Key);
        // Future buckets appear only after the wall clock moves back (Add ignores samples behind a restored archive); Last() walks every bucket.
        while (clockChanged && _buckets.Count > 0 && _buckets.Last().Key >= now.UtcTicks + TimeSpan.TicksPerMinute)
            _buckets.Remove(_buckets.Last().Key);
        while (_buckets.Count > RetainedMinutes) _buckets.Remove(_buckets.First().Key);
    }

    private static IEnumerable<(ResourceTrendMetric Metric, double? Value, string DeviceId, string DeviceLabel)> Values(
        MonitorSample sample, ResourceSample resources)
    {
        yield return (ResourceTrendMetric.Cpu, sample.TotalCpuPercent, "", "");
        yield return (ResourceTrendMetric.MemoryBytes, resources.UsedMemoryBytes, "", "");
        yield return (ResourceTrendMetric.MemoryPercent, resources.MemoryPercent, "", "");
        yield return (ResourceTrendMetric.CommitUtilizationPercent, resources.GetCommitUtilizationPercent(), "", "");
        yield return (ResourceTrendMetric.PagingReadsPerSecond, resources.PagingReadsPerSecond, "", "");
        yield return (ResourceTrendMetric.PrimaryDiskActive, resources.DiskActivePercent, resources.DiskName,
            resources.DiskName);
        yield return (ResourceTrendMetric.PrimaryDiskRead, resources.DiskReadBytesPerSecond, resources.DiskName,
            resources.DiskName);
        yield return (ResourceTrendMetric.PrimaryDiskWrite, resources.DiskWriteBytesPerSecond, resources.DiskName,
            resources.DiskName);
        yield return (ResourceTrendMetric.SecondaryDiskActive, resources.SecondaryDiskActivePercent,
            resources.SecondaryDiskName, resources.SecondaryDiskName);
        yield return (ResourceTrendMetric.SecondaryDiskRead, resources.SecondaryDiskReadBytesPerSecond,
            resources.SecondaryDiskName, resources.SecondaryDiskName);
        yield return (ResourceTrendMetric.SecondaryDiskWrite, resources.SecondaryDiskWriteBytesPerSecond,
            resources.SecondaryDiskName, resources.SecondaryDiskName);
        if (CaptureRules.Value(CaptureMetric.PrimaryDiskLatency, sample) is { } primaryLatency)
            yield return (ResourceTrendMetric.PrimaryDiskLatency, primaryLatency, resources.DiskName,
                resources.DiskName);
        if (CaptureRules.Value(CaptureMetric.SecondaryDiskLatency, sample) is { } secondaryLatency)
            yield return (ResourceTrendMetric.SecondaryDiskLatency, secondaryLatency, resources.SecondaryDiskName,
                resources.SecondaryDiskName);
        yield return (ResourceTrendMetric.Receive, resources.ReceiveBytesPerSecond, resources.NetworkId,
            resources.NetworkName);
        yield return (ResourceTrendMetric.Send, resources.SendBytesPerSecond, resources.NetworkId,
            resources.NetworkName);
        yield return (ResourceTrendMetric.Gpu, resources.GpuPercent, resources.GpuId, resources.GpuName);
        foreach (var metric in ThermalCaptureMetrics)
        {
            var reading = ThermalMetrics.Value(metric, resources);
            if (reading is null) continue;
            var identity = ThermalMetrics.Identity(metric, resources);
            yield return (TrendMetric(metric), reading, identity, ThermalLabel(metric, resources, identity));
        }

        if (CpuFan(resources) is { } fan)
            yield return (ResourceTrendMetric.CpuFanRpm, fan.Rpm, fan.SensorId ?? fan.Name, fan.Name);
    }

    /// <summary>The first CPU fan the sensor service reports, which the trend records as the CPU fan.</summary>
    public static HardwareFanReading? CpuFan(ResourceSample resources)
    {
        foreach (var fan in resources.HardwareFans)
            if (fan.IsCpu) return fan;
        return null;
    }

    /// <summary>Hardware-sensor readings, hidden with temperatures when sensor charts are off.</summary>
    public static bool IsSensor(ResourceTrendMetric metric) => IsTemperature(metric) || metric == ResourceTrendMetric.CpuFanRpm;

    private static string ThermalLabel(CaptureMetric metric, ResourceSample resources, string identity)
    {
        return metric switch
        {
            CaptureMetric.CpuTemperature => resources.CpuTemperature?.SensorName ?? "",
            CaptureMetric.PrimaryDiskTemperature => resources.DiskName,
            CaptureMetric.SecondaryDiskTemperature => resources.SecondaryDiskName,
            CaptureMetric.GpuTemperature or CaptureMetric.GpuThermalLimited => resources.GpuName,
            _ => identity
        };
    }

    private static readonly CaptureMetric[] ThermalCaptureMetrics =
    [
        CaptureMetric.CpuTemperature, CaptureMetric.GpuTemperature,
        CaptureMetric.PrimaryDiskTemperature, CaptureMetric.SecondaryDiskTemperature,
        CaptureMetric.CpuPerformanceLimited, CaptureMetric.GpuThermalLimited
    ];

    public static ResourceTrendMetric TrendMetric(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.CpuTemperature => ResourceTrendMetric.CpuTemperature,
            CaptureMetric.GpuTemperature => ResourceTrendMetric.GpuTemperature,
            CaptureMetric.PrimaryDiskTemperature => ResourceTrendMetric.PrimaryDiskTemperature,
            CaptureMetric.SecondaryDiskTemperature => ResourceTrendMetric.SecondaryDiskTemperature,
            CaptureMetric.CpuPerformanceLimited => ResourceTrendMetric.CpuPerformanceLimited,
            CaptureMetric.GpuThermalLimited => ResourceTrendMetric.GpuThermalLimited,
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
    }

    public static bool IsThermal(ResourceTrendMetric metric)
    {
        return metric >= ResourceTrendMetric.CpuTemperature && metric <= ResourceTrendMetric.GpuThermalLimited;
    }

    public static bool IsTemperature(ResourceTrendMetric metric)
    {
        return metric >= ResourceTrendMetric.CpuTemperature && metric <= ResourceTrendMetric.SecondaryDiskTemperature;
    }

    public static bool IsDiskLatency(ResourceTrendMetric metric)
    {
        return metric is ResourceTrendMetric.PrimaryDiskLatency or ResourceTrendMetric.SecondaryDiskLatency;
    }

    private static bool NeedsDevice(ResourceTrendMetric metric)
    {
        return IsTemperature(metric) || IsDiskLatency(metric) || metric == ResourceTrendMetric.GpuThermalLimited ||
               metric == ResourceTrendMetric.CpuFanRpm ||
               metric is ResourceTrendMetric.PrimaryDiskActive or ResourceTrendMetric.PrimaryDiskRead
                   or ResourceTrendMetric.PrimaryDiskWrite or
                   ResourceTrendMetric.SecondaryDiskActive or ResourceTrendMetric.SecondaryDiskRead
                   or ResourceTrendMetric.SecondaryDiskWrite or ResourceTrendMetric.Receive or ResourceTrendMetric.Send
                   or ResourceTrendMetric.Gpu;
    }

    private int InternDevice(string id, string label)
    {
        if (string.IsNullOrWhiteSpace(id)) return 0;
        id = id.Length > MaximumDeviceLength ? id[..MaximumDeviceLength] : id;
        label = label.Length > MaximumDeviceLength ? label[..MaximumDeviceLength] : label;
        var key = id + '\0' + label;
        if (_deviceIndexes.TryGetValue(key, out var index)) return index;
        if (_devices.Count >= 4096) return 0;
        index = _devices.Count;
        _devices.Add(new DeviceInfo(id, label));
        _deviceIndexes.Add(key, index);
        return index;
    }

    private static void Validate(ResourceTrendArchiveState state)
    {
        if (!ValidArchiveHeader(state))
            throw new InvalidDataException("Invalid resource trend archive.");
        var prior = long.MinValue;
        foreach (var bucket in state.Buckets)
        {
            ValidateBucket(bucket, prior);
            prior = bucket.StartUtc.UtcTicks;
        }
    }

    private static bool ValidArchiveHeader(ResourceTrendArchiveState state)
    {
        return state.SchemaVersion is >= 1 and <= 4 &&
               state.EndUtc.Offset == TimeSpan.Zero && state.Buckets is { Length: <= RetainedMinutes } &&
               !state.Buckets.Any(b => b is null);
    }

    private static void ValidateBucket(ResourceTrendBucket bucket, long prior)
    {
        if (bucket.StartUtc.Offset != TimeSpan.Zero || bucket.StartUtc.UtcTicks % TimeSpan.TicksPerMinute != 0 ||
            bucket.StartUtc.UtcTicks <= prior ||
            bucket.Values is null || bucket.Values.Count > MetricCount)
            throw new InvalidDataException("Invalid resource trend bucket.");
        if (ResourceTrendSnapshotEncoding.IsValidated(bucket)) return;
        if (!ResourceTrendSnapshotEncoding.AreValuesValidated(bucket))
            foreach (var pair in bucket.Values)
                ValidateValue(pair.Key, pair.Value, bucket.StartUtc.UtcTicks);
        if (bucket.NetworkProbes is { } probes && !ValidProbes(probes))
            throw new InvalidDataException("Invalid network probe trends.");
        ResourceTrendSnapshotEncoding.MarkValidated(bucket);
    }

    // Probed minutes are checked on every save; this runs without allocating.
    private static bool ValidProbes(NetworkProbeMinute[] probes)
    {
        if (probes.Length > NetworkProbeMinute.MaximumTargetsPerMinute) return false;
        for (var i = 0; i < probes.Length; i++)
        {
            if (probes[i] is not { } probe || !probe.IsValid()) return false;
            for (var j = 0; j < i; j++)
                if (string.Equals(probes[j].Target, probe.Target, StringComparison.OrdinalIgnoreCase)) return false;
        }

        return true;
    }

    private static void ValidateValue(ResourceTrendMetric metric, ResourceTrendValue value, long minute)
    {
        if (!Enum.IsDefined(metric) || value is null || !ValidDeviceNames(value) ||
            !ValidMeasurements(value) || !ValidRange(metric, value) || !ValidPeakMetadata(value, minute))
            throw new InvalidDataException("Invalid resource trend value.");
    }

    private static bool ValidPeakMetadata(ResourceTrendValue value, long minute)
    {
        return Enum.IsDefined(value.Break) &&
               (value.PeakUtcTicks is not { } ticks || (ticks >= minute &&
                                                        ticks - minute < 65 * TimeSpan.TicksPerSecond &&
                                                        ticks <= DateTime.MaxValue.Ticks));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ValidDeviceNames(ResourceTrendValue value)
    {
        return value.Device is not null && value.DeviceId is not null && value.DeviceLabel is not null &&
               value.Device.Length <= MaximumDeviceLength && value.DeviceId.Length <= MaximumDeviceLength &&
               value.DeviceLabel.Length <= MaximumDeviceLength;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ValidMeasurements(ResourceTrendValue value)
    {
        return FiniteMeasurements(value) &&
               value.ObservedSeconds is > 0 and <= 60 && value.WeightedSum >= 0 && value.Minimum >= 0 &&
               value.Maximum >= value.Minimum;
    }

    private static bool FiniteMeasurements(ResourceTrendValue value)
    {
        return double.IsFinite(value.WeightedSum) &&
               double.IsFinite(value.ObservedSeconds) && double.IsFinite(value.Minimum) &&
               double.IsFinite(value.Maximum);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ValidRange(ResourceTrendMetric metric, ResourceTrendValue value)
    {
        return (!IsTemperature(metric) || ValidTemperatureExtrema(value)) &&
               value.Maximum <= MaximumForMetric(metric) &&
               ValidWeightedSum(value);
    }

    private static bool ValidTemperatureExtrema(ResourceTrendValue value)
    {
        return ThermalHistory.IsTemperature(value.Minimum) && ThermalHistory.IsTemperature(value.Maximum);
    }

    private static bool ValidWeightedSum(ResourceTrendValue value)
    {
        return value.WeightedSum <= MaximumReading * 60 &&
               value.WeightedSum >= value.Minimum * value.ObservedSeconds - 0.001 &&
               value.WeightedSum <= value.Maximum * value.ObservedSeconds + 0.001;
    }

    private sealed class MutableBucket(DateTimeOffset startUtc)
    {
        private ResourceTrendBucket? _snapshot;
        private readonly long _startTicks = startUtc.UtcTicks;
        public DateTimeOffset StartUtc => new(_startTicks, TimeSpan.Zero);
        private readonly MetricValue[] _values = new MetricValue[MetricCount];
        private uint _present;
        private Dictionary<string, NetworkProbeMinute>? _probes;

        public void Add(ResourceTrendMetric metric, double? value, int device, double seconds, long observedAt)
        {
            if (value is not { } reading || !CanAccumulate(metric, reading, device, seconds)) return;
            ref var total = ref _values[(int)metric];
            seconds = Math.Min(seconds, 60 - total.Seconds);
            if (seconds <= 0) return;
            _snapshot = null;
            if (total.Seconds > 0 && total.Device != device) SetBreak(ref total, ResourceTrendBreak.ResourceChanged);
            AddExtrema(ref total, reading, observedAt);
            total.WeightedSum += reading * seconds;
            total.Seconds += seconds;
            total.Device = device;
            _present |= (uint)(1 << (int)metric);
        }

        private static bool CanAccumulate(ResourceTrendMetric metric, double reading, int device, double seconds)
        {
            return ValidLiveReading(metric, reading) && seconds > 0 && (!NeedsDevice(metric) || device != 0);
        }

        private static void AddExtrema(ref MetricValue total, double reading, long observedAt)
        {
            if (total.Seconds == 0)
            {
                total.Minimum = total.Maximum = reading;
                total.PeakUtcTicks = observedAt;
            }
            else
            {
                total.Minimum = Math.Min(total.Minimum, reading);
                if (reading > total.Maximum)
                {
                    total.Maximum = reading;
                    // A minute partly restored from an older archive still has unknown peak coverage.
                    if (total.PeakUtcTicks != 0) total.PeakUtcTicks = observedAt;
                }
            }
        }

        public void Restore(ResourceTrendMetric metric, ResourceTrendValue value, int device)
        {
            _snapshot = null;
            _values[(int)metric] = new MetricValue
            {
                WeightedSum = value.WeightedSum, Seconds = value.ObservedSeconds, Minimum = value.Minimum,
                Maximum = value.Maximum, Device = device, Break = value.Break,
                PeakUtcTicks = value.PeakUtcTicks.GetValueOrDefault()
            };
            _present |= (uint)(1 << (int)metric);
        }

        public ResourceTrendBucket Freeze(IReadOnlyList<DeviceInfo> devices)
        {
            var snapshot = _snapshot ??= FreezeValues(devices);
            // Probe arrays are caller-owned; share the immutable values but give every snapshot its own probes.
            return _probes is null ? snapshot : snapshot with { NetworkProbes = _probes.Values.ToArray() };
        }

        private ResourceTrendBucket FreezeValues(IReadOnlyList<DeviceInfo> devices)
        {
            var values = new Dictionary<ResourceTrendMetric, ResourceTrendValue>(System.Numerics.BitOperations.PopCount(_present));
            for (var index = 0; index < _values.Length; index++)
            {
                if ((_present & (1 << index)) == 0) continue;
                var value = _values[index];
                var device = devices[value.Device];
                values.Add((ResourceTrendMetric)index, new ResourceTrendValue(
                    IsThermal((ResourceTrendMetric)index) ? value.Maximum * value.Seconds : value.WeightedSum,
                    value.Seconds,
                    value.Minimum, value.Maximum, device.Label, value.Break)
                {
                    DeviceId = device.Id, DeviceLabel = device.Label,
                    PeakUtcTicks = value.PeakUtcTicks == 0 ? null : value.PeakUtcTicks
                });
            }

            var result = new ResourceTrendBucket(StartUtc, new ReadOnlyDictionary<ResourceTrendMetric, ResourceTrendValue>(values));
            ResourceTrendSnapshotEncoding.RegisterImmutable(result);
            return result;
        }

        public void RestoreProbes(NetworkProbeMinute[]? probes)
        {
            if (probes is { Length: > 0 })
            {
                _snapshot = null;
                _probes = probes.ToDictionary(probe => probe.Target, StringComparer.OrdinalIgnoreCase);
            }
        }

        public void AddProbe(NetworkProbeReading reading)
        {
            _snapshot = null;
            _probes ??= new(StringComparer.OrdinalIgnoreCase);
            if (!_probes.TryGetValue(reading.Target, out var minute))
            {
                if (_probes.Count >= NetworkProbeMinute.MaximumTargetsPerMinute) return;
                minute = new NetworkProbeMinute(reading.Target, 0, 0, 0, 0, null);
            }

            if (minute.Attempts < NetworkProbeMinute.MaximumAttemptsPerTarget)
                _probes[reading.Target] = minute.Add(reading);
        }

        public void MarkBreak(ResourceTrendBreak reason)
        {
            _snapshot = null;
            for (var index = 0; index < _values.Length; index++)
                if ((_present & (1 << index)) != 0)
                    SetBreak(ref _values[index], reason);
        }

        public void MarkMetricBreak(ResourceTrendMetric metric, ResourceTrendBreak reason)
        {
            _snapshot = null;
            if ((_present & (1 << (int)metric)) != 0) SetBreak(ref _values[(int)metric], reason);
        }

        private static void SetBreak(ref MetricValue value, ResourceTrendBreak reason)
        {
            // A restart must not turn mixed-device or ambiguous-clock totals into a usable average.
            if (reason == ResourceTrendBreak.ClockChanged || (value.Break != ResourceTrendBreak.ClockChanged &&
                                                              (reason == ResourceTrendBreak.ResourceChanged ||
                                                               value.Break == ResourceTrendBreak.None)))
                value.Break = reason;
        }
    }

    private struct MetricValue
    {
        public double WeightedSum;
        public double Minimum;
        public double Maximum;
        public double Seconds;
        public long PeakUtcTicks;
        public int Device;
        public ResourceTrendBreak Break;
    }

    private sealed record DeviceInfo(string Id, string Label);
}
