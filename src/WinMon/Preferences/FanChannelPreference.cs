using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Preferences;

/// <summary>A selected RPM channel. A null source identifies a hardware-qualified motherboard channel.</summary>
public sealed record FanChannelPreference(string? Source, string SensorId, string Name)
{
    internal bool IsValid => ValidText(SensorId) && ValidText(Name) && (Source is null || ValidText(Source));

    internal bool Matches(string? source, string? sensorId) =>
        string.Equals(Source, source, StringComparison.OrdinalIgnoreCase) && SensorId == sensorId;

    internal double? FindRpm(IReadOnlyList<HardwareFanReading> fans, IReadOnlyList<HardwareSensorReading> sensors)
    {
        double? rpm = null;
        if (Source is null)
        {
            foreach (var fan in fans)
            {
                if (!Matches(null, fan.SensorId)) continue;
                if (rpm.HasValue) return null;
                rpm = fan.Rpm;
            }
        }
        else
        {
            foreach (var sensor in sensors)
            {
                if (sensor.Kind != HardwareSensorKind.GpuFan || !Matches(sensor.Target, sensor.SensorId)) continue;
                if (rpm.HasValue) return null;
                rpm = sensor.Value;
            }
        }
        return rpm;
    }

    internal static bool ValidText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && !value.Any(char.IsControl);
}
