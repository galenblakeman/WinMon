using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MonCore.Monitoring;

/// <summary>On-demand analysis of a frozen set of retained observations.</summary>
public static class IncidentTimeline
{
    public sealed record Reading(double? Average, int Observations);

    public sealed record ProcessComparison(ProcessUsage Process, Reading Before, Reading During, Reading After)
    {
        public double? Change => During.Average - Before.Average;
    }

    public sealed record Comparison(
        Reading Before,
        Reading During,
        Reading After,
        IReadOnlyList<ProcessComparison> Processes);

    public sealed record ResourceSummary(DateTimeOffset SelectedUtc, int TotalObservations, int GapCount,
        int ObservedCount, double? Average, double? Peak, DateTimeOffset? PeakUtc,
        Reading Before, Reading During, Reading After);

    /// <summary>Summarize one resource in a recording with a selected observation.</summary>
    public static ResourceSummary SummarizeResource(IncidentRecording recording, CaptureMetric metric)
    {
        var samples = recording.Observations.Select(row => row.Sample).ToArray();
        var selected = samples[recording.SelectedIndex];
        var readings = samples.Where(sample => !sample.IsGap)
            .Select(sample => (sample.Timestamp, Value: CaptureRules.Value(metric, sample)))
            .Where(row => row.Value is { } value && double.IsFinite(value)).ToArray();
        var peak = readings.Length == 0 ? default : readings.MaxBy(row => row.Value);
        var periods = ResourceMeans(ComparisonWindows(samples, selected), metric);
        return new(selected.Timestamp.ToUniversalTime(), samples.Length, samples.Count(sample => sample.IsGap),
            readings.Length, readings.Length == 0 ? null : readings.Average(row => row.Value!.Value),
            peak.Value, peak.Value.HasValue ? peak.Timestamp.ToUniversalTime() : null, periods[0], periods[1], periods[2]);
    }

    /// <summary>Observed sample means in adjacent ten-second windows centered on the selected moment.
    /// Missing processes/readings are never substituted with zero; gaps are excluded, not interpolated.</summary>
    public static Comparison Compare(IReadOnlyList<MonitorSample> samples, MonitorSample selected, CaptureMetric metric)
    {
        return Compare(samples, selected, metric, null);
    }

    public static Comparison Compare(IReadOnlyList<MonitorSample> samples, MonitorSample selected, CaptureMetric metric,
        IReadOnlyDictionary<SampleKey, ConnectionCapture>? traffic)
    {
        var windows = ComparisonWindows(samples, selected);
        var resource = ResourceMeans(windows, metric);
        if (!SupportsProcessAttribution(metric)) return new(resource[0], resource[1], resource[2], []);
        var processes = windows.Select(window => ProcessMeans(window, metric, traffic)).ToArray();
        return new(resource[0], resource[1], resource[2], CompareProcesses(processes));
    }

    private static Reading[] ResourceMeans(IEnumerable<List<MonitorSample>> windows, CaptureMetric metric) =>
        windows.Select(window => Mean(window.Select(sample => CaptureRules.Value(metric, sample)))).ToArray();

    private static List<MonitorSample>[] ComparisonWindows(IReadOnlyList<MonitorSample> samples, MonitorSample selected)
    {
        var windows = new List<MonitorSample>[] { [], [], [] };
        foreach (var sample in samples)
        {
            if (sample.IsGap) continue;
            var offset = SecondsBetween(selected, sample);
            if (offset is < -15 or >= 15) continue;
            windows[offset < -5 ? 0 : offset < 5 ? 1 : 2].Add(sample);
        }

        return windows;
    }

    private static ProcessComparison[] CompareProcesses(
        Dictionary<(ProcessLifetimeIdentity Lifetime, string Path), (ProcessUsage Process, Reading Reading)>[] processes)
    {
        return processes.SelectMany(window => window.Keys).Distinct()
            .Select(identity => CompareProcess(processes, identity))
            .OrderByDescending(row => row.Change.HasValue)
            .ThenByDescending(row => Math.Abs(row.Change ?? 0))
            .ThenByDescending(row => row.During.Average)
            .ThenBy(row => row.Process.ProcessId).Take(10).ToArray();
    }

    private static ProcessComparison CompareProcess(
        Dictionary<(ProcessLifetimeIdentity Lifetime, string Path), (ProcessUsage Process, Reading Reading)>[] processes,
        (ProcessLifetimeIdentity Lifetime, string Path) identity)
    {
        var before = processes[0].GetValueOrDefault(identity);
        var during = processes[1].GetValueOrDefault(identity);
        var after = processes[2].GetValueOrDefault(identity);
        return new ProcessComparison(after.Process ?? during.Process ?? before.Process,
            before.Reading ?? new Reading(null, 0), during.Reading ?? new Reading(null, 0),
            after.Reading ?? new Reading(null, 0));
    }

    private static Dictionary<(ProcessLifetimeIdentity Lifetime, string Path), (ProcessUsage Process, Reading Reading)> ProcessMeans(
        IReadOnlyList<MonitorSample> window, CaptureMetric metric,
        IReadOnlyDictionary<SampleKey, ConnectionCapture>? traffic)
    {
        return metric == CaptureMetric.Network
            ? NetworkProcessMeans(window, traffic)
            : ScalarProcessMeans(window, metric);
    }

    private static (ProcessLifetimeIdentity Lifetime, string Path) ProcessKey(ProcessUsage process) =>
        (process.Identity, process.LifetimeDomain == ProcessLifetimeDomain.WindowsFileTime ? "" : process.ImagePath);

    private static Dictionary<(ProcessLifetimeIdentity Lifetime, string Path), (ProcessUsage Process, Reading Reading)> ScalarProcessMeans(
        IReadOnlyList<MonitorSample> window, CaptureMetric metric)
    {
        return window.SelectMany(sample => sample.Processes)
            .Where(process => process.CreationTicks > 0).GroupBy(ProcessKey)
            .ToDictionary(group => group.Key,
                group => (group.Last(), Mean(group.Select(process => ProcessValue(process, metric)))));
    }

    private static Dictionary<(ProcessLifetimeIdentity Lifetime, string Path), (ProcessUsage Process, Reading Reading)> NetworkProcessMeans(
        IReadOnlyList<MonitorSample> window, IReadOnlyDictionary<SampleKey, ConnectionCapture>? traffic)
    {
        return window.SelectMany(sample =>
                NetworkProcessValues(sample, traffic?.GetValueOrDefault(SampleKey.Of(sample))))
            .Where(row => row.Process.CreationTicks > 0).GroupBy(row => ProcessKey(row.Process))
            .ToDictionary(group => group.Key, group => (group.Last().Process, Mean(group.Select(row => row.Value))));
    }

    private static Reading Mean(IEnumerable<double?> readings)
    {
        var valid = readings.Where(value => value.HasValue && double.IsFinite(value.Value))
            .Select(value => value!.Value).ToArray();
        return new(valid.Length == 0 ? null : valid.Average(), valid.Length);
    }

    private static double? ProcessValue(ProcessUsage process, CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Memory => process.WorkingSetBytes,
            CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.PrimaryDiskLatency
                or CaptureMetric.SecondaryDiskLatency => process.IoBytesPerSecond,
            CaptureMetric.Gpu => process.GpuPercent,
            _ => process.ObservedCpuPercent
        };
    }

    /// <summary>Find the latest highest valid observation, without bridging recording gaps.</summary>
    public static MonitorSample? Peak(IReadOnlyList<MonitorSample> samples, CaptureMetric metric)
    {
        MonitorSample? peak = null;
        var highest = double.NegativeInfinity;
        foreach (var sample in samples)
            if (!sample.IsGap && CaptureRules.Value(metric, sample) is { } value &&
                double.IsFinite(value) && value >= highest)
            {
                highest = value;
                peak = sample;
            }

        return peak;
    }

    public readonly record struct ProcessReading(ProcessUsage Process, double? Value);

    public static bool SupportsProcessAttribution(CaptureMetric metric)
    {
        return !ThermalMetrics.IsThermal(metric) &&
               metric is not (CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond);
    }

    /// <summary>Join only the exact captured observation and Windows lifetime; absent traffic stays unknown.</summary>
    public static IReadOnlyList<ProcessReading> ProcessReadings(MonitorSample sample, CaptureMetric metric,
        ConnectionCapture? traffic = null)
    {
        return ProcessValues(sample, metric, traffic)
            .OrderByDescending(row => row.Value).ThenBy(row => row.Process.ProcessId).ToArray();
    }

    private static IEnumerable<ProcessReading> ProcessValues(MonitorSample sample, CaptureMetric metric,
        ConnectionCapture? traffic = null)
    {
        return !SupportsProcessAttribution(metric) ? [] :
            metric == CaptureMetric.Network ? NetworkProcessValues(sample, traffic) :
            ScalarProcessValues(sample, metric);
    }

    private static IEnumerable<ProcessReading> ScalarProcessValues(MonitorSample sample, CaptureMetric metric)
    {
        return sample.Processes.Select(process => new ProcessReading(process, ProcessValue(process, metric)));
    }

    private static IEnumerable<ProcessReading> NetworkProcessValues(MonitorSample sample, ConnectionCapture? traffic)
    {
        traffic = MatchingTraffic(sample, traffic);
        var frame = traffic?.Network;
        if (frame is { ObservationSessionId: var session } && session != Guid.Empty)
            return NativeNetworkProcessValues(sample, traffic!, frame);
        var readings = IndexNetworkReadings(frame);
        var valid = CanUseNetworkReadings(sample, frame);
        var observed = sample.Processes.Concat(traffic?.Owners ?? []).ToArray();
        var known = new HashSet<ProcessLifetimeIdentity>(observed.Length);
        foreach (var process in observed) known.Add(process.Identity);
        return IncludeTrafficOnlyOwners(frame, observed, known)
            .DistinctBy(process => process.Identity).Select(process => new ProcessReading(process,
                valid ? NetworkRate(process, frame!, readings) : null));
    }

    private static IEnumerable<ProcessReading> NativeNetworkProcessValues(MonitorSample sample,
        ConnectionCapture traffic, ProcessNetworkFrame frame)
    {
        var valid = CanUseNetworkReadings(sample, frame);
        var owners = sample.Processes.Concat(traffic.Owners).Concat(frame.Owners)
            .DistinctBy(process => (process.Identity, process.ImagePath));
        var readings = frame.Processes.ToLookup(reading => (reading.Identity, reading.ImagePath));
        foreach (var owner in owners)
        {
            var matching = readings[(owner.Identity, owner.ImagePath)]
                .Where(reading => reading.IsCurrent != false).ToArray();
            double? rate = null;
            if (valid && matching.Length > 0)
            {
                var rates = matching.Select(SumNetworkRates).ToArray();
                if (rates.All(value => value.HasValue) && double.IsFinite(rates.Sum(value => value!.Value)))
                    rate = rates.Sum(value => value!.Value);
            }
            yield return new ProcessReading(owner, rate);
        }
    }

    private static ConnectionCapture? MatchingTraffic(MonitorSample sample, ConnectionCapture? traffic)
    {
        return traffic is not null && SampleKey.Of(sample).Matches(traffic.Sample) ? traffic : null;
    }

    private static IEnumerable<ProcessUsage> IncludeTrafficOnlyOwners(ProcessNetworkFrame? frame,
        ProcessUsage[] observed,
        HashSet<ProcessLifetimeIdentity> known)
    {
        var owners = frame?.Owners ?? [];
        return owners is ProcessUsage[] { Length: 0 } ? observed : observed.Concat(UnseenOwners(owners, known));
    }

    private static IEnumerable<ProcessUsage> UnseenOwners(IReadOnlyList<ProcessUsage> owners,
        HashSet<ProcessLifetimeIdentity> known)
    {
        return owners.Where(process => !known.Contains(process.Identity)).Select(process => process with
        {
            CpuAvailable = false, WorkingSetBytes = null, IoBytesPerSecond = null,
            ReadIoBytesPerSecond = null, WriteIoBytesPerSecond = null, GpuPercent = null
        });
    }

    private static Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading> IndexNetworkReadings(
        ProcessNetworkFrame? frame)
    {
        return (frame?.Processes ?? []).ToDictionary(reading =>
            reading.Identity);
    }

    // Incomplete session totals can coexist with recovered, validated window rates.
    private static bool CanUseNetworkReadings(MonitorSample sample, ProcessNetworkFrame? frame)
    {
        return !sample.IsGap && frame is not null &&
               (frame.Quality & ~(ProcessNetworkQuality.Provisional | ProcessNetworkQuality.Incomplete)) ==
               ProcessNetworkQuality.None;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double? NetworkRate(ProcessUsage process, ProcessNetworkFrame frame,
        Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading> readings)
    {
        if (process.CreationTicks <= 0 || !readings.TryGetValue(process.Identity, out var reading)) return null;
        if (frame.CurrentLifetimes is { } current && !current.Contains(process.Identity)) return null;
        return SumNetworkRates(reading);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double? SumNetworkRates(ProcessNetworkReading reading)
    {
        return reading.ReceiveBytesPerSecond is >= 0 and var receive &&
               reading.SendBytesPerSecond is >= 0 and var send &&
               double.IsFinite(receive + send)
            ? receive + send
            : null;
    }

    public static IReadOnlyList<ProcessUsage> Contributors(MonitorSample sample, CaptureMetric metric)
    {
        return Contributors(sample, metric, null);
    }

    public static IReadOnlyList<ProcessUsage> Contributors(MonitorSample sample, CaptureMetric metric,
        ConnectionCapture? traffic)
    {
        return metric == CaptureMetric.Network
            ? ProcessReadings(sample, metric, traffic).Select(row => row.Process).ToArray()
            : sample.Processes.OrderByDescending(process => metric switch
            {
                CaptureMetric.Memory => process.WorkingSetBytes,
                CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.PrimaryDiskLatency
                    or CaptureMetric.SecondaryDiskLatency => process.IoBytesPerSecond,
                CaptureMetric.Gpu => process.GpuPercent,
                _ => process.ObservedCpuPercent
            }).ThenBy(process => process.ProcessId).ToArray();
    }

    /// <summary>Compare complete adjacent observations by lifetime; null means changes cannot be inferred.</summary>
    public static (IReadOnlyList<ProcessUsage> Started, IReadOnlyList<ProcessUsage> Stopped)? Changes(
        MonitorSample? before, MonitorSample after)
    {
        if (before is null || !CompleteProcessLists(before, after) || !HaveKnownLifetimes(before, after)) return null;
        if (!Connected(before, after)) return null;
        var previous = before.Processes.Select(p => p.Identity).ToHashSet();
        var current = after.Processes.Select(p => p.Identity).ToHashSet();
        return (after.Processes.Where(p => !previous.Contains(p.Identity)).ToArray(),
            before.Processes.Where(p => !current.Contains(p.Identity)).ToArray());
    }

    private static bool CompleteProcessLists(MonitorSample before, MonitorSample after)
    {
        return !before.IsGap && !after.IsGap && before.CompactedProcesses == 0 && after.CompactedProcesses == 0 &&
               before.UnavailableProcesses == 0 && after.UnavailableProcesses == 0 &&
               !before.ResourceOnly && !after.ResourceOnly;
    }

    private static bool HaveKnownLifetimes(MonitorSample before, MonitorSample after)
    {
        return !before.Processes.Any(p => p.CreationTicks <= 0) && !after.Processes.Any(p => p.CreationTicks <= 0);
    }

    /// <summary>Freeze lifecycle differences from existing uncompacted Usage inventories; missing keys mean unknown.</summary>
    public static IReadOnlyDictionary<SampleKey, (IReadOnlyList<ProcessUsage> Started, IReadOnlyList<ProcessUsage>
            Stopped)>
        CaptureChanges(IReadOnlyList<MonitorSample> samples, UsageHistory usage)
    {
        var frames = usage.Export().ToDictionary(frame => frame.Key);
        var changes = new Dictionary<SampleKey, (IReadOnlyList<ProcessUsage>, IReadOnlyList<ProcessUsage>)>();
        var oldIds = new HashSet<ProcessLifetimeIdentity>();
        var newIds = new HashSet<ProcessLifetimeIdentity>();
        for (var i = 1; i < samples.Count; i++)
        {
            var before = samples[i - 1];
            var after = samples[i];
            if (!TryLifecycleInventories(before, after, frames, out var previous, out var current)) continue;
            changes[SampleKey.Of(after)] = InventoryChanges(previous, current, oldIds, newIds);
        }

        return changes;
    }

    private static (IReadOnlyList<ProcessUsage> Started, IReadOnlyList<ProcessUsage> Stopped) InventoryChanges(
        UsageHistory.Frame previous, UsageHistory.Frame current, HashSet<ProcessLifetimeIdentity> oldIds,
        HashSet<ProcessLifetimeIdentity> newIds)
    {
        oldIds.Clear();
        newIds.Clear();
        foreach (var observation in previous.Observations) oldIds.Add(observation.Owner.Identity);
        foreach (var observation in current.Observations) newIds.Add(observation.Owner.Identity);
        return (OwnersMissingFrom(current.Observations, oldIds), OwnersMissingFrom(previous.Observations, newIds));
    }

    private static ProcessUsage[] OwnersMissingFrom(UsageHistory.Observation[] observations,
        HashSet<ProcessLifetimeIdentity> other)
    {
        List<ProcessUsage>? changes = null;
        foreach (var observation in observations)
            if (!other.Contains(observation.Owner.Identity))
                (changes ??= []).Add(Process(observation.Owner));
        return changes?.ToArray() ?? [];
    }

    private static bool TryLifecycleInventories(MonitorSample before, MonitorSample after,
        Dictionary<SampleKey, UsageHistory.Frame> frames, out UsageHistory.Frame previous,
        out UsageHistory.Frame current)
    {
        previous = null!;
        current = null!;
        if (!AdjacentInventories(before, after) || !TryGetValidInventory(frames, before, out var previousFrame) ||
            !TryGetValidInventory(frames, after, out var currentFrame) ||
            !InventoryHasKnownLifetimes(previousFrame) || !InventoryHasKnownLifetimes(currentFrame)) return false;
        previous = previousFrame;
        current = currentFrame;
        return true;
    }

    private static bool AdjacentInventories(MonitorSample before, MonitorSample after)
    {
        return !before.IsGap && !after.IsGap && before.UnavailableProcesses == 0 && after.UnavailableProcesses == 0 &&
               !before.ResourceOnly && !after.ResourceOnly && Connected(before, after);
    }

    private static bool TryGetValidInventory(Dictionary<SampleKey, UsageHistory.Frame> frames, MonitorSample sample,
        out UsageHistory.Frame frame)
    {
        return frames.TryGetValue(SampleKey.Of(sample), out frame!) && frame.Valid;
    }

    private static bool InventoryHasKnownLifetimes(UsageHistory.Frame frame)
    {
        return !frame.Observations.Any(p => p.Owner.Identity.StartToken <= 0);
    }

    private static ProcessUsage Process(UsageHistory.Owner owner)
    {
        return new ProcessUsage(owner.Identity.ProcessId,
            owner.Identity.StartToken, owner.Name, 0)
        {
            LifetimeDomain = owner.Identity.Domain, CpuAvailable = false
        };
    }

    private static bool Connected(MonitorSample before, MonitorSample after)
    {
        return SecondsBetween(before, after) is > 0 and <= 5;
    }

    private static double SecondsBetween(MonitorSample before, MonitorSample after)
    {
        return before.MonotonicTimestamp > 0 && after.MonotonicTimestamp > 0
            ? (after.MonotonicTimestamp - before.MonotonicTimestamp) / (double)Stopwatch.Frequency
            : (after.Timestamp - before.Timestamp).TotalSeconds;
    }
}
