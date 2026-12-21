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

    private enum Category
    {
        UnexpectedShutdown, PlannedShutdown, Hardware, Storage, FileSystem, Display, CpuLimited, ServiceStopped, LowMemory,
        UpdateFailed, UpdateInstalled
    }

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
        var groups = result.Events
            .Where(item => item.Timestamp >= start && item.Timestamp < end)
            .Select(item => (Item: item, Category: Classify(item)))
            .Where(row => row.Category is not null)
            .GroupBy(row => row.Category!.Value)
            .OrderBy(group => group.Key)
            .ToArray();
        if (groups.Length == 0 && status is IncidentEventCoverageStatus.Unreadable or IncidentEventCoverageStatus.TimedOut)
            return null;

        var lines = new List<string>
        {
            Strings.AiSystemEvents,
            Strings.Format(Strings.AiSystemEventsWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end))
        };
        if (status != IncidentEventCoverageStatus.Complete || result.LimitReached) lines.Add(Strings.AiSystemEventsPartial);
        if (groups.Length == 0) lines.Add(Strings.AiSystemEventsNone);
        lines.AddRange(groups.Select(group => Strings.Format(Strings.AiSystemEventRow, Label(group.Key), group.Count(),
            AiSkillData.Timestamp(group.Max(row => row.Item.Timestamp)))));
        return string.Join("\n", lines);
    }

    // The query selects these providers and IDs; 129 is a storage reset from any miniport driver.
    private static Category? Classify(IncidentEvent item) => (item.Provider, item.EventId) switch
    {
        ("Microsoft-Windows-Kernel-Power", 41) or ("EventLog", 6008) => Category.UnexpectedShutdown,
        ("User32", 1074) => Category.PlannedShutdown,
        ("Microsoft-Windows-WHEA-Logger", _) => Category.Hardware,
        ("disk", _) or (_, 129) => Category.Storage,
        // Ntfs 98 is also logged when a volume checks out healthy.
        ("Ntfs", _) when item.Level is IncidentEventLevel.Error or IncidentEventLevel.Warning => Category.FileSystem,
        ("Display", 4101) => Category.Display,
        ("Microsoft-Windows-Kernel-Processor-Power", 37) => Category.CpuLimited,
        ("Service Control Manager", _) => Category.ServiceStopped,
        ("Microsoft-Windows-Resource-Exhaustion-Detector", _) => Category.LowMemory,
        ("Microsoft-Windows-WindowsUpdateClient", 20) => Category.UpdateFailed,
        ("Microsoft-Windows-WindowsUpdateClient", 19) => Category.UpdateInstalled,
        _ => null
    };

    private static string Label(Category category) => category switch
    {
        Category.UnexpectedShutdown => Strings.AiSystemEventUnexpectedShutdown,
        Category.PlannedShutdown => Strings.AiSystemEventPlannedShutdown,
        Category.Hardware => Strings.AiSystemEventHardware,
        Category.Storage => Strings.AiSystemEventStorage,
        Category.FileSystem => Strings.AiSystemEventFileSystem,
        Category.Display => Strings.AiSystemEventDisplay,
        Category.CpuLimited => Strings.AiSystemEventCpuLimited,
        Category.ServiceStopped => Strings.AiSystemEventServiceStopped,
        Category.LowMemory => Strings.AiSystemEventLowMemory,
        Category.UpdateFailed => Strings.AiSystemEventUpdateFailed,
        _ => Strings.AiSystemEventUpdateInstalled
    };
}
