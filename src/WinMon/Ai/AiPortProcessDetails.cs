using System.Globalization;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static partial class AiPortProcessDetails
{
    internal static bool Matches(string prompt) => FollowUp().IsMatch(prompt);

    internal static (string? Snapshot, string Status) Read(AiPortOwnerReference? owner, MonitorSample? sample,
        DateTimeOffset now)
    {
        if (owner is not { ProcessId: > 0, StartToken: > 0 } || !Enum.IsDefined(owner.Domain))
            return (null, Strings.AiPortProcessNeedsOwner);
        if (sample is not { IsGap: false, ResourceOnly: false } || !AiCurrentReadings.IsFresh(sample, now))
            return (null, Strings.AiReadingsUnavailable);

        var identity = owner.Identity;
        var process = sample.Processes.FirstOrDefault(process => process.Identity == identity);
        if (process is null)
        {
            return (null, sample.Processes.Any(process => process.ProcessId == owner.ProcessId &&
                process.LifetimeDomain == owner.Domain && process.CreationTicks > 0)
                ? Strings.Format(Strings.AiPortProcessChanged, owner.ProcessId)
                : Strings.Format(Strings.AiPortProcessNotObserved, owner.ProcessId));
        }

        var name = string.IsNullOrWhiteSpace(process.Name) ? Strings.ConnectionsUnknownProcess : AiSkillData.PublicName(process.Name);
        var lines = new List<string>
        {
            $"{name} · {Strings.Format(Strings.PID, process.ProcessId)}",
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sample.Timestamp)),
            $"{Strings.CPU} · {Percent(process.ObservedCpuPercent)}",
            $"{Strings.GPU} · {Percent(process.GpuPercent)}",
            $"{Strings.ResidentMemory} · {Bytes(process.WorkingSetBytes)}",
            $"{Strings.ProcessPrivateMemoryLabel} · {Bytes(process.PrivateBytes)}",
            $"{Strings.ReadWriteIO} · {Rate(process.IoBytesPerSecond)}",
            $"{Strings.Threads} · {Count(process.ThreadCount)}",
            $"{Strings.Handles} · {Count(process.HandleCount)}"
        };
        if (process.StartedAtUtc is { } start)
            lines.Add($"{Strings.ProcessStartedLabel} · {AiSkillData.Timestamp(start)}");
        return (string.Join("\n", lines), "");
    }

    private static string Percent(double? value) => value is >= 0 and <= 100
        ? Strings.Format(Strings.PercentOneDecimal, value.Value) : Strings.Unavailable;

    private static string Bytes(ulong? bytes) => bytes is { } value ? UsageText.Bytes(value) : Strings.Unavailable;

    private static string Rate(double? bytes) => bytes is >= 0 and < double.PositiveInfinity
        ? UsageText.Bytes(bytes.Value) + "/s" : Strings.Unavailable;

    private static string Count(long? value) => value?.ToString("N0", CultureInfo.CurrentCulture) ?? Strings.Unavailable;

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:what\s+can\s+you\s+tell\s+me\s+about|tell\s+me\s+about|(?:show|give)\s+me\s+(?:the\s+)?(?:live\s+)?details\s+(?:for|about))\s+that\s+PID\s*[?.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FollowUp();
}
