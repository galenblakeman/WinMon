using System.Globalization;
using WinMon.Preferences;

namespace WinMon.Stress;

internal static class StressLimits
{
    internal static bool TryParse(string text, TemperatureUnit unit, CultureInfo culture, out double celsius)
    {
        if (!double.TryParse(text, NumberStyles.Float, culture, out celsius)) return false;
        if (unit == TemperatureUnit.Fahrenheit) celsius = (celsius - 32) * 5 / 9;
        return celsius is >= 0 and <= 150;
    }

    internal static StressOutcome? Check(double? cpuLimit, double? gpuLimit, double? cpu, double? gpu)
    {
        if (cpu >= cpuLimit || gpu >= gpuLimit) return StressOutcome.TemperatureLimit;
        if ((cpuLimit is not null && cpu is null) || (gpuLimit is not null && gpu is null))
            return StressOutcome.SensorLost;
        return null;
    }
}
