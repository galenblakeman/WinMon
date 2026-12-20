using System.Globalization;
using MonCore.Monitoring;

namespace WinMon.Ai;

internal static class AiNetworkReliability
{
    internal const int DefaultSeconds = 15 * 60;
    internal const string AnswerGuidance =
        "Summarize observed probe replies, timeouts, unavailable attempts and reply latency by target label. " +
        "Report the requested and observed intervals. A timeout is a missed probe reply and does not establish " +
        "a connection outage or its cause. Do not infer observations from minutes with no probes. " +
        "Numbered target labels apply only within this snapshot.";

    internal static string? Capture(ResourceTrendArchive? archive, IReadOnlyList<MonitorSample> samples,
        DateTimeOffset start, DateTimeOffset end, bool sharedWindow = false)
    {
        var buckets = archive?.GetBuckets(end, end - start)
            .Where(bucket => bucket.StartUtc >= start && bucket.StartUtc.AddMinutes(1) <= end &&
                bucket.NetworkProbes is { Length: > 0 })
            .ToArray() ?? [];
        var archivedMinutes = buckets.Select(bucket => bucket.StartUtc).ToHashSet();
        var recent = samples.Where(sample => !sample.IsGap &&
                (sharedWindow ? sample.Timestamp > start && sample.Timestamp <= end
                    : sample.Timestamp >= start && sample.Timestamp < end) &&
                sample.Resources.NetworkProbe is not null && !archivedMinutes.Contains(Minute(sample.Timestamp)))
            .Select(sample => (sample.Timestamp, Probe: sample.Resources.NetworkProbe!)).ToArray();
        if (buckets.Length == 0 && recent.Length == 0) return null;

        var targets = buckets.SelectMany(bucket => bucket.NetworkProbes!).Concat(recent.Select(row =>
            new NetworkProbeMinute(row.Probe.Target, row.Probe.Outcome == NetworkProbeOutcome.Reply ? 1 : 0,
                row.Probe.Outcome == NetworkProbeOutcome.Timeout ? 1 : 0,
                row.Probe.Outcome == NetworkProbeOutcome.Unavailable ? 1 : 0,
                row.Probe.RoundTripMilliseconds ?? 0, row.Probe.RoundTripMilliseconds)))
            .GroupBy(probe => probe.Target, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var lines = new List<string> { Strings.AiNetworkReliability };
        if (!sharedWindow)
            lines.Add(Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end)));
        if (buckets.Length > 0)
            lines.Add(Strings.Format(Strings.AiHistoryTrendCoverage, AiSkillData.Timestamp(buckets[0].StartUtc),
                AiSkillData.Timestamp(buckets[^1].StartUtc.AddMinutes(1)), buckets.Length));
        if (recent.Length > 0)
            lines.Add(Strings.Format(Strings.AiProbeRecentCoverage, AiSkillData.Timestamp(recent.Min(row => row.Timestamp)),
                AiSkillData.Timestamp(recent.Max(row => row.Timestamp)), recent.Length));
        AddTargetSummaries(lines, targets);
        return string.Join("\n", lines);
    }

    private static void AddTargetSummaries(List<string> lines, IGrouping<string, NetworkProbeMinute>[] targets)
    {
        const int targetLimit = 12;
        if (targets.Length > targetLimit)
            lines.Add(Strings.Format(Strings.AiProbeTargetLimit, targetLimit, targets.Length));
        foreach (var (target, index) in targets.Take(targetLimit).Select((target, index) => (target, index)))
        {
            var replies = target.Sum(probe => probe.Replies);
            var average = replies == 0 ? Strings.Unavailable :
                ((double)target.Sum(probe => probe.TotalRoundTripMilliseconds) / replies)
                    .ToString("0.0", CultureInfo.InvariantCulture);
            var peak = target.Max(probe => probe.PeakRoundTripMilliseconds)?.ToString(CultureInfo.InvariantCulture);
            lines.Add(Strings.Format(Strings.AiProbeSummary, index + 1, replies, target.Sum(probe => probe.Timeouts),
                target.Sum(probe => probe.Unavailable), average, peak ?? Strings.Unavailable));
        }
    }

    private static DateTimeOffset Minute(DateTimeOffset timestamp)
    {
        // The archive assigns a completed probe to the minute ending at its reading time.
        var tick = Math.Max(0, timestamp.UtcTicks - 1);
        return new(tick - tick % TimeSpan.TicksPerMinute, TimeSpan.Zero);
    }
}
