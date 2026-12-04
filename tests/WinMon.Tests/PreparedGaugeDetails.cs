using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed class PreparedGaugeDetails : IDisposable
{
    private static readonly string[] Cases =
        ["collapsed", "basic", "mismatched", "auto-fans", "board-fans", "gpu-channel"];

    private readonly Application _application;
    private readonly List<object> _addedResources = [];
    private readonly MainWindow _window;

    public PreparedGaugeDetails(string mode)
    {
        _application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            AddResource(key, new Style());
        AddResource("TitleBarButtonText", new DataTemplate());
        AddResource(typeof(Button), new Style(typeof(Button)));

        _window = new MainWindow(true);
        _window.Loaded -= _window.OnLoaded;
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

    public string Fingerprint()
    {
        return JsonSerializer.Serialize(new
        {
            Strip.DetailsHeight,
            Secondary = Strip.SecondaryDisk.Visibility,
            Columns = new[] { Strip.Cpu, Strip.Memory, Strip.Disk, Strip.SecondaryDisk, Strip.Network, Strip.Gpu }
                .Select(control => control.Content as GaugeDetailsStrip.Column)
        });
    }

    public static string LoadedAppPath()
    {
        return typeof(MainWindow).Assembly.Location;
    }

    public static string[] Matrix()
    {
        return Cases.Select(mode =>
        {
            using var fixture = new PreparedGaugeDetails(mode);
            fixture.Run();
            return fixture.Fingerprint();
        }).ToArray();
    }

    public void Dispose()
    {
        foreach (var view in new FrameworkElement[]
                     { _window.UsageView, _window.Processes, _window.ServiceView, _window.ConnectionView })
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        _window.CloseForFixture();
        foreach (var key in _addedResources) _application.Resources.Remove(key);
    }

    private void AddResource(object key, object value)
    {
        if (_application.Resources.Contains(key)) return;
        _application.Resources[key] = value;
        _addedResources.Add(key);
    }
}