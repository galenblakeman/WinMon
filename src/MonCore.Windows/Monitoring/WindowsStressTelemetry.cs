using System.ComponentModel;
using System.Diagnostics;

namespace MonCore.Windows.Monitoring;

/// <summary>Independent CPU and selected-adapter telemetry for the stress-test window.</summary>
public sealed class WindowsStressTelemetry : IDisposable
{
    private readonly WindowsCpuSampler _cpu = new();
    private readonly WindowsGpuSampler _gpu = new();

    public (double? Cpu, double? Gpu, double? GpuTemperature) Read(bool cpu, WindowsGpuDevice? device)
    {
        double? cpuPercent = null;
        if (cpu)
        {
            try { cpuPercent = _cpu.Sample().TotalCpuPercent; }
            catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
            {
                Trace.TraceWarning("Stress test CPU sampling unavailable: {0}", ex.Message);
                _cpu.Reset();
            }
        }

        var gpu = device is null ? default : _gpu.ReadStressMetrics(device.Adapter);
        return (cpuPercent, gpu.Percent, gpu.Temperature);
    }

    public void Dispose()
    {
        _gpu.Dispose();
        _cpu.Dispose();
    }
}
