using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    [McpServerTool(Name = "get_port_owner", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Identify running processes using one local TCP or UDP port, without exposing addresses, other ports or unrelated connections. Only confirmed lifetimes receive process names.")]
    public async Task<CallToolResult> GetPortOwner(int port, int limit = 50, CancellationToken cancellationToken = default)
    {
        if (port is < 1 or > 65535 || limit is < 1 or > 100) return Invalid();
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        if (frame is null || !owner.IsFresh(frame)) return Responses.Result(Responses.Envelope(owner, frame, null));
        var connections = frame.Frame.Connections;
        if (connections is not { Available: true })
            return Responses.Result(Responses.Envelope(owner, frame, null, "unavailable"));
        var matches = connections.Connections.Where(connection => connection.LocalEndpoint.Port == port)
            .DistinctBy(connection => (connection.ProcessId, connection.ProcessCreationTicks, connection.LifetimeDomain,
                connection.Protocol, connection.State)).Take(limit + 1).ToArray();
        var rows = matches.Take(limit).Select(connection =>
        {
            var process = frame.Frame.Full.Processes.FirstOrDefault(row => row.Identity == connection.Identity);
            return new PortOwnerObservation(connection.ProcessId,
                process is null ? null : ProcessIdentity.From(process),
                process is null ? null : Responses.Text(process.Name), connection.Protocol.ToString(),
                connection.State?.ToString());
        }).ToArray();
        return Responses.Result(Responses.Envelope(owner, frame,
            new PortOwnerResult(port, connections.PartiallyAvailable, rows),
            connections.PartiallyAvailable ? "partial" : "ok", rows.Length, matches.Length > limit));
    }
}

internal sealed record PortOwnerObservation(int Pid, ProcessIdentity? Identity, string? Name, string Protocol, string? State);
internal sealed record PortOwnerResult(int Port, bool PartiallyAvailable, PortOwnerObservation[] Owners);
