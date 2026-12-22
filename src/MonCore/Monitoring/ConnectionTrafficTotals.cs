using System.Diagnostics;

namespace MonCore.Monitoring;

/// <summary>Observed counter differences, ending at the displayed capture, without interpolating missing traffic.</summary>
public sealed record ConnectionTrafficTotals(
    IReadOnlyDictionary<ProcessLifetimeIdentity, (long Received, long Sent)> Processes,
    double CoveredSeconds,
    bool Available,
    bool Incomplete)
{
    public static ConnectionTrafficTotals Build(IReadOnlyList<ConnectionCapture> history,
        ConnectionCapture? end, int seconds)
    {
        if (end?.Network is not { } network || !IsUsableEnd(end.Sample, network)) return Unavailable();
        return BuildPeriod(history, end, network, seconds);
    }

    private static bool IsUsableEnd(MonitorSample sample, ProcessNetworkFrame network)
    {
        return !sample.IsGap &&
               (network.Quality & (ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp)) == 0;
    }

    private static ConnectionTrafficTotals BuildPeriod(IReadOnlyList<ConnectionCapture> history,
        ConnectionCapture end, ProcessNetworkFrame network, int seconds)
    {
        var finish = Moment(end.Sample);
        var incomplete = (network.Quality & (ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded |
                                             ProcessNetworkQuality.Discontinuity | ProcessNetworkQuality.WarmingUp)) !=
                         0;
        var start = FindStart(history, finish, seconds, network, ref incomplete);
        if (seconds > 0 && start is null) return Unavailable();
        var covered = CoveredPeriod(start, finish);
        if (seconds > 0 && covered < seconds - 1) incomplete = true;

        var totals = CollectTotals(network, start, seconds, ref incomplete);
        return new(totals, covered, network.Processes.Count == 0 || totals.Count > 0, incomplete);
    }

    private static double CoveredPeriod(ConnectionCapture? start, double finish)
    {
        return start is null ? 0 : Math.Max(0, finish - Moment(start.Sample));
    }

    private static ConnectionTrafficTotals Unavailable()
    {
        return new ConnectionTrafficTotals(new Dictionary<ProcessLifetimeIdentity, (long, long)>(), 0, false, true);
    }

    private static double Moment(MonitorSample sample)
    {
        return sample.MonotonicTimestamp > 0
            ? sample.MonotonicTimestamp / (double)Stopwatch.Frequency
            : sample.Timestamp.ToUnixTimeMilliseconds() / 1000d;
    }

    private static ConnectionCapture? FindStart(IReadOnlyList<ConnectionCapture> history, double finish, int seconds,
        ProcessNetworkFrame end, ref bool incomplete)
    {
        ConnectionCapture? start = null;
        var lastMoment = double.NaN;
        foreach (var capture in history)
        {
            var moment = Moment(capture.Sample);
            if (!InPeriod(moment, finish, seconds)) continue;
            if (DifferentCounterSeries(capture.Network, end))
            {
                start = null;
                incomplete = true;
                continue;
            }

            AccumulateCoverage(capture.Network, moment, ref lastMoment, ref incomplete);
            if (!HasBaseline(capture))
            {
                incomplete = true;
                continue;
            }

            start ??= capture;
        }

        return start;
    }

    private static bool InPeriod(double moment, double finish, int seconds)
    {
        return moment <= finish && (seconds <= 0 || moment >= finish - seconds);
    }

    private static bool DifferentCounterSeries(ProcessNetworkFrame? frame, ProcessNetworkFrame end)
    {
        return frame is not null &&
               (frame.AllProcesses != end.AllProcesses || frame.CounterSessionId != end.CounterSessionId);
    }

    private static void AccumulateCoverage(ProcessNetworkFrame? frame, double moment, ref double lastMoment,
        ref bool incomplete)
    {
        if (!double.IsNaN(lastMoment) && moment - lastMoment > 2) incomplete = true;
        lastMoment = moment;
        if (frame is not null && (frame.Quality & (ProcessNetworkQuality.Incomplete |
                                                   ProcessNetworkQuality.CapacityExceeded |
                                                   ProcessNetworkQuality.Discontinuity)) != 0) incomplete = true;
    }

    private static bool HasBaseline(ConnectionCapture capture)
    {
        return !capture.Sample.IsGap && capture.Network is { } frame &&
               !frame.Quality.HasFlag(ProcessNetworkQuality.Unavailable);
    }

    private static Dictionary<ProcessLifetimeIdentity, (long Received, long Sent)> CollectTotals(
        ProcessNetworkFrame network, ConnectionCapture? start, int seconds, ref bool incomplete)
    {
        var baseline = BaselineReadings(start, seconds);
        var totals = new Dictionary<ProcessLifetimeIdentity, (long, long)>(network.Processes.Count);
        foreach (var reading in network.Processes)
        {
            var identity = Identity(reading);
            baseline.TryGetValue(identity, out var first);
            if (!ValidCounters(reading) || !AtOrAfterBaseline(reading, first))
            {
                incomplete = true;
                continue;
            }

            totals.TryAdd(identity, (reading.ReceivedBytes - (first?.ReceivedBytes ?? 0),
                reading.SentBytes - (first?.SentBytes ?? 0)));
        }

        if (baseline.Keys.Any(identity => !totals.ContainsKey(identity))) incomplete = true;
        return totals;
    }

    private static Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading> BaselineReadings(ConnectionCapture? start,
        int seconds)
    {
        if (seconds <= 0) return new Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading>();
        var baseline = new Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading>(start!.Network!.Processes.Count);
        foreach (var reading in start.Network.Processes)
            baseline.TryAdd(Identity(reading), reading);
        return baseline;
    }

    private static bool ValidCounters(ProcessNetworkReading reading)
    {
        return reading.ReceivedBytes >= 0 && reading.SentBytes >= 0;
    }

    private static bool AtOrAfterBaseline(ProcessNetworkReading reading, ProcessNetworkReading? first)
    {
        return first is null || (ValidCounters(first) && reading.ReceivedBytes >= first.ReceivedBytes &&
                                 reading.SentBytes >= first.SentBytes);
    }

    private static ProcessLifetimeIdentity Identity(ProcessNetworkReading reading)
    {
        return reading.Identity;
    }

    public (long Received, long Sent) Sum(IEnumerable<ProcessLifetimeIdentity>? identities = null)
    {
        var received = 0L;
        var sent = 0L;
        foreach (var identity in identities?.Distinct() ?? Processes.Keys)
            if (Processes.TryGetValue(identity, out var total))
            {
                received = Add(received, total.Received);
                sent = Add(sent, total.Sent);
            }

        return (received, sent);
    }

    private static long Add(long total, long value)
    {
        return value > long.MaxValue - total ? long.MaxValue : total + value;
    }
}