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
    private readonly BoundedObservation<ServiceCatalog> _services;
    private readonly ServiceTree _serviceTree = new();
    private readonly BoundedObservation<NetworkConnectionsFrame> _connections;
    private NetworkProbeSampler? _networkProbes;

    public WindowsFrameSource() : this(new WindowsServices.Reader().Read, new WindowsConnections.Reader().Capture)
    {
    }

    internal WindowsFrameSource(Func<ServiceCatalog> readServices, Func<NetworkConnectionsFrame> readConnections)
    {
        _services = new BoundedObservation<ServiceCatalog>(readServices);
        _connections = new BoundedObservation<NetworkConnectionsFrame>(readConnections);
    }

    /// <summary>Prepare the native performance counter provider before the first capture.</summary>
    /// <remarks>Call on a background thread. Each sampler opens and owns its own query.</remarks>
    public static void WarmUpMemoryCounters()
    {
        MemoryPressureCounter.WarmUpNativeCounters();
    }

    /// <summary>Read one volume's response time and mapped physical disk temperature without changing the frame sampler.</summary>
    public static Task<(double? LatencyMilliseconds, DateTimeOffset? LatencyUtc, double? TemperatureCelsius)>
        ReadVolumeHealthAsync(string volume, CancellationToken token = default)
    {
        return WindowsResourceSampler.ReadVolumeHealthAsync(volume, token);
    }

    public CapturedFrame Capture(SamplingOptions options)
    {
        var ignored = default(CollectorPerformanceObservation);
        return CaptureCore(options, ref ignored, false);
    }

    CapturedFrame IPerformanceFrameSource.Capture(SamplingOptions options,
        ref CollectorPerformanceObservation performance)
    {
        return CaptureCore(options, ref performance, true);
    }

    private CapturedFrame CaptureCore(SamplingOptions options, ref CollectorPerformanceObservation performance,
        bool timed)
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
        var catalog = ReadServiceCatalog(timed, ref serviceEnumerationTicks, ref serviceEnumerationOutcome);
        var sample = ReadCpu(timed, ref cpuTicks, ref cpuOutcome, out var error);

        try
        {
            resourcesStartedAt = timed ? Stopwatch.GetTimestamp() : 0;
            var full = _resources.Sample(sample, options.PrimaryDrive, options.SecondaryDrive,
                options.NetworkInterfaceId, options.CpuTemperature, options.HardwareFans,
                options.IncludeDiskTemperatures,
                options.GpuDeviceId, options.IncludeGpuDeviceIdentity);
            if (options.NetworkProbeTargets.Count > 0 || _networkProbes is not null)
            {
                _networkProbes ??= new NetworkProbeSampler(TimeProvider.System, NetworkProbeSampler.ProbeAsync);
                if (_networkProbes.Capture(options.NetworkProbeTargets) is { } reading)
                    full = full with { Resources = full.Resources with { NetworkProbe = reading } };
            }

            if (timed)
            {
                resourceTicks = Stopwatch.GetTimestamp() - resourcesStartedAt;
                resourceOutcome = CollectorStageOutcome.Available;
            }

            var connections = ReadConnections(timed, ref connectionsTicks, ref connectionsOutcome);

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

    private ServiceCatalog? ReadServiceCatalog(bool timed, ref long ticks, ref CollectorStageOutcome outcome)
    {
        var started = 0L;
        try
        {
            started = timed ? Stopwatch.GetTimestamp() : 0;
            var catalog = _services.Read();
            if (timed) ticks = Stopwatch.GetTimestamp() - started;
            if (timed) outcome = catalog is null ? CollectorStageOutcome.Unavailable : CollectorStageOutcome.Available;
            return catalog;
        }
        // Service history is optional and must not discard the CPU/resource frame on failure.
        catch (Exception ex)
        {
            if (timed) ticks = Stopwatch.GetTimestamp() - started;
            if (timed) outcome = CollectorStageOutcome.Unavailable;
            Trace.TraceWarning("Service enumeration unavailable: {0}", ex.Message);
            return null;
        }
    }

    private MonitorSample ReadCpu(bool timed, ref long ticks, ref CollectorStageOutcome outcome,
        out SamplingError? error)
    {
        error = null;
        var started = 0L;
        try
        {
            started = timed ? Stopwatch.GetTimestamp() : 0;
            var sample = _cpu.Sample();
            if (timed) ticks = Stopwatch.GetTimestamp() - started;
            if (timed) outcome = CollectorStageOutcome.Available;
            return sample;
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
        {
            if (timed) ticks = Stopwatch.GetTimestamp() - started;
            if (timed) outcome = CollectorStageOutcome.Unavailable;
            _cpu.Reset();
            error = ex is PlatformNotSupportedException ? SamplingError.CpuUnsupported : SamplingError.CpuUnavailable;
            Trace.TraceWarning("CPU sampling unavailable: {0}", ex.Message);
            return new MonitorSample(DateTimeOffset.Now, null, [], 0, false, Stopwatch.GetTimestamp());
        }
    }

    private NetworkConnectionsFrame? ReadConnections(bool timed, ref long ticks, ref CollectorStageOutcome outcome)
    {
        var started = 0L;
        try
        {
            started = timed ? Stopwatch.GetTimestamp() : 0;
            var connections = _connections.Read();
            if (timed)
            {
                ticks = Stopwatch.GetTimestamp() - started;
                outcome = connections is null ? CollectorStageOutcome.Unavailable : CollectorStageOutcome.Available;
            }

            return connections;
        }
        // Endpoint history is optional: an unexpected IP Helper failure must not discard the resource sample.
        catch (Exception ex)
        {
            if (timed)
            {
                ticks = Stopwatch.GetTimestamp() - started;
                outcome = CollectorStageOutcome.Unavailable;
            }

            Trace.TraceWarning("Connection enumeration unavailable: {0}", ex.Message);
            return null;
        }
    }

    public void Reset()
    {
        _cpu.Reset();
        _resources.Reset();
    }

    public void Dispose()
    {
        _services.Dispose();
        _connections.Dispose();
        _networkProbes?.Dispose();
        _resources.Dispose();
        _cpu.Dispose();
    }
}
