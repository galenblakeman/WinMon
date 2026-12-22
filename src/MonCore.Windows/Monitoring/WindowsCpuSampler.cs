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

    // Process lifetimes map to their slots in the previous snapshot and its idle-record buffer.
    private readonly Dictionary<(int, long), int> _baselineSlots = [];
    private ProcessUsage?[] _idleUsages = [];
    private ProcessUsage?[] _nextIdleUsages = [];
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
            Rebaseline(current, true);
            return new MonitorSample(current.Timestamp, null, [], current.UnavailableProcesses, true,
                current.MonotonicTimestamp) { Resources = handles };
        }

        var prior = _previous;
        var totalDelta = current.SystemTimes.TotalTicks - prior.SystemTimes.TotalTicks;
        var idleDelta = current.SystemTimes.IdleTicks - prior.SystemTimes.IdleTicks;
        var busyDelta = totalDelta - idleDelta;

        if (totalDelta <= 0 || idleDelta < 0 || busyDelta < 0 || busyDelta > totalDelta)
        {
            Rebaseline(current, true);
            return new MonitorSample(current.Timestamp, null, [], current.UnavailableProcesses, true,
                current.MonotonicTimestamp) { Resources = handles };
        }

        var elapsedSeconds = (current.MonotonicTimestamp - prior.MonotonicTimestamp) / (double)Stopwatch.Frequency;
        _appNames.BeginSample();
        var usages = CreateProcessUsages(prior.Processes, current.Processes, totalDelta, elapsedSeconds);
        _appNames.EndSample();
        _appNames.PruneInactivePaths(current.Processes);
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
        _baselineSlots.Clear();
        ClearIdleUsages();
    }

    /// <summary>
    /// Releases the sampler and prevents additional samples.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _appNames.Dispose();
        _previous = null;
        _baselineSlots.Clear();
        ClearIdleUsages();
    }

    private void Rebaseline(CpuSnapshot snapshot, bool refreshMetadata = false)
    {
        var previous = _previous;
        if (refreshMetadata)
        {
            ClearIdleUsages();
            foreach (var process in snapshot.Processes)
                if (previous is null ||
                    !_baselineSlots.TryGetValue((process.ProcessId, process.CreationTicks), out var slot) ||
                    !string.Equals(process.ImagePath, previous.Processes[slot].ImagePath,
                        StringComparison.OrdinalIgnoreCase))
                    _appNames.Invalidate(process.ImagePath);
        }

        _baselineSlots.Clear();
        for (var slot = 0; slot < snapshot.Processes.Count; slot++)
        {
            var process = snapshot.Processes[slot];
            _baselineSlots[(process.ProcessId, process.CreationTicks)] = slot;
        }

        _previous = snapshot;
    }

    private void ClearIdleUsages()
    {
        Array.Clear(_idleUsages);
        Array.Clear(_nextIdleUsages);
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
        IReadOnlyList<ProcessCpuTimes> previousProcesses,
        IReadOnlyList<ProcessCpuTimes> currentProcesses,
        long totalDelta, double elapsedSeconds)
    {
        var usages = new List<ProcessUsage>(currentProcesses.Count);
        if (_nextIdleUsages.Length < currentProcesses.Count)
            Array.Resize(ref _nextIdleUsages, Math.Max(currentProcesses.Count, _nextIdleUsages.Length * 2));
        Array.Clear(_nextIdleUsages);

        for (var slot = 0; slot < currentProcesses.Count; slot++)
        {
            var process = currentProcesses[slot];
            var key = (process.ProcessId, process.CreationTicks);
            if (!_baselineSlots.TryGetValue(key, out var previousSlot))
            {
                _appNames.Invalidate(process.ImagePath);
                continue;
            }

            var priorCpuTicks = previousProcesses[previousSlot];

            if (!string.Equals(process.ImagePath, priorCpuTicks.ImagePath, StringComparison.OrdinalIgnoreCase))
                _appNames.Invalidate(process.ImagePath);

            var processDelta = process.CpuTicks - priorCpuTicks.CpuTicks;
            if (processDelta < 0) continue;

            var appNames = _appNames.Get(process.ImagePath ?? "");
            var cpu = Math.Clamp(100d * processDelta / totalDelta, 0d, 100d);
            var read = ResourceRates.PerSecond(priorCpuTicks.ReadBytes, process.ReadBytes, elapsedSeconds);
            var write = ResourceRates.PerSecond(priorCpuTicks.WriteBytes, process.WriteBytes, elapsedSeconds);
            var io = read + write;
            var idle = cpu == 0 && io == 0;
            var usage = idle && ReusableIdleUsage(previousSlot, process, appNames) is { } previous
                ? previous
                : new ProcessUsage(process.ProcessId, process.CreationTicks, process.Name, cpu, process.WorkingSetBytes,
                    io)
                {
                    ReadIoBytesPerSecond = read,
                    WriteIoBytesPerSecond = write,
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
                    HasHadAppWindow = process.HasHadAppWindow,
                    NotResponding = process.NotResponding
                };
            usages.Add(usage);
            if (idle) _nextIdleUsages[slot] = usage;
        }

        // Sorted in place: the keys form a total order (PIDs are unique in a snapshot), so this matches a stable sort.
        usages.Sort(BusiestFirst);
        (_idleUsages, _nextIdleUsages) = (_nextIdleUsages, _idleUsages);
        Array.Clear(_nextIdleUsages);
        return usages;
    }

    private static bool SameProcessDetails(ProcessUsage previous, in ProcessCpuTimes current)
    {
        return previous.Name == current.Name && previous.WorkingSetBytes == current.WorkingSetBytes &&
               previous.ParentProcessId == current.ParentProcessId && previous.PrivateBytes == current.PrivateBytes &&
               previous.ThreadCount == current.ThreadCount && previous.HandleCount == current.HandleCount &&
               previous.ImagePath == (current.ImagePath ?? "") && previous.HasAppWindow == current.HasAppWindow &&
               previous.HasHadAppWindow == current.HasHadAppWindow && previous.NotResponding == current.NotResponding;
    }

    private ProcessUsage? ReusableIdleUsage(int previousSlot, in ProcessCpuTimes process,
        (string Description, string Product, string Publisher, string FileVersion, string ProductVersion) appNames)
    {
        return previousSlot < _idleUsages.Length && _idleUsages[previousSlot] is { } previous &&
               SameProcessDetails(previous, process) && SameAppDetails(previous, appNames)
            ? previous
            : null;
    }

    private static bool SameAppDetails(ProcessUsage previous,
        (string Description, string Product, string Publisher, string FileVersion, string ProductVersion) appNames)
    {
        return (previous.AppName, previous.ProductName, previous.Publisher, previous.FileVersion,
            previous.ProductVersion) == appNames;
    }

    private static readonly Comparison<ProcessUsage> BusiestFirst = (left, right) =>
    {
        var order = right.CpuPercent.CompareTo(left.CpuPercent);
        if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return order != 0 ? order : left.ProcessId.CompareTo(right.ProcessId);
    };
}
