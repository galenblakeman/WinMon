using System.Diagnostics;
using System.Globalization;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Stress;

namespace WinMon.Tests;

[TestFixture]
public sealed class StressLimitsTests
{
    [Test]
    public async Task WatchdogCancelsWhenTelemetryStopsWithoutADispatcher()
    {
        using var run = new CancellationTokenSource();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = run.Token.Register(() => cancelled.TrySetResult());
        var sample = Stopwatch.GetTimestamp() - (long)(3.75 * Stopwatch.Frequency);
        using var safety = new StressSafety(run, 85, null, sample);

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(safety.Reason, Is.EqualTo(StressOutcome.SensorLost));
    }

    [Test]
    public void BackgroundSampleAtTheTemperatureLimitCancelsTheRun()
    {
        using var run = new CancellationTokenSource();
        using var safety = new StressSafety(run, 85, null, Stopwatch.GetTimestamp());

        safety.Observe(Stopwatch.GetTimestamp(), 85, null);

        Assert.Multiple(() =>
        {
            Assert.That(run.IsCancellationRequested, Is.True);
            Assert.That(safety.Reason, Is.EqualTo(StressOutcome.TemperatureLimit));
            Assert.That(safety.StopTemperatures.Cpu, Is.EqualTo(85));
        });
    }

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
        Assert.That(StressLimits.TryParse(text, TemperatureUnit.Celsius, CultureInfo.InvariantCulture, out _),
            Is.False);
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