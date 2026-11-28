using System.Diagnostics;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>
/// Samples total-machine and per-process CPU use across successive calls.
/// </summary>
public sealed class WindowsCpuSampler : IDisposable
{
    private const double GapThresholdSeconds = 5;
    private readonly ICpuSnapshotProvider _provider;
    private readonly ProcessAppNameProvider _appNames;

    private CpuSnapshot? _previous;

    // The previous snapshot's processes by lifetime, refilled in place: a new dictionary for ~1,000 processes
    // would land on the large object heap every second and force a full collection every few seconds.
    private readonly Dictionary<(int, long), ProcessCpuTimes> _baselines = [];
    private bool _disposed;

    /// <summary>
    /// Initializes a sampler that uses Windows system and process CPU timing APIs.
    /// </summary>
    public WindowsCpuSampler()
        : this(new WindowsCpuSnapshotProvider())
    {
    }

    internal WindowsCpuSampler(ICpuSnapshotProvider provider, ProcessAppNameProvider? appNames = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _appNames = appNames ?? new();
    }

    /// <summary>
    /// Captures the next interval-based CPU sample.
    /// </summary>
    /// <returns>A baseline or gap sample without CPU percentages, or an interval sample with total and process CPU use.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the sampler has been disposed.</exception>
    /// <exception cref="PlatformNotSupportedException">Thrown when Windows cannot provide total CPU timing for all active processor groups.</exception>
    public MonitorSample Sample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var current = _provider.Capture();

        var handles = new ResourceSample { HandleCount = HandleTotal(current) };
        if (_previous is null || IsGap(_previous, current))
        {
            Rebaseline(current, refreshMetadata: true);
            return new MonitorSample(current.Timestamp, null, [], current.UnavailableProcesses, true,
                current.MonotonicTimestamp) { Resources = handles };
        }

        var prior = _previous;
        var totalDelta = current.SystemTimes.TotalTicks - prior.SystemTimes.TotalTicks;
        var idleDelta = current.SystemTimes.IdleTicks - prior.SystemTimes.IdleTicks;
        var busyDelta = totalDelta - idleDelta;

        if (totalDelta <= 0 || idleDelta < 0 || busyDelta < 0 || busyDelta > totalDelta)
        {
            Rebaseline(current, refreshMetadata: true);
            return new MonitorSample(current.Timestamp, null, [], current.UnavailableProcesses, true,
                current.MonotonicTimestamp) { Resources = handles };
        }

        var elapsedSeconds = (current.MonotonicTimestamp - prior.MonotonicTimestamp) / (double)Stopwatch.Frequency;
        var usages = CreateProcessUsages(_baselines, current.Processes, totalDelta, elapsedSeconds);
        Rebaseline(current);
        var kernelDelta = current.SystemTimes.KernelTicks - prior.SystemTimes.KernelTicks - idleDelta;
        return new MonitorSample(
            current.Timestamp,
            Math.Clamp(100d * busyDelta / totalDelta, 0d, 100d),
            usages,
            current.UnavailableProcesses,
            false,
            current.MonotonicTimestamp)
        {
            IntervalSeconds = elapsedSeconds,
            IntervalCpuTicks = totalDelta,
            Resources = handles with
            {
                CpuKernelPercent = kernelDelta >= 0 && kernelDelta <= busyDelta
                    ? 100d * kernelDelta / totalDelta
                    : null
            },
            LogicalProcessorPercents =
                LogicalProcessorPercents(prior.LogicalProcessorTimes, current.LogicalProcessorTimes)
        };
    }

    /// <summary>
    /// Clears interval baselines so the next sample becomes a gap.
    /// </summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _previous = null;
        _baselines.Clear();
    }

    /// <summary>
    /// Releases the sampler and prevents additional samples.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _previous = null;
        _baselines.Clear();
    }

    private void Rebaseline(CpuSnapshot snapshot, bool refreshMetadata = false)
    {
        _previous = snapshot;
        if (refreshMetadata)
            foreach (var process in snapshot.Processes)
                if (!_baselines.TryGetValue((process.ProcessId, process.CreationTicks), out var prior) ||
                    !string.Equals(process.ImagePath, prior.ImagePath, StringComparison.OrdinalIgnoreCase))
                    _appNames.Invalidate(process.ImagePath);
        _baselines.Clear();
        foreach (var process in snapshot.Processes) _baselines[(process.ProcessId, process.CreationTicks)] = process;
    }

    /// <summary>
    /// Every process's handles counted once, as Task Manager does, from the full snapshot rather than the rows with a
    /// CPU baseline, so the first sample and new processes count too. <c>GetPerformanceInfo</c> adds the System process's
    /// handles a second time. Null when the snapshot hit its process cap or any count is missing.
    /// </summary>
    internal static uint? HandleTotal(CpuSnapshot snapshot)
    {
        if (snapshot.UnavailableProcesses != 0 || snapshot.Processes.Count == 0) return null;
        long total = 0;
        foreach (var process in snapshot.Processes)
        {
            if (process.HandleCount is not { } handles || handles < 0) return null;
            total += handles;
        }

        return total <= uint.MaxValue ? (uint)total : null;
    }

    private static bool IsGap(CpuSnapshot previousSnapshot, CpuSnapshot currentSnapshot)
    {
        var elapsed = (currentSnapshot.MonotonicTimestamp - previousSnapshot.MonotonicTimestamp) /
                      (double)Stopwatch.Frequency;
        return elapsed is <= 0 or > GapThresholdSeconds;
    }

    private static IReadOnlyList<double?>? LogicalProcessorPercents(
        IReadOnlyList<SystemCpuTimes>? previous, IReadOnlyList<SystemCpuTimes>? current)
    {
        if (previous is null || current is null) return null;

        var values = new double?[current.Count];
        if (previous.Count != current.Count) return values;
        for (var index = 0; index < values.Length; index++)
        {
            var total = current[index].TotalTicks - previous[index].TotalTicks;
            var idle = current[index].IdleTicks - previous[index].IdleTicks;
            var busy = total - idle;
            if (total > 0 && idle >= 0 && busy >= 0 && busy <= total)
                values[index] = Math.Clamp(100d * busy / total, 0d, 100d);
        }

        return values;
    }

    private IReadOnlyList<ProcessUsage> CreateProcessUsages(
        Dictionary<(int, long), ProcessCpuTimes> baselines,
        IReadOnlyList<ProcessCpuTimes> currentProcesses,
        long totalDelta, double elapsedSeconds)
    {
        var usages = new List<ProcessUsage>(currentProcesses.Count);

        foreach (var process in currentProcesses)
        {
            if (!baselines.TryGetValue((process.ProcessId, process.CreationTicks), out var priorCpuTicks))
            {
                _appNames.Invalidate(process.ImagePath);
                continue;
            }

            if (!string.Equals(process.ImagePath, priorCpuTicks.ImagePath, StringComparison.OrdinalIgnoreCase))
                _appNames.Invalidate(process.ImagePath);

            var processDelta = process.CpuTicks - priorCpuTicks.CpuTicks;
            if (processDelta < 0) continue;

            var appNames = _appNames.Get(process.ImagePath ?? "");
            usages.Add(new ProcessUsage(
                process.ProcessId,
                process.CreationTicks,
                process.Name,
                Math.Clamp(100d * processDelta / totalDelta, 0d, 100d),
                process.WorkingSetBytes,
                ResourceRates.PerSecond(priorCpuTicks.ReadBytes, process.ReadBytes, elapsedSeconds) +
                ResourceRates.PerSecond(priorCpuTicks.WriteBytes, process.WriteBytes, elapsedSeconds))
            {
                ParentProcessId = process.ParentProcessId,
                PrivateBytes = process.PrivateBytes,
                ThreadCount = process.ThreadCount,
                HandleCount = process.HandleCount,
                ImagePath = process.ImagePath ?? "",
                AppName = appNames.Description,
                ProductName = appNames.Product,
                Publisher = appNames.Publisher,
                FileVersion = appNames.FileVersion,
                ProductVersion = appNames.ProductVersion,
                HasAppWindow = process.HasAppWindow,
                HasHadAppWindow = process.HasHadAppWindow
            });
        }

        // Sorted in place: the keys form a total order (PIDs are unique in a snapshot), so this matches a stable sort.
        usages.Sort(BusiestFirst);
        return usages;
    }

    private static readonly Comparison<ProcessUsage> BusiestFirst = (left, right) =>
    {
        var order = right.CpuPercent.CompareTo(left.CpuPercent);
        if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return order != 0 ? order : left.ProcessId.CompareTo(right.ProcessId);
    };
}
