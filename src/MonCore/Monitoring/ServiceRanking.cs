namespace MonCore.Monitoring;

/// <summary>Five-second CPU/I/O averages; memory and membership are from the selected latest frame.</summary>
public sealed record ServiceRanking(
    IReadOnlyDictionary<string, ServiceMetrics> Groups,
    IReadOnlyDictionary<(int Pid, long Created), ServiceMetrics> Processes,
    int IntervalCount)
{
    public static ServiceRanking Build(IReadOnlyList<ServiceFrame> history, bool workers)
    {
        if (history.Count == 0)
            return new ServiceRanking(new Dictionary<string, ServiceMetrics>(),
                new Dictionary<(int, long), ServiceMetrics>(), 0);
        // Missing service discovery breaks the service window even if CPU collection continued.
        var samples = history.Select(f => f.Available ? f.Sample : f.Sample with { IsGap = true }).ToArray();
        var first = ProcessRanking.WindowStart(samples);
        var count = history.Count - first;
        // Reused on each thread and cleared on exit, like ProcessRanking's totals.
        var groups = _scratchGroups ??= [];
        var processes = _scratchProcesses ??= [];
        try
        {
            return Build(history, workers, first, count, groups, processes);
        }
        finally
        {
            groups.Clear();
            processes.Clear();
        }
    }

    [ThreadStatic] private static Dictionary<string, Totals>? _scratchGroups;
    [ThreadStatic] private static Dictionary<(int, long), Totals>? _scratchProcesses;

    private static ServiceRanking Build(IReadOnlyList<ServiceFrame> history, bool workers, int first, int count,
        Dictionary<string, Totals> groups, Dictionary<(int, long), Totals> processes)
    {
        var duration = 0d;
        for (var i = first; i < history.Count; i++)
        {
            var frame = history[i];
            var seconds = ProcessRanking.IntervalWeight(frame.Sample);
            duration += seconds;
            for (var j = 0; j < frame.Groups.Count; j++)
            {
                var group = frame.Groups[j];
                groups.TryGetValue(group.Key, out var groupTotal);
                groups[group.Key] = groupTotal.Add(frame.Index.Metrics(j, workers), seconds);
                foreach (var process in group.Processes)
                {
                    var key = (process.ProcessId, process.CreationTicks);
                    processes.TryGetValue(key, out var processTotal);
                    processes[key] = processTotal.Add(process.CpuPercent, process.IoBytesPerSecond, seconds);
                }
            }
        }

        var latest = history[^1];
        // Add, like ToDictionary: a duplicate key is an error, not a silent choice.
        var groupMetrics = new Dictionary<string, ServiceMetrics>(latest.Groups.Count);
        var processMetrics = new Dictionary<(int, long), ServiceMetrics>();
        for (var j = 0; j < latest.Groups.Count; j++)
        {
            var group = latest.Groups[j];
            groupMetrics.Add(group.Key,
                groups.GetValueOrDefault(group.Key).Average(duration, latest.Index.Metrics(j, workers).PrivateBytes));
            foreach (var process in group.Processes)
            {
                var key = (process.ProcessId, process.CreationTicks);
                processMetrics.Add(key, processes.GetValueOrDefault(key).Average(duration, process.PrivateBytes));
            }
        }

        return new ServiceRanking(groupMetrics, processMetrics, count);
    }

    private readonly record struct Totals(double Cpu, double Io, bool HasCpu, bool HasIo)
    {
        public Totals Add(ServiceMetrics metrics, double seconds)
        {
            return Add(metrics.Cpu, metrics.Io, seconds);
        }

        public Totals Add(double? cpu, double? io, double seconds)
        {
            return new Totals(Cpu + (cpu ?? 0) * seconds, Io + (io ?? 0) * seconds,
                HasCpu || cpu.HasValue, HasIo || io.HasValue);
        }

        // Match ProcessRanking: weight each interval by its seconds over the whole window; no readable I/O
        // remains unavailable.
        public ServiceMetrics Average(double duration, ulong? memory)
        {
            return new ServiceMetrics(duration > 0 && HasCpu ? Cpu / duration : null,
                memory, duration > 0 && HasIo ? Io / duration : null);
        }
    }
}