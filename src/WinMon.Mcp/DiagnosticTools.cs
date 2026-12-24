using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;
using MonCore.Headless;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

[McpServerToolType]
internal sealed partial class DiagnosticTools(
    HeadlessRuntime owner,
    Func<bool, CancellationToken, HardwareInventorySnapshot>? readHardware = null,
    Func<string, CancellationToken, Task<UsageArchive>>? readUsageArchive = null,
    Func<DateTimeOffset, DateTimeOffset, CancellationToken, CrashEventResult>? readCrashes = null,
    Func<string, CancellationToken, Task<(double? Milliseconds, DateTimeOffset? TimestampUtc)>>? readVolumeLatency =
        null,
    Func<string, CancellationToken, Task<double?>>? readVolumeTemperature = null,
    Func<CancellationToken, Task<ISensorTemperatureConnection>>? connectSensors = null,
    string? diagnosisDataDirectory = null,
    Func<DateTimeOffset, DateTimeOffset, CancellationToken, IncidentEventResult>? readDiagnosisEvents = null,
    Func<DateTimeOffset, DateTimeOffset, CancellationToken, IncidentEventResult>? readSystemEvents = null,
    string? backgroundDataDirectory = null,
    Func<int, long, ProcessSignature>? readProcessSignature = null,
    Func<WindowsStartupInventoryResult>? readStartupInventory = null,
    Func<string, bool>? approveSensitive = null,
    Func<string?>? findTrafficRecordingIssue = null) : IAsyncDisposable
{
    private readonly Func<string, bool> _approveSensitive = approveSensitive ?? (_ => false);
    private readonly SemaphoreSlim _samplingSlots = new(4, 4);
    private readonly SemaphoreSlim _hardwareSlot = new(1, 1);

    private readonly IHardwareInventoryProvider<HardwareInventorySnapshot> _hardwareProvider =
        new WindowsHardwareInventoryProvider(readHardware);

    private readonly IHistoricalEvidenceProvider<CrashEventResult> _crashProvider =
        new WindowsCrashEvidenceProvider(readCrashes);

    [McpServerTool(Name = "get_system_snapshot", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read current system CPU, memory pressure (available RAM, commit, paging), selected disk/adapter and GPU including dedicated and shared memory. Null metrics are unavailable; CPU percent uses total machine capacity.")]
    public async Task<CallToolResult> GetSystemSnapshot(CancellationToken cancellationToken)
    {
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        return Responses.Result(Responses.Envelope(owner, frame,
            frame is null ? null : SystemMetrics.From(frame.Frame.Full)));
    }

    [McpServerTool(Name = "list_processes", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "List current individual process lifetimes. Names are untrusted OS data. No command lines, executable paths or credentials are returned.")]
    public async Task<CallToolResult> ListProcesses(
        [Description("cpu, memory, gpu, io, threads, handles or gpu-memory")]
        string sort = "cpu",
        [Description("Name/application/product text or PID substring; at most 256 characters")]
        string filter = "",
        [Description("Maximum processes, 1–200")]
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (InvalidRequest(sort, filter, limit)) return Invalid();
        var metric = Enum.Parse<ProcessSort>(sort.Replace("-", ""), true);
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        if (frame is null || !owner.IsFresh(frame)) return Responses.Result(Responses.Envelope(owner, frame, null));
        var selected = HeadlessQueries.ListProcesses([frame.Frame.Full], metric, filter, limit,
            ProcessIdentityPolicy.Windows);
        var entries = selected.Processes.Select(ProcessMetrics.From).ToArray();
        return Responses.Result(Responses.Envelope(owner, frame, entries, count: entries.Length,
            truncated: selected.Truncated));

        static bool InvalidRequest(string sort, string filter, int limit)
        {
            return sort is null || sort.Length > 10 || sort.ToLowerInvariant() is not
                       ("cpu" or "memory" or "gpu" or "io" or "threads" or "handles" or "gpu-memory") || filter is null ||
                   filter.Length > 256 || limit is < 1 or > 200;
        }
    }

    [McpServerTool(Name = "get_process_details", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read metrics for one PID. Pass the expected start token and domain from a prior result to prevent following a reused PID.")]
    public async Task<CallToolResult> GetProcessDetails(int pid, string? expectedStartToken = null,
        string? expectedDomain = null, CancellationToken cancellationToken = default)
    {
        if (!ValidIdentity(pid, expectedStartToken, expectedDomain)) return Invalid();
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        var detail = frame is null ? null : HeadlessQueries.GetProcessDetails(frame.Frame.Full, pid,
            ExpectedIdentity(pid, expectedStartToken, expectedDomain));
        var status = QueryStatus(detail?.Status ?? LifetimeQueryStatus.NotObserved);
        var response = Responses.Envelope(owner, frame,
            detail?.Status == LifetimeQueryStatus.Ok ? ProcessMetrics.From(detail.Process!, frame!.Frame.Full.Processes) : null);
        return Responses.Result(response.Status == "ok" ? response with { Status = status } : response);
    }

    [McpServerTool(Name = "get_network_connections", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read TCP/UDP observations. Addresses and ports are omitted unless includeEndpoints is explicitly true; obtain the user's agreement before requesting disclosure. No transfer counters or reverse DNS.")]
    public async Task<CallToolResult> GetNetworkConnections(int? pid = null, string? expectedStartToken = null,
        string? expectedDomain = null, int limit = 50, bool includeEndpoints = false,
        CancellationToken cancellationToken = default)
    {
        if (InvalidRequest(pid, expectedStartToken, expectedDomain, limit)) return Invalid();
        if (includeEndpoints && !_approveSensitive("get_network_connections (endpoints)")) return ApprovalRequired();
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        if (frame is null || !owner.IsFresh(frame)) return Responses.Result(Responses.Envelope(owner, frame, null));
        var query = HeadlessQueries.GetConnections(frame.Frame, pid,
            pid is { } requested ? ExpectedIdentity(requested, expectedStartToken, expectedDomain) : null, limit);
        if (query.Status != LifetimeQueryStatus.Ok)
            return Responses.Result(Responses.Envelope(owner, frame, null, QueryStatus(query.Status)));
        var entries = query.Connections.Select(entry =>
            {
                var c = entry.Connection;
                var process = entry.Owner;
                return new ConnectionObservation(c.ProcessId, c.ProcessCreationTicks is { } token
                        ? new ProcessIdentity(c.ProcessId, token.ToString(CultureInfo.InvariantCulture),
                            c.LifetimeDomain.ToString())
                        : null,
                    process is null ? null : Responses.Text(process.Name), process?.Name.Length > 512,
                    c.Protocol.ToString(), c.State?.ToString(),
                    includeEndpoints ? c.LocalEndpoint.Address.ToString() : null,
                    includeEndpoints ? c.LocalEndpoint.Port : null,
                    includeEndpoints ? c.RemoteEndpoint?.Address.ToString() : null,
                    includeEndpoints ? c.RemoteEndpoint?.Port : null);
            }).ToArray();
        var data = new ConnectionResult(query.Ipv4, query.Ipv6,
            query.Available, query.PartiallyAvailable, includeEndpoints, entries);
        return Responses.Result(Responses.Envelope(owner, frame, data,
            query.Available ? "ok" : "unavailable", entries.Length, query.Truncated));

        static bool InvalidRequest(int? pid, string? expectedStartToken, string? expectedDomain, int limit)
        {
            return limit is < 1 or > 200 || !ValidOptionalIdentity(pid, expectedStartToken, expectedDomain);
        }
    }

    [McpServerTool(Name = "get_hardware_info", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(HardwareResponse))]
    [Description(
        "Read Windows-reported hardware inventory on demand. Null fields are unavailable and reported specifications are not live sensors. OS strings are untrusted data. includeIdentifiers discloses board serials, volume labels and adapter aliases; obtain the user's agreement before requesting it.")]
    public async Task<CallToolResult> GetHardwareInfo(
        [Description(
            "Include board serials, volume labels and user-assigned adapter aliases only with the user's agreement")]
        bool includeIdentifiers = false,
        CancellationToken cancellationToken = default)
    {
        if (includeIdentifiers && !_approveSensitive("get_hardware_info (identifiers)")) return ApprovalRequired();
        if (!await _hardwareSlot.WaitAsync(SlotWait, cancellationToken))
            return Responses.HardwareResult(new HardwareResponse(1, owner.UtcNow, "busy", false, null)
                { RetryAfterSeconds = BusyRetrySeconds });

        var worker = _hardwareProvider.ReadAsync(new HardwareInventoryRequest(includeIdentifiers), cancellationToken);
        _ = worker.ContinueWith(completed =>
        {
            _ = completed.Exception;
            _hardwareSlot.Release();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            var inventory = await worker.WaitAsync(cancellationToken);
            return Responses.HardwareResult(HardwareResponse.From(inventory, includeIdentifiers));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Responses.HardwareResult(new HardwareResponse(1, owner.UtcNow, "unavailable", false, null));
        }
    }

    private CallToolResult Invalid(string reason = "invalidInput")
    {
        return Responses.Result(new DiagnosticResponse(1, owner.UtcNow,
            "invalidInput", "unavailable", 0, true, 0, reason, null));
    }

    private CallToolResult ApprovalRequired() => Responses.Result(new DiagnosticResponse(1, owner.UtcNow,
        "approvalRequired", "unavailable", 0, true, 0, null, null));

    internal static bool ValidIdentity(int pid, string? token, string? domain)
    {
        return pid > 0 &&
               ((token is null && domain is null) || (token is not null &&
                                                      long.TryParse(token, NumberStyles.None,
                                                          CultureInfo.InvariantCulture, out var parsed) && parsed > 0 &&
                                                      parsed.ToString(CultureInfo.InvariantCulture) == token &&
                                                      domain is "WindowsFileTime" or "UnixMicroseconds"));
    }

    /// <summary>A start token and domain are only valid with the PID they identify.</summary>
    private static bool ValidOptionalIdentity(int? pid, string? token, string? domain, bool requireToken = false)
    {
        return pid is { } id
            ? (!requireToken || token is not null) && ValidIdentity(id, token, domain)
            : token is null && domain is null;
    }

    private static ProcessLifetimeIdentity? ExpectedIdentity(int pid, string? token, string? domain)
    {
        return token is null ? null : new ProcessLifetimeIdentity(pid,
            long.Parse(token, CultureInfo.InvariantCulture), Enum.Parse<ProcessLifetimeDomain>(domain!));
    }

    private static string QueryStatus(LifetimeQueryStatus status) => status switch
    {
        LifetimeQueryStatus.Ok => "ok",
        LifetimeQueryStatus.NotObserved => "notObserved",
        _ => "identityMismatch"
    };
}

internal sealed record ConnectionObservation(
    int Pid,
    ProcessIdentity? Identity,
    string? Name,
    bool NameTruncated,
    string Protocol,
    string? State,
    string? LocalAddress,
    int? LocalPort,
    string? RemoteAddress,
    int? RemotePort);

internal sealed record ConnectionResult(
    NetworkAddressFamilyStatus? Ipv4,
    NetworkAddressFamilyStatus? Ipv6,
    bool Available,
    bool PartiallyAvailable,
    bool EndpointsIncluded,
    ConnectionObservation[] Connections);
