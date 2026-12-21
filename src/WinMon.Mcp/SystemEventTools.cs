using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _systemEventSlot = new(1, 1);
    private readonly Func<DateTimeOffset, DateTimeOffset, CancellationToken, IncidentEventResult> _readSystemEvents =
        readSystemEvents ?? new WindowsHistoryEventReader().ReadSystem;

    [McpServerTool(Name = "get_system_events", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Summarize curated Windows System log events, including unexpected shutdowns, hardware and storage errors, driver resets, CPU limits and Windows updates. Counts and latest timestamps only; no event messages or device names. Events are evidence, not proof of cause.")]
    public async Task<CallToolResult> GetSystemEvents(DateTimeOffset startUtc, DateTimeOffset endUtc,
        CancellationToken cancellationToken = default)
    {
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();
        if (end <= start || end - start > TimeSpan.FromDays(7) || end > owner.UtcNow) return Invalid();
        if (!await _systemEventSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        var worker = Task.Run(() =>
        {
            try
            {
                var result = _readSystemEvents(start, end, cancellationToken);
                var coverage = result.Coverage.FirstOrDefault(row => row.Log == "System")?.Status ??
                               IncidentEventCoverageStatus.Unknown;
                var counts = SystemEventSummary.Count(result, start, end)
                    .Select(row => new { category = row.Category.ToString(), row.Count, row.LatestUtc }).ToArray();
                // Same rule as Ask AI: only an unread log with nothing found is unavailable.
                var status = coverage == IncidentEventCoverageStatus.Complete && !result.LimitReached ? "ok" :
                    counts.Length == 0 && coverage is IncidentEventCoverageStatus.Unreadable or
                        IncidentEventCoverageStatus.TimedOut ? "unavailable" : "partial";
                return Historical(status, new { startUtc = start, endUtc = end, coverage = coverage.ToString(),
                    result.LimitReached, categories = counts }, counts.Length, result.LimitReached);
            }
            finally
            {
                _systemEventSlot.Release();
            }
        });
        _ = worker.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await worker.WaitAsync(cancellationToken);
    }
}
