using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

public sealed class FlightRecorderTrendValueTests
{
    [Test]
    public void DiskLatencyTrendsUseTheMatchingVolumeReading()
    {
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 1, [], 0)
        {
            Resources = new ResourceSample
            {
                DiskName = "C:", DiskResponseSeconds = 0.025,
                SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = 0.05
            }
        };
        Assert.Multiple(() =>
        {
            Assert.That(FlightRecorderWindow.TrendSampleValue(sample, ResourceTrendMetric.PrimaryDiskLatency),
                Is.EqualTo(25));
            Assert.That(FlightRecorderWindow.TrendSampleValue(sample, ResourceTrendMetric.SecondaryDiskLatency),
                Is.EqualTo(50));
        });
    }
}
