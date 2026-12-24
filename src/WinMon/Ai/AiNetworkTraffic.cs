using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiNetworkTraffic
{
    internal static string AnswerGuidance =>
        $"Report the download leader and the upload leader separately. The first row under {Strings.ConnectionsReceiveRate} " +
        $"or {Strings.ConnectionsReceived} is the download leader. The first row under {Strings.ConnectionsSendRate} " +
        $"or {Strings.ConnectionsSent} is the upload leader. Copy each leader's name and value exactly. " +
        "Then list the other supplied rows of each ranking in the order given, unless the question asks only for the leader. " +
        "Describe rates as delayed five-second averages. For byte totals, use only the stated traffic period. " +
        "Do not calculate or invent start and end times. If a ranking is unavailable, say so. " +
        "For a named lookup report only the matching rows, their upload and download values and their individual coverage. " +
        "Keep separate executable groups separate.";

    private const int Top = 5;
    private const ProcessNetworkQuality Incomplete = ProcessNetworkQuality.Incomplete |
        ProcessNetworkQuality.Discontinuity | ProcessNetworkQuality.CapacityExceeded;

    internal static (string? Context, string Status) Capture(bool enabled, ConnectionCapture? capture,
        IReadOnlyList<ConnectionCapture> history, DateTimeOffset now, bool totals, int seconds, string? application = null,
        Action<AiLead>? addLead = null)
    {
        if (!enabled) return (null, Strings.NetworkProcessMonitoringDisabled);
        if (capture?.Network is not { } network) return (null, Strings.NetworkProcessMonitoringUnavailable);
        if (network.Quality.HasFlag(ProcessNetworkQuality.WarmingUp))
            return (null, Strings.NetworkProcessMonitoringWarmingUp);
        if (capture.Sample.IsGap || !AiCurrentReadings.IsFresh(capture.Sample, now) ||
            network.Quality.HasFlag(ProcessNetworkQuality.Unavailable))
            return (null, Strings.NetworkProcessMonitoringUnavailable);

        var sort = totals ? ConnectionSortMetric.Received : ConnectionSortMetric.Receive;
        var rows = ConnectionQuery.Build(capture.Connections, capture.Owners, network, history, capture,
            new(Sort: sort, NetworkEnabled: true, TrafficSeconds: seconds));
        return application is null ? FormatRankings(rows, capture.Sample.Timestamp, totals, seconds, addLead)
            : FormatApplication(rows, capture.Sample.Timestamp, totals, seconds, application, addLead);
    }

    private static (string? Context, string Status) FormatApplication(IEnumerable<ConnectionQueryRow> rows,
        DateTimeOffset sampledAt, bool totals, int seconds, string application, Action<AiLead>? addLead)
    {
        var matches = rows.Where(row => row.Process is { } process &&
            ProcessSearch.MatchesApplication(application, process.Name, process.AppName, process.ProductName)).ToArray();
        var lines = new List<string>
        {
            Strings.AiNetworkTraffic,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sampledAt)),
            TrafficScope(totals, seconds)
        };
        if (matches.Length == 0)
            lines.Add($"{AiSkillData.PublicName(application)} · {Strings.Unavailable}");
        if (matches.Length > 0) addLead?.Invoke(new(null, null, matches[0].Process!.Name));
        if (matches.Length > Top)
            lines.Add(Strings.Format(Strings.ActivityTopCountFormat, Top));
        foreach (var row in matches.Take(Top))
        {
            var process = row.Process!;
            var name = AiSkillData.PublicName(AiSkillData.ProcessName(process));
            var partial = totals ? row.Traffic.Incomplete : (row.Network.Quality & Incomplete) != 0;
            lines.Add(name);
            lines.Add($"{(totals ? Strings.ConnectionsReceived : Strings.ConnectionsReceiveRate)} · {Value(upload: false)}");
            lines.Add($"{(totals ? Strings.ConnectionsSent : Strings.ConnectionsSendRate)} · {Value(upload: true)}");
            if (totals && row.Traffic.Available)
                lines.Add(Strings.Format(Strings.ConnectionsTrafficCoverage, row.Traffic.CoveredSeconds));

            string Value(bool upload) => Traffic(row, upload, totals) is not { } value ? Strings.Unavailable :
                (partial ? "≈ " : "") + (totals ? UsageText.Bytes(value) : ConnectionsView.NetworkRate(value));
        }
        return (string.Join("\n", lines), "");
    }

    private static (string? Context, string Status) FormatRankings(IEnumerable<ConnectionQueryRow> rows,
        DateTimeOffset sampledAt, bool totals, int seconds, Action<AiLead>? addLead)
    {
        var labelled = rows.Where(row => row.Process is not null).ToArray();
        var receiveLabel = totals ? Strings.ConnectionsReceived : Strings.ConnectionsReceiveRate;
        var sendLabel = totals ? Strings.ConnectionsSent : Strings.ConnectionsSendRate;
        var received = Ranked(upload: false, receiveLabel);
        var sent = Ranked(upload: true, sendLabel);
        if (received.Length == 0 && sent.Length == 0) return (null, Strings.NetworkProcessMonitoringUnavailable);

        var busiest = labelled.MaxBy(row => Math.Max(Traffic(row, upload: false, totals) ?? 0, Traffic(row, upload: true, totals) ?? 0))!;
        addLead?.Invoke(new(null, null, busiest.Process!.Name));

        var lines = new List<string>
        {
            Strings.AiNetworkTraffic,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sampledAt))
        };
        lines.AddRange(received.Prepend(receiveLabel));
        if (received.Length == 0) lines.Add(Strings.Unavailable);
        lines.AddRange(sent.Prepend(sendLabel));
        if (sent.Length == 0) lines.Add(Strings.Unavailable);
        lines.Add(TrafficScope(totals, seconds));
        if (totals)
            lines.Add(Strings.Format(Strings.ConnectionsTrafficCoverage, labelled.Max(row => row.Traffic.CoveredSeconds)));
        return (string.Join("\n", lines), "");

        string[] Ranked(bool upload, string metric)
        {
            return labelled.Select(row => (Row: row, Value: Traffic(row, upload, totals)))
                .Where(item => item.Value is not null)
                .OrderByDescending(item => item.Value)
                .Take(Top)
                .Select((item, index) =>
                {
                    var row = item.Row;
                    var owner = row.Process!;
                    var name = AiSkillData.PublicName(AiSkillData.ProcessName(owner));
                    var partial = totals ? row.Traffic.Incomplete : (row.Network.Quality & Incomplete) != 0;
                    var value = totals
                        ? UsageText.Bytes(upload ? row.Traffic.SentBytes : row.Traffic.ReceivedBytes)
                        : ConnectionsView.NetworkRate(item.Value);
                    return $"{index + 1}. {name} · {metric}: {(partial ? "≈ " : "")}{value}";
                }).ToArray();
        }
    }

    /// <summary>Formats per-app totals that background collection recorded, including while WinMon was closed.</summary>
    internal static (string? Context, string Status) Background(BackgroundAppTrafficResult? read, string? application,
        Action<AiLead>? addLead)
    {
        if (read is not { FilesRead: > 0, Period.ObservedSeconds: > 0 }) return (null, Strings.AiBackgroundTrafficNone);
        var apps = read.Period.Apps.Where(app => application is null || app.Key != AppTrafficArchive.OtherAppsKey &&
            ProcessSearch.MatchesApplication(application, app.Name)).ToArray();
        var named = apps.Where(app => app.Key != AppTrafficArchive.OtherAppsKey).ToArray();
        if (named.Length == 0 && application is not null) return (null, Strings.AiBackgroundTrafficNone);
        if (named.Length > 0)
            addLead?.Invoke(new(null, null, named.MaxBy(app => Math.Max(app.ReceivedBytes, app.SentBytes))!.Name));

        var partial = read.Period.IncompleteHours > 0 ? "≈ " : "";
        var lines = new List<string>
        {
            Strings.AiBackgroundAppTraffic,
            Strings.Format(Strings.AiBackgroundTrafficPeriod, AiSkillData.Timestamp(read.SinceUtc),
                AiSkillData.Timestamp(read.UntilUtc)),
            Strings.Format(Strings.AiBackgroundTrafficCoverage, read.Period.Hours,
                (int)Math.Ceiling((read.UntilUtc - read.SinceUtc).TotalHours), read.Period.IncompleteHours)
        };
        if (read.FilesUnreadable > 0) lines.Add(Strings.AiBackgroundTrafficOtherAccounts);
        lines.AddRange(Ranked(Strings.ConnectionsReceived, app => app.ReceivedBytes));
        lines.AddRange(Ranked(Strings.ConnectionsSent, app => app.SentBytes));
        return (string.Join("\n", lines), "");

        IEnumerable<string> Ranked(string metric, Func<AppTrafficApp, long> value) =>
            apps.Where(app => value(app) > 0).OrderByDescending(value).Take(Top)
                .Select((app, index) => $"{index + 1}. {Name(app)} · {metric}: {partial}{UsageText.Bytes(value(app))}")
                .DefaultIfEmpty($"{metric} · {Strings.Unavailable}");

        static string Name(AppTrafficApp app) => app.Key == AppTrafficArchive.OtherAppsKey ? Strings.UsageOtherApps
            : app.Name.Length == 0 ? Strings.Unknown : AiSkillData.PublicName(app.Name);
    }

    private static string TrafficScope(bool totals, int seconds) => totals
        ? (seconds == 0 ? Strings.ConnectionsSinceStart : Strings.Format(Strings.GaugePeakWindowMinutes, seconds / 60))
        : Strings.ConnectionsRateTiming;

    private static double? Traffic(ConnectionQueryRow row, bool upload, bool totals)
    {
        if (totals) return row.Traffic.Available ? upload ? row.Traffic.SentBytes : row.Traffic.ReceivedBytes : null;
        return row.Network.RatesAvailable ? upload ? row.Network.SendBytesPerSecond : row.Network.ReceiveBytesPerSecond : null;
    }
}
