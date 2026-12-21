using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal sealed record AiPortOwnerReference(int ProcessId, long StartToken, ProcessLifetimeDomain Domain)
{
    internal ProcessLifetimeIdentity Identity => new(ProcessId, StartToken, Domain);
}

internal sealed record AiPortReadout(string Text, AiPortOwnerReference? Owner);

internal readonly partial record struct AiPortLookup(int Port, TransportProtocol? Protocol, bool ListenersOnly = false)
{
    private const int OwnerLimit = 12;

    internal static AiPortLookup? Parse(string question)
    {
        var match = Question().Match(question);
        if (!match.Success || !ushort.TryParse(match.Groups["port"].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var port) || port == 0)
            return null;
        var protocol = match.Groups["protocol"].Value.ToUpperInvariant() switch
        {
            "TCP" => (TransportProtocol?)TransportProtocol.Tcp,
            "UDP" => TransportProtocol.Udp,
            _ => null
        };
        return new(port, protocol, match.Groups["listen"].Success);
    }

    internal AiPortReadout? Read(ConnectionCapture? capture, DateTimeOffset now)
    {
        if (capture is not { Connections: { Available: true } connections, Sample.IsGap: false } ||
            !AiCurrentReadings.IsFresh(capture.Sample, now)) return null;

        var rows = Endpoints(connections)
            .GroupBy(connection => (connection.ProcessId, connection.Protocol, connection.Identity))
            .OrderBy(group => group.Key.Protocol).ThenBy(group => group.Key.ProcessId)
            .ToArray();
        var lines = DescribePort(capture.Sample.Timestamp, connections.PartiallyAvailable);
        if (rows.Length == 0)
        {
            lines.Add(ListenersOnly ? Strings.ConnectionsEmpty : Strings.AiNoLocalPortOwner);
            return new(string.Join("\n", lines), null);
        }

        var owners = capture.Owners.ToLookup(process => process.Identity);
        foreach (var row in rows.Take(OwnerLimit))
            lines.Add(DescribeOwner(row, owners));
        if (rows.Length > OwnerLimit)
            lines.Add(Strings.Format(Strings.AiLocalPortOwnerLimit, OwnerLimit, rows.Length));
        return new(string.Join("\n", lines), SingleOwner(rows.Select(row => row.Key.Identity)));
    }

    private static AiPortOwnerReference? SingleOwner(IEnumerable<ProcessLifetimeIdentity?> identities)
    {
        // One lifetime can own both TCP and UDP rows. Any unresolved or different lifetime makes "that PID" ambiguous.
        return identities.FirstOrDefault() is { StartToken: > 0 } owner && identities.All(identity => identity == owner)
            ? new AiPortOwnerReference(owner.ProcessId, owner.StartToken, owner.Domain)
            : null;
    }

    private List<string> DescribePort(DateTimeOffset sampledAt, bool partiallyAvailable)
    {
        var scope = Protocol is { } selected ? ConnectionsView.ProtocolText(selected) : "TCP / UDP";
        var lines = new List<string>
        {
            $"{Strings.Format(Strings.AiLocalPort, Port)} · {scope}",
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sampledAt))
        };
        if (partiallyAvailable) lines.Add(Strings.ConnectionsPartial);
        return lines;
    }

    private static string DescribeOwner(
        IGrouping<(int ProcessId, TransportProtocol Protocol, ProcessLifetimeIdentity? Identity), NetworkConnection> row,
        ILookup<ProcessLifetimeIdentity, ProcessUsage> owners)
    {
        var owner = row.Key.Identity is { } identity ? owners[identity].FirstOrDefault() : null;
        var name = owner is null || string.IsNullOrWhiteSpace(owner.Name)
            ? Strings.ConnectionsUnknownProcess : AiSkillData.PublicName(owner.Name);
        var states = row.Where(connection => connection.State.HasValue).Select(connection => connection.State)
            .Distinct().Select(TableMetricText.ConnectionState);
        var stateText = string.Join(", ", states);
        var suffix = stateText.Length > 0 ? $" · {stateText}" : "";
        return $"{name} · {Strings.Format(Strings.PID, row.Key.ProcessId)} · " +
               $"{ConnectionsView.ProtocolText(row.Key.Protocol)}{suffix}";
    }

    internal bool NeedsOwnerRefresh(ConnectionCapture? capture, DateTimeOffset now) =>
        capture is { Connections.Available: true, Sample.IsGap: false } &&
        AiCurrentReadings.IsFresh(capture.Sample, now) &&
        Endpoints(capture.Connections).Any(endpoint => endpoint.Identity is not { } identity ||
            !capture.Owners.Any(owner => owner.Identity == identity && !string.IsNullOrWhiteSpace(owner.Name)));

    internal ConnectionCapture? RefreshOwners(CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var processes = new WindowsCpuSnapshotProvider();
            var before = processes.CaptureProcessTimes();
            var frame = WindowsConnections.Capture();
            var observedAt = DateTimeOffset.UtcNow;
            if (!frame.Available) return null;
            token.ThrowIfCancellationRequested();
            var after = processes.CaptureProcessTimes();
            return LinkRefreshedOwners(frame, before, after, observedAt);
        }
        catch (Exception error) when (error is Win32Exception or PlatformNotSupportedException)
        {
            Trace.TraceWarning("Ask AI could not refresh the local port owners: {0}", error.Message);
            return null;
        }
    }

    internal ConnectionCapture LinkRefreshedOwners(NetworkConnectionsFrame frame,
        IReadOnlyList<ProcessCpuTimes> before, IReadOnlyList<ProcessCpuTimes> after, DateTimeOffset observedAt)
    {
        var beforeByPid = before.Where(process => process.CreationTicks > 0).ToDictionary(process => process.ProcessId);
        var afterByPid = after.Where(process => process.CreationTicks > 0).ToDictionary(process => process.ProcessId);
        var owners = new Dictionary<ProcessLifetimeIdentity, ProcessUsage>();
        var rows = new List<NetworkConnection>();
        foreach (var endpoint in Endpoints(frame))
        {
            // A PID with the same creation time on both sides of the table read could not have been reused during it.
            if (endpoint.LifetimeDomain == ProcessLifetimeDomain.WindowsFileTime &&
                beforeByPid.TryGetValue(endpoint.ProcessId, out var previous) &&
                afterByPid.TryGetValue(endpoint.ProcessId, out var current) &&
                previous.CreationTicks == current.CreationTicks &&
                (endpoint.ProcessCreationTicks is null || endpoint.ProcessCreationTicks == current.CreationTicks))
            {
                var owner = new ProcessUsage(current.ProcessId, current.CreationTicks, current.Name, 0);
                owners.TryAdd(owner.Identity, owner);
                rows.Add(endpoint with { ProcessCreationTicks = current.CreationTicks });
            }
            else
            {
                rows.Add(endpoint);
            }
        }
        return new(new MonitorSample(observedAt, null, [], 0), frame with { Connections = rows },
            owners.Values.ToArray(), null);
    }

    private IEnumerable<NetworkConnection> Endpoints(NetworkConnectionsFrame frame)
    {
        var port = Port;
        var protocol = Protocol;
        var listenersOnly = ListenersOnly;
        return frame.Connections.Where(connection => connection.LocalEndpoint.Port == port && connection.ProcessId > 0 &&
            (protocol is null || connection.Protocol == protocol) &&
            (!listenersOnly || connection.Protocol == TransportProtocol.Udp || connection.State == TcpState.Listen));
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:what|which)\s+(?:process|app(?:lication)?|program)\s+|who\s+)(?:is\s+(?:using|bound\s+to)|owns|uses|(?<listen>is\s+listening\s+on|listens\s+on))\s+(?:the\s+)?(?:local\s+)?(?:(?<protocol>tcp|udp)\s+)?port\s+(?<port>[0-9]{1,5})\s*[?.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Question();
}
