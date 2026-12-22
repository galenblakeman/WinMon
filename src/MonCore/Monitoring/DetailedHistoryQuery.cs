namespace MonCore.Monitoring;

/// <summary>A bounded page of retained observations within an exact half-open UTC interval.</summary>
public sealed record DetailedHistoryPage(
    DateTimeOffset RequestedStartUtc,
    DateTimeOffset RequestedEndUtc,
    DateTimeOffset? RetainedStartUtc,
    DateTimeOffset? RetainedEndUtc,
    int MatchingObservations,
    int Offset,
    IReadOnlyList<MonitorSample> Observations,
    int? NextOffset);

/// <summary>Shared exact-observation selection for desktop and external diagnostic hosts.</summary>
public static class DetailedHistoryQuery
{
    public const int MaximumLimit = 30;

    public static DetailedHistoryPage Read(IReadOnlyList<MonitorSample> samples, DateTimeOffset startUtc,
        DateTimeOffset endUtc, int offset = 0, int limit = 20)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();
        if (end <= start) throw new ArgumentOutOfRangeException(nameof(endUtc));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit is < 1 or > MaximumLimit) throw new ArgumentOutOfRangeException(nameof(limit));

        var matches = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp < end).ToArray();
        var observations = matches.Skip(offset).Take(limit).ToArray();
        return new DetailedHistoryPage(start, end,
            samples.FirstOrDefault()?.Timestamp.ToUniversalTime(),
            samples.LastOrDefault()?.Timestamp.ToUniversalTime(),
            matches.Length, offset, observations,
            offset + observations.Length < matches.Length ? offset + observations.Length : null);
    }
}
