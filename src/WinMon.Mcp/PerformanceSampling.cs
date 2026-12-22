using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Headless;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    [McpServerTool(Name = "sample_performance", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Collect bounded system or single-process trends, including process CPU, memory, I/O, GPU, thread and handle counts. Internal collection stays at one second. Reports weighted averages and valid coverage; cannot observe sub-second peaks. A process lifetime is pinned and never follows PID reuse.")]
    public async Task<CallToolResult> SamplePerformance(
        [Description("Integer duration, 1–60 seconds")]
        int durationSeconds = 10,
        [Description("Output bucket seconds, 1–10; must divide duration")]
        int outputIntervalSeconds = 1,
        int? pid = null, string? expectedStartToken = null, string? expectedDomain = null,
        CancellationToken cancellationToken = default)
    {
        if (InvalidRequest(durationSeconds, outputIntervalSeconds, pid, expectedStartToken, expectedDomain))
            return Invalid();
        if (!await _samplingSlots.WaitAsync(0, cancellationToken))
            return Responses.Result(new DiagnosticResponse(1, owner.UtcNow, "busy", "unavailable", 0, true, 0, "busy",
                null) { RetryAfterSeconds = BusyRetrySeconds });
        try
        {
            await using var request = await owner.AcquireAsync(cancellationToken);
            var initial = await owner.CurrentAsync(cancellationToken);
            if (initial is null || !owner.IsFresh(initial))
                return Responses.Result(Responses.Envelope(owner, initial, null));
            var detail = pid is { } requested
                ? HeadlessQueries.GetProcessDetails(initial.Frame.Full, requested,
                    ExpectedIdentity(requested, expectedStartToken, expectedDomain))
                : null;
            if (detail is { Status: not LifetimeQueryStatus.Ok })
                return Responses.Result(Responses.Envelope(owner, initial, null, QueryStatus(detail.Status)));
            var process = detail?.Process;
            var observation = await HeadlessPerformanceObserver.ObserveAsync(owner, initial,
                process, durationSeconds, outputIntervalSeconds, cancellationToken);
            var result = new PerformanceResult(observation.StartedAtUtc, durationSeconds,
                observation.ActualDurationSeconds, outputIntervalSeconds,
                process is null ? null : ProcessIdentity.From(process),
                PerformanceTargets.From(initial.Frame.Full.Resources),
                PerformanceTargets.From(observation.Latest.Frame.Full.Resources),
                observation.TargetsChanged, observation.Metrics, observation.Trend,
                observation.CollectionErrors,
                "Per-process network traffic is not collected; process I/O is not physical disk throughput.");
            return Responses.Result(Responses.Envelope(owner, observation.Latest, result, observation.Status,
                result.Trend.Length, allowHistorical: true));
        }
        finally
        {
            _samplingSlots.Release();
        }

        static bool InvalidRequest(int duration, int interval, int? processId, string? startToken, string? domain)
        {
            return duration is < 1 or > 60 || interval is < 1 or > 10 || duration % interval != 0 ||
                   (processId is { } id
                       ? !ValidIdentity(id, startToken, domain)
                       : startToken is not null || domain is not null);
        }
    }
}

internal sealed record PerformanceResult(
    DateTimeOffset StartedAtUtc,
    int RequestedDurationSeconds,
    double ActualDurationSeconds,
    int OutputIntervalSeconds,
    ProcessIdentity? Identity,
    PerformanceTargets StartingTargets,
    PerformanceTargets EndingTargets,
    bool TargetsChanged,
    Dictionary<string, MetricSummary> Metrics,
    PerformanceBucket[] Trend,
    string[] CollectionErrors,
    string Limitation);

internal sealed record PerformanceTargets(string DiskName, string NetworkId, string GpuId, bool MetadataTruncated)
{
    internal static PerformanceTargets From(ResourceSample resources)
    {
        return new PerformanceTargets(Responses.Text(resources.DiskName),
            Responses.Text(resources.NetworkId), Responses.Text(resources.GpuId),
            resources.DiskName.Length > 512 || resources.NetworkId.Length > 512 || resources.GpuId.Length > 512);
    }
}
