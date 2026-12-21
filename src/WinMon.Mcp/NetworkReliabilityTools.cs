using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    [McpServerTool(Name = "get_network_reliability", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Summarize previously recorded network probe replies, timeouts, unavailable attempts and latency. Reads completed UTC minutes from retained trend archives; no target addresses or new probes. A missed reply does not prove an outage.")]
    public async Task<CallToolResult> GetNetworkReliability(DateTimeOffset startUtc, DateTimeOffset endUtc,
        string? filePath = null, CancellationToken cancellationToken = default)
    {
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();
        if (end <= start || end - start > TimeSpan.FromDays(7) ||
            start.UtcTicks % TimeSpan.TicksPerMinute != 0 || end.UtcTicks % TimeSpan.TicksPerMinute != 0 ||
            end > owner.UtcNow || filePath is not null && !IsLocalDiagnosticPath(filePath)) return Invalid();
        if (!await _trendSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var archive = await ReadTrendArchivesAsync(filePath, cancellationToken);
            var buckets = archive.Buckets.Where(bucket => bucket.StartUtc >= start && bucket.StartUtc < end &&
                bucket.NetworkProbes is { Length: > 0 }).ToArray();
            var summaries = NetworkProbeSummary.Aggregate(buckets.SelectMany(bucket => bucket.NetworkProbes!));
            var rows = summaries.Take(12).Select((row, index) => new
            {
                target = index + 1, row.Replies, row.Timeouts, row.Unavailable,
                row.AverageRoundTripMilliseconds, row.PeakRoundTripMilliseconds
            }).ToArray();
            return Historical(archive.Status(rows.Length > 0), new
            {
                startUtc = start, endUtc = end, archive.Sources, observedMinutes = buckets.Length,
                firstObservedMinuteUtc = buckets.FirstOrDefault()?.StartUtc,
                lastObservedMinuteUtc = buckets.LastOrDefault()?.StartUtc,
                targetCount = summaries.Length, targets = rows
            }, rows.Length, summaries.Length > rows.Length);
        }
        finally
        {
            _trendSlot.Release();
        }
    }
}
