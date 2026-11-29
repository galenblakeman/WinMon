using System.ComponentModel;
using System.Diagnostics;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Captures processes, resources and services from Windows, keeping what remains readable.</summary>
public sealed class WindowsFrameSource : IFrameSource
{
    public CollectorCapabilities Capabilities => new(
        SystemMetricCapabilities.Cpu | SystemMetricCapabilities.Memory | SystemMetricCapabilities.Disk |
        SystemMetricCapabilities.Network | SystemMetricCapabilities.Gpu | SystemMetricCapabilities.Services |
        (_resources.HasTemperature ? SystemMetricCapabilities.Temperature : SystemMetricCapabilities.None),
        ProcessMetricCapabilities.Cpu | ProcessMetricCapabilities.ResidentMemory |
        ProcessMetricCapabilities.PrivateMemory | ProcessMetricCapabilities.Io | ProcessMetricCapabilities.Gpu |
        ProcessMetricCapabilities.Threads | ProcessMetricCapabilities.Handles |
        ProcessMetricCapabilities.ExecutablePath | ProcessMetricCapabilities.AppWindow,
        ProcessActionCapabilities.Terminate | ProcessActionCapabilities.ChangePriority |
        ProcessActionCapabilities.CreateDump | ProcessActionCapabilities.ControlServices);

    private readonly WindowsCpuSampler _cpu = new();
    private readonly WindowsResourceSampler _resources = new();
    private readonly WindowsServices.Reader _services = new();
    private readonly ServiceTree _serviceTree = new();
    private readonly WindowsConnections.Reader _connections = new();

    /// <summary>Prepare the native performance counter provider before the first capture.</summary>
    /// <remarks>Call on a background thread. Each sampler opens and owns its own query.</remarks>
    public static void WarmUpMemoryCounters() => MemoryPressureCounter.WarmUpNativeCounters();

    /// <summary>Read one volume's response time and mapped physical disk temperature without changing the frame sampler.</summary>
    public static Task<(double? LatencyMilliseconds, DateTimeOffset? LatencyUtc, double? TemperatureCelsius)>
        ReadVolumeHealthAsync(string volume, CancellationToken token = default) =>
        WindowsResourceSampler.ReadVolumeHealthAsync(volume, token);

    public CapturedFrame Capture(SamplingOptions options)
    {
        ServiceCatalog? catalog = null;
        try
        {
            catalog = _services.Read();
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Service enumeration unavailable: {0}", ex.Message);
        }

        MonitorSample sample;
        SamplingError? error = null;
        try
        {
            sample = _cpu.Sample();
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
        {
            _cpu.Reset();
            error = ex is PlatformNotSupportedException ? SamplingError.CpuUnsupported : SamplingError.CpuUnavailable;
            Trace.TraceWarning("CPU sampling unavailable: {0}", ex.Message);
            sample = new MonitorSample(DateTimeOffset.Now, null, [], 0, false, Stopwatch.GetTimestamp());
        }

        var full = _resources.Sample(sample, options.PrimaryDrive, options.SecondaryDrive,
            options.NetworkInterfaceId, options.CpuTemperature, options.HardwareFans, options.IncludeDiskTemperatures,
            options.GpuDeviceId, options.IncludeGpuDeviceIdentity);
        NetworkConnectionsFrame? connections = null;
        try
        {
            connections = _connections.Capture();
        }
        // Endpoint history is optional: an unexpected IP Helper failure must not discard the resource sample.
        catch (Exception ex)
        {
            Trace.TraceWarning("Connection enumeration unavailable: {0}", ex.Message);
        }

        return new CapturedFrame(full, _serviceTree.Capture(full, catalog), error) { Connections = connections };
    }

    public void Reset()
    {
        _cpu.Reset();
        _resources.Reset();
    }

    public void Dispose()
    {
        _resources.Dispose();
        _cpu.Dispose();
    }
}
