using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.SensorService;

internal sealed partial class LibreHardwareMonitorProvider
{
    private bool _gpuInitializationAttempted;

    public PeripheralSensorPass ReadPeripherals(PeripheralCategory category, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_opened) return default;
        var fans = new List<HardwareFanReading>();
        var sensors = new List<HardwareSensorReading>();

        if (category == PeripheralCategory.Motherboard)
        {
            TryRead(() => ReadMotherboards(_computer.Hardware, fans, sensors, token), "motherboard");
            return new(fans, sensors);
        }

        if (!_gpuInitializationAttempted)
        {
            _gpuInitializationAttempted = true;
            TryRead(() => _computer.IsGpuEnabled = true, "GPU initialization");
        }

        ReadGpus(_computer.Hardware, sensors, token);
        return new(null, sensors);
    }

    private static void TryRead(Action read, string category)
    {
        try
        {
            read();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.TraceWarning("WinMon {0} sensor acquisition failed: {1}", category, ex.Message);
        }
    }

    internal static void ReadMotherboards(IEnumerable<IHardware> hardware, List<HardwareFanReading> fans,
        List<HardwareSensorReading> readings, CancellationToken token)
    {
        const int maximumPerKind = 8;
        var temperatures = 0;
        var voltages = 0;
        foreach (var device in hardware.Where(device => device.HardwareType == HardwareType.Motherboard)
                     .SelectMany(Descendants))
        {
            token.ThrowIfCancellationRequested();
            var sensors = device.Sensors.Where(IsBoardSensor).ToArray();
            Update(device, sensors);
            var now = Stopwatch.GetTimestamp();
            foreach (var sensor in sensors)
            {
                if (FreshValue(sensor) is not { } value) continue;
                var name = sensor.Name;
                if (sensor.SensorType == SensorType.Fan)
                {
                    AddBoardFan(fans, sensor, name, value);
                }
                else if (sensor.SensorType == SensorType.Temperature && temperatures < maximumPerKind)
                {
                    if (Add(readings, new(HardwareSensorKind.BoardTemperature, null, name, value, now))) temperatures++;
                }
                else if (sensor.SensorType == SensorType.Voltage && voltages < maximumPerKind)
                {
                    if (Add(readings, new(HardwareSensorKind.BoardVoltage, null, name, value, now))) voltages++;
                }
            }
        }
    }

    private static bool IsBoardSensor(ISensor sensor)
    {
        return sensor.SensorType == SensorType.Fan ||
               (!sensor.IsDefaultHidden && sensor.SensorType is SensorType.Temperature or SensorType.Voltage);
    }

    private static void AddBoardFan(List<HardwareFanReading> fans, ISensor sensor, string name, float value)
    {
        if (fans.Count >= SensorSnapshotValidation.MaximumFans || value is not (>= 0 and <= 30000) ||
            string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl)) return;
        fans.Add(new(name, value, name.StartsWith("CPU", StringComparison.OrdinalIgnoreCase))
        {
            SensorId = FanChannelId(sensor)
        });
    }

    internal static void ReadGpus(IEnumerable<IHardware> hardware, List<HardwareSensorReading> readings,
        CancellationToken token)
    {
        var devices = hardware.OfType<GenericGpu>()
            .Where(gpu => !string.IsNullOrWhiteSpace(gpu.DeviceId))
            .GroupBy(gpu => gpu.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (var group in devices)
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 1) continue;
            var device = group.Single();
            try
            {
                ReadGpu(device, group.Key, readings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Trace.TraceWarning("WinMon GPU sensor acquisition failed for {0}: {1}", group.Key, ex.Message);
            }
        }
    }

    internal static void ReadGpu(IHardware device, string deviceId, List<HardwareSensorReading> readings)
    {
        var sensors = device.Sensors.Select(sensor => (Sensor: sensor, Kind: GpuKind(sensor)))
            .Where(item => item.Kind.HasValue).ToArray();
        Update(device, sensors.Select(item => item.Sensor));
        var readAt = Stopwatch.GetTimestamp();
        foreach (var (sensor, kind) in sensors)
            if (FreshValue(sensor) is { } value)
                Add(readings, new(kind!.Value, deviceId, sensor.Name, value, readAt)
                {
                    SensorId = kind == HardwareSensorKind.GpuFan ? FanChannelId(sensor) : null
                });
    }

    private static string? FanChannelId(ISensor sensor)
    {
        var id = sensor.Identifier.ToString();
        return id.Length is > 0 and <= 256 && !id.Any(char.IsControl) ? id : null;
    }

    private static HardwareSensorKind? GpuKind(ISensor sensor)
    {
        return sensor.SensorType switch
        {
            SensorType.Temperature when sensor.Name is "GPU Hot Spot" or "GPU Memory Junction" or "GPU Memory" =>
                HardwareSensorKind.GpuTemperature,
            SensorType.Power when sensor.Name is "GPU Package" or "GPU Power" => HardwareSensorKind.GpuPower,
            SensorType.Fan => HardwareSensorKind.GpuFan,
            _ => null
        };
    }

    private static void Update(IHardware device, IEnumerable<ISensor> sensors)
    {
        foreach (var sensor in sensors)
        {
            sensor.ResetMin();
            sensor.ResetMax();
        }

        device.Update();
    }

    private static float? FreshValue(ISensor sensor)
    {
        return sensor.Value is { } value &&
               sensor.Min == value && sensor.Max == value
            ? value
            : null;
    }

    private static bool Add(List<HardwareSensorReading> readings, HardwareSensorReading sensor)
    {
        if (readings.Count >= SensorSnapshotValidation.MaximumHardwareSensors ||
            !SensorSnapshotValidation.IsValidHardwareSensor(sensor, sensor.LastReadAt)) return false;
        readings.Add(sensor);
        return true;
    }
}