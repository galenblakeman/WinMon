namespace MonCore.Monitoring;

public enum SystemEventCategory
{
    UnexpectedShutdown, PlannedShutdown, Hardware, Storage, FileSystem, Display, CpuLimited, ServiceStopped,
    LowMemory, UpdateFailed, UpdateInstalled
}

public sealed record SystemEventCount(SystemEventCategory Category, int Count, DateTimeOffset LatestUtc);

/// <summary>Curated, message-free evidence shared by desktop and MCP callers.</summary>
public static class SystemEventSummary
{
    public static SystemEventCount[] Count(IncidentEventResult result, DateTimeOffset start, DateTimeOffset end) =>
        result.Events.Where(item => item.Timestamp >= start && item.Timestamp < end)
            .Select(item => (Item: item, Category: Classify(item)))
            .Where(row => row.Category.HasValue)
            .GroupBy(row => row.Category!.Value)
            .OrderBy(group => group.Key)
            .Select(group => new SystemEventCount(group.Key, group.Count(),
                group.Max(row => row.Item.Timestamp).ToUniversalTime()))
            .ToArray();

    internal static SystemEventCategory? Classify(IncidentEvent item) => (item.Provider, item.EventId) switch
    {
        ("Microsoft-Windows-Kernel-Power", 41) or ("EventLog", 6008) => SystemEventCategory.UnexpectedShutdown,
        ("User32", 1074) => SystemEventCategory.PlannedShutdown,
        ("Microsoft-Windows-WHEA-Logger", _) => SystemEventCategory.Hardware,
        ("disk", _) => SystemEventCategory.Storage,
        // Storage resets come from many miniport drivers; the time service reuses 129 for a missing domain peer.
        (not "Microsoft-Windows-Time-Service", 129) => SystemEventCategory.Storage,
        ("Ntfs", _) when item.Level is IncidentEventLevel.Error or IncidentEventLevel.Warning => SystemEventCategory.FileSystem,
        ("Display", 4101) => SystemEventCategory.Display,
        ("Microsoft-Windows-Kernel-Processor-Power", 37) => SystemEventCategory.CpuLimited,
        ("Service Control Manager", _) => SystemEventCategory.ServiceStopped,
        ("Microsoft-Windows-Resource-Exhaustion-Detector", _) => SystemEventCategory.LowMemory,
        ("Microsoft-Windows-WindowsUpdateClient", 20) => SystemEventCategory.UpdateFailed,
        ("Microsoft-Windows-WindowsUpdateClient", 19) => SystemEventCategory.UpdateInstalled,
        _ => null
    };
}
