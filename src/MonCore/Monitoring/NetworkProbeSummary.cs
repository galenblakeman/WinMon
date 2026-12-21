namespace MonCore.Monitoring;

/// <summary>Aggregated observations; callers should replace target addresses with numbered labels before sharing.</summary>
public sealed record NetworkProbeSummary(long Replies, long Timeouts, long Unavailable,
    double? AverageRoundTripMilliseconds, long? PeakRoundTripMilliseconds)
{
    public static NetworkProbeSummary[] Aggregate(IEnumerable<NetworkProbeMinute> probes) =>
        probes.GroupBy(probe => probe.Target, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var replies = group.Sum(probe => (long)probe.Replies);
                return new NetworkProbeSummary(replies, group.Sum(probe => (long)probe.Timeouts),
                    group.Sum(probe => (long)probe.Unavailable),
                    replies > 0 ? (double)group.Sum(probe => probe.TotalRoundTripMilliseconds) / replies : null,
                    group.Max(probe => probe.PeakRoundTripMilliseconds));
            }).ToArray();
}
