namespace MonCore.Monitoring;

public enum ReliabilityKind
{
    AppCrash,
    AppHang,
    UnexpectedShutdown,
    DiskError,
    FileSystemError
}

/// <summary>One reliability problem and the Windows event that recorded it.</summary>
public sealed record ReliabilityEntry(ReliabilityKind Kind, IncidentEvent Event);

/// <summary>Turns curated Windows events into a list of problems without counting one shutdown twice.</summary>
public static class ReliabilityHistory
{
    private static readonly TimeSpan SameShutdown = TimeSpan.FromMinutes(5);

    /// <summary>Lists problems recorded from <paramref name="start" /> up to <paramref name="end" />, newest first.</summary>
    public static IReadOnlyList<ReliabilityEntry> Build(IEnumerable<IncidentEvent> events, DateTimeOffset start,
        DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(events);
        var entries = events.Where(item => item.Timestamp >= start && item.Timestamp <= end)
            .Select(item => (Event: item, Kind: Classify(item))).Where(row => row.Kind.HasValue)
            .Select(row => new ReliabilityEntry(row.Kind!.Value, row.Event)).ToList();

        // Windows writes both events at the restart after one unexpected shutdown. Keep EventLog 6008, whose text
        // names the time of the shutdown, and drop the Kernel-Power 41 event nearest to it.
        foreach (var named in entries.Where(entry => entry.Event is { Provider: "EventLog", EventId: 6008 }).ToArray())
        {
            var pair = entries.Where(entry => entry.Event is
                    { Provider: "Microsoft-Windows-Kernel-Power", EventId: 41 })
                .MinBy(entry => (entry.Event.Timestamp - named.Event.Timestamp).Duration());
            if (pair is not null && (pair.Event.Timestamp - named.Event.Timestamp).Duration() <= SameShutdown)
                entries.Remove(pair);
        }

        return entries.OrderByDescending(entry => entry.Event.Timestamp).ToArray();
    }

    private static ReliabilityKind? Classify(IncidentEvent item)
    {
        return (item.Provider, item.EventId) switch
        {
            ("Application Error", 1000) => ReliabilityKind.AppCrash,
            ("Application Hang", 1002) => ReliabilityKind.AppHang,
            _ => SystemEventSummary.Classify(item) switch
            {
                SystemEventCategory.UnexpectedShutdown => ReliabilityKind.UnexpectedShutdown,
                SystemEventCategory.Storage => ReliabilityKind.DiskError,
                SystemEventCategory.FileSystem => ReliabilityKind.FileSystemError,
                _ => null
            }
        };
    }
}
