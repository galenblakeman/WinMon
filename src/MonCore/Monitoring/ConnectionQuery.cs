using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace MonCore.Monitoring;

/// <summary>Column used to order grouped connection observations. The values match the desktop Connections tab.</summary>
public enum ConnectionSortMetric
{
    Receive = 0,
    Send = 1,
    Tcp = 2,
    Udp = 3,
    Received = 4,
    Sent = 5
}

/// <summary>Read-only filters and display choices for a grouped connection query.</summary>
public sealed record ConnectionQueryOptions(
    ConnectionSortMetric Sort = ConnectionSortMetric.Receive,
    bool AppsOnly = false,
    string Search = "",
    bool NetworkEnabled = false,
    int TrafficSeconds = 300,
    string UnknownProcessName = "Unknown process");

/// <summary>Observed process-network counters for one grouped connection row.</summary>
public sealed record ConnectionNetworkSummary(
    long ReceivedBytes,
    long SentBytes,
    double? ReceiveBytesPerSecond,
    double? SendBytesPerSecond,
    ProcessNetworkQuality Quality,
    bool Enabled,
    bool HasTotals)
{
    public static ConnectionNetworkSummary Disabled { get; } =
        new(0, 0, null, null, ProcessNetworkQuality.None, false, false);

    public static ConnectionNetworkSummary Unavailable { get; } =
        new(0, 0, null, null, ProcessNetworkQuality.Unavailable, true, false);

    public bool RatesAvailable => HasTotals && !Quality.HasFlag(ProcessNetworkQuality.Unavailable);
}

/// <summary>Traffic accumulated for the requested period for one grouped connection row.</summary>
public sealed record ConnectionTrafficSummary(
    long ReceivedBytes,
    long SentBytes,
    bool Available,
    bool Incomplete,
    double CoveredSeconds);

/// <summary>A grouped executable or process-lifetime row suitable for a Connections display.</summary>
public sealed record ConnectionQueryRow(
    string Key,
    ProcessUsage? Process,
    IReadOnlyList<ProcessUsage> Members,
    IReadOnlyList<NetworkConnection> Connections,
    ConnectionNetworkSummary Network,
    ConnectionTrafficSummary Traffic)
{
    /// <summary>Endpoint-pair traffic that belongs to this owner group, including flows missed by an endpoint-table poll.</summary>
    public IReadOnlyList<ProcessNetworkFlowReading> Flows { get; init; } = [];

    public int TcpCount => Connections.Count(connection => connection.Protocol == TransportProtocol.Tcp);
    public int UdpCount => Connections.Count(connection => connection.Protocol == TransportProtocol.Udp);
}

/// <summary>Shared desktop-equivalent grouping, filtering, traffic attribution and ordering for Connections displays.</summary>
public static class ConnectionQuery
{
    /// <summary>
    /// Builds all visible connection rows. Callers apply their own pins and top limit after this query so those controls
    /// do not affect the shared desktop ordering.
    /// </summary>
    public static IReadOnlyList<ConnectionQueryRow> Build(NetworkConnectionsFrame? frame,
        IReadOnlyList<ProcessUsage> processes, ProcessNetworkFrame? network,
        IReadOnlyList<ConnectionCapture> history, ConnectionCapture? capture, ConnectionQueryOptions? options = null)
    {
        return Build(frame, processes, network, history, capture, options, null);
    }

    /// <summary>Builds the rows reusing traffic totals the caller already computed for the same history, capture and period.</summary>
    internal static IReadOnlyList<ConnectionQueryRow> Build(NetworkConnectionsFrame? frame,
        IReadOnlyList<ProcessUsage> processes, ProcessNetworkFrame? network,
        IReadOnlyList<ConnectionCapture> history, ConnectionCapture? capture, ConnectionQueryOptions? options,
        ConnectionTrafficTotals? knownTotals)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(history);
        options ??= new ConnectionQueryOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(options.TrafficSeconds);
        var groups = EndpointGroups(frame, processes);
        var networkMembers = NetworkMembers(processes, network);
        MergeFlowGroups(network, networkMembers, processes, groups);
        var readings = Readings(network);
        var totals = options.NetworkEnabled
            ? knownTotals ?? ConnectionTrafficTotals.Build(history, capture, options.TrafficSeconds)
            : null;
        var effectiveSort = !options.NetworkEnabled && IsTrafficSort(options.Sort)
            ? ConnectionSortMetric.Tcp
            : options.Sort;

        return groups.Values.Where(group => Visible(group, options))
            .Select(group => CreateRow(group, network, networkMembers, readings, totals, options.NetworkEnabled))
            .OrderByDescending(row => SortValue(row, effectiveSort))
            .ThenBy(row => DisplayName(row.Process, options.UnknownProcessName),
                StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Key, StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, Group> EndpointGroups(NetworkConnectionsFrame? frame,
        IReadOnlyList<ProcessUsage> processes)
    {
        return (frame?.Available == true ? Entries(frame, processes) : Enumerable.Empty<Entry>())
            .GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => Group.Create(group.Key, group))
            .ToDictionary(group => group.Key, StringComparer.OrdinalIgnoreCase);
    }

    private static void MergeFlowGroup(Dictionary<string, Group> groups, Group group)
    {
        if (groups.TryGetValue(group.Key, out var existing))
            groups[group.Key] = existing with
            {
                Members = existing.Members.Concat(group.Members).DistinctBy(member => member.Identity).ToArray(),
                Flows = existing.Flows.Concat(group.Flows).ToArray()
            };
        else groups.Add(group.Key, group);
    }

    /// <summary>Formats an endpoint consistently for searching and detail rendering.</summary>
    public static string Endpoint(IPEndPoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return endpoint.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{endpoint.Address}]:{endpoint.Port.ToString(CultureInfo.InvariantCulture)}"
            : $"{endpoint.Address}:{endpoint.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Returns the stable row key used by Connections for an owner with no observed endpoint yet.</summary>
    public static string OwnerKey(ProcessUsage owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.ImagePath.Length > 0
            ? "image:" + ProcessRanking.GroupKey(owner).ToUpperInvariant()
            : LifetimeKey(owner.ProcessId, owner.CreationTicks);
    }

    private static ConnectionQueryRow CreateRow(Group group, ProcessNetworkFrame? network,
        IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> networkMembers,
        IReadOnlyDictionary<ProcessLifetimeIdentity, ProcessNetworkReading> readings,
        ConnectionTrafficTotals? totals, bool networkEnabled)
    {
        var members = MembersFor(group, networkMembers);
        var identities = Identities(members, group.Flows);
        var networkSummary = CollectNetworkSummary(identities, network, readings, networkEnabled);
        var traffic = TrafficSummary(totals, identities);
        return new ConnectionQueryRow(group.Key, group.Process, members,
                group.Entries.Select(entry => entry.Connection).ToArray(), networkSummary, traffic)
            { Flows = group.Flows };
    }

    private static ProcessLifetimeIdentity[] Identities(IReadOnlyList<ProcessUsage> members,
        IReadOnlyList<ProcessNetworkFlowReading> flows)
    {
        return members.Select(member => member.Identity).Concat(flows.Select(FlowIdentity)).Distinct().ToArray();
    }

    /// <summary>A row's traffic from totals built for another period.</summary>
    internal static ConnectionTrafficSummary TrafficSummary(ConnectionTrafficTotals totals,
        IReadOnlyList<ProcessUsage> members, IReadOnlyList<ProcessNetworkFlowReading> flows)
    {
        return TrafficSummary(totals, Identities(members, flows));
    }

    private static ConnectionTrafficSummary TrafficSummary(ConnectionTrafficTotals? totals,
        ProcessLifetimeIdentity[] identities)
    {
        var available = totals?.Available == true && identities.Any(totals.Processes.ContainsKey);
        var traffic = totals?.Sum(identities) ?? (0L, 0L);
        return new ConnectionTrafficSummary(traffic.Received, traffic.Sent, available,
            totals?.Incomplete == true, totals?.CoveredSeconds ?? 0);
    }

    private static double SortValue(ConnectionQueryRow row, ConnectionSortMetric sort)
    {
        return sort switch
        {
            ConnectionSortMetric.Receive => row.Network.ReceiveBytesPerSecond ?? double.NegativeInfinity,
            ConnectionSortMetric.Send => row.Network.SendBytesPerSecond ?? double.NegativeInfinity,
            ConnectionSortMetric.Tcp => row.TcpCount,
            ConnectionSortMetric.Udp => row.UdpCount,
            ConnectionSortMetric.Received =>
                row.Traffic.Available ? row.Traffic.ReceivedBytes : double.NegativeInfinity,
            ConnectionSortMetric.Sent => row.Traffic.Available ? row.Traffic.SentBytes : double.NegativeInfinity,
            _ => double.NegativeInfinity
        };
    }

    private static bool IsTrafficSort(ConnectionSortMetric sort)
    {
        return sort is ConnectionSortMetric.Receive or ConnectionSortMetric.Send or ConnectionSortMetric.Received or
            ConnectionSortMetric.Sent;
    }

    private static ConnectionNetworkSummary CollectNetworkSummary(IReadOnlyList<ProcessLifetimeIdentity> identities,
        ProcessNetworkFrame? network, IReadOnlyDictionary<ProcessLifetimeIdentity, ProcessNetworkReading> readings,
        bool networkEnabled)
    {
        if (!networkEnabled) return ConnectionNetworkSummary.Disabled;
        if (identities.Count == 0 || network is null) return ConnectionNetworkSummary.Unavailable;
        var totals = new NetworkSummaryTotals();
        if (!AccumulateNetworkSummary(identities, network, readings, ref totals) || totals.Found == 0)
            return ConnectionNetworkSummary.Unavailable;
        var (receiveRate, sendRate) = totals.Rates.Finish();
        return new ConnectionNetworkSummary(totals.Received, totals.Sent, receiveRate, sendRate,
            network.Quality | (totals.Found == identities.Count
                ? ProcessNetworkQuality.None
                : ProcessNetworkQuality.Incomplete),
            true, true);
    }

    private static bool AccumulateNetworkSummary(IReadOnlyList<ProcessLifetimeIdentity> identities,
        ProcessNetworkFrame network,
        IReadOnlyDictionary<ProcessLifetimeIdentity, ProcessNetworkReading> readings, ref NetworkSummaryTotals totals)
    {
        foreach (var identity in identities)
        {
            if (!readings.TryGetValue(identity, out var reading)) continue;
            totals.Found++;
            if (reading.ReceivedBytes < 0 || reading.SentBytes < 0) return false;
            totals.Received = SaturatingAdd(totals.Received, reading.ReceivedBytes);
            totals.Sent = SaturatingAdd(totals.Sent, reading.SentBytes);
            if (network.CurrentLifetimes is not null && !network.CurrentLifetimes.Contains(identity)) continue;
            totals.Rates.Add(reading);
        }

        return true;
    }

    private struct NetworkSummaryTotals
    {
        public long Received;
        public long Sent;
        public int Found;
        public NetworkRates Rates;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> NetworkMembers(
        IReadOnlyList<ProcessUsage> processes, ProcessNetworkFrame? network)
    {
        return IndexNetworkOwners(processes, network).Values.Where(process => process.ImagePath.Length > 0)
            .GroupBy(process => process.ImagePath, ProcessIdentityPolicy.Windows.Comparer)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<ProcessUsage>)group.ToArray(),
                ProcessIdentityPolicy.Windows.Comparer);
    }

    private static Dictionary<ProcessLifetimeIdentity, ProcessUsage> IndexNetworkOwners(
        IReadOnlyList<ProcessUsage> processes, ProcessNetworkFrame? network)
    {
        // Presized: these per-refresh indexes otherwise reallocate several times while growing.
        var known = new Dictionary<ProcessLifetimeIdentity, ProcessUsage>(processes.Count + (network?.Owners?.Count ?? 0));
        foreach (var owner in network?.Owners ?? []) known[owner.Identity] = owner;
        foreach (var process in processes)
            if (CanReplaceNetworkOwner(known, process))
                known[process.Identity] = process;

        return known;
    }

    private static bool CanReplaceNetworkOwner(Dictionary<ProcessLifetimeIdentity, ProcessUsage> known,
        ProcessUsage process)
    {
        return !known.TryGetValue(process.Identity, out var owner) || process.ImagePath.Length > 0 ||
               owner.ImagePath.Length == 0;
    }

    private static IReadOnlyDictionary<ProcessLifetimeIdentity, ProcessNetworkReading> Readings(
        ProcessNetworkFrame? network)
    {
        var readings = new Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading>(network?.Processes?.Count ?? 0);
        foreach (var reading in network?.Processes ?? []) readings.TryAdd(reading.Identity, reading);

        return readings;
    }

    private static IReadOnlyList<ProcessUsage> MembersFor(Group group,
        IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> networkMembers)
    {
        var path = group.Members.Append(group.Process).OfType<ProcessUsage>()
            .FirstOrDefault(process => process.ImagePath.Length > 0)?.ImagePath;
        return path is not null && networkMembers.TryGetValue(path, out var members) ? members : group.Members;
    }

    private static void MergeFlowGroups(ProcessNetworkFrame? network,
        IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> networkMembers, IReadOnlyList<ProcessUsage> processes,
        Dictionary<string, Group> groups)
    {
        if (network is not { FlowTrafficSupported: true } || network.Flows.Count == 0) return;
        var flowsByIdentity = network.Flows.GroupBy(FlowIdentity).ToDictionary(group => group.Key,
            group => (IReadOnlyList<ProcessNetworkFlowReading>)group.ToArray());
        var represented = new HashSet<ProcessLifetimeIdentity>();
        MergeExecutableFlowGroups(networkMembers, flowsByIdentity, represented, groups);
        var owners = FlowOwners(network.Owners.Concat(processes));
        MergeUnrepresentedFlowGroups(flowsByIdentity, represented, owners, groups);
    }

    private static void MergeUnrepresentedFlowGroups(
        Dictionary<ProcessLifetimeIdentity, IReadOnlyList<ProcessNetworkFlowReading>> flowsByIdentity,
        HashSet<ProcessLifetimeIdentity> represented, Dictionary<ProcessLifetimeIdentity, ProcessUsage> owners,
        Dictionary<string, Group> groups)
    {
        foreach (var (identity, flows) in flowsByIdentity)
            if (!represented.Contains(identity))
                MergeFlowGroup(groups, LifetimeFlowGroup(identity, flows, owners));
    }

    private static void MergeExecutableFlowGroups(
        IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> networkMembers,
        Dictionary<ProcessLifetimeIdentity, IReadOnlyList<ProcessNetworkFlowReading>> flowsByIdentity,
        HashSet<ProcessLifetimeIdentity> represented, Dictionary<string, Group> groups)
    {
        foreach (var members in networkMembers.Values)
        {
            var observed = members.Where(member => flowsByIdentity.ContainsKey(member.Identity)).ToArray();
            if (observed.Length == 0) continue;
            foreach (var member in observed) represented.Add(member.Identity);
            var process = observed.OrderBy(member => DisplayName(member), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(member => member.ProcessId).First();
            MergeFlowGroup(groups, new Group(OwnerKey(process), [], observed, process,
                observed.SelectMany(member => flowsByIdentity[member.Identity]).ToArray()));
        }
    }

    private static Group LifetimeFlowGroup(ProcessLifetimeIdentity identity,
        IReadOnlyList<ProcessNetworkFlowReading> flows,
        Dictionary<ProcessLifetimeIdentity, ProcessUsage> owners)
    {
        owners.TryGetValue(identity, out var owner);
        return owner is null
            ? new Group(LifetimeKey(identity.ProcessId, identity.StartToken), [], [], null, flows)
            : new Group(OwnerKey(owner), [], [owner], owner, flows);
    }

    private static Dictionary<ProcessLifetimeIdentity, ProcessUsage> FlowOwners(IEnumerable<ProcessUsage> source)
    {
        var owners = new Dictionary<ProcessLifetimeIdentity, ProcessUsage>();
        foreach (var owner in source) owners[owner.Identity] = owner;
        return owners;
    }

    private static ProcessLifetimeIdentity FlowIdentity(ProcessNetworkFlowReading flow)
    {
        return new ProcessLifetimeIdentity(flow.ProcessId, flow.CreationTicks,
            ProcessLifetimeIdentity.WindowsFileTime);
    }

    private static IEnumerable<Entry> Entries(NetworkConnectionsFrame frame, IReadOnlyList<ProcessUsage> processes)
    {
        var owners = new Dictionary<ProcessLifetimeIdentity, ProcessUsage>(processes.Count);
        foreach (var process in processes) owners[process.Identity] = process;
        var executableKeys = new Dictionary<string, string>(ProcessIdentityPolicy.Windows.Comparer);
        foreach (var connection in frame.Connections)
        {
            ProcessUsage? owner = null;
            if (connection.ProcessCreationTicks is { } created)
                owners.TryGetValue(new ProcessLifetimeIdentity(connection.ProcessId, created,
                    connection.LifetimeDomain), out owner);
            string key;
            if (owner is { ImagePath.Length: > 0 })
            {
                if (!executableKeys.TryGetValue(owner.ImagePath, out key!))
                {
                    key = OwnerKey(owner);
                    executableKeys.Add(owner.ImagePath, key);
                }
            }
            else
            {
                key = LifetimeKey(connection.ProcessId, connection.ProcessCreationTicks);
            }

            yield return new Entry(connection, owner, key);
        }
    }

    private static bool Visible(Group group, ConnectionQueryOptions options)
    {
        var query = options.Search.Trim();
        if (!Matches(group, query, options.UnknownProcessName)) return false;
        return !options.AppsOnly || group.Members.Append(group.Process).Any(process =>
            process is not null && (process.HasHadAppWindow || process.HasAppWindow == true));
    }

    private static bool Matches(Group group, string query, string unknownProcessName)
    {
        return Matches(query, group.Members.Append(group.Process).OfType<ProcessUsage>(),
            group.Entries.Select(entry => (entry.Connection, entry.Process)), group.Flows, unknownProcessName);
    }

    /// <summary>The Connections search shared by the desktop tab, CLI, MCP and Ask AI.</summary>
    internal static bool Matches(string query, IEnumerable<ProcessUsage> processes,
        IEnumerable<(NetworkConnection Connection, ProcessUsage? Process)> entries,
        IEnumerable<ProcessNetworkFlowReading> flows, string unknownProcessName)
    {
        if (query.Length == 0) return true;
        if (processes.Any(process =>
                DisplayName(process, unknownProcessName).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                process.ProcessId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal)))
            return true;
        if (flows.Any(flow => flow.LocalEndpoint.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                              flow.RemoteEndpoint.Contains(query, StringComparison.OrdinalIgnoreCase)))
            return true;
        return entries.Any(entry =>
            DisplayName(entry.Process, unknownProcessName).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            entry.Connection.ProcessId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
            Endpoint(entry.Connection.LocalEndpoint).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (entry.Connection.RemoteEndpoint is { } remote &&
             Endpoint(remote).Contains(query, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Returns the application name, then the executable name, then <paramref name="unknownProcessName"/>.</summary>
    public static string DisplayName(ProcessUsage? process, string unknownProcessName = "Unknown process")
    {
        return process?.AppName is { Length: > 0 } appName ? appName :
            process?.Name is { Length: > 0 } name ? name : unknownProcessName;
    }

    internal static string LifetimeKey(int processId, long? creationTicks)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"lifetime:{processId}:{creationTicks?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
    }

    private static bool ValidRate(double? rate)
    {
        return rate is null || (double.IsFinite(rate.Value) && rate.Value >= 0);
    }

    internal static long SaturatingAdd(long total, long value)
    {
        return value > long.MaxValue - total ? long.MaxValue : total + value;
    }

    private struct NetworkRates
    {
        private int _count;
        private bool _invalid;
        private double _receive;
        private double _send;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(ProcessNetworkReading reading)
        {
            _count++;
            if (!ValidRate(reading.ReceiveBytesPerSecond) || !ValidRate(reading.SendBytesPerSecond) ||
                reading.ReceiveBytesPerSecond is null || reading.SendBytesPerSecond is null)
            {
                _invalid = true;
                return;
            }

            _receive += reading.ReceiveBytesPerSecond.Value;
            _send += reading.SendBytesPerSecond.Value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly (double? Receive, double? Send) Finish()
        {
            var available = !_invalid && double.IsFinite(_receive) && double.IsFinite(_send) && _count > 0;
            return (available ? _receive : null, available ? _send : null);
        }
    }

    private sealed record Entry(NetworkConnection Connection, ProcessUsage? Process, string Key);

    private sealed record Group(
        string Key,
        IReadOnlyList<Entry> Entries,
        IReadOnlyList<ProcessUsage> Members,
        ProcessUsage? Process,
        IReadOnlyList<ProcessNetworkFlowReading> Flows)
    {
        public static Group Create(string key, IEnumerable<Entry> source)
        {
            var entries = source.ToArray();
            var members = entries.Select(entry => entry.Process).OfType<ProcessUsage>()
                .DistinctBy(process => process.Identity)
                .ToArray();
            var process = members.OrderBy(member => DisplayName(member), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(member => member.ProcessId).FirstOrDefault();
            return new Group(key, entries, members, process, []);
        }
    }
}
