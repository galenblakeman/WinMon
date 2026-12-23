using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Headless;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _rollingUsageSlot = new(1, 1);

    [McpServerTool(Name = "get_rolling_usage", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read saved desktop app CPU time (100 ns ticks), I/O bytes and GPU seconds over the last 12 or 24 hours, ending at the latest completed UTC minute. Missing intervals and truncated app attribution are not idle time. No paths or grouping keys.")]
    public async Task<CallToolResult> GetRollingUsage(int hours = 24, string sort = "cpu-time", string filter = "",
        int limit = 20, string? filePath = null, CancellationToken cancellationToken = default)
    {
        var metric = Array.IndexOf(new[] { "cpu-time", "io", "gpu-time" }, sort);
        if (metric < 0 || InvalidRequest(hours, filter, limit, filePath)) return Invalid();
        using var slotLease = await TryEnterAsync(_rollingUsageSlot, cancellationToken);
        if (slotLease is null) return Busy();
        try
        {
            var end = RollingUsageArchive.CompletedMinuteEnd(owner.UtcNow);
            var archive = await RollingUsageArchive.LoadAsync(filePath ?? Path.Combine(DesktopDataFolder,
                "usage-rolling.json.gz"), cancellationToken);
            var period = archive.Query(end, hours * 60);
            if (period is null)
                return Historical("notObserved",
                    new RollingUsageResult(end.AddHours(-hours), end, null, null, 0, false, []));
            var (apps, truncated) = HeadlessQueries.GetUsage(
                period.Apps.Where(app => app.Key != UsageLedger.OtherAppsKey), metric, filter, limit);
            var rows = apps.Select(app => new RollingUsageEntry(
                Responses.Text(app.Name), Responses.Text(app.AppName), app.CpuTicks, app.IoBytes, app.GpuSeconds)).ToArray();
            return Historical(period.Complete ? "ok" : "partial",
                new RollingUsageResult(end.AddHours(-hours), end, period.Since, period.Latest,
                    period.ObservedSeconds, period.Complete, rows), rows.Length, truncated);
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return Historical("unavailable");
        }

        static bool InvalidRequest(int hours, string? filter, int limit, string? filePath)
        {
            return hours is not (12 or 24) || filter is null || filter.Length > 256 || limit is < 1 or > 200 ||
                   filePath is not null && !IsLocalDiagnosticPath(filePath);
        }
    }
}

internal sealed record RollingUsageEntry(string Name, string AppName, long CpuTicks, double IoBytes, double? GpuSeconds);

internal sealed record RollingUsageResult(DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    DateTimeOffset? RecordedStartUtc, DateTimeOffset? RecordedEndUtc, double ObservedSeconds,
    bool Complete, RollingUsageEntry[] Apps);
