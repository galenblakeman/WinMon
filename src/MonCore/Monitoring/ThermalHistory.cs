using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Bounded historical sensor observations. No acquisition clock or live service lease is restored.</summary>
public sealed record ThermalHistory(
    CpuTemperatureReading? Cpu,
    double? CpuLimit,
    uint? CpuLimitFlags,
    ThermalZoneReading[] Zones,
    GpuThermalReading[] Gpus,
    double? Disk,
    double? SecondaryDisk)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GpuGraphicsClockMhz { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiskTemperatureReading? DiskSensor { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiskTemperatureReading? SecondaryDiskSensor { get; init; }

    public static ThermalHistory From(ResourceSample r)
    {
        return new ThermalHistory(r.CpuTemperature, r.CpuPerformanceLimitPercent,
                r.CpuPerformanceLimitFlags, r.ThermalZones?.ToArray()!, r.GpuThermals?.ToArray()!,
                r.DiskTemperatureCelsius, r.SecondaryDiskTemperatureCelsius)
            { GpuGraphicsClockMhz = r.GpuGraphicsClockMhz, DiskSensor = r.DiskTemperature, SecondaryDiskSensor = r.SecondaryDiskTemperature };
    }

    public ResourceSample Apply(ResourceSample r)
    {
        return r with
        {
            DiskTemperature = DiskSensor, SecondaryDiskTemperature = SecondaryDiskSensor,
            CpuTemperature = Cpu, CpuPerformanceLimitPercent = CpuLimit, CpuPerformanceLimitFlags = CpuLimitFlags,
            ThermalZones = Zones, GpuThermals = Gpus, DiskTemperatureCelsius = Disk,
            SecondaryDiskTemperatureCelsius = SecondaryDisk,
            GpuGraphicsClockMhz = GpuGraphicsClockMhz
        };
    }

    public static bool IsTemperature(double? value)
    {
        return value is >= 1 and <= 150;
    }

    private static bool Temperature(double? value)
    {
        return value is null || IsTemperature(value);
    }

    private static bool Name(string? value)
    {
        return value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);
    }

    private static bool GpuName(string? value)
    {
        return value is { Length: <= 1024 } && !value.Any(char.IsControl);
    }

    private static bool Nonnegative(double? value)
    {
        return value is null || value is >= 0 and <= 1_000_000;
    }

    public bool Valid()
    {
        return ValidScalars() && ValidDisk(DiskSensor, Disk) && ValidDisk(SecondaryDiskSensor, SecondaryDisk) && ValidCpu(Cpu) && ValidZones(Zones) && ValidGpus(Gpus);
    }

    private bool ValidScalars()
    {
        return Temperature(Disk) && Temperature(SecondaryDisk) && Nonnegative(GpuGraphicsClockMhz) &&
               (CpuLimit is null || CpuLimit is >= 0 and <= 100);
    }

    private static bool ValidDisk(DiskTemperatureReading? reading, double? scalar) => reading is null ||
        reading.Generation != Guid.Empty && Name(reading.DeviceId) && Name(reading.SensorId) && Name(reading.Source) &&
        IsTemperature(reading.Celsius) && scalar == reading.Celsius;

    private static bool ValidCpu(CpuTemperatureReading? cpu)
    {
        return cpu is null ||
               (IsTemperature(cpu.Celsius) && cpu.Generation != Guid.Empty && ValidCpuNames(cpu));
    }

    private static bool ValidCpuNames(CpuTemperatureReading cpu)
    {
        return Name(cpu.HardwareId) &&
               Name(cpu.HardwareName) && Name(cpu.SensorId) && Name(cpu.SensorName) && Name(cpu.Source);
    }

    private static bool ValidZones(ThermalZoneReading[] zones)
    {
        return zones is { Length: <= 64 } &&
               (zones.Length == 0 || (zones.All(z => z is not null && Name(z.Name) && IsTemperature(z.Celsius)) &&
                                      zones.Select(z => z.Name).Distinct(StringComparer.Ordinal).Count() ==
                                      zones.Length));
    }

    private static bool ValidGpus(GpuThermalReading[] gpus)
    {
        return gpus is { Length: <= 64 } &&
               (gpus.Length == 0 || (gpus.All(g =>
                                         g is not null && Name(g.AdapterId) && GpuName(g.Name) &&
                                         (g.SensorGeneration is null || g.SensorGeneration != Guid.Empty) &&
                                         (g.SensorId is null || Name(g.SensorId)) && (g.Source is null || Name(g.Source)) &&
                                         ValidGpuReadings(g)) &&
                                     gpus.Select(g => g.AdapterId).Distinct(StringComparer.Ordinal).Count() ==
                                     gpus.Length));
    }

    private static bool ValidGpuReadings(GpuThermalReading gpu)
    {
        return Temperature(gpu.TemperatureCelsius) &&
               Temperature(gpu.WarningCelsius) && Temperature(gpu.MaxCelsius) && Nonnegative(gpu.FanRpm) &&
               Nonnegative(gpu.PowerPercent);
    }

    internal static void Write(BinaryWriter writer, ResourceSample resources)
    {
        if (HasNoRecordedSensors(resources))
        {
            writer.Write(0);
            return;
        }

        var value = From(resources);
        if (!value.Valid()) throw new InvalidDataException("Invalid historical sensors.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > 65536) throw new InvalidDataException("Historical sensors exceed size limit.");
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static bool HasNoRecordedSensors(ResourceSample resources)
    {
        return NoCpuReadings(resources) && resources.ThermalZones is { Count: 0 } &&
               resources.GpuThermals is { Count: 0 } &&
               resources.DiskTemperatureCelsius is null && resources.SecondaryDiskTemperatureCelsius is null &&
               resources.GpuGraphicsClockMhz is null && resources.DiskTemperature is null && resources.SecondaryDiskTemperature is null;
    }

    private static bool NoCpuReadings(ResourceSample resources)
    {
        return resources.CpuTemperature is null &&
               resources.CpuPerformanceLimitPercent is null && resources.CpuPerformanceLimitFlags is null;
    }

    internal static ResourceSample Read(BinaryReader reader, ResourceSample resources)
    {
        var length = reader.ReadInt32();
        if (length == 0) return resources;
        if (length is < 1 or > 65536) throw new InvalidDataException("Invalid historical sensor size.");
        var value = JsonSerializer.Deserialize<ThermalHistory>(reader.ReadBytes(length));
        if (value is null || !value.Valid()) throw new InvalidDataException("Invalid historical sensors.");
        return value.Apply(resources);
    }
}

/// <summary>Shared projection for charts, recording analysis and rules; temperatures are always absolute Celsius.</summary>
public static class ThermalMetrics
{
    public static bool IsThermal(CaptureMetric metric)
    {
        return metric is CaptureMetric.CpuTemperature or CaptureMetric.GpuTemperature or
            CaptureMetric.PrimaryDiskTemperature or CaptureMetric.SecondaryDiskTemperature
            or CaptureMetric.CpuPerformanceLimited or CaptureMetric.GpuThermalLimited;
    }

    public static bool IsTemperature(CaptureMetric metric)
    {
        return IsThermal(metric) &&
               metric is not (CaptureMetric.CpuPerformanceLimited or CaptureMetric.GpuThermalLimited);
    }

    public static GpuThermalReading? Gpu(ResourceSample r)
    {
        for (var index = 0; index < r.GpuThermals.Count; index++)
            if (r.GpuThermals[index].AdapterId == r.GpuId)
                return r.GpuThermals[index];
        return null;
    }

    public static double? Temperature(double? value)
    {
        return ThermalHistory.IsTemperature(value) ? value : null;
    }

    public static string Identity(CaptureMetric metric, ResourceSample r)
    {
        return metric switch
        {
            CaptureMetric.CpuTemperature => r.CpuTemperature is { } cpu
                ? $"{cpu.Generation}/{cpu.HardwareId}/{cpu.SensorId}"
                : "",
            CaptureMetric.GpuTemperature or CaptureMetric.GpuThermalLimited => Gpu(r) is { SensorGeneration: { } generation, SensorId: { } sensor }
                ? $"{r.GpuId}/{generation}/{sensor}" : r.GpuId,
            CaptureMetric.PrimaryDiskTemperature => r.DiskTemperature is { } disk ? $"{disk.Generation}/{disk.DeviceId}/{disk.SensorId}" : r.DiskName,
            CaptureMetric.SecondaryDiskTemperature => r.SecondaryDiskTemperature is { } second ? $"{second.Generation}/{second.DeviceId}/{second.SensorId}" : r.SecondaryDiskName,
            _ => ""
        };
    }

    public static double? Value(CaptureMetric metric, ResourceSample r)
    {
        return metric switch
        {
            CaptureMetric.CpuTemperature => Temperature(r.CpuTemperature?.Celsius),
            CaptureMetric.GpuTemperature => Temperature(Gpu(r)?.TemperatureCelsius),
            CaptureMetric.PrimaryDiskTemperature => DiskTemperature(r.DiskName, r.DiskTemperatureCelsius),
            CaptureMetric.SecondaryDiskTemperature => DiskTemperature(r.SecondaryDiskName,
                r.SecondaryDiskTemperatureCelsius),
            CaptureMetric.CpuPerformanceLimited => CpuLimited(r.CpuPerformanceLimitPercent),
            CaptureMetric.GpuThermalLimited => GpuLimited(Gpu(r)),
            _ => null
        };
    }

    private static double? DiskTemperature(string diskName, double? reading)
    {
        return diskName.Length > 0 ? Temperature(reading) : null;
    }

    private static double? CpuLimited(double? percent)
    {
        return percent is >= 0 and <= 100 and var limit ? (limit < 100 ? 1 : 0) : null;
    }

    private static double? GpuLimited(GpuThermalReading? gpu)
    {
        return gpu is { TemperatureCelsius: { } temperature, WarningCelsius: { } warning } &&
               ThermalHistory.IsTemperature(temperature) && ThermalHistory.IsTemperature(warning)
            ? (temperature >= warning ? 1 : 0)
            : null;
    }
}