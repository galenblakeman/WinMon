using System.Net.NetworkInformation;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

/// <summary>The local ports a named running app has open. Like port lookup, it sends no addresses or paths.</summary>
internal static class AiAppPorts
{
    private const int PortLimit = 20;

    internal const string AnswerGuidance =
        "List the listening TCP ports and bound UDP ports with their PIDs. A bound UDP port accepts datagrams, so it counts as listening. " +
        "The other TCP connections are counts by state, not listeners. Say plainly when the app has no listening ports. " +
        "These are live readings at the stated time and include only processes running then.";

    /// <summary>Returns null when the process or connection readings are unavailable.</summary>
    internal static string? Read(string? application, int? processId, MonitorSample? sample, NetworkConnectionsFrame? frame,
        DateTimeOffset now)
    {
        if (sample is not { IsGap: false, ResourceOnly: false } || !AiCurrentReadings.IsFresh(sample, now) ||
            frame is not { Available: true })
            return null;

        var processes = Match(application, processId, sample.Processes);
        var name = processId is { } pid
            ? $"{AiSkillData.PublicName(processes.FirstOrDefault()?.Name ?? Strings.ConnectionsUnknownProcess)} · {Strings.Format(Strings.PID, pid)}"
            : AiSkillData.PublicName(application ?? "");
        var lines = new List<string>
        {
            $"{name} · {Strings.Format(Strings.ConnectionsProcessCount, processes.Length)}",
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(now))
        };
        if (processes.Length == 0)
        {
            lines.Add(Strings.CliNoMatches);
            return string.Join("\n", lines);
        }
        if (frame.PartiallyAvailable) lines.Add(Strings.ConnectionsPartial);

        var rows = frame.Connections.Where(row => processes.Any(process => Owns(process, row))).ToArray();
        var listeners = rows.Where(row => row.Protocol == TransportProtocol.Udp || row.State == TcpState.Listen)
            .GroupBy(row => (row.Protocol, row.LocalEndpoint.Port))
            .OrderBy(group => group.Key.Protocol).ThenBy(group => group.Key.Port)
            .ToArray();
        if (listeners.Length == 0) lines.Add(Strings.AiAppPortsNoListeners);
        else lines.Add(Strings.AiAppPortsListening);
        if (listeners.Length > PortLimit) lines.Add(Strings.Format(Strings.ActivityTopCountFormat, PortLimit));
        lines.AddRange(listeners.Take(PortLimit).Select(group =>
            $"{ConnectionsView.ProtocolText(group.Key.Protocol)} {group.Key.Port} · " +
            string.Join(", ", group.Select(row => row.ProcessId).Distinct().Order()
                .Select(pid => Strings.Format(Strings.PID, pid)))));

        var others = rows.Where(row => row is { Protocol: TransportProtocol.Tcp } && row.State != TcpState.Listen)
            .GroupBy(row => row.State).OrderByDescending(group => group.Count())
            .Select(group => $"{ConnectionsView.StateText(group.Key)} {group.Count()}").ToArray();
        if (others.Length > 0) lines.Add(Strings.Format(Strings.AiAppPortsOtherTcp, string.Join(", ", others)));
        return string.Join("\n", lines);
    }

    private static ProcessUsage[] Match(string? application, int? processId, IReadOnlyList<ProcessUsage> processes)
    {
        if (processId is { } pid) return processes.Where(process => process.ProcessId == pid).ToArray();
        if (string.IsNullOrWhiteSpace(application)) return [];
        // Match the same display, product, and executable names as Processes search.
        var query = application.Length > 4 && application.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? application[..^4] : application;
        return ProcessSearch.Filter(processes, query).Where(process => process.ProcessId > 0).ToArray();
    }

    // A PID reused after the sample has a different start time; a row without one is taken at its PID.
    private static bool Owns(ProcessUsage process, NetworkConnection row) =>
        row.ProcessId == process.ProcessId &&
        (row.ProcessCreationTicks is not { } ticks || process.CreationTicks <= 0 || ticks == process.CreationTicks);
}
