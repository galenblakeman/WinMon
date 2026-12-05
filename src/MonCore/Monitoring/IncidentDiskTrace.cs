namespace MonCore.Monitoring;

public enum IncidentDiskTraceStatus
{
    Recorded,
    Shortened,
    RequiresAdministrator,
    VolumeUnavailable,
    Busy,
    Unavailable
}

/// <summary>Totals for one process lifetime observed by the trace.</summary>
public sealed record IncidentDiskProcess(
    int ProcessId,
    long Lifetime,
    string Name,
    int Operations,
    long ReadBytes,
    long WriteBytes);

/// <summary>Bounded read/write attribution from a single volume's post-trigger ETW window.</summary>
public sealed record IncidentDiskTrace(
    string Volume,
    IncidentDiskTraceStatus Status,
    DateTimeOffset? StartUtc,
    DateTimeOffset? EndUtc,
    int ObservedOperations,
    long ObservedBytes,
    int BoundaryOperations,
    long EventsLost,
    bool LimitsReached,
    IncidentDiskProcess[] Processes)
{
    public const int MaximumEvents = 250_000;
    public const int MaximumRows = 128;
    public const int Seconds = 8;

    public static IncidentDiskTrace Missing(string volume, IncidentDiskTraceStatus status)
    {
        return new IncidentDiskTrace(volume, status, null, null, 0, 0, 0, 0, false, []);
    }

    public static bool IsDriveLetter(string? volume)
    {
        return volume is { Length: 2 } && char.IsAsciiLetter(volume[0]) && volume[1] == ':';
    }

    internal bool Valid()
    {
        if (!ValidTotals()) return false;
        if (Status is not (IncidentDiskTraceStatus.Recorded or IncidentDiskTraceStatus.Shortened))
            return ValidMissingTrace();
        return ValidWindow() && ValidProcesses();
    }

    private bool ValidMissingTrace()
    {
        return StartUtc is null && EndUtc is null && ObservedOperations == 0 && ObservedBytes == 0 &&
               BoundaryOperations == 0 && EventsLost == 0 && !LimitsReached && Processes.Length == 0;
    }

    private bool ValidWindow()
    {
        return StartUtc is { Offset.Ticks: 0 } start && EndUtc is { Offset.Ticks: 0 } end &&
               end >= start && end - start <= TimeSpan.FromSeconds(Seconds + 1);
    }

    private bool ValidTotals()
    {
        return IsDriveLetter(Volume) && Enum.IsDefined(Status) && Processes is { Length: <= MaximumRows } &&
            ObservedOperations is >= 0 and <= MaximumEvents && BoundaryOperations >= 0 &&
            BoundaryOperations <= MaximumEvents - ObservedOperations && ObservedBytes >= ObservedOperations &&
            ObservedBytes <= (long)ObservedOperations * int.MaxValue && EventsLost is >= 0 and <= uint.MaxValue &&
            (EventsLost == 0 || Processes.Length == 0);
    }

    private bool ValidProcesses()
    {
        var identities = new HashSet<(int, long)>();
        var operations = 0L;
        var bytes = 0L;
        foreach (var process in Processes)
        {
            if (!ValidProcessIdentity(process) || !ValidProcessTotals(process) ||
                !identities.Add((process.ProcessId, process.Lifetime))) return false;
            operations += process.Operations;
            bytes += process.ReadBytes + process.WriteBytes;
        }

        return operations <= ObservedOperations && bytes <= ObservedBytes;
    }

    private static bool ValidProcessIdentity(IncidentDiskProcess? process)
    {
        return process is { ProcessId: > 0, Lifetime: > 0, Name.Length: > 0 and <= 260 } &&
               !process.Name.Any(value => char.IsControl(value) || value is '/' or '\\' or ':');
    }

    private bool ValidProcessTotals(IncidentDiskProcess process)
    {
        return process.Operations is > 0 and <= MaximumEvents && process.ReadBytes >= 0 &&
               process.WriteBytes >= 0 && process.ReadBytes <= ObservedBytes &&
               process.WriteBytes <= ObservedBytes &&
               process.ReadBytes + process.WriteBytes >= process.Operations;
    }
}
