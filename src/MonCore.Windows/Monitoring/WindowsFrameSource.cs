using System.ComponentModel;
using System.Diagnostics;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Captures processes, resources and services from Windows, keeping what remains readable.</summary>
public sealed class WindowsFrameSource : IFrameSource, IPerformanceFrameSource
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
        var ignored = default(CollectorPerformanceObservation);
        return CaptureCore(options, ref ignored, timed: false);
    }

    CapturedFrame IPerformanceFrameSource.Capture(SamplingOptions options, ref CollectorPerformanceObservation performance)
    {
        return CaptureCore(options, ref performance, timed: true);
    }

    private CapturedFrame CaptureCore(SamplingOptions options, ref CollectorPerformanceObservation performance, bool timed)
    {
        var serviceEnumerationTicks = 0L;
        var serviceEnumerationOutcome = CollectorStageOutcome.NotMeasured;
        var cpuTicks = 0L;
        var cpuOutcome = CollectorStageOutcome.NotMeasured;
        var resourceTicks = 0L;
        var resourceOutcome = CollectorStageOutcome.NotMeasured;
        var connectionsTicks = 0L;
        var connectionsOutcome = CollectorStageOutcome.NotMeasured;
        var serviceTreeTicks = 0L;
        var serviceTreeOutcome = CollectorStageOutcome.NotMeasured;
        var resourcesStartedAt = 0L;
        var serviceTreeStartedAt = 0L;
        ServiceCatalog? catalog = null;
        var serviceEnumerationStartedAt = 0L;
        try
        {
            serviceEnumerationStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
            catalog = _services.Read();
            if (timed) serviceEnumerationTicks = Stopwatch.GetTimestamp() - serviceEnumerationStartedAt;
            if (timed) serviceEnumerationOutcome = CollectorStageOutcome.Available;
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            if (timed) serviceEnumerationTicks = Stopwatch.GetTimestamp() - serviceEnumerationStartedAt;
            if (timed) serviceEnumerationOutcome = CollectorStageOutcome.Unavailable;
            Trace.TraceWarning("Service enumeration unavailable: {0}", ex.Message);
        }

        MonitorSample sample;
        SamplingError? error = null;
        var cpuStartedAt = 0L;
        try
        {
            cpuStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
            sample = _cpu.Sample();
            if (timed) cpuTicks = Stopwatch.GetTimestamp() - cpuStartedAt;
            if (timed) cpuOutcome = CollectorStageOutcome.Available;
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
        {
            if (timed) cpuTicks = Stopwatch.GetTimestamp() - cpuStartedAt;
            if (timed) cpuOutcome = CollectorStageOutcome.Unavailable;
            _cpu.Reset();
            error = ex is PlatformNotSupportedException ? SamplingError.CpuUnsupported : SamplingError.CpuUnavailable;
            Trace.TraceWarning("CPU sampling unavailable: {0}", ex.Message);
            sample = new MonitorSample(DateTimeOffset.Now, null, [], 0, false, Stopwatch.GetTimestamp());
        }

        try
        {
            resourcesStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
            var full = _resources.Sample(sample, options.PrimaryDrive, options.SecondaryDrive,
                options.NetworkInterfaceId, options.CpuTemperature, options.HardwareFans, options.IncludeDiskTemperatures,
                options.GpuDeviceId, options.IncludeGpuDeviceIdentity);
            if (timed)
            {
                resourceTicks = Stopwatch.GetTimestamp() - resourcesStartedAt;
                resourceOutcome = CollectorStageOutcome.Available;
            }
            NetworkConnectionsFrame? connections = null;
            var connectionsStartedAt = 0L;
            try
            {
                connectionsStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
                connections = _connections.Capture();
                if (timed)
                {
                    connectionsTicks = Stopwatch.GetTimestamp() - connectionsStartedAt;
                    connectionsOutcome = CollectorStageOutcome.Available;
                }
            }
            // Endpoint history is optional: an unexpected IP Helper failure must not discard the resource sample.
            catch (Exception ex)
            {
                if (timed)
                {
                    connectionsTicks = Stopwatch.GetTimestamp() - connectionsStartedAt;
                    connectionsOutcome = CollectorStageOutcome.Unavailable;
                }
                Trace.TraceWarning("Connection enumeration unavailable: {0}", ex.Message);
            }

            serviceTreeStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
            var services = _serviceTree.Capture(full, catalog);
            if (timed)
            {
                serviceTreeTicks = Stopwatch.GetTimestamp() - serviceTreeStartedAt;
                serviceTreeOutcome = CollectorStageOutcome.Available;
            }
            return new CapturedFrame(full, services, error) { Connections = connections };
        }
        finally
        {
            if (timed)
            {
                if (resourcesStartedAt != 0 && resourceOutcome == CollectorStageOutcome.NotMeasured)
                {
                    resourceTicks = Stopwatch.GetTimestamp() - resourcesStartedAt;
                    resourceOutcome = CollectorStageOutcome.Unavailable;
                }
                if (serviceTreeStartedAt != 0 && serviceTreeOutcome == CollectorStageOutcome.NotMeasured)
                {
                    serviceTreeTicks = Stopwatch.GetTimestamp() - serviceTreeStartedAt;
                    serviceTreeOutcome = CollectorStageOutcome.Unavailable;
                }
                performance = new CollectorPerformanceObservation(serviceEnumerationTicks, serviceEnumerationOutcome,
                    cpuTicks, cpuOutcome, resourceTicks, resourceOutcome, connectionsTicks, connectionsOutcome,
                    serviceTreeTicks, serviceTreeOutcome);
            }
        }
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
