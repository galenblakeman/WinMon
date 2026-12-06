using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Immutable system resources for a single interval. Null means unavailable, never zero.</summary>
public sealed record ResourceSample
{
    public CpuTemperatureReading? CpuTemperature { get; init; }
    public IReadOnlyList<HardwareFanReading> HardwareFans { get; init; } = [];
    public DiskTemperatureReading? DiskTemperature { get; init; }
    public DiskTemperatureReading? SecondaryDiskTemperature { get; init; }
    public double? DiskTemperatureCelsius { get; init; }
    public double? SecondaryDiskTemperatureCelsius { get; init; }
    public double? CpuPerformanceLimitPercent { get; init; }
    public uint? CpuPerformanceLimitFlags { get; init; }
    public IReadOnlyList<ThermalZoneReading> ThermalZones { get; init; } = [];
    public double? CpuClockMhz { get; init; }
    public double? CpuKernelPercent { get; init; }
    public ulong? AvailableMemoryBytes { get; init; }
    public ulong? CommittedBytes { get; init; }
    public ulong? CommitLimitBytes { get; init; }
    public ulong? CachedBytes { get; init; }
    public double? PagingReadsPerSecond { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetworkProbeReading? NetworkProbe { get; init; }

    public ulong? StandbyBytes { get; init; }
    public ulong? ModifiedBytes { get; init; }
    public ulong? FreeBytes { get; init; }
    public ulong? CompressionStoreBytes { get; init; }
    public ulong? PagedPoolBytes { get; init; }
    public ulong? NonPagedPoolBytes { get; init; }
    public uint? ProcessCount { get; init; }
    public uint? ThreadCount { get; init; }
    public uint? HandleCount { get; init; }
    public double? GpuPercent { get; init; }
    public string GpuId { get; init; } = "";

    /// <summary>Persistent Windows device instance ID for the sampled GPU, when requested and available.</summary>
    public string? GpuDeviceInstanceId { get; init; }

    public string GpuEngine { get; init; } = "";

    /// <summary>Sampled 3D engine frequency for the adapter identified by <see cref="GpuId"/>.</summary>
    public double? GpuGraphicsClockMhz { get; init; }

    public ulong? GpuMemoryUsedBytes { get; init; }
    public ulong? GpuMemoryTotalBytes { get; init; }
    public ulong? GpuSharedMemoryUsedBytes { get; init; }
    public string GpuName { get; init; } = "";
    public IReadOnlyList<GpuThermalReading> GpuThermals { get; init; } = [];
    public ulong? TotalMemoryBytes { get; init; }
    public ulong? UsedMemoryBytes { get; init; }

    /// <summary>Committed bytes as a percentage of the sampled commit limit.</summary>
    public double? GetCommitUtilizationPercent()
    {
        return CommitLimitBytes is > 0 and var limit && CommittedBytes is { } committed
            ? 100d * committed / limit
            : null;
    }

    public double? MemoryPercent => TotalMemoryBytes is > 0 && UsedMemoryBytes is { } used
        ? 100d * used / TotalMemoryBytes.Value
        : null;

    public string DiskName { get; init; } = "";
    public double? DiskActivePercent { get; init; }
    public double? DiskBytesPerSecond { get; init; }
    public double? DiskReadBytesPerSecond { get; init; }
    public double? DiskWriteBytesPerSecond { get; init; }
    public double? DiskResponseSeconds { get; init; }
    public double? DiskQueueLength { get; init; }
    public ulong? DiskFreeBytes { get; init; }
    public ulong? DiskTotalBytes { get; init; }
    public string SecondaryDiskName { get; init; } = "";
    public double? SecondaryDiskActivePercent { get; init; }
    public double? SecondaryDiskBytesPerSecond { get; init; }
    public double? SecondaryDiskReadBytesPerSecond { get; init; }
    public double? SecondaryDiskWriteBytesPerSecond { get; init; }
    public double? SecondaryDiskResponseSeconds { get; init; }
    public double? SecondaryDiskQueueLength { get; init; }
    public ulong? SecondaryDiskFreeBytes { get; init; }
    public ulong? SecondaryDiskTotalBytes { get; init; }
    public string NetworkName { get; init; } = "";
    public string NetworkId { get; init; } = "";
    public long? LinkBitsPerSecond { get; init; }
    public double? ReceiveBytesPerSecond { get; init; }

    public double? SendBytesPerSecond { get; init; }
    public ulong? ReceivedBytesSinceStart { get; init; }
    public ulong? SentBytesSinceStart { get; init; }

    // Full-duplex utilization is the busier direction, not the sum of both directions.
    public double? NetworkPercent =>
        LinkBitsPerSecond is > 0 && ReceiveBytesPerSecond is { } rx && SendBytesPerSecond is { } tx
            ? Math.Clamp(Math.Max(rx, tx) * 800d / LinkBitsPerSecond.Value, 0, 100)
            : null;
}
/// <summary>Read-only physical storage temperature with acquisition identity. No live clocks are restored.</summary>
public sealed record DiskTemperatureReading(Guid Generation, string DeviceId, string SensorId, string Source, double Celsius);

/// <summary>An ACPI thermal-zone reading. This is a system sensor, not a CPU die temperature.</summary>
public sealed record ThermalZoneReading(string Name, double Celsius, bool Unchanging);

/// <summary>A live CPU sensor observation from one optional collector generation.</summary>
public sealed record CpuTemperatureReading(
    Guid Generation,
    string HardwareId,
    string HardwareName,
    string SensorId,
    string SensorName,
    double Celsius,
    string Source);

/// <summary>Readings reported by one physical GPU adapter. Null means that field is unavailable.</summary>
public sealed record GpuThermalReading(
    string AdapterId,
    string Name,
    double? TemperatureCelsius,
    double? FanRpm,
    double? PowerPercent,
    double? WarningCelsius,
    double? MaxCelsius)
{
    /// <summary>Optional acquisition identity; absent for legacy driver readings.</summary>
    public Guid? SensorGeneration { get; init; }
    public string? SensorId { get; init; }
    public string? Source { get; init; }
}

/// <summary>Validate cumulative counters before turning them into rates.</summary>
public static class ResourceRates
{
    public static double? PerSecond(ulong? before, ulong? after, double seconds)
    {
        return before is { } prior && after is { } current && current >= prior && seconds is > 0 and <= 5
            ? (current - prior) / seconds
            : null;
    }
}
