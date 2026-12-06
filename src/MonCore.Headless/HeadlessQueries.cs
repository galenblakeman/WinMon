using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>A transport-neutral process query over one observed history window.</summary>
public sealed record ProcessQueryResult(
    DateTimeOffset ObservedUtc,
    double IntervalSeconds,
    bool IsGap,
    int UnavailableProcesses,
    IReadOnlyList<ProcessUsage> Processes,
    bool Truncated);

public static partial class HeadlessQueries
{
    public static ProcessQueryResult ListProcesses(IReadOnlyList<MonitorSample> history, ProcessSort sort,
        string filter, int limit, ProcessIdentityPolicy identityPolicy, bool grouped = false)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(identityPolicy);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var latest = history.Count == 0 ? null : history[^1];
        if (latest is null)
            return new ProcessQueryResult(default, 0, true, 0, [], false);
        var ranked = ProcessRanking.Rank(history, sort: sort, grouped: grouped, includeInactive: true,
            identityPolicy: identityPolicy);
        var matches = ProcessSearch.Filter(ranked.Processes, filter);
        var selected = (limit == 0 ? matches : matches.Take(limit + 1)).ToArray();
        return new ProcessQueryResult(latest.Timestamp.ToUniversalTime(), latest.IntervalSeconds, latest.IsGap,
            latest.UnavailableProcesses, limit > 0 ? selected.Take(limit).ToArray() : selected,
            limit > 0 && selected.Length > limit);
    }
}
