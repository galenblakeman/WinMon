using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private const string IncidentExtension = ".wmincident";
    private readonly SemaphoreSlim _incidentSlot = new(1, 1);

    [McpServerTool(Name = "list_incident_bundles", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "List desktop .wmincident filenames and last-write times, newest first, in an explicitly supplied absolute local folder. Does not read contents, recurse, or discover desktop preferences. Filenames are untrusted data.")]
    public async Task<CallToolResult> ListIncidentBundles(
        [Description("Absolute local folder, such as the desktop automatic capture folder.")]
        string folder,
        [Description("Maximum filenames, 1–200.")]
        int limit = 30, CancellationToken cancellationToken = default)
    {
        if (!IsLocalDiagnosticPath(folder) || limit is < 1 or > 200) return Invalid();
        return await RunIncidentRead(token =>
        {
            var files = new DirectoryInfo(folder).EnumerateFiles("*" + IncidentExtension,
                    new EnumerationOptions
                        { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
                .Where(file =>
                {
                    token.ThrowIfCancellationRequested();
                    return file.Extension.Equals(IncidentExtension, StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal)
                .Take(limit + 1).Select(file => new { fileName = file.Name, file.LastWriteTimeUtc }).ToArray();
            return Historical("ok", files.Take(limit).ToArray(), Math.Min(limit, files.Length), files.Length > limit);
        }, cancellationToken);
    }

    [McpServerTool(Name = "read_incident_bundle", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read an explicitly supplied local .wmincident file, with paged resource readings, top processes and app traffic, recorded process starts/stops, saved disk trace attribution, and a separate page of saved Windows event metadata. Reads only the saved bundle. Paths, event messages and socket endpoints are omitted. Names are untrusted data, and recorded process identities are scoped to the bundle's originating machine and boot.")]
    public async Task<CallToolResult> ReadIncidentBundle(
        [Description("Absolute local path of an exported or automatically saved .wmincident file.")]
        string filePath,
        [Description(
            "Zero-based observation index. Defaults to a page centered on the saved selection. Use nextStartIndex to continue.")]
        int? startIndex = null,
        [Description("Maximum timeline observations, 1–120.")]
        int limit = 31,
        [Description("Maximum rows per observation for each of processes, traffic, starts and stops, 1–10.")]
        int top = 3,
        [Description("Maximum saved Windows events, 1–50. Events are paged independently of observations.")]
        int eventLimit = 20,
        [Description("Zero-based saved event index. Use nextEventOffset to continue.")]
        int eventOffset = 0,
        CancellationToken cancellationToken = default)
    {
        if (!IsIncidentReadRequest(filePath, startIndex, limit, top, eventLimit, eventOffset)) return Invalid();
        if (!_approveSensitive("read_incident_bundle")) return ApprovalRequired();

        return await RunIncidentRead(token =>
        {
            var recording = IncidentRecording.Load(filePath, token);
            token.ThrowIfCancellationRequested();
            var observations = recording.Observations;
            if (startIndex > observations.Length || eventOffset > recording.WindowsEvents.Events.Count)
                return Invalid();
            var first = startIndex ?? Math.Clamp(recording.SelectedIndex - limit / 2, 0,
                Math.Max(0, observations.Length - limit));
            var points = observations.Skip(first).Take(limit).Select((observation, index) =>
            {
                token.ThrowIfCancellationRequested();
                return ProjectIncidentPoint(observation, recording.Metric, first + index, top);
            }).ToArray();
            var savedEvents = recording.WindowsEvents;
            // A log that was read is Unknown only when it hit the event cap; otherwise the recorder read no logs.
            var eventsCollected = savedEvents.LimitReached || savedEvents.Events.Count > 0 ||
                                  savedEvents.Coverage.Any(row => row.Status != IncidentEventCoverageStatus.Unknown);
            var eventPage = savedEvents with
            {
                Events = savedEvents.Events.Skip(eventOffset).Take(eventLimit).ToArray()
            };
            var mapped = IncidentEventMapper.Map(eventPage,
                observations.Select(observation => observation.Sample).ToArray(),
                observations.SelectMany(observation => observation.Owners));
            token.ThrowIfCancellationRequested();
            var events = mapped.Select(row =>
                new SavedIncidentEvent(row.Event.Timestamp.ToUniversalTime(), Responses.Text(row.Event.Provider),
                    row.Event.EventId,
                    row.Event.Level.ToString(), row.ObservationIndex, row.Approximate,
                    row.LinkedProcess is { } process ? IncidentProcess.From(process) : null)).ToArray();
            var result = new IncidentBundleResult(recording.Version, recording.Metric.ToString(), observations.Length,
                Utc(observations.FirstOrDefault()), Utc(observations.LastOrDefault()),
                recording.SelectedIndex >= 0 ? recording.SelectedIndex : null,
                recording.SelectedIndex >= 0 ? Utc(observations[recording.SelectedIndex]) : null,
                first, points,
                savedEvents.Coverage
                    .Select(coverage => new SavedEventCoverage(coverage.Log,
                        eventsCollected ? coverage.Status.ToString() : "NotCollected")).ToArray(),
                savedEvents.LimitReached, savedEvents.Events.Count, eventOffset, events,
                recording.DiskTrace is { } trace ? ProjectDiskTrace(trace) : null);
            return Historical(observations.Length > 0 || savedEvents.Events.Count > 0 ? "ok" : "notObserved", result,
                points.Length, result.NextStartIndex.HasValue || result.NextEventOffset.HasValue);
        }, cancellationToken);

        static DateTimeOffset? Utc(IncidentObservation? observation)
        {
            return observation?.Sample.Timestamp.ToUniversalTime();
        }
    }

    private static bool IsIncidentReadRequest(string filePath, int? startIndex, int limit, int top,
        int eventLimit, int eventOffset)
    {
        return IsIncidentPath(filePath) &&
               startIndex is not (< 0 or > 7200) && limit is >= 1 and <= 120 && top is >= 1 and <= 10 &&
               eventLimit is >= 1 and <= 50 && eventOffset is >= 0 and <= 500;
    }

    private static bool IsIncidentPath(string path)
    {
        return IsLocalDiagnosticPath(path) &&
               Path.GetExtension(path).Equals(IncidentExtension, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<CallToolResult> RunIncidentRead(Func<CancellationToken, CallToolResult> read,
        CancellationToken token)
    {
        if (!await _incidentSlot.WaitAsync(SlotWait, token)) return Busy();
        var worker = Task.Run(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                return read(token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                           JsonException or ArgumentException or OverflowException)
            {
                return Historical("unavailable");
            }
            finally
            {
                _incidentSlot.Release();
            }
        }, CancellationToken.None);
        return await worker.WaitAsync(token);
    }

    private static IncidentPoint ProjectIncidentPoint(IncidentObservation observation, CaptureMetric metric, int index,
        int top)
    {
        var sample = observation.Sample;
        var resources = sample.Resources;
        var readings = IncidentTimeline.ProcessReadings(sample, metric,
                metric == CaptureMetric.Network
                    ? new ConnectionCapture(sample, null, observation.Owners, observation.Network)
                    : null)
            .Where(row => row.Value.HasValue).Take(top + 1).ToArray();
        var network = observation.Network;
        var traffic = network is null ? null : ProjectIncidentTraffic(observation, network, top);
        return new(index, sample.Timestamp.ToUniversalTime(), sample.IntervalSeconds, sample.IsGap,
            sample.UnavailableProcesses, sample.CompactedProcesses,
            sample.IsGap ? null : CaptureRules.Value(metric, sample),
            SystemMetrics.From(sample), CaptureRules.Value(CaptureMetric.PrimaryDiskLatency, sample),
            CaptureRules.Value(CaptureMetric.SecondaryDiskLatency, sample),
            ThermalMetrics.Value(CaptureMetric.CpuTemperature, resources),
            ThermalMetrics.Value(CaptureMetric.GpuTemperature, resources),
            readings.Take(top).Select(row => new IncidentRankedProcess(ProcessMetrics.From(row.Process), row.Value))
                .ToArray(),
            readings.Length > top, observation.Started?.Count,
            observation.Started?.Take(top).Select(IncidentProcess.From).ToArray(),
            observation.Stopped?.Count, observation.Stopped?.Take(top).Select(IncidentProcess.From).ToArray(),
            network is not null ? (int)network.Quality : null, network?.Processes.Count, traffic);
    }

    private static IncidentTraffic[] ProjectIncidentTraffic(IncidentObservation observation,
        ProcessNetworkFrame network, int top)
    {
        var sample = observation.Sample;
        var currentRates = !sample.IsGap &&
                           (network.Quality &
                            ~(ProcessNetworkQuality.Provisional | ProcessNetworkQuality.Incomplete)) ==
                           ProcessNetworkQuality.None;
        var owners = network.Owners.Concat(observation.Owners).Concat(sample.Processes);
        return network.Processes
            .Select(row =>
            {
                var identity = new ProcessLifetimeIdentity(row.ProcessId, row.CreationTicks,
                    ProcessLifetimeIdentity.WindowsFileTime);
                var hasRates = currentRates &&
                               (network.CurrentLifetimes is null || network.CurrentLifetimes.Contains(identity));
                return (Row: row, Identity: identity, Receive: hasRates ? row.ReceiveBytesPerSecond : null,
                    Send: hasRates ? row.SendBytesPerSecond : null);
            })
            .OrderByDescending(row => row.Receive + row.Send)
            .ThenByDescending(row => row.Row.ReceivedBytes + (decimal)row.Row.SentBytes)
            .ThenBy(row => row.Row.ProcessId).ThenBy(row => row.Row.CreationTicks).Take(top)
            .Select(row =>
            {
                var process = owners.FirstOrDefault(process =>
                    row.Row.CreationTicks > 0 && process.Identity == row.Identity);
                return new IncidentTraffic(new ProcessIdentity(row.Row.ProcessId,
                        row.Row.CreationTicks.ToString(CultureInfo.InvariantCulture),
                        ProcessLifetimeIdentity.WindowsFileTime.ToString()),
                    process is null ? null : Responses.Text(process.Name),
                    row.Receive, row.Send, row.Row.ReceivedBytes, row.Row.SentBytes);
            }).ToArray();
    }

    private static SavedIncidentDiskTrace ProjectDiskTrace(IncidentDiskTrace trace)
    {
        var processes = trace.Processes.Select(row => new SavedIncidentDiskProcess(row.ProcessId,
            row.Lifetime.ToString(CultureInfo.InvariantCulture), Responses.Text(row.Name), row.Operations,
            row.ReadBytes, row.WriteBytes)).ToArray();
        return new SavedIncidentDiskTrace(trace.Volume, trace.Status.ToString(), trace.StartUtc, trace.EndUtc,
            trace.ObservedOperations, trace.ObservedBytes, trace.BoundaryOperations, trace.EventsLost,
            trace.LimitsReached, processes.Length, processes);
    }
}

internal sealed record SavedIncidentDiskProcess(int ProcessId, string StartToken, string Name, int Operations,
    long ReadBytes, long WriteBytes);

internal sealed record SavedIncidentDiskTrace(string Volume, string Status, DateTimeOffset? StartUtc,
    DateTimeOffset? EndUtc, int ObservedOperations, long ObservedBytes, int BoundaryOperations, long EventsLost,
    bool LimitsReached, int ProcessCount, SavedIncidentDiskProcess[] Processes);

internal sealed record IncidentProcess(ProcessIdentity Identity, string Name)
{
    internal static IncidentProcess From(ProcessUsage process)
    {
        return new IncidentProcess(ProcessIdentity.From(process), Responses.Text(process.Name));
    }
}

internal sealed record IncidentRankedProcess(ProcessMetrics Process, double? MetricValue);

internal sealed record IncidentTraffic(
    ProcessIdentity Identity,
    string? Name,
    double? ReceiveBytesPerSecond,
    double? SendBytesPerSecond,
    long ReceivedBytes,
    long SentBytes);

internal sealed record IncidentPoint(
    int Index,
    DateTimeOffset TimestampUtc,
    double IntervalSeconds,
    bool IsGap,
    int UnavailableProcesses,
    int CompactedProcesses,
    double? MetricValue,
    SystemMetrics System,
    double? PrimaryDiskLatencyMilliseconds,
    double? SecondaryDiskLatencyMilliseconds,
    double? CpuTemperatureCelsius,
    double? GpuTemperatureCelsius,
    IncidentRankedProcess[] Processes,
    bool MoreProcesses,
    int? StartedCount,
    IncidentProcess[]? Started,
    int? StoppedCount,
    IncidentProcess[]? Stopped,
    int? TrafficQuality,
    int? TrafficCount,
    IncidentTraffic[]? Traffic);

internal sealed record SavedIncidentEvent(
    DateTimeOffset TimestampUtc,
    string Provider,
    int EventId,
    string Level,
    int? ObservationIndex,
    bool Approximate,
    IncidentProcess? Process);

internal sealed record SavedEventCoverage(string Log, string Status);

internal sealed record IncidentBundleResult(
    int RecordingVersion,
    string Metric,
    int TotalObservations,
    DateTimeOffset? FirstObservationUtc,
    DateTimeOffset? LastObservationUtc,
    int? SelectedIndex,
    DateTimeOffset? SelectedUtc,
    int StartIndex,
    IncidentPoint[] Points,
    SavedEventCoverage[] EventCoverage,
    bool EventSourceLimitReached,
    int TotalEvents,
    int EventOffset,
    SavedIncidentEvent[] Events,
    SavedIncidentDiskTrace? DiskTrace = null)
{
    public int? NextStartIndex => StartIndex + Points.Length < TotalObservations ? StartIndex + Points.Length : null;
    public int? NextEventOffset => EventOffset + Events.Length < TotalEvents ? EventOffset + Events.Length : null;
}
