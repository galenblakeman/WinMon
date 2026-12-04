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

    public static bool IsValidTarget(string? target)
    {
        return target is { Length: > 0 and <= 253 } &&
               target.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or ':' or '%') &&
               (IPAddress.TryParse(target, out _) || Uri.CheckHostName(target) == UriHostNameType.Dns);
    }

    internal bool IsValid()
    {
        return IsValidTarget(Target) && Enum.IsDefined(Outcome) &&
               (Outcome == NetworkProbeOutcome.Reply
                   ? RoundTripMilliseconds is >= 0 and <= 60_000
                   : RoundTripMilliseconds is null);
    }
}