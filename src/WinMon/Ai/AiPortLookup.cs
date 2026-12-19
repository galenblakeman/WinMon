using System.Globalization;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal readonly partial record struct AiPortLookup(int Port, TransportProtocol? Protocol)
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
        return new(port, protocol);
    }

    internal string? Read(ConnectionCapture? capture, DateTimeOffset now)
    {
        if (capture is not { Connections.Available: true, Sample.IsGap: false } ||
            !AiCurrentReadings.IsFresh(capture.Sample, now)) return null;

        var port = Port;
        var protocol = Protocol;
        var rows = capture.Connections.Connections
            .Where(connection => connection.LocalEndpoint.Port == port && connection.ProcessId > 0 &&
                                 (protocol is null || connection.Protocol == protocol))
            .GroupBy(connection => (connection.ProcessId, connection.Protocol, connection.Identity))
            .OrderBy(group => group.Key.Protocol).ThenBy(group => group.Key.ProcessId)
            .ToArray();
        var scope = protocol is { } selected ? ConnectionsView.ProtocolText(selected) : "TCP / UDP";
        var lines = new List<string>
        {
            $"{Strings.Format(Strings.AiLocalPort, port)} · {scope}",
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(capture.Sample.Timestamp))
        };
        if (capture.Connections.PartiallyAvailable) lines.Add(Strings.ConnectionsPartial);
        if (rows.Length == 0)
        {
            lines.Add(Strings.AiNoLocalPortOwner);
            return string.Join("\n", lines);
        }

        var owners = capture.Owners.ToLookup(process => process.Identity);
        foreach (var row in rows.Take(OwnerLimit))
        {
            var owner = row.Key.Identity is { } identity ? owners[identity].FirstOrDefault() : null;
            var name = owner is null || string.IsNullOrWhiteSpace(owner.Name)
                ? Strings.ConnectionsUnknownProcess : AiSkillData.PublicName(owner.Name);
            var states = row.Where(connection => connection.State.HasValue).Select(connection => connection.State)
                .Distinct().Select(ConnectionsView.StateText);
            var stateText = string.Join(", ", states);
            var suffix = stateText.Length > 0 ? $" · {stateText}" : "";
            lines.Add($"{name} · {Strings.Format(Strings.PID, row.Key.ProcessId)} · " +
                      $"{ConnectionsView.ProtocolText(row.Key.Protocol)}{suffix}");
        }
        if (rows.Length > OwnerLimit)
            lines.Add(Strings.Format(Strings.AiLocalPortOwnerLimit, OwnerLimit, rows.Length));
        return string.Join("\n", lines);
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:what|which)\s+(?:process|app(?:lication)?|program)\s+|who\s+)(?:is\s+(?:using|listening\s+on|bound\s+to)|owns|uses|listens\s+on)\s+(?:the\s+)?(?:local\s+)?(?:(?<protocol>tcp|udp)\s+)?port\s+(?<port>[0-9]{1,5})\s*[?.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Question();
}
