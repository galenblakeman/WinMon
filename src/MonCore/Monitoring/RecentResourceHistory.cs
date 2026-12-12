namespace MonCore.Monitoring;

/// <summary>Merge machine resource observations with richer desktop history before live sampling starts.</summary>
public static class RecentResourceHistory
{
    public const int RetentionSeconds = 3600;

    /// <summary>Align both sources to one startup clock and prefer desktop intervals over machine intervals.</summary>
    public static (IReadOnlyList<MonitorSample> Samples, long LiveOffset) Merge(
        IReadOnlyList<MonitorSample> desktop, IReadOnlyList<MonitorSample> machine,
        RestartClock clock, DateTimeOffset now, int retentionSeconds, long desktopLiveOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retentionSeconds, 1);
        var cutoff = now.AddSeconds(-retentionSeconds);
        var offset = desktop.Count > 0 ? desktopLiveOffset :
            Math.Max(0L, checked((long)(retentionSeconds + 1) * clock.Frequency - clock.Timestamp()));
        var live = checked(clock.Timestamp() + offset);
        // A wall-clock correction cannot safely join observations from separate sources. Keep desktop order.
        if (ClockChanged(desktop) || ClockChanged(machine)) return (desktop.Where(Eligible).ToArray(), offset);
        var machineSamples = machine.Where(Eligible).OrderBy(s => s.Timestamp).ToArray();
        var observedMachine = machineSamples.Where(s => !s.IsGap && s.IntervalSeconds > 0).ToArray();
        var desktopSamples = desktop.Where(Eligible)
            .Where(s => !s.IsGap || !Covered(s.Timestamp, observedMachine)).OrderBy(s => s.Timestamp).ToArray();
        var retainedDesktop = new HashSet<MonitorSample>(desktopSamples, ReferenceEqualityComparer.Instance);
        var merged = new List<MonitorSample>(desktopSamples);
        var index = 0;
        foreach (var sample in machineSamples)
        {
            var start = sample.Timestamp.AddSeconds(-Math.Clamp(sample.IntervalSeconds, 0, 5));
            while (index < desktopSamples.Length && desktopSamples[index].Timestamp <= start) index++;
            // Discard a machine interval if any retained desktop interval overlaps it. No invented subintervals.
            if (index < desktopSamples.Length)
            {
                var next = desktopSamples[index];
                var nextStart = next.Timestamp.AddSeconds(-Math.Clamp(next.IntervalSeconds, 0, 5));
                if (nextStart < sample.Timestamp || next.Timestamp == sample.Timestamp) continue;
            }
            merged.Add(sample with { ResourceOnly = true, Processes = [], CompactedProcesses = 0 });
        }

        var result = new List<MonitorSample>();
        foreach (var sample in merged.OrderBy(s => s.Timestamp).DistinctBy(s => s.Timestamp))
        {
            // Desktop keys also identify saved investigation frames. Preserve their clock and fields.
            if (retainedDesktop.Contains(sample))
            {
                var prior = result.Count > 0 ? result[^1] : null;
                result.Add(prior is not null && (sample.Timestamp - prior.Timestamp).TotalSeconds > 5
                    ? sample with { IsGap = true, IntervalSeconds = 0 } : sample);
                continue;
            }
            var stamp = checked(live - (long)((now - sample.Timestamp).TotalSeconds * clock.Frequency));
            if (stamp <= 0) continue;
            var previous = result.Count > 0 ? result[^1] : null;
            var elapsed = previous is null ? 0 : (sample.Timestamp - previous.Timestamp).TotalSeconds;
            var gap = sample.IsGap || previous is null || elapsed > 5 || elapsed <= 0;
            result.Add(sample with { MonotonicTimestamp = stamp, IsGap = gap,
                IntervalSeconds = gap ? 0 : Math.Min(sample.IntervalSeconds, elapsed) });
        }
        return (result, offset);

        bool Eligible(MonitorSample sample) => sample.Timestamp >= cutoff && sample.Timestamp <= now &&
            double.IsFinite(sample.IntervalSeconds) && sample.IntervalSeconds is >= 0 and <= 5;

        bool ClockChanged(IReadOnlyList<MonitorSample> samples)
        {
            for (var i = 1; i < samples.Count; i++)
            {
                var before = samples[i - 1];
                var after = samples[i];
                if (before.MonotonicTimestamp <= 0 || after.MonotonicTimestamp <= 0) continue;
                var elapsed = (after.MonotonicTimestamp - before.MonotonicTimestamp) / (double)clock.Frequency;
                if (elapsed <= 0 || Math.Abs((after.Timestamp - before.Timestamp).TotalSeconds - elapsed) > 5)
                    return true;
            }
            return false;
        }
    }

    private static bool Covered(DateTimeOffset timestamp, MonitorSample[] observations)
    {
        var lower = 0;
        var upper = observations.Length;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (observations[middle].Timestamp < timestamp) lower = middle + 1;
            else upper = middle;
        }
        return lower < observations.Length &&
               timestamp >= observations[lower].Timestamp.AddSeconds(-observations[lower].IntervalSeconds);
    }
}
