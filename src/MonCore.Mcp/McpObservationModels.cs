using System.Globalization;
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
    int ReturnedCount = 0);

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
            process.GpuPercent, process.ThreadCount, process.HandleCount);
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
    public Dictionary<string, bool> MetricAvailability => new()
    {
        ["cpuPercent"] = CpuPercent is not null, ["memoryUsedBytes"] = MemoryUsedBytes is not null,
        ["memoryTotalBytes"] = MemoryTotalBytes is not null, ["memoryPercent"] = MemoryPercent is not null,
        ["gpuPercent"] = GpuPercent is not null, ["diskActivePercent"] = DiskActivePercent is not null,
        ["diskReadBytesPerSecond"] = DiskReadBytesPerSecond is not null,
        ["diskWriteBytesPerSecond"] = DiskWriteBytesPerSecond is not null,
        ["receiveBytesPerSecond"] = ReceiveBytesPerSecond is not null,
        ["sendBytesPerSecond"] = SendBytesPerSecond is not null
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
            metadata.Any(value => value.Length > 512));
    }
}

public static class McpText
{
    public static string Safe(string value)
    {
        var end = Math.Min(value.Length, 512);
        if (end < value.Length && end > 0 && char.IsHighSurrogate(value[end - 1])) end--;
        return string.Concat(value.AsSpan(0, end).ToString().Where(c => !char.IsControl(c)));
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
