using System.Globalization;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Stress;

namespace WinMon.Tests;

[TestFixture]
public sealed class StressLimitsTests
{
    [TestCase("32", TemperatureUnit.Fahrenheit, "en-US", 0)]
    [TestCase("176", TemperatureUnit.Fahrenheit, "en-US", 80)]
    [TestCase("302", TemperatureUnit.Fahrenheit, "en-US", 150)]
    [TestCase("84,5", TemperatureUnit.Celsius, "de-DE", 84.5)]
    public void TemperatureLimitUsesTheDisplayUnitAndCulture(string text, TemperatureUnit unit, string culture,
        double expected)
    {
        Assert.That(StressLimits.TryParse(text, unit, CultureInfo.GetCultureInfo(culture), out var parsed), Is.True);
        Assert.That(parsed, Is.EqualTo(expected));
    }

    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("-1")]
    [TestCase("151")]
    public void InvalidTemperatureLimitIsRejected(string text)
    {
        Assert.That(StressLimits.TryParse(text, TemperatureUnit.Celsius, CultureInfo.InvariantCulture, out _), Is.False);
    }

    [TestCase(80d, null, 80d, null, "TemperatureLimit")]
    [TestCase(null, 80d, null, 85d, "TemperatureLimit")]
    [TestCase(80d, null, null, 85d, "SensorLost")]
    [TestCase(null, 80d, 40d, null, "SensorLost")]
    [TestCase(null, null, null, null, null)]
    [TestCase(80d, 80d, 79d, 79d, null)]
    public void OnlyEnabledLimitsControlTheRun(double? cpuLimit, double? gpuLimit, double? cpu, double? gpu,
        string? outcome)
    {
        Assert.That(StressLimits.Check(cpuLimit, gpuLimit, cpu, gpu)?.ToString(), Is.EqualTo(outcome));
    }
}
