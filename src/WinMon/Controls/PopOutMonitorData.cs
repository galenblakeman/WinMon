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
    ServiceObservation? Service = null, bool SharedHost = false, bool Exited = false,
    bool NetworkIncomplete = false, double? ReadIoRate = null, double? WriteIoRate = null,
    long? ThreadCount = null, long? HandleCount = null, bool HasLiveSample = false, ulong? ResidentBytes = null)
{
    internal static PopOutReading Observe(PopOutTarget target, MonitorSample sample, bool full,
        ServiceFrame? services, ProcessNetworkFrame? network)
    {
        if (sample.IsGap || sample.ResourceOnly) return new(CreateChart(sample));
        if (target.Kind == PopOutTargetKind.Service)
            return ObserveService(target, sample, full, services, network);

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

        if (members.Count > 0)
            return Summarize(sample, members, network, full, target.Kind == PopOutTargetKind.App ? target.Key : null);
        // A retained compact sample may omit idle processes. Only a complete live observation establishes absence.
        var absent = full && sample.UnavailableProcesses == 0 &&
                     (sample.TotalCpuPercent is not null || sample.IndependentProcessReadings);
        var inactiveCount = absent && target.Kind == PopOutTargetKind.App ? 0L : (long?)null;
        return new(CreateChart(sample), absent ? 0 : null,
            Exited: (absent || full && pidReused) && target.Kind == PopOutTargetKind.Process,
            ThreadCount: inactiveCount, HandleCount: inactiveCount);
    }

    private static PopOutReading ObserveService(PopOutTarget target, MonitorSample sample, bool full,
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
                return Summarize(sample, members, network, full) with { Service = service };
            }
        }

        return new(CreateChart(sample));
    }

    private static PopOutReading Summarize(MonitorSample sample, IReadOnlyList<ProcessUsage> members,
        ProcessNetworkFrame? network, bool full, string? appKey = null)
    {
        double? cpu = 0;
        ulong? memory = 0;
        long? threads = 0, handles = 0;
        double? io = 0, readIo = 0, writeIo = 0;
        var gpuByEngine = new Dictionary<(string Adapter, string Engine), double>();
        foreach (var process in members)
        {
            cpu += Valid(process.ObservedCpuPercent);
            memory += process.PrivateBytes;
            threads += process.ThreadCount;
            handles += process.HandleCount;
            io += Valid(process.IoBytesPerSecond);
            readIo += Valid(process.ReadIoBytesPerSecond);
            writeIo += Valid(process.WriteIoBytesPerSecond);
            if (Valid(process.GpuPercent) is { } gpu)
            {
                var engine = (process.GpuId, process.GpuEngine);
                gpuByEngine[engine] = gpuByEngine.GetValueOrDefault(engine) + gpu;
            }
        }

        KeyValuePair<(string Adapter, string Engine), double>? busiest = gpuByEngine.Count == 0
            ? null
            : gpuByEngine.MaxBy(entry => entry.Value);
        var (receive, send, incomplete) = Traffic(members, network, appKey);
        var chart = CreateChart(sample, Percent(cpu), memory, Percent(busiest?.Value), receive, send, busiest?.Key,
            Valid(readIo), Valid(writeIo));
        // A compacted app observation can omit idle members even if exactly one member is retained.
        var resident = members.Count == 1 && (appKey is null || sample.CompactedProcesses == 0)
            ? members[0].WorkingSetBytes : null;
        return new(chart, members.Count, Valid(io), NetworkIncomplete: incomplete,
            ReadIoRate: Valid(readIo), WriteIoRate: Valid(writeIo), ThreadCount: threads, HandleCount: handles,
            HasLiveSample: full, ResidentBytes: resident);
    }

    private static string SampleGpuAdapterName(ResourceSample resources, string adapter)
    {
        if (adapter.Length == 0) return "";
        if (resources.GpuName.Length > 0 && StringComparer.OrdinalIgnoreCase.Equals(resources.GpuId, adapter))
            return resources.GpuName;
        return resources.GpuThermals.FirstOrDefault(reading =>
            StringComparer.OrdinalIgnoreCase.Equals(reading.AdapterId, adapter))?.Name ?? "";
    }

    private static (double? Receive, double? Send, bool Incomplete) Traffic(IReadOnlyList<ProcessUsage> members,
        ProcessNetworkFrame? network, string? appKey)
    {
        const ProcessNetworkQuality unusable = ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp;
        const ProcessNetworkQuality incomplete =
            ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded | ProcessNetworkQuality.Discontinuity;
        if (network is null || (network.Quality & unusable) != 0) return default;

        var pending = members.Select(member => member.Identity).ToHashSet();
        if (appKey is not null)
        {
            // Connections can still identify a traffic owner omitted from a compacted CPU observation.
            foreach (var owner in network.Owners)
                if (StringComparer.OrdinalIgnoreCase.Equals(ProcessRanking.GroupKey(owner), appKey))
                    pending.Add(owner.Identity);
        }

        double receive = 0, send = 0;
        var hasRates = false;
        foreach (var reading in network.Processes)
        {
            if (pending.Count == 0) break;
            var identity = reading.Identity;
            if (!pending.Remove(identity) || reading.IsCurrent == false ||
                network.CurrentLifetimes?.Contains(identity) == false) continue;
            if (Valid(reading.ReceiveBytesPerSecond) is not { } rx || Valid(reading.SendBytesPerSecond) is not { } tx)
                return default;
            receive += rx;
            send += tx;
            hasRates = true;
        }

        if (!hasRates || !double.IsFinite(receive) || !double.IsFinite(send)) return default;
        return (receive, send, pending.Count > 0 || (network.Quality & incomplete) != 0);
    }

    private static MonitorSample CreateChart(MonitorSample sample, double? cpu = null, ulong? memory = null,
        double? gpu = null, double? receive = null, double? send = null,
        (string Adapter, string Engine)? busiest = null, double? readIo = null, double? writeIo = null)
    {
        // Adapt to the existing chart's slots. This projection carries target readings only.
        return new MonitorSample(sample.Timestamp.ToLocalTime(), cpu, [], 0, sample.IsGap, sample.MonotonicTimestamp)
        {
            Resources = new ResourceSample
            {
                UsedMemoryBytes = memory,
                TotalMemoryBytes = sample.Resources.CommitLimitBytes,
                GpuPercent = gpu,
                GpuId = busiest?.Adapter ?? "",
                GpuEngine = busiest?.Engine ?? "",
                GpuName = busiest is { } engine ? SampleGpuAdapterName(sample.Resources, engine.Adapter) : "",
                // These slots represent target-wide process I/O only in the pop-out projection.
                DiskReadBytesPerSecond = readIo,
                DiskWriteBytesPerSecond = writeIo,
                ReceiveBytesPerSecond = receive,
                SendBytesPerSecond = send
            }
        };
    }

    private static double? Valid(double? value) => value is >= 0 && double.IsFinite(value.Value) ? value : null;

    private static double? Percent(double? value) => Valid(value) is { } number ? Math.Min(100, number) : null;
}
