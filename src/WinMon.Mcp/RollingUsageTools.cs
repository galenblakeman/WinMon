using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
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
        if (hours is not (12 or 24) || metric < 0 || filter is null || filter.Length > 256 || limit is < 1 or > 200 ||
            filePath is not null && !IsLocalDiagnosticPath(filePath)) return Invalid();
        if (!await _rollingUsageSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var end = RollingUsageArchive.CompletedMinuteEnd(owner.UtcNow);
            var archive = await RollingUsageArchive.LoadAsync(filePath ?? Path.Combine(diagnosisDataDirectory ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon"),
                "usage-rolling.json.gz"), cancellationToken);
            var period = archive.Query(end, hours * 60);
            var apps = period?.Apps.Where(app => app.Key != UsageLedger.OtherAppsKey &&
                (app.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                 app.AppName.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray() ?? [];
            var selected = UsageQuery.Select(apps, metric, "", false, limit + 1,
                app => app.AppName.Length > 0 ? app.AppName : app.Name);
            var rows = selected.Take(limit).Select(app => new RollingUsageEntry(
                Responses.Text(app.Name), Responses.Text(app.AppName), app.CpuTicks, app.IoBytes, app.GpuSeconds)).ToArray();
            return Historical(period is null ? "notObserved" : period.Complete ? "ok" : "partial",
                new RollingUsageResult(end.AddHours(-hours), end, period?.Since, period?.Latest,
                    period?.ObservedSeconds ?? 0, period?.Complete ?? false, rows), rows.Length, selected.Count > limit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                       ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
        finally
        {
            _rollingUsageSlot.Release();
        }
    }
}

internal sealed record RollingUsageEntry(string Name, string AppName, long CpuTicks, double IoBytes, double? GpuSeconds);

internal sealed record RollingUsageResult(DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    DateTimeOffset? RecordedStartUtc, DateTimeOffset? RecordedEndUtc, double ObservedSeconds,
    bool Complete, RollingUsageEntry[] Apps);
