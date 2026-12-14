using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MonCore.Monitoring;

public sealed record ServiceMetrics(double? Cpu, ulong? PrivateBytes, double? Io)
{
    public static readonly ServiceMetrics None = new(null, null, null);

    public static ServiceMetrics Sum(IReadOnlyList<ProcessUsage> processes)
    {
        if (processes.Count == 0) return None;
        double cpu = 0, io = 0;
        ulong memory = 0;
        bool hasMemory = true, hasIo = true;
        // Indexing avoids a boxed enumerator over the interface.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (var i = 0; i < processes.Count; i++)
        {
            var process = processes[i];
            cpu += process.CpuPercent;
            if (process.PrivateBytes is { } bytes) memory += bytes;
            else hasMemory = false;
            if (process.IoBytesPerSecond is { } rate) io += rate;
            else hasIo = false;
        }

        return new ServiceMetrics(cpu, hasMemory ? memory : null, hasIo ? io : null);
    }

    // The same sums as a one-member list, without allocating one.
    public static ServiceMetrics Of(ProcessUsage process)
    {
        return new ServiceMetrics(0d + process.CpuPercent, process.PrivateBytes,
            process.IoBytesPerSecond is { } io ? 0d + io : null);
    }
}

public sealed record ServiceGroup(
    string Key,
    IReadOnlyList<ServiceObservation> Services,
    ProcessUsage? Host,
    IReadOnlyList<ProcessUsage> Processes)
{
    public bool Shared => Services.Count > 1;

    public ServiceMetrics Metrics(bool workers)
    {
        return workers ? ServiceMetrics.Sum(Processes)
            : Host is null ? ServiceMetrics.None : ServiceMetrics.Of(Host);
    }
}

public sealed record ServiceFrame(MonitorSample Sample, IReadOnlyList<ServiceGroup> Groups, bool Available = true)
{
    private static readonly ConditionalWeakTable<ServiceFrame, ServiceFrameIndex> Indexes = new();

    /// <summary>Group lookup and metrics for this frame, built on first use; frames never change after capture.</summary>
    public ServiceFrameIndex Index => Indexes.GetValue(this, static frame => new ServiceFrameIndex(frame.Groups));
}

/// <summary>Per-frame lookups that every Services refresh needs for each retained frame.</summary>
public sealed class ServiceFrameIndex
{
    private readonly IReadOnlyList<ServiceGroup> _groups;
    private readonly Dictionary<string, int> _positions;
    private ServiceMetrics[]? _host, _workers;
    private double? _hostPeak, _workersPeak;

    public ServiceFrameIndex(IReadOnlyList<ServiceGroup> groups)
    {
        _groups = groups;
        _positions = new Dictionary<string, int>(groups.Count);
        for (var i = 0; i < groups.Count; i++) _positions.TryAdd(groups[i].Key, i);
    }

    /// <summary>Position of the group with this key in <see cref="ServiceFrame.Groups"/>, or -1.</summary>
    public int IndexOf(string key)
    {
        return _positions.GetValueOrDefault(key, -1);
    }

    public ServiceGroup? Find(string key)
    {
        return IndexOf(key) is var i and >= 0 ? _groups[i] : null;
    }

    public ServiceMetrics Metrics(int position, bool workers)
    {
        ref var metrics = ref workers ? ref _workers : ref _host;
        if (metrics is not null) return metrics[position];
        metrics = new ServiceMetrics[_groups.Count];
        for (var i = 0; i < metrics.Length; i++) metrics[i] = _groups[i].Metrics(workers);
        return metrics[position];
    }

    /// <summary>Busiest group CPU in this frame, counting a missing reading as zero.</summary>
    public double PeakCpu(bool workers)
    {
        ref var peak = ref workers ? ref _workersPeak : ref _hostPeak;
        if (peak is not null) return peak.Value;
        var busiest = 0d;
        for (var i = 0; i < _groups.Count; i++)
            if ((Metrics(i, workers).Cpu ?? 0) is var cpu && cpu > busiest)
                busiest = cpu;
        peak = busiest;
        return busiest;
    }
}

/// <summary>Observed ancestry, bounded to live lifetimes and current service hosts. Never groups by executable name.</summary>
/// <remarks>
/// Collections are reused between captures, and so are group keys, service arrays and unchanged groups, so the two
/// minutes of retained frames share them instead of each holding its own copies.
/// </remarks>
public sealed class ServiceTree
{
    // Each capture has one observation per PID. A cached entry also records its lifetime for the next capture.
    private Dictionary<int, ObservedOwner> _owners = [];
    private Dictionary<int, ObservedOwner> _nextOwners = [];

    private readonly record struct ObservedOwner(long CreationTicks, (int Pid, long Created) Host);

    private readonly Dictionary<int, ProcessUsage> _processes = [];
    private readonly Dictionary<int, List<ServiceObservation>> _servicesByPid = [];

    private readonly List<int> _hostPids = [];
    private readonly Dictionary<int, long> _previousHostCandidates = [];
    private long _previousProcessTimestamp;

    // A null value marks a service PID whose current process lifetime could not be verified.
    private readonly Dictionary<int, ProcessUsage?> _hosts = [];
    private readonly Dictionary<(int, long), List<ProcessUsage>> _members = [];
    private readonly Stack<List<ServiceObservation>> _spareServiceLists = [];

    private readonly Stack<List<ProcessUsage>> _spareMemberLists = [];

    // The previous capture's groups: hosts by lifetime, pending hosts by PID, host-less services by observation.
    private Dictionary<(int, long), ServiceGroup> _hostGroups = [];
    private Dictionary<(int, long), ServiceGroup> _nextHostGroups = [];
    private Dictionary<int, ServiceGroup> _pendingGroups = [];
    private Dictionary<int, ServiceGroup> _nextPendingGroups = [];
    private Dictionary<ServiceObservation, ServiceGroup> _serviceGroups = new(ReferenceEqualityComparer.Instance);
    private Dictionary<ServiceObservation, ServiceGroup> _nextServiceGroups = new(ReferenceEqualityComparer.Instance);

    private static readonly Comparison<ProcessUsage> ByProcessId = (left, right) =>
        left.ProcessId.CompareTo(right.ProcessId);

    public ServiceFrame Capture(MonitorSample sample, ServiceCatalog? catalog)
    {
        var moment = sample with { Processes = [] };
        if (catalog is null || sample.IsGap)
        {
            _owners.Clear();
            _previousHostCandidates.Clear();
            _previousProcessTimestamp = 0;
            return new ServiceFrame(moment, [], false);
        }

        Reset();
        IndexHosts(sample, catalog);
        AssignOwners();
        CollectMembers();
        return new ServiceFrame(moment, BuildGroups(catalog));
    }

    private void IndexHosts(MonitorSample sample, ServiceCatalog catalog)
    {
        // Add, not the indexer: a duplicate PID fails the pass rather than picking one entry.
        foreach (var process in sample.Processes) _processes.Add(process.ProcessId, process);
        IndexHostedServices(catalog.Services);
        var catalogTimestamp = catalog.MonotonicTimestamp;
        var bracketed = _previousProcessTimestamp > 0 && _previousProcessTimestamp < catalogTimestamp &&
                        catalogTimestamp <= sample.MonotonicTimestamp;
        foreach (var pid in _hostPids) _hosts.Add(pid, FindHost(pid, catalog.ObservedFileTime, bracketed));

        _previousHostCandidates.Clear();
        foreach (var pid in _hostPids)
        {
            if (_processes.TryGetValue(pid, out var process) && process.CreationTicks > 0)
                _previousHostCandidates.Add(pid, process.CreationTicks);
        }

        _previousProcessTimestamp = sample.MonotonicTimestamp;
    }

    private ProcessUsage? FindHost(int pid, long observedFileTime, bool bracketed)
    {
        if (!_processes.TryGetValue(pid, out var host) || host.CreationTicks <= 0) return null;
        if (host.CreationTicks <= observedFileTime) return host;

        // A wall-clock rollback can put creation in the future. The same process lifetime
        // on both sides of SCM enumeration proves it already existed when the PID was read.
        return bracketed && _previousHostCandidates.GetValueOrDefault(pid) == host.CreationTicks ? host : null;
    }

    private void IndexHostedServices(IReadOnlyList<ServiceObservation> services)
    {
        foreach (var service in services)
        {
            if (!service.HasHost) continue;
            if (!_servicesByPid.TryGetValue(service.ProcessId, out var list))
            {
                list = _spareServiceLists.TryPop(out var spare) ? spare : [];
                _servicesByPid.Add(service.ProcessId, list);
                _hostPids.Add(service.ProcessId);
            }

            list.Add(service);
        }
    }

    private void AssignOwners()
    {
        var next = _nextOwners;
        next.Clear();
        foreach (var process in _processes.Values)
        {
            // Each step moves to a strictly older parent lifetime, so the walk cannot revisit a process.
            var current = process;
            while (true)
            {
                if (_hosts.TryGetValue(current.ProcessId, out var host))
                {
                    if (host is not null)
                        next[process.ProcessId] = new(process.CreationTicks, (host.ProcessId, host.CreationTicks));
                    break;
                }

                if (TryGetCurrentOwner(current, out var owner))
                {
                    next[process.ProcessId] = new(process.CreationTicks, owner.Host);
                    break;
                }

                if (!_processes.TryGetValue(current.ParentProcessId, out var parent) ||
                    !IsOlderParent(parent.CreationTicks, current.CreationTicks)) break;
                current = parent;
            }
        }

        (_owners, _nextOwners) = (next, _owners);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetCurrentOwner(ProcessUsage process, out ObservedOwner owner)
    {
        return _owners.TryGetValue(process.ProcessId, out owner) && owner.CreationTicks == process.CreationTicks &&
               _hosts.TryGetValue(owner.Host.Pid, out var host) && host is not null &&
               host.CreationTicks == owner.Host.Created;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsOlderParent(long parentCreation, long childCreation)
    {
        return parentCreation > 0 && parentCreation < childCreation;
    }

    private void CollectMembers()
    {
        foreach (var process in _processes.Values)
        {
            if (!_owners.TryGetValue(process.ProcessId, out var owner)) continue;
            if (!_members.TryGetValue(owner.Host, out var list))
            {
                list = _spareMemberLists.TryPop(out var spare) ? spare : [];
                _members.Add(owner.Host, list);
            }

            list.Add(process);
        }
    }

    private List<ServiceGroup> BuildGroups(ServiceCatalog catalog)
    {
        var groups = new List<ServiceGroup>(catalog.Services.Count);
        _nextHostGroups.Clear();
        _nextPendingGroups.Clear();
        _nextServiceGroups.Clear();
        foreach (var pid in _hostPids) groups.Add(BuildHostGroup(pid));

        foreach (var service in catalog.Services)
        {
            if (service.HasHost) continue;
            if (!_serviceGroups.TryGetValue(service, out var group))
                group = new ServiceGroup("service:" + service.Name, [service], null, []);
            _nextServiceGroups[service] = group;
            groups.Add(group);
        }

        (_hostGroups, _nextHostGroups) = (_nextHostGroups, _hostGroups);
        (_pendingGroups, _nextPendingGroups) = (_nextPendingGroups, _pendingGroups);
        (_serviceGroups, _nextServiceGroups) = (_nextServiceGroups, _serviceGroups);
        return groups;
    }

    private ServiceGroup BuildHostGroup(int pid)
    {
        var services = _servicesByPid[pid];
        if (_hosts[pid] is { } host)
        {
            var lifetime = (pid, host.CreationTicks);
            var previous = _hostGroups.GetValueOrDefault(lifetime);
            ProcessUsage[] owned = [];
            if (_members.TryGetValue(lifetime, out var members))
            {
                members.Sort(ByProcessId);
                owned = [.. members];
            }

            var group = new ServiceGroup(previous?.Key ?? $"host:{pid}:{host.CreationTicks}",
                SameServices(previous, services) ? previous!.Services : [.. services], host, owned);
            _nextHostGroups[lifetime] = group;
            return group;
        }

        var pending = _pendingGroups.GetValueOrDefault(pid);
        var pendingGroup = SameServices(pending, services)
            ? pending!
            : new ServiceGroup($"pending:{pid}", [.. services], null, []);
        _nextPendingGroups[pid] = pendingGroup;
        return pendingGroup;
    }

    private void Reset()
    {
        _processes.Clear();
        foreach (var list in _servicesByPid.Values)
        {
            list.Clear();
            _spareServiceLists.Push(list);
        }

        _servicesByPid.Clear();
        _hostPids.Clear();
        _hosts.Clear();
        foreach (var list in _members.Values)
        {
            list.Clear();
            _spareMemberLists.Push(list);
        }

        _members.Clear();
    }

    // Observations are reused while a service is unchanged, so reference equality finds an unchanged host.
    private static bool SameServices(ServiceGroup? previous, List<ServiceObservation> services)
    {
        if (previous is null || previous.Services.Count != services.Count) return false;
        // ReSharper disable once LoopCanBeConvertedToQuery
        for (var i = 0; i < services.Count; i++)
            if (!ReferenceEquals(previous.Services[i], services[i]))
                return false;
        return true;
    }
}

/// <summary>Keep complete service frames separately from compacted process history, with an absolute frame cap.</summary>
public sealed class ServiceHistory
{
    public const int Seconds = 120;
    public const int MaximumObservations = 120_000;
    public int Capacity { get; private set; } = Seconds;
    public bool WasMemoryLimited { get; private set; }
    private readonly List<ServiceFrame> _frames = [];
    private int _observations;
    public IReadOnlyList<ServiceFrame> Frames => _frames;

    public void Add(ServiceFrame frame)
    {
        _frames.Add(frame);
        _observations += Cost(frame);
        Trim();
    }

    public void Resize(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        Trim();
    }

    private void Trim()
    {
        while (_frames.Count > 1 && (Age(_frames[0].Sample, _frames[^1].Sample) > Capacity ||
                                     _frames.Count > Capacity + 1 ||
                                     _observations > MaximumObservations))
        {
            WasMemoryLimited |= _observations > MaximumObservations;
            _observations -= Cost(_frames[0]);
            _frames.RemoveAt(0);
        }
    }

    private static int Cost(ServiceFrame frame)
    {
        return frame.Groups.Sum(g => g.Processes.Count + g.Services.Count);
    }

    private static double Age(MonitorSample oldest, MonitorSample newest)
    {
        return oldest.MonotonicTimestamp > 0 && newest.MonotonicTimestamp > 0
            ? (newest.MonotonicTimestamp - oldest.MonotonicTimestamp) / (double)Stopwatch.Frequency
            : (newest.Timestamp - oldest.Timestamp).TotalSeconds;
    }

    public ServiceFrame? Find(MonitorSample? sample)
    {
        return sample is null
            ? _frames.LastOrDefault()
            : _frames.LastOrDefault(f =>
                f.Sample.MonotonicTimestamp == sample.MonotonicTimestamp && f.Sample.Timestamp == sample.Timestamp);
    }
}