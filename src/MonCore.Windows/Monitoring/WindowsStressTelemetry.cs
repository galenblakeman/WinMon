using System.ComponentModel;
using System.Diagnostics;

namespace MonCore.Windows.Monitoring;

/// <summary>Independent CPU and selected-adapter telemetry for the stress-test window.</summary>
public sealed class WindowsStressTelemetry : IDisposable
{
    private readonly WindowsCpuSampler _cpu = new(new WindowsCpuSnapshotProvider(includeProcesses: false));
    private readonly WindowsGpuSampler _gpu = new();

    public (double? Cpu, double? Gpu, double? GpuTemperature, double? WorkerGpu,
        IReadOnlyList<double?>? Processors) Read(
        bool cpu, WindowsGpuDevice? device, int? worker)
    {
        double? cpuPercent = null;
        IReadOnlyList<double?>? processors = null;
        if (cpu)
        {
            try
            {
                var sample = _cpu.Sample();
                cpuPercent = sample.TotalCpuPercent;
                processors = sample.LogicalProcessorPercents;
            }
            catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
            {
                Trace.TraceWarning("Stress test CPU sampling unavailable: {0}", ex.Message);
                _cpu.Reset();
            }
        }

        var gpu = device is null ? default : _gpu.ReadStressMetrics(device.Adapter, worker);
        return (cpuPercent, gpu.Percent, gpu.Temperature, gpu.WorkerPercent, processors);
    }

    public void Dispose()
    {
        _gpu.Dispose();
        _cpu.Dispose();
    }
}
