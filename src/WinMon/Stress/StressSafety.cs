using System.Diagnostics;

namespace WinMon.Stress;

internal sealed class StressSafety : IDisposable
{
    internal static readonly TimeSpan Freshness = TimeSpan.FromSeconds(4);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _run;
    private readonly double? _cpuLimit, _gpuLimit;
    private readonly Timer _timer;
    private long _lastSample;
    private bool _disposed;
    private StressOutcome? _reason;
    internal (double? Cpu, double? Gpu) StopTemperatures { get; private set; }

    internal StressSafety(CancellationTokenSource run, double? cpuLimit, double? gpuLimit, long lastSample)
    {
        _run = run;
        (_cpuLimit, _gpuLimit, _lastSample) = (cpuLimit, gpuLimit, lastSample);
        _timer = new Timer(_ => CheckFreshness());
        CheckFreshness();
    }

    internal StressOutcome? Reason
    {
        get
        {
            lock (_gate)
            {
                return _reason;
            }
        }
    }

    internal void Observe(long timestamp, double? cpu, double? gpu)
    {
        lock (_gate)
        {
            if (_disposed || _run.IsCancellationRequested) return;
            if (StressLimits.Check(_cpuLimit, _gpuLimit, cpu, gpu) is { } reason)
            {
                StopTemperatures = (cpu, gpu);
                Stop(reason);
                return;
            }

            // A sample that arrives after the previous one expires cannot revive the run.
            if (Stopwatch.GetElapsedTime(_lastSample, timestamp) < Freshness)
                _lastSample = timestamp;
            CheckFreshness();
        }
    }

    private void CheckFreshness()
    {
        lock (_gate)
        {
            if (_disposed || _run.IsCancellationRequested) return;
            var remaining = Freshness - Stopwatch.GetElapsedTime(_lastSample);
            if (remaining <= TimeSpan.Zero) Stop(StressOutcome.SensorLost);
            else _timer.Change(remaining, Timeout.InfiniteTimeSpan);
        }
    }

    private void Stop(StressOutcome reason)
    {
        _reason = reason;
        _run.Cancel();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}