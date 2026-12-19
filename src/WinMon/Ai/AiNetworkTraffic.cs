using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiNetworkTraffic
{
    internal static string AnswerGuidance =>
        $"Report the download leader and the upload leader separately. The first row under {Strings.ConnectionsReceiveRate} " +
        $"or {Strings.ConnectionsReceived} is the download leader. The first row under {Strings.ConnectionsSendRate} " +
        $"or {Strings.ConnectionsSent} is the upload leader. Copy each leader's name and value exactly. " +
        "Describe rates as delayed five-second averages. For byte totals, use only the stated traffic period. " +
        "Do not calculate or invent start and end times. If a ranking is unavailable, say so.";

    private const int Top = 5;
    private const ProcessNetworkQuality Incomplete = ProcessNetworkQuality.Incomplete |
        ProcessNetworkQuality.Discontinuity | ProcessNetworkQuality.CapacityExceeded;

    internal static (string? Context, string Status) Capture(bool enabled, ConnectionCapture? capture,
        IReadOnlyList<ConnectionCapture> history, DateTimeOffset now, bool totals, int seconds)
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
        var labelled = rows.Where(row => row.Process is not null).ToArray();
        var receiveLabel = totals ? Strings.ConnectionsReceived : Strings.ConnectionsReceiveRate;
        var sendLabel = totals ? Strings.ConnectionsSent : Strings.ConnectionsSendRate;
        var received = Ranked(upload: false, receiveLabel);
        var sent = Ranked(upload: true, sendLabel);
        if (received.Length == 0 && sent.Length == 0) return (null, Strings.NetworkProcessMonitoringUnavailable);

        var scope = totals
            ? (seconds == 0 ? Strings.ConnectionsSinceStart : Strings.Format(Strings.GaugePeakWindowMinutes, seconds / 60))
            : Strings.ConnectionsRateTiming;
        var lines = new List<string>
        {
            Strings.AiNetworkTraffic,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(capture.Sample.Timestamp))
        };
        lines.AddRange(received.Prepend(receiveLabel));
        if (received.Length == 0) lines.Add(Strings.Unavailable);
        lines.AddRange(sent.Prepend(sendLabel));
        if (sent.Length == 0) lines.Add(Strings.Unavailable);
        lines.Add(scope);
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
                    var name = AiSkillData.PublicName(string.IsNullOrWhiteSpace(owner.AppName) ? owner.Name : owner.AppName);
                    var partial = totals ? row.Traffic.Incomplete : (row.Network.Quality & Incomplete) != 0;
                    var value = totals
                        ? UsageText.Bytes(upload ? row.Traffic.SentBytes : row.Traffic.ReceivedBytes)
                        : ConnectionsView.NetworkRate(item.Value);
                    return $"{index + 1}. {name} · {metric}: {(partial ? "≈ " : "")}{value}";
                }).ToArray();
        }
    }

    private static double? Traffic(ConnectionQueryRow row, bool upload, bool totals)
    {
        if (totals) return row.Traffic.Available ? upload ? row.Traffic.SentBytes : row.Traffic.ReceivedBytes : null;
        return row.Network.RatesAvailable ? upload ? row.Network.SendBytesPerSecond : row.Network.ReceiveBytesPerSecond : null;
    }
}
