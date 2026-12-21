using MonCore.Monitoring;

namespace WinMon.TestFixtures;

// The desktop text and MCP structured-result tests consume exactly the same evidence.
internal static class AiMcpParityFixture
{
    internal static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    internal static DateTimeOffset End => Start.AddHours(1);
    internal static IncidentEventResult Events => new(
        [new(Start, "Microsoft-Windows-Kernel-Power", 41, IncidentEventLevel.Error, "private evidence"),
         new(Start.AddMinutes(1), "EventLog", 6008, IncidentEventLevel.Warning, "private evidence"),
         new(End, "disk", 7, IncidentEventLevel.Error, "excluded evidence")],
        [new("System", IncidentEventCoverageStatus.Complete)], false);

    internal static ResourceTrendArchive Probes()
    {
        var archive = new ResourceTrendArchive();
        foreach (var (seconds, outcome, latency) in new (int, NetworkProbeOutcome, long?)[]
                 { (5, NetworkProbeOutcome.Reply, 20), (65, NetworkProbeOutcome.Timeout, null),
                   (125, NetworkProbeOutcome.Reply, 40) })
            archive.Add(new MonitorSample(Start.AddSeconds(seconds), 10, [], 0)
            {
                IntervalSeconds = 5,
                Resources = new() { NetworkProbe = new("private.example", outcome, latency) }
            });
        return archive;
    }
}
