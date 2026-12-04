using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Independent outcome counts and reply latency for one target in a UTC minute.</summary>
public sealed record NetworkProbeMinute(
    string Target,
    int Replies,
    int Timeouts,
    int Unavailable,
    long TotalRoundTripMilliseconds,
    long? PeakRoundTripMilliseconds)
{
    internal const int MaximumTargetsPerMinute = 12;
    internal const int MaximumAttemptsPerTarget = 60;

    [JsonIgnore]
    public double? AverageRoundTripMilliseconds => Replies > 0 ? (double)TotalRoundTripMilliseconds / Replies : null;

    [JsonIgnore] public int Attempts => Replies + Timeouts + Unavailable;

    internal NetworkProbeMinute Add(NetworkProbeReading reading)
    {
        return reading.Outcome switch
        {
            NetworkProbeOutcome.Reply => this with
            {
                Replies = Replies + 1,
                TotalRoundTripMilliseconds = TotalRoundTripMilliseconds + reading.RoundTripMilliseconds!.Value,
                PeakRoundTripMilliseconds =
                Math.Max(PeakRoundTripMilliseconds ?? 0, reading.RoundTripMilliseconds.Value)
            },
            NetworkProbeOutcome.Timeout => this with { Timeouts = Timeouts + 1 },
            _ => this with { Unavailable = Unavailable + 1 }
        };
    }

    internal bool IsValid()
    {
        return NetworkProbeReading.IsValidTarget(Target) && Replies is >= 0 and <= MaximumAttemptsPerTarget &&
               Timeouts is >= 0 and <= MaximumAttemptsPerTarget &&
               Unavailable is >= 0 and <= MaximumAttemptsPerTarget &&
               Attempts is > 0 and <= MaximumAttemptsPerTarget &&
               (Replies == 0
                   ? PeakRoundTripMilliseconds is null && TotalRoundTripMilliseconds == 0
                   : PeakRoundTripMilliseconds is >= 0 and <= 60_000 &&
                     TotalRoundTripMilliseconds >= PeakRoundTripMilliseconds.Value &&
                     TotalRoundTripMilliseconds <= PeakRoundTripMilliseconds.Value * Replies);
    }
}