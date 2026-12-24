using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MonCore.Monitoring;

/// <summary>Column that orders the process list.</summary>
public enum ProcessSort
{
    /// <summary>Five-second average share of total machine CPU.</summary>
    Cpu,

    /// <summary>Busiest GPU engine, averaged over readable intervals.</summary>
    Gpu,

    /// <summary>Latest resident working set; only processes present in the newest sample.</summary>
    Memory,

    /// <summary>Five-second average read/write I/O.</summary>
    Io,

    /// <summary>Latest thread count of processes present in the newest sample.</summary>
    Threads,

    /// <summary>Latest open handle count of processes present in the newest sample.</summary>
    Handles,

    /// <summary>Latest memory in use on the monitored GPU; only processes present in the newest sample.</summary>
    GpuMemory
}

/// <summary>
/// Ranks processes by CPU, GPU, memory, I/O, threads, handles or GPU memory over a short window ending at one sample.
/// </summary>
/// <remarks>
/// Windows charges process CPU time in clock ticks (about 15.6 ms), so in any single one-second
/// interval most lightly active processes read exactly zero. Averaging a few intervals keeps the
/// ranked list stable, and a process stays listed while any interval in the window measured it.
/// </remarks>
/// <param name="Processes">Processes active in the selected metric, busiest first. Memory is the latest reading; I/O is averaged over the window and GPU over readable intervals.</param>
/// <param name="TotalCpuPercent">Average total machine CPU over the same intervals, or <see langword="null"/> with no measurable interval.</param>
/// <param name="IntervalCount">Number of measured intervals averaged.</param>
public sealed record ProcessRanking(IReadOnlyList<ProcessUsage> Processes, double? TotalCpuPercent, int IntervalCount)
{
    /// <summary>Default averaging window in seconds.</summary>
    public const int DefaultWindowSeconds = 5;

    // Consecutive samples further apart than this are a recording gap, matching the chart.
    private const double GapSeconds = 2.5;

    /// <summary>Rank processes over the window ending at the last of <paramref name="history"/>.</summary>
    /// <param name="history">Chronological samples; the last one is the live or selected sample.</param>
    /// <param name="windowSeconds">Averaging window; with one-second sampling it covers that many intervals.</param>
    /// <param name="sort">Ranking column; missing GPU, memory or I/O readings never become zero.</param>
    /// <param name="grouped">Combine processes of the same executable into one row each.</param>
    /// <param name="includeInactive">Include observed processes even without activity or a reading in the sort column, for search.</param>
    /// <param name="identityPolicy">Executable identity comparison; the Windows policy when omitted.</param>
    /// <returns>The ranking, empty when the last sample is a gap or has no CPU reading.</returns>
    public static ProcessRanking Rank(IReadOnlyList<MonitorSample> history, int windowSeconds = DefaultWindowSeconds,
        ProcessSort sort = ProcessSort.Cpu, bool grouped = false, bool includeInactive = false,
        ProcessIdentityPolicy? identityPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);
        var policy = identityPolicy ?? ProcessIdentityPolicy.Windows;
        var window = new List<MonitorSample>(windowSeconds + 1);
        var first = WindowStart(history, windowSeconds);
        for (var i = history.Count - 1; i >= first; i--) window.Add(history[i]);
        if (window.Count == 0) return new ProcessRanking([], null, 0);
        var (duration, machineCpu) = WindowCpu(window);
        if (grouped && !ReferenceEquals(policy, ProcessIdentityPolicy.Windows))
            return RankExecutableGroups(window, policy, sort, includeInactive, duration, machineCpu);
        return RankByLifetime(window, policy, sort, grouped, includeInactive, duration, machineCpu);
    }

    private static ProcessRanking RankByLifetime(List<MonitorSample> window, ProcessIdentityPolicy policy,
        ProcessSort sort, bool grouped, bool includeInactive, double duration, double? machineCpu)
    {
        // Reused on each thread: for ~1,000 processes, new collections would land on the large object heap on
        // every refresh. Cleared again on exit so they do not keep samples alive.
        var newest = _scratchNewest ??= [];
        var totals = _scratchTotals ??= [];
        var groups = grouped ? GetGroupScratch(policy) : null;
        try
        {
            // Memory and counts are point-in-time readings: exclude processes that exited earlier in the window.
            foreach (var process in window[0].Processes) newest.Add(process.Identity);
            AccumulateWindow(window, totals);
            var (individual, measuredCpu) = CreateRows(duration, totals, newest, groups, policy, sort,
                includeInactive);
            var ranked = OrderRows(individual, groups, sort, grouped, includeInactive);
            return new ProcessRanking(ranked, machineCpu, window.Count)
                { MeasuredCpuPercent = measuredCpu };
        }
        finally
        {
            ClearScratch(newest, totals, groups);
        }
    }

    // exec changes the executable within a lifetime. Keep its old activity in the old group, while only the
    // newest executable contributes current memory/counts. Windows keeps its allocation-free scratch path.
    private static ProcessRanking RankExecutableGroups(List<MonitorSample> window, ProcessIdentityPolicy policy,
        ProcessSort sort, bool includeInactive, double duration, double? machineCpu)
    {
        var (totals, newest) = GetExecutableScratch(policy);
        var groups = GetGroupScratch(policy);
        try
        {
            foreach (var process in window[0].Processes)
                newest.Add(new ExecutableLifetime(process.Identity, ExecutableForRanking(process, policy)));
            AccumulateExecutableWindow(window, policy, totals);
            var measuredCpu = CreateExecutableGroups(duration, policy, totals, newest, groups);
            return new ProcessRanking(OrderRows([], groups, sort, true, includeInactive),
                machineCpu, window.Count) { MeasuredCpuPercent = measuredCpu };
        }
        finally
        {
            totals.Clear();
            newest.Clear();
            RecycleGroupMembers(groups);
        }
    }

    private static (Dictionary<ExecutableLifetime, WindowTotals>, HashSet<ExecutableLifetime>) GetExecutableScratch(
        ProcessIdentityPolicy policy)
    {
        if (_scratchExecutableTotals?.Comparer is not ExecutableLifetimeComparer comparer ||
            !ReferenceEquals(comparer.Comparer, policy.Comparer))
        {
            comparer = new ExecutableLifetimeComparer(policy.Comparer);
            _scratchExecutableTotals = new Dictionary<ExecutableLifetime, WindowTotals>(comparer);
            _scratchExecutableNewest = new HashSet<ExecutableLifetime>(comparer);
        }

        return (_scratchExecutableTotals, _scratchExecutableNewest!);
    }

    private static void AccumulateExecutableWindow(List<MonitorSample> window, ProcessIdentityPolicy policy,
        Dictionary<ExecutableLifetime, WindowTotals> totals)
    {
        foreach (var sample in window)
        {
            var seconds = IntervalWeight(sample);
            foreach (var process in sample.Processes)
            {
                var key = new ExecutableLifetime(process.Identity, ExecutableForRanking(process, policy));
                ref var total = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, key, out _);
                total.Add(process, seconds);
            }
        }
    }

    private static double CreateExecutableGroups(double duration, ProcessIdentityPolicy policy,
        Dictionary<ExecutableLifetime, WindowTotals> totals, HashSet<ExecutableLifetime> newest,
        Dictionary<string, List<Member>> groups)
    {
        var measuredCpu = 0d;
        foreach (var (key, total) in totals)
        {
            var cpu = total.AverageCpu(duration, out var cpuAvailable);
            measuredCpu += cpu;
            var groupKey = ReferenceEquals(policy, ProcessIdentityPolicy.ExactPaths)
                ? policy.ExecutableKey(total.Latest!)
                : key.Executable;
            var members = GetGroupMembers(groups, groupKey);
            members.Add(total.ToMember(cpu, total.AverageIo(duration), total.AverageGpu(), newest.Contains(key),
                cpuAvailable));
        }

        return measuredCpu;
    }

    [ThreadStatic] private static Dictionary<ExecutableLifetime, WindowTotals>? _scratchExecutableTotals;
    [ThreadStatic] private static HashSet<ExecutableLifetime>? _scratchExecutableNewest;

    // The lifetime already distinguishes unreadable ExactPaths identities. Use the original path internally
    // instead of allocating its public "path:" prefix for every process in every interval.
    private static string ExecutableForRanking(ProcessUsage process, ProcessIdentityPolicy policy)
    {
        return ReferenceEquals(policy, ProcessIdentityPolicy.ExactPaths)
            ? process.ImagePath
            : policy.ExecutableKey(process);
    }

    private readonly record struct ExecutableLifetime(ProcessLifetimeIdentity Lifetime, string Executable);

    private sealed class ExecutableLifetimeComparer(StringComparer comparer) : IEqualityComparer<ExecutableLifetime>
    {
        public StringComparer Comparer { get; } = comparer;

        public bool Equals(ExecutableLifetime x, ExecutableLifetime y)
        {
            return x.Lifetime == y.Lifetime && Comparer.Equals(x.Executable, y.Executable);
        }

        public int GetHashCode(ExecutableLifetime value)
        {
            return HashCode.Combine(value.Lifetime, Comparer.GetHashCode(value.Executable));
        }
    }

    private static void AccumulateWindow(List<MonitorSample> window,
        Dictionary<ProcessLifetimeIdentity, WindowTotals> totals)
    {
        // Newest first: the first entry seen for a process carries its latest name and memory.
        foreach (var sample in window)
        {
            var seconds = IntervalWeight(sample);
            foreach (var process in sample.Processes)
            {
                // Update in place: a second hash lookup per process would magnify the identity checks' cost.
                ref var total = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, process.Identity, out _);
                total.Add(process, seconds);
            }
        }
    }

    private static (double Duration, double? Cpu) WindowCpu(List<MonitorSample> window)
    {
        double duration = 0, observed = 0, weighted = 0;
        foreach (var sample in window)
        {
            var seconds = IntervalWeight(sample);
            duration += seconds;
            if (sample.TotalCpuPercent is not { } cpu) continue;
            observed += seconds;
            weighted += cpu * seconds;
        }

        return (duration, observed > 0 ? weighted / observed : null);
    }

    // Fixtures and callers without interval metadata retain the nominal one-second weight.
    internal static double IntervalWeight(MonitorSample sample)
    {
        return sample.IntervalSeconds > 0 && double.IsFinite(sample.IntervalSeconds) ? sample.IntervalSeconds : 1;
    }

    private static (List<ProcessUsage> Rows, double MeasuredCpu) CreateRows(double duration,
        Dictionary<ProcessLifetimeIdentity, WindowTotals> totals,
        HashSet<ProcessLifetimeIdentity> newest, Dictionary<string, List<Member>>? groups, ProcessIdentityPolicy policy,
        ProcessSort sort, bool includeInactive)
    {
        var measuredCpu = 0d;
        var individual = new List<ProcessUsage>();
        foreach (var (key, total) in totals)
        {
            var cpu = total.AverageCpu(duration, out var cpuAvailable);
            measuredCpu += cpu;
            // Like CPU, intervals without an entry are idle (compacted) and count as zero.
            var io = total.AverageIo(duration);
            var gpu = total.AverageGpu();
            // Groups need every member, but only each group's busiest member becomes a row.
            if (groups is not null)
            {
                var groupKey = policy.ExecutableKey(total.Latest!);
                GetGroupMembers(groups, groupKey).Add(total.ToMember(cpu, io, gpu, newest.Contains(key), cpuAvailable));
                continue;
            }

            if (includeInactive || ListedIndividual(sort, newest, key, total.Latest!, cpu, io, gpu, cpuAvailable))
                individual.Add(total.ToRow(cpu, io, gpu, cpuAvailable));
        }

        return (individual, measuredCpu);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ListedIndividual(ProcessSort sort, HashSet<ProcessLifetimeIdentity> newest,
        ProcessLifetimeIdentity key,
        ProcessUsage latest, double cpu, double? io, double? gpu, bool cpuAvailable)
    {
        return (sort != ProcessSort.Cpu || cpuAvailable) &&
               Listed(sort, cpu, io, gpu, latest.WorkingSetBytes, IsPointInTimeSort(sort) && newest.Contains(key),
                   latest.ThreadCount, latest.HandleCount, latest.GpuMemoryBytes);
    }

    private static bool IsPointInTimeSort(ProcessSort sort)
    {
        return sort is ProcessSort.Memory or ProcessSort.Threads or ProcessSort.Handles or ProcessSort.GpuMemory;
    }

    private static Dictionary<string, List<Member>> GetGroupScratch(ProcessIdentityPolicy policy)
    {
        if (_scratchGroups is null || !ReferenceEquals(_scratchGroups.Comparer, policy.Comparer))
            _scratchGroups = new Dictionary<string, List<Member>>(policy.Comparer);
        return _scratchGroups;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<Member> GetGroupMembers(Dictionary<string, List<Member>> groups, string groupKey)
    {
        if (!groups.TryGetValue(groupKey, out var members))
        {
            members = _spareMembers?.TryPop(out var spare) == true ? spare : [];
            groups.Add(groupKey, members);
        }

        return members;
    }

    private static ProcessUsage[] OrderRows(List<ProcessUsage> individual, Dictionary<string, List<Member>>? groups,
        ProcessSort sort, bool grouped, bool includeInactive)
    {
        // Groups sum private bytes (working sets share pages); a grouped row is current if any member is.
        var ranked = (groups is not null
                ? Group(groups).Where(p => includeInactive || Listed(sort, p.CpuPercent, p.IoBytesPerSecond,
                    p.GpuPercent, p.PrivateBytes, true, p.ThreadCount, p.HandleCount,
                    p.GpuMemoryBytes))
                : individual)
            .OrderByDescending(p => sort switch
            {
                ProcessSort.Gpu => p.GpuPercent ?? 0,
                ProcessSort.Memory => (grouped ? p.PrivateBytes : p.WorkingSetBytes) ?? 0,
                ProcessSort.Io => p.IoBytesPerSecond ?? 0,
                ProcessSort.Threads => p.ThreadCount ?? 0,
                ProcessSort.Handles => p.HandleCount ?? 0,
                ProcessSort.GpuMemory => p.GpuMemoryBytes ?? 0,
                _ => p.ObservedCpuPercent ?? double.NegativeInfinity
            })
            .ThenBy(p => p.ProcessId)
            .ToArray();
        return ranked;
    }

    private static void ClearScratch(HashSet<ProcessLifetimeIdentity> newest,
        Dictionary<ProcessLifetimeIdentity, WindowTotals> totals, Dictionary<string, List<Member>>? groups)
    {
        newest.Clear();
        totals.Clear();
        if (groups is not null) RecycleGroupMembers(groups);
    }

    private static void RecycleGroupMembers(Dictionary<string, List<Member>> groups)
    {
        var spares = _spareMembers ??= [];
        foreach (var members in groups.Values)
        {
            members.Clear();
            spares.Push(members);
        }

        groups.Clear();
    }

    /// <summary>Average CPU of every measured process in the window, whatever the sort; zero with no measurable interval.</summary>
    public double MeasuredCpuPercent { get; init; }

    /// <summary>Shared interval selection for process and service rankings, including jitter and gap boundaries.</summary>
    public static int WindowStart(IReadOnlyList<MonitorSample> history, int windowSeconds = DefaultWindowSeconds)
    {
        var first = history.Count;
        if (first == 0) return first;
        // Half a second of slack keeps timer jitter from adding or dropping an interval.
        var start = Moment(history[^1]) - (windowSeconds - 0.5);
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var sample = history[i];
            if (!MeasurableInWindow(sample, start) || HasGapToNext(history, i, sample)) break;
            first = i;
        }

        return first;
    }

    private static bool MeasurableInWindow(MonitorSample sample, double start)
    {
        return Moment(sample) >= start && !sample.IsGap &&
               (sample.TotalCpuPercent is not null || sample.IndependentProcessReadings);
    }

    private static bool HasGapToNext(IReadOnlyList<MonitorSample> history, int index, MonitorSample sample)
    {
        return index < history.Count - 1 && Moment(history[index + 1]) - Moment(sample) > GapSeconds;
    }

    [ThreadStatic] private static HashSet<ProcessLifetimeIdentity>? _scratchNewest;
    [ThreadStatic] private static Dictionary<ProcessLifetimeIdentity, WindowTotals>? _scratchTotals;

    private struct WindowTotals
    {
        public ProcessUsage? Latest;
        public ProcessUsage? GpuLatest;
        public double Cpu;
        public double Io;
        public double Gpu;
        public double CpuUnavailableSeconds;
        public int IoCount;
        public int GpuCount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly double AverageCpu(double duration, out bool available)
        {
            var seconds = duration - CpuUnavailableSeconds;
            available = seconds > 0;
            return available ? Cpu / seconds : 0;
        }

        // Rates are weighted by interval seconds, like CPU, so a late interval counts for the time it covers.
        public readonly double? AverageIo(double duration)
        {
            return IoCount > 0 && duration > 0 ? Io / duration : null;
        }

        public readonly double? AverageGpu()
        {
            return GpuCount > 0 ? Gpu / GpuCount : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Member ToMember(double cpu, double? io, double? gpu, bool current, bool cpuAvailable)
        {
            return new Member(Latest!, cpu, io, gpu, GpuLatest?.GpuId ?? "", GpuLatest?.GpuEngine ?? "", current,
                cpuAvailable);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ProcessUsage ToRow(double cpu, double? io, double? gpu, bool cpuAvailable)
        {
            return Latest! with
            {
                CpuPercent = cpu,
                CpuAvailable = cpuAvailable,
                IoBytesPerSecond = io,
                GpuPercent = gpu,
                GpuId = GpuLatest?.GpuId ?? "",
                GpuEngine = GpuLatest?.GpuEngine ?? ""
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(ProcessUsage process, double seconds)
        {
            Latest ??= process;
            if (process.CpuAvailable) Cpu += process.CpuPercent * seconds;
            else CpuUnavailableSeconds += seconds;
            if (process.IoBytesPerSecond is { } io)
            {
                Io += io * seconds;
                IoCount++;
            }

            if (process.GpuPercent is { } gpu)
            {
                GpuLatest ??= process;
                Gpu += gpu;
                GpuCount++;
            }
        }
    }

    /// <summary>Whether a process or group has a reading in the sort column; missing readings never become zero.</summary>
    private static bool Listed(ProcessSort sort, double cpu, double? io, double? gpu, ulong? memory, bool current,
        long? threads, long? handles, ulong? gpuMemory)
    {
        return sort switch
        {
            ProcessSort.Gpu => gpu > 0,
            ProcessSort.Memory => memory > 0 && current,
            ProcessSort.Io => io > 0,
            ProcessSort.Threads => threads is not null && current,
            ProcessSort.Handles => handles is not null && current,
            ProcessSort.GpuMemory => gpuMemory > 0 && current,
            _ => cpu > 0
        };
    }

    /// <summary>Executable identity for grouping: the full path, or the name when the path is unreadable.</summary>
    /// <remarks>A path always contains a backslash and a name never does, so the two kinds cannot collide.</remarks>
    public static string GroupKey(ProcessUsage process, ProcessIdentityPolicy? identityPolicy = null)
    {
        return (identityPolicy ?? ProcessIdentityPolicy.Windows).ExecutableKey(process);
    }

    [ThreadStatic] private static Dictionary<string, List<Member>>? _scratchGroups;
    [ThreadStatic] private static Stack<List<Member>>? _spareMembers;

    /// <summary>A process's window averages before grouping; <paramref name="Latest"/> is its newest observation.</summary>
    private readonly record struct Member(
        ProcessUsage Latest,
        double Cpu,
        double? Io,
        double? Gpu,
        string GpuId,
        string GpuEngine,
        bool Current,
        bool CpuAvailable);

    /// <summary>Combine window averages by executable. CPU and I/O add up; GPU members may use different
    /// engines, so a group reports its busiest member; memory sums the private bytes, and GPU memory
    /// the readings, of current members.</summary>
    /// <remarks>Members keep window order, so ties pick the same busiest member as a stable maximum.</remarks>
    private static List<ProcessUsage> Group(Dictionary<string, List<Member>> groups)
    {
        var rows = new List<ProcessUsage>(groups.Count);
        foreach (var members in groups.Values)
        {
            var readings = new GroupReadings(members[0]);
            var ids = new int[members.Count];
            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                readings.Add(member);
                ids[i] = member.Latest.ProcessId;
            }

            Array.Sort(ids);
            rows.Add(readings.ToRow(ids));
        }

        return rows;
    }

    private struct GroupReadings(Member first)
    {
        private Member _busiest = first;
        private Member? _gpu;
        private double _cpu, _io;
        private bool _hasIo;
        private bool _allCpu = true;

        private CurrentGroupReadings _current = new();

        // Historical window state is the fallback only when the group has no current members.
        private bool _anyApp, _allBackground = true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(in Member member)
        {
            var process = member.Latest;
            if (member.Cpu.CompareTo(_busiest.Cpu) > 0) _busiest = member;
            if (member.Gpu is { } percent && (_gpu is null || percent.CompareTo(_gpu.Value.Gpu!.Value) > 0))
                _gpu = member;
            _cpu += member.Cpu;
            _allCpu &= member.CpuAvailable;
            if (member.Io is { } rate)
            {
                _io += rate;
                _hasIo = true;
            }

            _anyApp |= process.HasAppWindow == true;
            _allBackground &= process.HasAppWindow == false;
            if (member.Current) _current.Add(process);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ProcessUsage ToRow(int[] ids)
        {
            return _busiest.Latest with
            {
                CpuPercent = _cpu,
                CpuAvailable = _allCpu,
                IoBytesPerSecond = _hasIo ? _io : null,
                GpuPercent = _gpu?.Gpu,
                GpuEngine = _gpu?.GpuEngine ?? "",
                GpuId = _gpu?.GpuId ?? "",
                WorkingSetBytes = _current.WorkingSet,
                PrivateBytes = _current.PrivateBytes,
                GpuMemoryBytes = _current.GpuMemory,
                ThreadCount = _current.ThreadCount,
                HandleCount = _current.HandleCount,
                MemberCount = ids.Length,
                HasAppWindow = _current.AppWindow(_anyApp, _allBackground),
                NotResponding = _current.NotResponding,
                MemberIds = ids
            };
        }
    }

    // Point-in-time fields exclude exited members but retain checked sums even after an unknown reading.
    private struct CurrentGroupReadings
    {
        private ulong _workingSet, _privateBytes, _gpuMemory;
        private long _threads, _handles;
        private bool _hasWorkingSet, _hasPrivate, _hasGpuMemory, _allThreads = true, _allHandles = true;
        public int Count;
        private bool _anyApp;
        private bool _allBackground = true;
        public bool NotResponding;

        public CurrentGroupReadings()
        {
        }

        public readonly ulong? WorkingSet => _hasWorkingSet ? _workingSet : null;
        public readonly ulong? PrivateBytes => _hasPrivate ? _privateBytes : null;
        public readonly ulong? GpuMemory => _hasGpuMemory ? _gpuMemory : null;
        public readonly long? ThreadCount => Count > 0 && _allThreads ? _threads : null;
        public readonly long? HandleCount => Count > 0 && _allHandles ? _handles : null;

        public readonly bool? AppWindow(bool historicalApp, bool historicalBackground)
        {
            // Current window ownership wins even when an exited member is the CPU representative.
            var (app, background) = Count > 0 ? (_anyApp, _allBackground) : (historicalApp, historicalBackground);
            return app ? true : background ? false : null;
        }

        public void Add(ProcessUsage process)
        {
            Count++;
            NotResponding |= process.NotResponding;
            _anyApp |= process.HasAppWindow == true;
            _allBackground &= process.HasAppWindow == false;
            if (process.WorkingSetBytes is { } bytes)
            {
                _workingSet = checked(_workingSet + bytes);
                _hasWorkingSet = true;
            }

            if (process.PrivateBytes is { } committed)
            {
                _privateBytes = checked(_privateBytes + committed);
                _hasPrivate = true;
            }

            if (process.GpuMemoryBytes is { } gpu)
            {
                _gpuMemory = checked(_gpuMemory + gpu);
                _hasGpuMemory = true;
            }

            if (process.ThreadCount is { } count) _threads = checked(_threads + count);
            else _allThreads = false;
            if (process.HandleCount is { } open) _handles = checked(_handles + open);
            else _allHandles = false;
        }
    }

    /// <summary>Map an observation to monotonic seconds; support wall-time-only imported fixtures.</summary>
    public static double Moment(MonitorSample sample) => Moment(sample.MonotonicTimestamp, sample.Timestamp);

    internal static double Moment(long monotonicTimestamp, DateTimeOffset timestamp)
    {
        return monotonicTimestamp > 0
            ? monotonicTimestamp / (double)Stopwatch.Frequency
            : timestamp.UtcTicks / (double)TimeSpan.TicksPerSecond;
    }

    /// <summary>Seconds from one observation to another, on the monotonic clock when both have it, else wall time.</summary>
    internal static double SecondsBetween(MonitorSample from, MonitorSample to)
    {
        return from.MonotonicTimestamp > 0 && to.MonotonicTimestamp > 0
            ? (to.MonotonicTimestamp - from.MonotonicTimestamp) / (double)Stopwatch.Frequency
            : (to.Timestamp - from.Timestamp).TotalSeconds;
    }
}