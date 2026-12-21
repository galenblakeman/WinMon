namespace MonCore.Monitoring;

/// <summary>Identifies one recorded sample, so a later lookup finds that exact sample and never a neighbour.</summary>
/// <remarks>Compaction keeps both timestamps, so a full sample and its compacted copy share a key.</remarks>
public readonly record struct SampleKey(long MonotonicTimestamp, DateTimeOffset Timestamp)
{
    public static SampleKey Of(MonitorSample sample)
    {
        return new SampleKey(sample.MonotonicTimestamp, sample.Timestamp);
    }

    /// <summary>The sample's position in <see cref="ProcessRanking.Moment"/> seconds.</summary>
    public double Moment => ProcessRanking.Moment(MonotonicTimestamp, Timestamp);

    public bool Matches(MonitorSample sample)
    {
        return sample.MonotonicTimestamp == MonotonicTimestamp && sample.Timestamp == Timestamp;
    }
}