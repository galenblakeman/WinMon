using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static partial class AiLiveProcessDetails
{
    private const int ProcessLimit = 5;

    internal static bool IsPortOwnerFollowUp(string prompt) => FollowUp().IsMatch(prompt);

    internal static string? ParseApplication(string prompt)
    {
        var match = ApplicationQuestion().Match(prompt);
        var name = match.Groups["name"].Value.Trim().Trim('"', '\'', '“', '”').Trim();
        return name.Length > 0 ? name : null;
    }

    internal static (string? Snapshot, string Status) ReadPortOwner(AiPortOwnerReference? owner, MonitorSample? sample,
        DateTimeOffset now)
    {
        if (owner is not { ProcessId: > 0, StartToken: > 0 } || !Enum.IsDefined(owner.Domain))
            return (null, Strings.AiPortProcessNeedsOwner);
        if (!HasFreshProcesses(sample, now))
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

        return (Describe(process, sample), "");
    }

    /// <summary>Live details for one PID in the latest full sample.</summary>
    internal static (string? Snapshot, string Status) ReadProcess(int processId, MonitorSample? sample, DateTimeOffset now)
    {
        if (!HasFreshProcesses(sample, now))
            return (null, Strings.AiReadingsUnavailable);
        var process = sample.Processes.FirstOrDefault(process => process.ProcessId == processId);
        return process is null ? (null, Strings.CliNoMatches) : (Describe(process, sample), "");
    }

    private static string Describe(ProcessUsage process, MonitorSample sample)
    {
        var lines = new List<string>
        {
            ProcessTitle(process),
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sample.Timestamp)),
            $"{Strings.CPU} · {Percent(process.ObservedCpuPercent)}",
            $"{Strings.GPU} · {Percent(process.GpuPercent)}",
            $"{Strings.ResidentMemory} · {Bytes(process.WorkingSetBytes)}",
            $"{Strings.ProcessPrivateMemoryLabel} · {Bytes(process.PrivateBytes)}",
            $"{Strings.ReadWriteIO} · {Rate(process.IoBytesPerSecond)}",
            $"{Strings.Threads} · {Count(process.ThreadCount)}",
            $"{Strings.Handles} · {Count(process.HandleCount)}",
            $"{Strings.AiParentProcess} · {Parent(process, sample)}"
        };
        if (process.StartedAtUtc is { } start)
            lines.Add($"{Strings.ProcessStartedLabel} · {AiSkillData.Timestamp(start)}");
        return string.Join("\n", lines);
    }

    internal static (string? Snapshot, string Status) ReadApplication(string name, MonitorSample? sample, DateTimeOffset now)
    {
        if (!HasFreshProcesses(sample, now))
            return (null, Strings.AiReadingsUnavailable);

        // Match the same display, product, and executable names as Processes search.
        var query = name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        var matches = ProcessSearch.Filter(sample.Processes, query)
            .Where(process => process.ProcessId > 0)
            .OrderByDescending(process => process.ObservedCpuPercent)
            .ThenByDescending(process => process.WorkingSetBytes)
            .ThenBy(process => process.ProcessId)
            .ToArray();
        if (matches.Length == 0) return (null, Strings.CliNoMatches);

        var lines = new List<string>
        {
            $"{AiSkillData.PublicName(name)} · {Strings.Format(Strings.ConnectionsProcessCount, matches.Length)}",
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sample.Timestamp))
        };
        if (matches.Length > ProcessLimit)
            lines.Add(Strings.Format(Strings.ActivityTopCountFormat, ProcessLimit));
        lines.AddRange(matches.Take(ProcessLimit).Select(process =>
            $"{ProcessTitle(process)} · {Strings.CPU} {Percent(process.ObservedCpuPercent)} · " +
            $"{Strings.ResidentMemory} {Bytes(process.WorkingSetBytes)} · {Strings.ReadWriteIO} {Rate(process.IoBytesPerSecond)} · " +
            $"{Strings.AiParentProcess} {Parent(process, sample)}"));
        return (string.Join("\n", lines), "");
    }

    private static bool HasFreshProcesses([NotNullWhen(true)] MonitorSample? sample, DateTimeOffset now) =>
        sample is { IsGap: false, ResourceOnly: false } && AiCurrentReadings.IsFresh(sample, now);

    private static string ProcessTitle(ProcessUsage process)
    {
        var name = string.IsNullOrWhiteSpace(process.Name) ? Strings.ConnectionsUnknownProcess : AiSkillData.PublicName(process.Name);
        return $"{name} · {Strings.Format(Strings.PID, process.ProcessId)}";
    }

    // A full sample lists every process, so a parent PID that is missing, or reused by a process that started later, has exited.
    private static string Parent(ProcessUsage process, MonitorSample sample)
    {
        var pid = Strings.Format(Strings.PID, process.ParentProcessId);
        var parent = sample.Processes.FirstOrDefault(candidate => candidate.ProcessId == process.ParentProcessId);
        if (process.ParentProcessId <= 0 || parent is null && sample.CompactedProcesses > 0) return Strings.Unavailable;
        return parent is null || parent.LifetimeDomain == process.LifetimeDomain && process.CreationTicks > 0 &&
               parent.CreationTicks >= process.CreationTicks
            ? $"{pid} · {Strings.AiParentProcessNotRunning}"
            : ProcessTitle(parent);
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

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:what\s+can\s+you\s+tell\s+me\s+about|tell\s+me\s+about)\s+(?:the\s+)?(?<name>[^?!\r\n]{1,120}?)(?:\s+(?:app(?:lication)?|process))?\s+running\s+on\s+(?:this|my)\s+(?:computer|pc|machine|system)\s*[?.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApplicationQuestion();
}
