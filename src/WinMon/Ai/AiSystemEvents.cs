using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Ai;

/// <summary>Counts curated Windows System log events by category. Messages are never read, so no names or paths are sent.</summary>
internal static class AiSystemEvents
{
    internal const string AnswerGuidance =
        "List each category with its count and latest time. An unexpected shutdown means Windows did not shut down cleanly, " +
        "such as a power loss, hard reset, or crash; the log does not say which. A planned restart or shutdown was " +
        "started by a user or a program such as Windows Update; its reason is not included. Hardware, storage and file system errors " +
        "are evidence worth checking, not a diagnosis. The System log may not reach back to the start of the window. " +
        "Event messages, service names and device names are not included, so do not guess them. Do not infer missing events.";

    private static readonly WindowsHistoryEventReader Reader = new();

    internal static async Task<string?> ReadAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token,
        Func<DateTimeOffset, DateTimeOffset, CancellationToken, IncidentEventResult>? read = null)
    {
        read ??= Reader.ReadSystem;
        var result = await Task.Run(() => read(start, end, token), token).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        return Format(result, start, end);
    }

    /// <summary>Returns null when the log could not be read and no events were found.</summary>
    internal static string? Format(IncidentEventResult result, DateTimeOffset start, DateTimeOffset end)
    {
        var status = result.Coverage.FirstOrDefault(coverage => coverage.Log == "System")?.Status ??
                     IncidentEventCoverageStatus.Unknown;
        var groups = SystemEventSummary.Count(result, start, end);
        if (groups.Length == 0 && status is IncidentEventCoverageStatus.Unreadable or IncidentEventCoverageStatus.TimedOut)
            return null;

        var lines = new List<string>
        {
            Strings.AiSystemEvents,
            Strings.Format(Strings.AiSystemEventsWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end))
        };
        if (status != IncidentEventCoverageStatus.Complete || result.LimitReached) lines.Add(Strings.AiSystemEventsPartial);
        if (groups.Length == 0) lines.Add(Strings.AiSystemEventsNone);
        lines.AddRange(groups.Select(group => Strings.Format(Strings.AiSystemEventRow, Label(group.Category), group.Count,
            AiSkillData.Timestamp(group.LatestUtc))));
        return string.Join("\n", lines);
    }

    private static string Label(SystemEventCategory category) => category switch
    {
        SystemEventCategory.UnexpectedShutdown => Strings.AiSystemEventUnexpectedShutdown,
        SystemEventCategory.PlannedShutdown => Strings.AiSystemEventPlannedShutdown,
        SystemEventCategory.Hardware => Strings.AiSystemEventHardware,
        SystemEventCategory.Storage => Strings.AiSystemEventStorage,
        SystemEventCategory.FileSystem => Strings.AiSystemEventFileSystem,
        SystemEventCategory.Display => Strings.AiSystemEventDisplay,
        SystemEventCategory.CpuLimited => Strings.AiSystemEventCpuLimited,
        SystemEventCategory.ServiceStopped => Strings.AiSystemEventServiceStopped,
        SystemEventCategory.LowMemory => Strings.AiSystemEventLowMemory,
        SystemEventCategory.UpdateFailed => Strings.AiSystemEventUpdateFailed,
        _ => Strings.AiSystemEventUpdateInstalled
    };
}
