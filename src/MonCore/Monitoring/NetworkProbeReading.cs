using System.Buffers;
using System.Net;

namespace MonCore.Monitoring;

public enum NetworkProbeOutcome : byte
{
    Reply,
    Timeout,
    Unavailable
}

/// <summary>One completed probe attached to the next resource sample for comparison with traffic.</summary>
public sealed record NetworkProbeReading(string Target, NetworkProbeOutcome Outcome, long? RoundTripMilliseconds)
{
    public const int MaximumTargets = 3;

    private static readonly SearchValues<char> TargetCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-.:%");

    public static bool IsValidTarget(string? target)
    {
        return target is { Length: > 0 and <= 253 } && !target.AsSpan().ContainsAnyExcept(TargetCharacters) &&
               (IPAddress.IsValid(target) || Uri.CheckHostName(target) == UriHostNameType.Dns);
    }

    internal bool IsValid()
    {
        return IsValidTarget(Target) && Enum.IsDefined(Outcome) &&
               (Outcome == NetworkProbeOutcome.Reply
                   ? RoundTripMilliseconds is >= 0 and <= 60_000
                   : RoundTripMilliseconds is null);
    }
}