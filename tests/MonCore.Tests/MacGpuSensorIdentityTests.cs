using MonCore.Monitoring;
using NUnit.Framework;
namespace MonCore.Tests;
public sealed class MacGpuSensorIdentityTests
{
    [Test]
    public void SensorGenerationBreaksIdentityAndMetadataSurvivesHistoricalProjection()
    {
        var gpu = new GpuThermalReading("adapter", "GPU sensors average", 52, null, null, null, null)
        { SensorGeneration = Guid.NewGuid(), SensorId = "Tg0f+Tg0j", Source = "AppleSMC" };
        var a = new ResourceSample { GpuId = "adapter", GpuThermals = [gpu] };
        var b = a with { GpuThermals = [gpu with { SensorGeneration = Guid.NewGuid() }] };
        Assert.That(ThermalMetrics.Identity(CaptureMetric.GpuTemperature, a), Is.Not.EqualTo(ThermalMetrics.Identity(CaptureMetric.GpuTemperature, b)));
        Assert.That(ThermalHistory.From(a).Apply(new()).GpuThermals.Single(), Is.EqualTo(gpu));
        Assert.That(ThermalHistory.From(a).Valid(), Is.True);
        Assert.That(ThermalHistory.From(a with { GpuThermals = [gpu with { SensorGeneration = Guid.Empty }] }).Valid(), Is.False);
        Assert.That(ThermalMetrics.Identity(CaptureMetric.GpuTemperature, new ResourceSample { GpuId = "legacy" }), Is.EqualTo("legacy"));
    }
}
