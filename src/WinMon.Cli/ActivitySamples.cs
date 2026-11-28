using MonCore.Monitoring;

namespace WinMon.Cli;

internal sealed class ActivitySamples(string kind, DateTimeOffset since)
{
    private readonly List<ServiceFrame> _services = [];

    internal string Kind { get; } = kind;
    internal DateTimeOffset Since { get; } = since;
    internal CapturedFrame Latest { get; private set; } = null!;
    internal UsageLedger? Usage { get; } = kind == "usage" ? new UsageLedger(since) : null;
    internal IReadOnlyList<ServiceFrame> Services => _services;
    internal bool Available { get; private set; }
    internal double ObservedSeconds { get; private set; }

    internal void Add(CapturedFrame frame)
    {
        Latest = frame;
        var full = frame.Full;
        var observed = Kind switch
        {
            "services" => frame.Services?.Available == true,
            "connections" => frame.Connections?.Available == true,
            _ => UsageLedger.IsValid(full)
        };
        Available = Usage is null ? observed : Available || observed;
        if (observed && !full.IsGap && double.IsFinite(full.IntervalSeconds) && full.IntervalSeconds > 0)
            ObservedSeconds += full.IntervalSeconds;

        Usage?.Add(full);
        if (Kind == "services")
        {
            var service = frame.Services ?? new ServiceFrame(full, [], false);
            // Keep a slightly wider window than ServiceRanking, which owns the exact jitter and gap rules.
            var cutoff = ProcessRanking.Moment(service.Sample) - ProcessRanking.DefaultWindowSeconds;
            var first = 0;
            while (first < _services.Count && ProcessRanking.Moment(_services[first].Sample) < cutoff)
                first++;
            _services.RemoveRange(0, first);
            _services.Add(service);
        }
    }
}
