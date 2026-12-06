using MonCore.Monitoring;
using NUnit.Framework;
namespace MonCore.Tests;
public sealed class DiskTemperatureIdentityTests
{
    [Test]
    public void PhysicalIdentityAndGenerationBreakContinuityAndRoundTrip()
    {
        var reading = new DiskTemperatureReading(Guid.NewGuid(), "gpt:test", "nvme/10/20/composite", "NVMe SMART", 31.85);
        var sample = new ResourceSample { DiskName = "disk0 · SSD", DiskTemperature = reading, DiskTemperatureCelsius = reading.Celsius };
        Assert.That(ThermalHistory.From(sample).Valid(), Is.True);
        var archive = new ResourceTrendArchive();
        archive.Add(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 10, [], 0, MonotonicTimestamp: System.Diagnostics.Stopwatch.Frequency) { IntervalSeconds = 1, Resources = sample });
        var trend = archive.Snapshot(DateTimeOffset.UnixEpoch.AddSeconds(2)).Buckets.Single().Values[ResourceTrendMetric.PrimaryDiskTemperature];
        Assert.That(trend.DeviceLabel, Is.EqualTo(sample.DiskName));
        Assert.That(trend.DeviceId, Does.Contain(reading.DeviceId));
        Assert.That(ThermalHistory.From(sample).Apply(new()).DiskTemperature, Is.EqualTo(reading));
        var replacement = sample with { DiskTemperature = reading with { DeviceId = "gpt:replacement" } };
        Assert.That(ThermalMetrics.Identity(CaptureMetric.PrimaryDiskTemperature, replacement), Is.Not.EqualTo(ThermalMetrics.Identity(CaptureMetric.PrimaryDiskTemperature, sample)));
        Assert.That(ThermalHistory.From(sample with { DiskTemperatureCelsius = 55 }).Valid(), Is.False);
        Assert.That(ThermalHistory.From(sample with { DiskTemperature = reading with { Generation = Guid.Empty } }).Valid(), Is.False);
        Assert.That(ThermalMetrics.Identity(CaptureMetric.PrimaryDiskTemperature, new ResourceSample { DiskName = "legacy" }), Is.EqualTo("legacy"));
    }
}
