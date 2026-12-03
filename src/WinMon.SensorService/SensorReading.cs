namespace WinMon.SensorService;

/// <summary>Internal, service-owned reading before it crosses the protected pipe boundary.</summary>
internal sealed record SensorReading(
    string HardwareId,
    string HardwareName,
    string SensorId,
    string SensorName,
    double? Celsius,
    string Source,
    long LastReadAt,
    string? AvailabilityReason = null)
{
    internal const string NotRefreshed = "not-refreshed";
}

internal enum SensorCollectorQuality
{
    Idle,
    Starting,
    Complete,
    Partial,
    Failed,
    Suspended
}

internal sealed record SensorCollectorSnapshot(
    Guid Generation,
    long Sequence,
    long UpdatedAt,
    long Frequency,
    SensorCollectorQuality Quality,
    SensorReading? CpuTemperature = null,
    string? FailureReason = null)
{
    public int Revision { get; init; }
    public IReadOnlyList<MonCore.Monitoring.HardwareFanReading>? Fans { get; init; }
    public MonCore.Windows.Monitoring.CpuPackagePowerReading? CpuPackagePower { get; init; }
    public IReadOnlyList<MonCore.Windows.Monitoring.HardwareSensorReading>? Sensors { get; init; }
    public bool RestartRequired { get; init; }
}
