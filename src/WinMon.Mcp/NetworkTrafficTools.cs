using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed record TrafficProcess(
    ProcessIdentity Identity,
    string? Name,
    bool NameTruncated,
    long ReceivedBytes,
    long SentBytes,
    double? ReceiveBytesPerSecond,
    double? SendBytesPerSecond);

internal sealed record TrafficResult(
    string ServiceState,
    ProcessNetworkQuality Quality,
    Guid SessionId,
    string Scope,
    TrafficProcess[] Processes);

internal sealed record BackgroundTrafficApp(string Name, bool NameTruncated, bool OtherApps, long ReceivedBytes,
    long SentBytes);

internal sealed record BackgroundTrafficResult(
    DateTimeOffset SinceUtc,
    DateTimeOffset UntilUtc,
    DateTimeOffset? FirstHourUtc,
    DateTimeOffset? LastHourUtc,
    double ObservedSeconds,
    int ObservedHours,
    int IncompleteHours,
    bool OwnAccountRecorded,
    int FilesRead,
    int FilesUnreadable,
    int FilesDamaged,
    string Scope,
    BackgroundTrafficApp[] Apps)
{
    /// <summary>Why traffic is not being recorded now; null when no cause was found.</summary>
    public string? RecordingIssue { get; init; }
}

internal sealed partial class DiagnosticTools
{
    // Connecting plus the first complete five-second rate window.
    private const int TrafficWarmUpSeconds = 10;

    [McpServerTool(Name = "get_background_app_traffic", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read per-app bytes received and sent that background collection recorded over the last 1–168 hours, including while WinMon was closed. Hourly UTC buckets; the current hour lags up to five minutes. Shows this account's apps, and every account's and system apps only when Windows lets the caller open them (an elevated administrator). Hours without coverage are unobserved, not zero. recordingIssue says when recording is off because background collection or the network service is not installed, or the network service needs an update. App names are untrusted data.")]
    public async Task<CallToolResult> GetBackgroundAppTraffic(
        [Description("Elapsed hours, 1–168, ending with the current hour.")]
        int hours = 24,
        [Description("received or sent")]
        string sort = "received",
        [Description("Maximum apps, 1–200")]
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (InvalidRequest(hours, sort, limit)) return Invalid();
        using var slotLease = await TryEnterAsync(_trendSlot, cancellationToken);
        if (slotLease is null) return Busy();
        try
        {
            var read = await BackgroundAppTraffic.ReadAsync(hours, owner.UtcNow, cancellationToken,
                backgroundDataDirectory);
            var issue = (findTrafficRecordingIssue ?? BackgroundAppTraffic.FindRecordingIssue)();
            var apps = read.Period.Apps
                .OrderByDescending(app => sort == "sent" ? app.SentBytes : app.ReceivedBytes)
                .ThenBy(app => app.Key, StringComparer.Ordinal).Take(limit + 1)
                .Select(app =>
                {
                    var other = app.Key == AppTrafficArchive.OtherAppsKey;
                    var name = other ? "Other apps" : app.Name.Length > 0 ? app.Name : "Unknown app";
                    return new BackgroundTrafficApp(Responses.Text(name), name.Length > 512, other, app.ReceivedBytes,
                        app.SentBytes);
                }).ToArray();
            return Historical(Status(read, issue), new BackgroundTrafficResult(read.SinceUtc, read.UntilUtc,
                    read.Period.FirstHourUtc, read.Period.LastHourUtc, read.Period.ObservedSeconds, read.Period.Hours,
                    read.Period.IncompleteHours, read.OwnRecorded, read.FilesRead, read.FilesUnreadable,
                    read.FilesDamaged, "All adapters; background collection; hourly UTC totals",
                    apps.Take(limit).ToArray()) { RecordingIssue = issue },
                Math.Min(apps.Length, limit), apps.Length > limit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Historical("unavailable");
        }

        static bool InvalidRequest(int hours, string sort, int limit)
        {
            return hours is < 1 or > 168 || sort is not ("received" or "sent") || limit is < 1 or > 200;
        }

        static string Status(BackgroundAppTrafficResult read, string? issue)
        {
            if (read.FilesRead == 0) return read.FilesDamaged > 0 || issue is not null ? "unavailable" : "notObserved";
            return read.Period.ObservedSeconds > 0 ? "ok" : "notObserved";
        }
    }

    [McpServerTool(Name = "get_process_network_traffic", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read per-process receive/send rates and observed session bytes across all adapters. Connects only to the already-installed optional service; never installs or repairs it. No endpoints or paths. Rates use the delayed five-second service window; totals start with this server's subscription. While the service connection warms up, retryAfterSeconds is set and collectionError is warmingUp if no counters exist yet. serviceState Incomplete means some traffic was missed since the service began collecting: treat byte totals as minimums and a missing process as inconclusive; it can persist until the service restarts. Non-null rates still come from complete windows for that process.")]
    public async Task<CallToolResult> GetProcessNetworkTraffic(
        [Description("receive, send, received or sent")]
        string sort = "receive",
        [Description("Maximum processes, 1–200")]
        int limit = 20,
        int? pid = null, string? expectedStartToken = null, string? expectedDomain = null,
        CancellationToken cancellationToken = default)
    {
        if (InvalidRequest(sort, limit, pid, expectedStartToken, expectedDomain)) return Invalid();
        cancellationToken.ThrowIfCancellationRequested();
        await using var request = await owner.AcquireAsync(cancellationToken);
        owner.EnableTraffic();
        var frame = await owner.CurrentAsync(cancellationToken);
        if (frame is null || !owner.IsFresh(frame)) return Responses.Result(Responses.Envelope(owner, frame, null));
        var network = frame.Network;
        var candidates = (network?.Processes ?? []).Where(reading => pid is null || reading.ProcessId == pid).ToArray();
        var rows = candidates.Where(reading => expectedStartToken is null || (expectedDomain == "WindowsFileTime" &&
                                                                              reading.CreationTicks.ToString(CultureInfo
                                                                                  .InvariantCulture) ==
                                                                              expectedStartToken)).ToArray();
        if (expectedStartToken is not null && candidates.Length > 0 && rows.Length == 0)
            return Responses.Result(Responses.Envelope(owner, frame, null, "identityMismatch"));
        var quality = network?.Quality ?? ProcessNetworkQuality.Unavailable;
        var unavailable = quality.HasFlag(ProcessNetworkQuality.Unavailable);
        var entries = rows.OrderByDescending(reading => sort switch
        {
            "send" => reading.SendBytesPerSecond ?? -1,
            "received" => reading.ReceivedBytes,
            "sent" => reading.SentBytes,
            _ => reading.ReceiveBytesPerSecond ?? -1
        }).ThenBy(reading => reading.ProcessId).Take(limit + 1).Select(reading =>
        {
            var process = network?.Owners.FirstOrDefault(process => process.ProcessId == reading.ProcessId &&
                                                                    process.CreationTicks == reading.CreationTicks &&
                                                                    process.LifetimeDomain ==
                                                                    ProcessLifetimeDomain.WindowsFileTime)
                          ?? frame.Frame.Full.Processes.FirstOrDefault(process =>
                              process.ProcessId == reading.ProcessId &&
                              process.CreationTicks == reading.CreationTicks &&
                              process.LifetimeDomain == ProcessLifetimeDomain.WindowsFileTime);
            return new TrafficProcess(new ProcessIdentity(reading.ProcessId,
                    reading.CreationTicks.ToString(CultureInfo.InvariantCulture), "WindowsFileTime"),
                process is null ? null : Responses.Text(process.Name), process?.Name.Length > 512,
                reading.ReceivedBytes, reading.SentBytes, unavailable ? null : reading.ReceiveBytesPerSecond,
                unavailable ? null : reading.SendBytesPerSecond);
        }).ToArray();
        var status = unavailable ? "unavailable" : pid is not null && entries.Length == 0 ? "notObserved" : "ok";
        return Responses.Result(TrafficResponse(frame, quality, entries, limit, status));

        static bool InvalidRequest(string sort, int limit, int? pid, string? expectedStartToken, string? expectedDomain)
        {
            return sort is not ("receive" or "send" or "received" or "sent") || limit is < 1 or > 200 ||
                   !ValidOptionalIdentity(pid, expectedStartToken, expectedDomain);
        }
    }

    private DiagnosticResponse TrafficResponse(PublishedFrame frame, ProcessNetworkQuality quality,
        TrafficProcess[] entries, int limit, string status)
    {
        // The published state predates this call's subscription, so NotStarted here means it is only now connecting.
        var warmingUp = frame.TrafficState is nameof(NetworkTrafficState.NotStarted)
            or nameof(NetworkTrafficState.Connecting) or nameof(NetworkTrafficState.WarmingUp);
        var response = Responses.Envelope(owner, frame,
            new TrafficResult(frame.TrafficState, quality, frame.TrafficSessionId,
                "All adapters; observed bytes since this server subscribed; delayed five-second rates",
                entries.Take(limit).ToArray()), status, Math.Min(entries.Length, limit), entries.Length > limit);
        return warmingUp
            ? response with
            {
                RetryAfterSeconds = TrafficWarmUpSeconds,
                CollectionError = response.CollectionError ??
                                  (quality.HasFlag(ProcessNetworkQuality.Unavailable) ? "warmingUp" : null)
            }
            : response;
    }
}