using System.Globalization;
using System.Text.Json.Serialization;
using MonCore.Headless;
using MonCore.Monitoring;

namespace MonCore.Mcp;

/// <summary>The stable diagnostic response body shared by MCP monitoring hosts.</summary>
public sealed record DiagnosticResponse(
    int SchemaVersion,
    DateTimeOffset TimestampUtc,
    string Status,
    string Freshness,
    double CollectionIntervalSeconds,
    bool IsGap,
    int UnavailableProcesses,
    string? CollectionError,
    object? Data,
    bool Truncated = false,
    int ReturnedCount = 0)
{
    /// <summary>Present only when the same request is worth repeating after this delay.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterSeconds { get; init; }
}

public sealed record ProcessIdentity(int Pid, string StartToken, string Domain)
{
    public static ProcessIdentity From(ProcessUsage process)
    {
        return new ProcessIdentity(process.ProcessId,
            process.CreationTicks.ToString(CultureInfo.InvariantCulture), process.LifetimeDomain.ToString());
    }
}

public sealed record ProcessMetrics(
    ProcessIdentity Identity,
    string Name,
    bool NameTruncated,
    double? CpuPercent,
    ulong? WorkingSetBytes,
    ulong? PrivateBytes,
    double? IoBytesPerSecond,
    double? GpuPercent,
    long? Threads,
    long? Handles)
{
    // Omitted when unavailable, with no availability entry, to save response budget on long lists.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? GpuMemoryBytes { get; init; }
    public DateTimeOffset? StartedAtUtc { get; init; }
    public int? ParentPid { get; init; }
    public ProcessIdentity? ParentIdentity { get; init; }
    public string? ParentName { get; init; }

    public Dictionary<string, bool> MetricAvailability => new()
    {
        ["cpuPercent"] = CpuPercent is not null, ["workingSetBytes"] = WorkingSetBytes is not null,
        ["privateBytes"] = PrivateBytes is not null, ["ioBytesPerSecond"] = IoBytesPerSecond is not null,
        ["gpuPercent"] = GpuPercent is not null, ["threads"] = Threads is not null, ["handles"] = Handles is not null
    };

    public static ProcessMetrics From(ProcessUsage process)
    {
        return new ProcessMetrics(ProcessIdentity.From(process),
            McpText.Safe(process.Name), process.Name.Length > 512, process.ObservedCpuPercent,
            process.WorkingSetBytes, process.PrivateBytes, process.IoBytesPerSecond,
            process.GpuPercent, process.ThreadCount, process.HandleCount)
        {
            GpuMemoryBytes = process.GpuMemoryBytes,
            StartedAtUtc = StartTime(process),
            ParentPid = process.ParentProcessId > 0 ? process.ParentProcessId : null
        };
    }

    // Collectors keep only the start token. Its units are known for Windows file times alone.
    private static DateTimeOffset? StartTime(ProcessUsage process)
    {
        if (process.StartedAtUtc is { } started) return started.ToUniversalTime();
        return process.LifetimeDomain == ProcessLifetimeDomain.WindowsFileTime &&
               process.CreationTicks > 0 && process.CreationTicks <= DateTime.MaxValue.Ticks - WindowsEpochTicks
            ? new DateTimeOffset(process.CreationTicks + WindowsEpochTicks, TimeSpan.Zero)
            : null;
    }

    private static readonly long WindowsEpochTicks = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    public static ProcessMetrics From(ProcessUsage process, IReadOnlyList<ProcessUsage> processes)
    {
        var result = From(process);
        var parent = processes.FirstOrDefault(candidate => candidate.ProcessId == process.ParentProcessId &&
            candidate.LifetimeDomain == process.LifetimeDomain && candidate.CreationTicks > 0 &&
            process.CreationTicks > candidate.CreationTicks);
        return parent is null ? result : result with
        {
            ParentIdentity = ProcessIdentity.From(parent),
            ParentName = McpText.Safe(parent.Name)
        };
    }
}

public sealed record SystemMetrics(
    double? CpuPercent,
    ulong? MemoryUsedBytes,
    ulong? MemoryTotalBytes,
    double? MemoryPercent,
    double? GpuPercent,
    string GpuId,
    string GpuName,
    string GpuEngine,
    string DiskName,
    double? DiskActivePercent,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond,
    string NetworkId,
    string NetworkName,
    double? ReceiveBytesPerSecond,
    double? SendBytesPerSecond,
    bool MetadataTruncated)
{
    public ulong? AvailableMemoryBytes { get; init; }
    public ulong? CommittedBytes { get; init; }
    public ulong? CommitLimitBytes { get; init; }
    public double? CommitUtilizationPercent { get; init; }
    public double? PagingReadsPerSecond { get; init; }
    public ulong? GpuMemoryUsedBytes { get; init; }
    public ulong? GpuMemoryTotalBytes { get; init; }
    public ulong? GpuSharedMemoryUsedBytes { get; init; }
    public IReadOnlyList<DiskMetrics> Disks { get; init; } = [];

    public Dictionary<string, bool> MetricAvailability => new()
    {
        ["cpuPercent"] = CpuPercent is not null, ["memoryUsedBytes"] = MemoryUsedBytes is not null,
        ["memoryTotalBytes"] = MemoryTotalBytes is not null, ["memoryPercent"] = MemoryPercent is not null,
        ["gpuPercent"] = GpuPercent is not null, ["diskActivePercent"] = DiskActivePercent is not null,
        ["diskReadBytesPerSecond"] = DiskReadBytesPerSecond is not null,
        ["diskWriteBytesPerSecond"] = DiskWriteBytesPerSecond is not null,
        ["receiveBytesPerSecond"] = ReceiveBytesPerSecond is not null,
        ["sendBytesPerSecond"] = SendBytesPerSecond is not null,
        ["availableMemoryBytes"] = AvailableMemoryBytes is not null,
        ["committedBytes"] = CommittedBytes is not null,
        ["commitLimitBytes"] = CommitLimitBytes is not null,
        ["commitUtilizationPercent"] = CommitUtilizationPercent is not null,
        ["pagingReadsPerSecond"] = PagingReadsPerSecond is not null,
        ["gpuMemoryUsedBytes"] = GpuMemoryUsedBytes is not null,
        ["gpuMemoryTotalBytes"] = GpuMemoryTotalBytes is not null,
        ["gpuSharedMemoryUsedBytes"] = GpuSharedMemoryUsedBytes is not null
    };

    public static SystemMetrics From(MonitorSample sample)
    {
        var resources = sample.Resources;
        string[] metadata = [resources.GpuId, resources.GpuName, resources.GpuEngine, resources.DiskName,
            resources.NetworkId, resources.NetworkName];
        return new SystemMetrics(sample.TotalCpuPercent, resources.UsedMemoryBytes, resources.TotalMemoryBytes,
            resources.MemoryPercent, resources.GpuPercent, McpText.Safe(resources.GpuId),
            McpText.Safe(resources.GpuName), McpText.Safe(resources.GpuEngine), McpText.Safe(resources.DiskName),
            resources.DiskActivePercent, resources.DiskReadBytesPerSecond, resources.DiskWriteBytesPerSecond,
            McpText.Safe(resources.NetworkId), McpText.Safe(resources.NetworkName),
            resources.ReceiveBytesPerSecond, resources.SendBytesPerSecond,
            metadata.Any(value => value.Length > 512))
        {
            AvailableMemoryBytes = resources.AvailableMemoryBytes,
            CommittedBytes = resources.CommittedBytes,
            CommitLimitBytes = resources.CommitLimitBytes,
            CommitUtilizationPercent = resources.GetCommitUtilizationPercent(),
            PagingReadsPerSecond = resources.PagingReadsPerSecond is >= 0 and < double.PositiveInfinity
                ? resources.PagingReadsPerSecond : null,
            GpuMemoryUsedBytes = resources.GpuMemoryUsedBytes,
            GpuMemoryTotalBytes = resources.GpuMemoryTotalBytes,
            GpuSharedMemoryUsedBytes = resources.GpuSharedMemoryUsedBytes,
            Disks = DiskMetrics.From(resources)
        };
    }
}

/// <summary>Measurements for one sampled physical disk. Null means unavailable and zero remains measured zero.</summary>
public sealed record DiskMetrics(string Name, double? ActivePercent, double? ReadBytesPerSecond,
    double? WriteBytesPerSecond, double? CombinedBytesPerSecond, double? QueueLength,
    double? LatencyMilliseconds, ulong? FreeBytes, ulong? TotalBytes)
{
    internal static DiskMetrics[] From(ResourceSample resources)
    {
        var primary = Create(resources.DiskName, resources.DiskActivePercent, resources.DiskReadBytesPerSecond,
            resources.DiskWriteBytesPerSecond, resources.DiskBytesPerSecond, resources.DiskQueueLength,
            resources.DiskResponseSeconds, resources.DiskFreeBytes, resources.DiskTotalBytes);
        var secondary = Create(resources.SecondaryDiskName, resources.SecondaryDiskActivePercent,
            resources.SecondaryDiskReadBytesPerSecond, resources.SecondaryDiskWriteBytesPerSecond,
            resources.SecondaryDiskBytesPerSecond, resources.SecondaryDiskQueueLength,
            resources.SecondaryDiskResponseSeconds, resources.SecondaryDiskFreeBytes, resources.SecondaryDiskTotalBytes);
        return [.. new[] { primary, secondary }.OfType<DiskMetrics>()];
    }

    private static DiskMetrics? Create(string name, double? active, double? read, double? write, double? combined,
        double? queue, double? responseSeconds, ulong? free, ulong? total)
    {
        combined ??= read.HasValue && write.HasValue ? read + write : null;
        return name.Length > 0 || active.HasValue || read.HasValue || write.HasValue || combined.HasValue ||
               queue.HasValue || responseSeconds.HasValue || free.HasValue || total.HasValue
            ? new DiskMetrics(McpText.Safe(name), active, read, write, combined, queue,
                responseSeconds * 1000, free, total)
            : null;
    }
}

public static class McpText
{
    public static string Safe(string value)
    {
        var end = Math.Min(value.Length, 512);
        if (end < value.Length && end > 0 && char.IsHighSurrogate(value[end - 1])) end--;
        var bounded = value.AsSpan(0, end);
        for (var index = 0; index < bounded.Length; index++)
        {
            if (!char.IsControl(bounded[index])) continue;

            Span<char> cleaned = stackalloc char[end];
            bounded[..index].CopyTo(cleaned);
            var written = index;
            foreach (var character in bounded[(index + 1)..])
                if (!char.IsControl(character)) cleaned[written++] = character;
            return new string(cleaned[..written]);
        }

        return end == value.Length ? value : new string(bounded);
    }
}

/// <summary>Common MCP freshness and disclosure gate; hosts retain their own wire DTOs.</summary>
public sealed record McpObservationEnvelope(
    DateTimeOffset TimestampUtc, string Status, string Freshness, double CollectionIntervalSeconds,
    bool IsGap, int UnavailableProcesses, string? CollectionError, object? Data,
    bool Truncated, int ReturnedCount)
{
    public static McpObservationEnvelope Create(PublishedFrame? published, DateTimeOffset nowUtc, bool fresh,
        object? data, string status = "ok", int count = 0, bool truncated = false, bool allowHistorical = false)
    {
        var sample = published?.Frame.Full;
        return new McpObservationEnvelope((sample?.Timestamp ?? nowUtc).ToUniversalTime(),
            !fresh && !allowHistorical && status == "ok" ? "unavailable" : status,
            published is null ? "unavailable" : fresh ? "current" : "stale",
            sample?.IntervalSeconds ?? 0, sample?.IsGap ?? true, sample?.UnavailableProcesses ?? 0,
            published?.Frame.Error?.ToString(), fresh || allowHistorical ? data : null, truncated,
            fresh || allowHistorical ? count : 0);
    }
}
