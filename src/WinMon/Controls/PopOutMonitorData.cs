using MonCore.Monitoring;

namespace WinMon.Controls;

internal enum PopOutTargetKind { Process, App, Service }

internal sealed record PopOutTarget(
    PopOutTargetKind Kind, string Key, string Name, string Detail,
    ProcessLifetimeIdentity Lifetime = default, bool IncludeWorkers = false)
{
    internal static PopOutTarget ForProcess(ProcessUsage process, bool grouped, string name)
    {
        return grouped
            ? ForApp(ProcessRanking.GroupKey(process), name, process.Name)
            : new(PopOutTargetKind.Process, "", name,
                JoinDetails(process.Name, Strings.Format(Strings.PID, process.ProcessId)), process.Identity);
    }

    internal static PopOutTarget ForApp(string key, string name, string executable)
    {
        return new(PopOutTargetKind.App, key, name, executable);
    }

    internal static string JoinDetails(string first, string second)
    {
        return first.Length == 0 ? second : second.Length == 0 ? first : first + " · " + second;
    }
}

internal sealed record PopOutReading(
    MonitorSample Chart, int? ProcessCount = null, double? IoRate = null,
    ServiceObservation? Service = null, bool SharedHost = false, bool Exited = false)
{
    internal static PopOutReading Observe(PopOutTarget target, MonitorSample sample, bool full,
        ServiceFrame? services, ProcessNetworkFrame? network)
    {
        if (sample.IsGap || sample.ResourceOnly) return new(CreateChart(sample));
        if (target.Kind == PopOutTargetKind.Service)
            return ObserveService(target, sample, services, network);

        List<ProcessUsage> members = [];
        var pidReused = false;
        foreach (var process in sample.Processes)
        {
            if (target.Kind == PopOutTargetKind.Process)
            {
                if (process.Identity != target.Lifetime)
                {
                    pidReused |= process.ProcessId == target.Lifetime.ProcessId && process.CreationTicks > 0;
                    continue;
                }
                members.Add(process);
                break;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(ProcessRanking.GroupKey(process), target.Key))
                members.Add(process);
        }

        if (members.Count > 0) return Summarize(sample, members, network);
        // A retained compact sample may omit idle processes. Only a complete live observation establishes absence.
        var absent = full && sample.UnavailableProcesses == 0 &&
                     (sample.TotalCpuPercent is not null || sample.IndependentProcessReadings);
        return new(CreateChart(sample), absent ? 0 : null,
            Exited: (absent || full && pidReused) && target.Kind == PopOutTargetKind.Process);
    }

    private static PopOutReading ObserveService(PopOutTarget target, MonitorSample sample,
        ServiceFrame? frame, ProcessNetworkFrame? network)
    {
        if (frame is not { Available: true }) return new(CreateChart(sample));
        foreach (var group in frame.Groups)
        {
            foreach (var service in group.Services)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(service.Name, target.Key)) continue;
                if (group.Shared || group.Host is null)
                    return new(CreateChart(sample), Service: service, SharedHost: group.Shared);
                IReadOnlyList<ProcessUsage> members = target.IncludeWorkers && group.Processes.Count > 0
                    ? group.Processes
                    : [group.Host];
                return Summarize(sample, members, network) with { Service = service };
            }
        }

        return new(CreateChart(sample));
    }

    private static PopOutReading Summarize(MonitorSample sample, IReadOnlyList<ProcessUsage> members,
        ProcessNetworkFrame? network)
    {
        double? cpu = 0;
        ulong? memory = 0;
        double? io = 0;
        var gpuByEngine = new Dictionary<(string Adapter, string Engine), double>();
        foreach (var process in members)
        {
            cpu += Valid(process.ObservedCpuPercent);
            memory += process.PrivateBytes;
            io += Valid(process.IoBytesPerSecond);
            if (Valid(process.GpuPercent) is { } gpu)
            {
                var engine = (process.GpuId, process.GpuEngine);
                gpuByEngine[engine] = gpuByEngine.GetValueOrDefault(engine) + gpu;
            }
        }

        var gpuPercent = gpuByEngine.Count == 0 ? (double?)null : gpuByEngine.Values.Max();
        var (receive, send) = Traffic(members, network);
        return new(CreateChart(sample, Percent(cpu), memory, Percent(gpuPercent), receive, send), members.Count,
            Valid(io));
    }

    private static (double? Receive, double? Send) Traffic(IReadOnlyList<ProcessUsage> members,
        ProcessNetworkFrame? network)
    {
        const ProcessNetworkQuality unusable = ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp |
            ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded | ProcessNetworkQuality.Discontinuity;
        if (network is null || (network.Quality & unusable) != 0) return default;
        double? receive = 0, send = 0;
        var readings = network.Processes;
        foreach (var process in members)
        {
            if (network.CurrentLifetimes?.Contains(process.Identity) == false) return default;
            var reading = readings.FirstOrDefault(item => item.Identity == process.Identity && item.IsCurrent != false);
            receive += Valid(reading?.ReceiveBytesPerSecond);
            send += Valid(reading?.SendBytesPerSecond);
        }

        return (Valid(receive), Valid(send));
    }

    private static MonitorSample CreateChart(MonitorSample sample, double? cpu = null, ulong? memory = null,
        double? gpu = null, double? receive = null, double? send = null)
    {
        // Adapt to the existing chart's slots. This projection carries target readings only.
        return new MonitorSample(sample.Timestamp.ToLocalTime(), cpu, [], 0, sample.IsGap, sample.MonotonicTimestamp)
        {
            Resources = new ResourceSample
            {
                UsedMemoryBytes = memory,
                TotalMemoryBytes = sample.Resources.CommitLimitBytes,
                GpuPercent = gpu,
                ReceiveBytesPerSecond = receive,
                SendBytesPerSecond = send
            }
        };
    }

    private static double? Valid(double? value) => value is >= 0 && double.IsFinite(value.Value) ? value : null;

    private static double? Percent(double? value) => Valid(value) is { } number ? Math.Min(100, number) : null;
}
