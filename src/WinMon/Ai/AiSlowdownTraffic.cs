using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiSlowdownTraffic
{
    private const ProcessNetworkQuality Invalid = ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp;
    private const ProcessNetworkQuality Partial = ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded;

    internal static string? Capture(IReadOnlyList<ConnectionCapture> captures, DateTimeOffset start, DateTimeOffset end)
    {
        var totals = new Dictionary<string, AppTraffic>(StringComparer.OrdinalIgnoreCase);
        ConnectionCapture? previous = null;
        var seconds = 0d;
        var partial = false;
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        foreach (var capture in captures.Where(capture => capture.Sample.Timestamp >= start && capture.Sample.Timestamp <= end)
                     .OrderBy(capture => capture.Sample.Timestamp))
        {
            if (capture.Sample.IsGap || capture.Network is not { } current || (current.Quality & Invalid) != 0)
            {
                previous = null;
                continue;
            }
            if (previous?.Network is not { } baseline ||
                (current.Quality & ProcessNetworkQuality.Discontinuity) != 0 ||
                baseline.CounterSessionId != current.CounterSessionId || baseline.AllProcesses != current.AllProcesses ||
                baseline.ObservationSessionId != current.ObservationSessionId ||
                baseline.Frequency != current.Frequency || current.TimestampQpc < baseline.TimestampQpc)
            {
                previous = capture;
                continue;
            }
            // Replayed service frames contribute no new measurement, even if collected by a later desktop sample.
            if (current.TimestampQpc == baseline.TimestampQpc) continue;
            var duration = (capture.Sample.Timestamp - previous.Sample.Timestamp).TotalSeconds;
            if (duration is > 0 and <= 2)
            {
                first ??= previous.Sample.Timestamp;
                last = capture.Sample.Timestamp;
                seconds += duration;
                partial |= ((baseline.Quality | current.Quality) & Partial) != 0;
                AddDifferences(previous, capture, totals, ref partial);
            }
            previous = capture;
        }
        if (first is null || last is null) return null;

        var lines = new List<string>
        {
            Strings.AiNetworkTraffic,
            $"{Strings.Format(Strings.ConnectionsTrafficCoverage, Math.Round(seconds, 2))} · " +
            $"{AiSkillData.Timestamp(first.Value)} – {AiSkillData.Timestamp(last.Value)}"
        };
        if (partial || seconds < (end - start).TotalSeconds - 0.01)
            lines.Add(Strings.NetworkProcessMonitoringIncomplete);
        var ranked = totals.Values.Where(app => app.Received > 0 || app.Sent > 0)
            .OrderByDescending(app => (double)app.Received + app.Sent)
            .ThenBy(app => app.Name, StringComparer.OrdinalIgnoreCase).Take(5).ToArray();
        if (ranked.Length == 0)
            lines.Add(partial ? Strings.Unavailable : Strings.RowHistoryNoTraffic);
        foreach (var app in ranked)
            lines.Add($"{app.Name} · {Strings.ConnectionsReceived}: {UsageText.Bytes(app.Received)} · " +
                      $"{Strings.ConnectionsSent}: {UsageText.Bytes(app.Sent)}");
        return string.Join("\n", lines);
    }

    private static void AddDifferences(ConnectionCapture previous, ConnectionCapture current,
        Dictionary<string, AppTraffic> totals, ref bool partial)
    {
        var before = previous.Network!.Processes.DistinctBy(reading => reading.Identity)
            .ToDictionary(reading => reading.Identity);
        var owners = current.Owners.Concat(current.Network!.Owners).Concat(previous.Owners).Concat(previous.Network.Owners)
            .DistinctBy(owner => owner.Identity).ToDictionary(owner => owner.Identity);
        foreach (var reading in current.Network.Processes.DistinctBy(reading => reading.Identity))
        {
            if (!before.Remove(reading.Identity, out var baseline) ||
                baseline.ReceivedBytes < 0 || baseline.SentBytes < 0 ||
                reading.ReceivedBytes < baseline.ReceivedBytes || reading.SentBytes < baseline.SentBytes)
            {
                partial = true;
                continue;
            }
            var received = reading.ReceivedBytes - baseline.ReceivedBytes;
            var sent = reading.SentBytes - baseline.SentBytes;
            if (received == 0 && sent == 0) continue;
            if (!owners.TryGetValue(reading.Identity, out var owner))
            {
                partial = true;
                continue;
            }
            var key = ConnectionQuery.OwnerKey(owner);
            if (!totals.TryGetValue(key, out var app))
                totals.Add(key, app = new AppTraffic(AiSkillData.PublicName(
                    string.IsNullOrWhiteSpace(owner.AppName) ? owner.Name : owner.AppName)));
            app.Received += Math.Min(received, long.MaxValue - app.Received);
            app.Sent += Math.Min(sent, long.MaxValue - app.Sent);
        }
        partial |= before.Count > 0;
    }

    private sealed class AppTraffic(string name)
    {
        internal string Name { get; } = name;
        internal long Received { get; set; }
        internal long Sent { get; set; }
    }
}
