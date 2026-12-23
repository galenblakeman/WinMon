using System.ComponentModel;
using System.Diagnostics;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Collects local machine trends without enumerating processes, services, or connections.</summary>
public sealed class WindowsResourceTrendSampler : IDisposable
{
    private readonly WindowsCpuSampler _cpu = new(new WindowsCpuSnapshotProvider(false));
    private readonly WindowsResourceSampler _resources = new();
    private long _previous;

    /// <summary>Reads one trend sample; sensor-service readings are passed in because the service is optional.</summary>
    public MonitorSample Sample(CpuTemperatureReading? cpuTemperature = null,
        IReadOnlyList<HardwareFanReading>? hardwareFans = null, string? secondaryDrive = null)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = _previous == 0 ? 0 : Stopwatch.GetElapsedTime(_previous, now).TotalSeconds;
        _previous = now;
        var gap = elapsed is <= 0 or > 5;
        MonitorSample sample;
        try
        {
            sample = _cpu.Sample();
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
        {
            _cpu.Reset();
            sample = new MonitorSample(DateTimeOffset.UtcNow, null, [], 0);
        }

        return _resources.Sample(sample with
        {
            IsGap = gap,
            ResourceOnly = true,
            MonotonicTimestamp = now,
            IntervalSeconds = gap ? 0 : elapsed
        }, secondaryDrive: secondaryDrive, cpuTemperature: cpuTemperature, hardwareFans: hardwareFans, includeDiskTemperatures: true,
            includeGpuDeviceIdentity: true, trendsOnly: true);
    }

    public void Dispose()
    {
        _resources.Dispose();
        _cpu.Dispose();
    }
}
