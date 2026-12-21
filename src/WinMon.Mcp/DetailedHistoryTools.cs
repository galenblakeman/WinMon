using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _detailedHistorySlot = new(1, 1);
    private static readonly CaptureMetric[] HistoricalResourceMetrics =
    [
        CaptureMetric.Cpu, CaptureMetric.Memory, CaptureMetric.PrimaryDisk, CaptureMetric.SecondaryDisk,
        CaptureMetric.Network, CaptureMetric.Gpu, CaptureMetric.CpuTemperature, CaptureMetric.GpuTemperature,
        CaptureMetric.PrimaryDiskTemperature, CaptureMetric.SecondaryDiskTemperature,
        CaptureMetric.CpuPerformanceLimited, CaptureMetric.GpuThermalLimited,
        CaptureMetric.PrimaryDiskLatency, CaptureMetric.SecondaryDiskLatency
    ];

    [McpServerTool(Name = "get_detailed_history", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read a bounded page of saved desktop detailed history from its checkpoint (normally the most recent hour). Returns resource readings and ranked process lifetimes around a requested UTC interval. Does not read live desktop memory or start sampling. Paths, command lines and endpoints are omitted; names are untrusted data.")]
    public async Task<CallToolResult> GetDetailedHistory(
        [Description("Inclusive UTC start of the requested interval.")]
        DateTimeOffset startUtc,
        [Description("Exclusive UTC end; interval must be at most one hour.")]
        DateTimeOffset endUtc,
        [Description("System resource metric used to rank processes.")]
        string metric = "Cpu",
        [Description("Zero-based offset in matching observations.")]
        int offset = 0,
        [Description("Maximum observations per page, 1–30.")]
        int limit = 20,
        [Description("Maximum ranked processes per observation, 1–5.")]
        int top = 3,
        [Description("Optional absolute local desktop history checkpoint path.")]
        string? filePath = null,
        CancellationToken cancellationToken = default,
        [Description("Optional public executable or process name; does not search private paths.")]
        string? application = null,
        int? pid = null, string? expectedStartToken = null, string? expectedDomain = null)
    {
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();
        if (!ValidDetailedHistoryRequest(start, end, metric, offset, limit, top, filePath, out var selected) ||
            application is { Length: 0 or > 256 } || application is not null && pid.HasValue ||
            (pid is { } id ? expectedStartToken is null || !ValidIdentity(id, expectedStartToken, expectedDomain) :
                expectedStartToken is not null || expectedDomain is not null))
            return Invalid();

        if (!await _detailedHistorySlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var path = filePath ?? Path.Combine(diagnosisDataDirectory ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon"),
                RestartHistory.NormalFileName);
            var archive = await ReadCheckpointAsync(path, cancellationToken);
            var source = filePath is null ? "desktopCheckpoint" : "explicitCheckpoint";
            if (filePath is null && application is null && pid is null &&
                (archive is null || !archive.Samples.Any(sample => !sample.IsGap && sample.Timestamp >= start && sample.Timestamp < end)))
            {
                var machine = await ReadCheckpointAsync(Path.Combine(backgroundDataDirectory ?? BackgroundCollection.DataDirectory,
                    "recent-history.bin"), cancellationToken);
                if (machine is not null && machine.Samples.Any(sample => !sample.IsGap && sample.Timestamp >= start && sample.Timestamp < end))
                {
                    archive = machine with { Samples = machine.Samples.Select(sample =>
                        sample with { ResourceOnly = true, Processes = [], CompactedProcesses = 0 }).ToArray() };
                    source = "backgroundCollection";
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (archive is null) return Historical("unavailable");
            var samples = archive.Samples;
            var matches = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp < end).ToArray();
            var filtered = application is not null || pid.HasValue;
            var expected = pid.HasValue ? ExpectedIdentity(pid.Value, expectedStartToken, expectedDomain) : null;
            var page = matches.Skip(offset).Take(limit).Select((sample, index) =>
            {
                var point = ProjectIncidentPoint(new IncidentObservation(sample, null, [], null, null), selected,
                    offset + index, top);
                if (!filtered) return point;
                var processes = sample.ResourceOnly || sample.IsGap ? [] : sample.Processes.Where(process =>
                    application is not null ? process.Name.Contains(application, StringComparison.OrdinalIgnoreCase) ||
                        process.AppName.Contains(application, StringComparison.OrdinalIgnoreCase) :
                        process.ProcessId == pid && (expected is null || process.Identity == expected)).Take(top + 1).ToArray();
                return point with { Processes = processes.Take(top)
                    .Select(process => new IncidentRankedProcess(ProcessMetrics.From(process), null)).ToArray(),
                    MoreProcesses = processes.Length > top };
            }).ToArray();
            var data = new DetailedHistoryResult(start, end, samples.FirstOrDefault()?.Timestamp.ToUniversalTime(),
                samples.LastOrDefault()?.Timestamp.ToUniversalTime(), matches.Length, offset, page,
                offset + page.Length < matches.Length ? offset + page.Length : null) { Source = source };
            return Historical(matches.Length > 0 ? "ok" : "notObserved", data, page.Length,
                data.NextOffset.HasValue);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       JsonException or ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
        finally
        {
            _detailedHistorySlot.Release();
        }
    }

    private static async Task<RestartContents?> ReadCheckpointAsync(string path, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            return await Task.Run(() => RestartHistory.ReadNormalArchive(stream, RestartClock.System), token);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static bool ValidDetailedHistoryRequest(DateTimeOffset start, DateTimeOffset end, string metric,
        int offset, int limit, int top, string? filePath, out CaptureMetric selected)
    {
        selected = default;
        return metric is not null && Enum.GetNames<CaptureMetric>().Contains(metric, StringComparer.OrdinalIgnoreCase) &&
               Enum.TryParse(metric, true, out selected) && HistoricalResourceMetrics.Contains(selected) &&
               end > start && end - start <= TimeSpan.FromHours(1) && offset is >= 0 and <= 3600 &&
               limit is >= 1 and <= 30 && top is >= 1 and <= 5 &&
               (filePath is null || (IsLocalDiagnosticPath(filePath) &&
                                     Path.GetExtension(filePath).Equals(".bin", StringComparison.OrdinalIgnoreCase)));
    }
}

internal sealed record DetailedHistoryResult(
    DateTimeOffset RequestedStartUtc,
    DateTimeOffset RequestedEndUtc,
    DateTimeOffset? RetainedStartUtc,
    DateTimeOffset? RetainedEndUtc,
    int MatchingObservations,
    int Offset,
    IncidentPoint[] Points,
    int? NextOffset)
{
    public string Source { get; init; } = "desktopCheckpoint";
}
