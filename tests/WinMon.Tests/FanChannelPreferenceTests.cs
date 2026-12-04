using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Preferences;

namespace WinMon.Tests;

[TestFixture]
public sealed class FanChannelPreferenceTests
{
    [Test]
    public void AdapterLookupRejectsAmbiguousCounterIdentity()
    {
        var device = new WindowsGpuDevice("gpu-a", "GPU A", "adapter-a");
        Assert.Multiple(() =>
        {
            Assert.That(WindowsGpuDevices.FindByAdapter([device], "ADAPTER-A"), Is.EqualTo(device));
            Assert.That(WindowsGpuDevices.FindByAdapter([device, device with { Id = "gpu-b" }], "adapter-a"), Is.Null);
            Assert.That(WindowsGpuDevices.FindByAdapter([device], "adapter-b"), Is.Null);
        });
    }

    [Test]
    public void GpuChannelUsesSourceHardwareAndPreservesZeroRpm()
    {
        var selection = new FanChannelPreference("gpu-b", "/gpu/fan/1", "Fan 1");
        var other = new HardwareSensorReading(HardwareSensorKind.GpuFan, "gpu-a", "Fan 1", 1500, 1)
            { SensorId = "/gpu/fan/1" };
        var chosen = other with { Target = "GPU-B", Value = 0 };

        Assert.Multiple(() =>
        {
            Assert.That(selection.FindRpm([], [other, chosen]), Is.Zero);
            Assert.That(selection.FindRpm([], [other]), Is.Null);
            Assert.That(selection.FindRpm([], [chosen, chosen]), Is.Null);
        });
    }

    [Test]
    public async Task SharedMotherboardChannelSurvivesPreferenceReload()
    {
        var folder = Path.Combine(Path.GetTempPath(), "WinMon.FanPreferences." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new PreferenceStore(Path.Combine(folder, "settings.json"));
            var pump = new FanChannelPreference(null, "/board/fan/2", "Pump");
            var radiator = new FanChannelPreference(null, "/board/fan/3", "Radiator");
            await store.SaveAsync(new MonitorPreferences
            {
                CpuFanChannel = pump,
                GpuFanChannels = new Dictionary<string, FanChannelPreference> { ["gpu-a"] = pump, ["gpu-b"] = radiator }
            });
            var saved = await store.LoadAsync();
            var fans = new HardwareFanReading[]
            {
                new("Pump", 1300, false) { SensorId = "/board/fan/2" },
                new("Radiator", 800, false) { SensorId = "/board/fan/3" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(saved.CpuFanChannel?.FindRpm(fans, []), Is.EqualTo(1300));
                Assert.That(saved.GpuFanChannels["GPU-A"].FindRpm(fans, []), Is.EqualTo(1300));
                Assert.That(saved.GpuFanChannels["GPU-B"].FindRpm(fans, []), Is.EqualTo(800));
                Assert.That(saved.GpuFanChannels["GPU-A"].FindRpm([fans[1]], []), Is.Null);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}