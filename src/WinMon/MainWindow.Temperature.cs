using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    private readonly record struct TemperaturePeak(double Value, MonitorSample Sample);

    private TimeSpan? CpuPerformanceLimitDuration(MonitorSample? latest)
    {
        return CpuPerformanceLimited(Session.History.Samples, latest, out var duration) ? duration : null;
    }

    internal static bool CpuPerformanceLimited(IReadOnlyList<MonitorSample> samples, MonitorSample? latest,
        out TimeSpan duration)
    {
        duration = default;
        if (latest?.Resources.CpuPerformanceLimitPercent is not (>= 0 and < 100) || latest.IsGap)
            return false;
        var first = latest;
        var newer = latest;
        var count = 0;
        for (var i = samples.Count - 1; i >= 0; i--)
        {
            var sample = samples[i];
            if (sample.IsGap || sample.Resources.CpuPerformanceLimitPercent is not (>= 0 and < 100) ||
                (count > 0 && ProcessRanking.SecondsBetween(sample, newer) is not (> 0 and <= 5))) break;
            first = sample;
            newer = sample;
            count++;
        }

        if (count < 2) return false;
        duration = TimeSpan.FromSeconds(ProcessRanking.SecondsBetween(first, latest));
        return true;
    }

    private TemperaturePeak? ThermalZonePeak(MonitorSample latest, string name) =>
        TemperaturePeakOver(latest, resource => resource.ThermalZones.FirstOrDefault(item => item.Name == name)?.Celsius);

    private TemperaturePeak? GpuThermalPeak(MonitorSample latest, string adapterId) =>
        TemperaturePeakOver(latest, resource =>
            resource.GpuThermals.FirstOrDefault(item => item.AdapterId == adapterId)?.TemperatureCelsius);

    private TemperaturePeak? CpuTemperaturePeak(MonitorSample latest, CpuTemperatureReading temperature) =>
        TemperaturePeakOver(latest, resource => resource.CpuTemperature is { } reading &&
            reading.Generation == temperature.Generation && reading.HardwareId == temperature.HardwareId &&
            reading.SensorId == temperature.SensorId ? reading.Celsius : null);

    private TemperaturePeak? TemperaturePeakOver(MonitorSample latest, Func<ResourceSample, double?> read)
    {
        TemperaturePeak? peak = null;
        foreach (var sample in NewestFirst(Session.History.Samples))
        {
            if (!InTemperatureWindow(sample, latest) || sample.IsGap) break;
            if (read(sample.Resources) is { } value && (peak is null || value > peak.Value.Value))
                peak = new TemperaturePeak(value, sample);
        }

        return peak;
    }

    private string TemperaturePeakText(TemperaturePeak peak) =>
        Strings.Format(Strings.TemperaturePeakAt,
            GaugeReadoutText.Temperature(peak.Value, _preferences.TemperatureUnit),
            peak.Sample.Timestamp.ToLocalTime());

    private static bool InTemperatureWindow(MonitorSample sample, MonitorSample latest)
    {
        return ProcessRanking.SecondsBetween(sample, latest) is var age && age >= 0 && age <= 600;
    }
}