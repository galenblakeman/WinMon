using MonCore.Monitoring;

namespace MonCore.Headless;

public enum LifetimeQueryStatus
{
    Ok,
    NotObserved,
    IdentityMismatch
}

public sealed record ProcessDetailQueryResult(LifetimeQueryStatus Status, ProcessUsage? Process);

public sealed record ConnectionQueryEntry(NetworkConnection Connection, ProcessUsage? Owner);

public sealed record ConnectionObservationQueryResult(
    LifetimeQueryStatus Status,
    NetworkAddressFamilyStatus? Ipv4,
    NetworkAddressFamilyStatus? Ipv6,
    bool Available,
    bool PartiallyAvailable,
    IReadOnlyList<ConnectionQueryEntry> Connections,
    bool Truncated);

public sealed record UsageObservationQueryResult(
    DateTimeOffset SinceUtc,
    long MachineBusyTicks,
    IReadOnlyList<AppUsage> Apps,
    bool Truncated);

public sealed record HistoryObservationPoint(PublishedFrame Publication, IReadOnlyList<ProcessUsage> Processes);

public sealed record PerformanceHistoryQueryResult(
    DateTimeOffset RequestedStartUtc,
    DateTimeOffset RequestedEndUtc,
    DateTimeOffset? RetainedStartUtc,
    DateTimeOffset? RetainedEndUtc,
    IReadOnlyList<HistoryObservationPoint> Points,
    bool TargetObserved);

public static partial class HeadlessQueries
{
    public static ProcessDetailQueryResult GetProcessDetails(MonitorSample sample, int pid,
        ProcessLifetimeIdentity? expected = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        var process = sample.Processes.FirstOrDefault(candidate => candidate.ProcessId == pid);
        return new ProcessDetailQueryResult(IdentityStatus(process, expected), process);
    }

    public static ConnectionObservationQueryResult GetConnections(CapturedFrame frame, int? pid,
        ProcessLifetimeIdentity? expected, int limit)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (pid is <= 0 || expected is { } identity && identity.ProcessId != pid)
            throw new ArgumentOutOfRangeException(nameof(pid));
        ProcessUsage? requested = null;
        if (pid is { } processId)
        {
            var candidates = frame.Full.Processes.Where(process => process.ProcessId == processId).ToArray();
            requested = expected is null
                ? candidates.FirstOrDefault()
                : candidates.FirstOrDefault(process => process.Identity == expected.Value) ?? candidates.FirstOrDefault();
            var status = IdentityStatus(requested, expected);
            if (status != LifetimeQueryStatus.Ok)
                return new ConnectionObservationQueryResult(status, frame.Connections?.Ipv4, frame.Connections?.Ipv6,
                    frame.Connections?.Available == true, frame.Connections?.PartiallyAvailable == true, [], false);
        }

        var connections = frame.Connections;
        var lifetime = requested?.Identity;
        using var matches = (connections?.Connections ?? [])
            .Where(connection => lifetime is null || connection.Identity == lifetime).GetEnumerator();
        var selected = new List<NetworkConnection>(Math.Min(limit, connections?.Connections.Count ?? 0));
        while (selected.Count < limit && matches.MoveNext()) selected.Add(matches.Current);
        var truncated = selected.Count == limit && matches.MoveNext();
        var entries = new ConnectionQueryEntry[selected.Count];
        var owners = requested is null && selected.Count > 1
            ? IndexConnectionOwners(selected, frame.Full.Processes)
            : null;
        for (var i = 0; i < entries.Length; i++)
        {
            var connection = selected[i];
            var owner = requested;
            if (owner is null && connection.Identity is { } key)
                owner = owners is null
                    ? frame.Full.Processes.FirstOrDefault(process => process.Identity == key)
                    : owners[key];
            entries[i] = new ConnectionQueryEntry(connection, owner);
        }

        return new ConnectionObservationQueryResult(LifetimeQueryStatus.Ok, connections?.Ipv4, connections?.Ipv6,
            connections?.Available == true, connections?.PartiallyAvailable == true,
            entries, truncated);
    }

    private static Dictionary<ProcessLifetimeIdentity, ProcessUsage?> IndexConnectionOwners(
        IReadOnlyList<NetworkConnection> connections, IReadOnlyList<ProcessUsage> processes)
    {
        var owners = new Dictionary<ProcessLifetimeIdentity, ProcessUsage?>();
        foreach (var connection in connections)
            if (connection.Identity is { } identity) owners.TryAdd(identity, null);

        var remaining = owners.Count;
        if (remaining == 0) return owners;
        foreach (var process in processes)
        {
            var identity = process.Identity;
            if (!owners.TryGetValue(identity, out var owner) || owner is not null) continue;
            owners[identity] = process;
            if (--remaining == 0) break;
        }

        return owners;
    }

    /// <summary>Searches only public names, so private executable paths cannot become a search oracle.</summary>
    public static UsageObservationQueryResult GetUsage(PublishedUsage usage, int sort, string filter, int limit)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var (apps, truncated) = GetUsage(usage.Apps, sort, filter, limit);
        return new UsageObservationQueryResult(usage.Since.ToUniversalTime(), usage.MachineBusyTicks, apps, truncated);
    }

    /// <summary>Searches only public names, so private executable paths cannot become a search oracle.</summary>
    public static (IReadOnlyList<AppUsage> Apps, bool Truncated) GetUsage(IEnumerable<AppUsage> apps, int sort,
        string filter, int limit)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var matching = apps.Where(app => filter.Length == 0 ||
            app.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            app.AppName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        var selected = UsageQuery.Select(matching, sort, "", false, limit + 1,
            app => app.AppName.Length > 0 ? app.AppName : app.Name);
        return (selected.Take(limit).ToArray(), selected.Count > limit);
    }

    public static PerformanceHistoryQueryResult ReadPerformanceHistory(IReadOnlyList<PublishedFrame> retained,
        DateTimeOffset endUtc, int seconds, ProcessSort sort, int top, ProcessIdentityPolicy identityPolicy,
        ProcessLifetimeIdentity? target = null)
    {
        ArgumentNullException.ThrowIfNull(retained);
        ArgumentNullException.ThrowIfNull(identityPolicy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var end = endUtc.ToUniversalTime();
        var start = end.AddSeconds(-seconds);
        var frames = retained.Where(frame => frame.Frame.Full.Timestamp > start &&
                                             frame.Frame.Full.Timestamp <= end).ToArray();
        var points = frames.Select(frame => new HistoryObservationPoint(frame,
            (target is { } expected
                ? frame.Frame.Full.Processes.Where(process => process.Identity == expected)
                : ProcessRanking.Rank([frame.Frame.Full], sort: sort, includeInactive: true,
                    identityPolicy: identityPolicy).Processes.Take(top)).ToArray())).ToArray();
        return new PerformanceHistoryQueryResult(start, end, retained.FirstOrDefault()?.Frame.Full.Timestamp,
            retained.LastOrDefault()?.Frame.Full.Timestamp, points,
            target is null || points.Any(point => point.Processes.Count > 0));
    }

    private static LifetimeQueryStatus IdentityStatus(ProcessUsage? process, ProcessLifetimeIdentity? expected)
    {
        if (process is null) return LifetimeQueryStatus.NotObserved;
        return expected is null || process.Identity == expected.Value
            ? LifetimeQueryStatus.Ok
            : LifetimeQueryStatus.IdentityMismatch;
    }
}
