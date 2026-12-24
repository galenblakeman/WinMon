namespace MonCore.Monitoring;

/// <summary>Bound history memory by keeping only the process entries that ranking and sparklines can use.</summary>
/// <remarks>
/// A sample lists about a thousand processes, but in any one second most read zero CPU, I/O, GPU and GPU memory.
/// Those are dropped and counted in <see cref="MonitorSample.CompactedProcesses"/>, except the largest working
/// sets and largest thread/handle counts, which point-in-time ranking needs.
/// Averages treat a dropped process as zero for that interval.
/// Processes that have shown an app window are also retained, including later background observations.
/// </remarks>
public static class ProcessRetention
{
    /// <summary>Largest working sets and counts kept for finite Top N choices.</summary>
    public const int LargestByMemory = 50;

    public static MonitorSample Compact(MonitorSample sample, int largestByMemory = LargestByMemory,
        Func<ProcessUsage, bool>? retain = null, bool retainAll = false)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (retainAll || sample.Processes.Count <= largestByMemory) return sample;
        var threshold = WorkingSetThreshold(sample.Processes, largestByMemory);
        var threadThreshold = CountThreshold(sample.Processes, largestByMemory, true);
        var handleThreshold = CountThreshold(sample.Processes, largestByMemory, false);
        ProcessUsage[] kept =
        [
            .. sample.Processes.Where(p => retain?.Invoke(p) == true || HasActivity(p) ||
                                           p.WorkingSetBytes >= threshold || p.ThreadCount >= threadThreshold ||
                                           p.HandleCount >= handleThreshold)
        ];
        return kept.Length == sample.Processes.Count
            ? sample
            : sample with
            {
                Processes = kept,
                CompactedProcesses = sample.CompactedProcesses + sample.Processes.Count - kept.Length
            };
    }

    private static bool HasActivity(ProcessUsage process)
    {
        return process.HasHadAppWindow || process.HasAppWindow == true || !process.CpuAvailable ||
               process.CpuPercent > 0 || process.GpuPercent is not null || process.GpuMemoryBytes > 0 ||
               process.IoBytesPerSecond > 0 ||
               (process.IoBytesPerSecond is null && (process.ReadIoBytesPerSecond > 0 || process.WriteIoBytesPerSecond > 0));
    }

    private static ulong WorkingSetThreshold(IReadOnlyList<ProcessUsage> processes, int count)
    {
        // A small min-heap finds the Nth-largest working set without sorting every process each second.
        var largest = new PriorityQueue<ProcessUsage, ulong>(count + 1);
        foreach (var process in processes)
        {
            if (process.WorkingSetBytes is not { } bytes) continue;
            largest.Enqueue(process, bytes);
            if (largest.Count > count) largest.Dequeue();
        }

        // Ties at the cut-off are all kept, so ranking never depends on which equal entry survived.
        return largest.Count == count && largest.TryPeek(out _, out var smallest) ? smallest : 0UL;
    }

    // Keep the largest counts even for CPU-idle processes, so historical count ranking has its top rows.
    private static long CountThreshold(IReadOnlyList<ProcessUsage> processes, int count, bool threads)
    {
        var largest = new PriorityQueue<long, long>(count + 1);
        foreach (var process in processes)
        {
            if ((threads ? process.ThreadCount : process.HandleCount) is not { } value) continue;
            largest.Enqueue(value, value);
            if (largest.Count > count) largest.Dequeue();
        }

        return largest.Count == count && largest.TryPeek(out var smallest, out _) ? smallest : 0;
    }
}
