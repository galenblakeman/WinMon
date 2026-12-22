using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed class PreparedGaugeDetails : IDisposable
{
    private readonly TestMainWindow _ui = new();
    private readonly MainWindow _window;

    public PreparedGaugeDetails(string mode)
    {
        _window = _ui.Window;
        var preferences = new MonitorPreferences { PrimaryDrive = "C:", SecondaryDrive = "D:" };
        var resources = new ResourceSample
        {
            ProcessCount = 231, ThreadCount = 900, CpuKernelPercent = 2.8,
            CommittedBytes = 3_000, CommitLimitBytes = 4_000, CachedBytes = 200, PagingReadsPerSecond = 3.5,
            DiskName = "C:", DiskResponseSeconds = .012, DiskQueueLength = 2, DiskFreeBytes = 1_099_511_627_776,
            SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = .025, SecondaryDiskFreeBytes = 100,
            NetworkName = "Fixture Ethernet", LinkBitsPerSecond = 1_000_000_000, ReceivedBytesSinceStart = 240,
            GpuId = "gpu/0", GpuDeviceInstanceId = "fixture/gpu", GpuMemoryUsedBytes = 64, GpuMemoryTotalBytes = 256,
            GpuSharedMemoryUsedBytes = 20, GpuEngine = "3D",
            GpuThermals = [new("gpu/0", "Fixture GPU", 61, 900, null, null, null)],
            HardwareFans =
            [
                new("CPU", 1240, true), new("Pump", 870, false) { SensorId = "board/pump" },
                new("Radiator", 0, false) { SensorId = "board/radiator" }
            ]
        };

        if (mode is "auto-fans" or "board-fans" or "gpu-channel")
        {
            preferences = preferences with { CpuTemperatureMonitoringEnabled = true };
            _window.CpuPackageWattsForFixture = 74;
        }

        if (mode is "board-fans" or "gpu-channel")
        {
            var gpu = mode == "board-fans"
                ? new FanChannelPreference(null, "board/radiator", "Radiator")
                : new FanChannelPreference("gpu/0", "gpu/fan", "GPU sensor");
            preferences = preferences with
            {
                CpuFanChannel = new(null, "board/pump", "Pump"),
                GpuFanChannels = new Dictionary<string, FanChannelPreference> { ["fixture/gpu"] = gpu }
            };
            _window.HardwareSensorsForFixture =
            [
                new(HardwareSensorKind.GpuFan, "gpu/0", "GPU sensor", 510, 1)
                    { SensorId = "gpu/fan" }
            ];
        }

        if (mode == "mismatched")
            resources = resources with
            {
                DiskName = "E:", SecondaryDiskName = "F:", CommitLimitBytes = 0,
                LinkBitsPerSecond = 0, NetworkName = ""
            };

        _window.Preferences = preferences;
        _window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch, 25, [], 0) { Resources = resources });
        if (mode != "collapsed") Strip.DetailsHeight = GaugeDetailsStrip.ExpandedHeight;
    }

    internal GaugeDetailsStrip Strip => _window.FullGaugeDetails;
    internal MainWindow Window => _window;

    public void Run()
    {
        _window.RefreshVisiblePresentation();
    }

    public void Dispose()
    {
        _ui.Dispose();
    }
}