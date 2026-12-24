using System.Runtime.CompilerServices;
using MonCore.Monitoring;

namespace MonCore.Headless;

public sealed record MetricSummary(
    double? Minimum,
    double? Average,
    double? Maximum,
    int ValidSampleCount,
    double ValidSeconds,
    double Coverage,
    string Unit)
{
    public bool Available => ValidSampleCount > 0;
}

public sealed record PerformanceBucket(
    double StartSeconds,
    double DurationSeconds,
    Dictionary<string, MetricSummary> Metrics);

public sealed class PerformanceAggregate(int duration, int interval)
{
    private readonly Dictionary<string, Accumulator> _total = [];

    private readonly Dictionary<string, Accumulator>[] _buckets =
        Enumerable.Range(0, duration / interval).Select(_ => new Dictionary<string, Accumulator>()).ToArray();

    private double _previousEnd;

    public void Add(MonitorSample sample, ProcessUsage? process, double end, bool fresh)
    {
        var start = Math.Max(_previousEnd, Math.Max(0, end - sample.IntervalSeconds));
        _previousEnd = Math.Max(_previousEnd, end);
        var finish = Math.Min(end, duration);
        var valid = fresh && !sample.IsGap && sample.IntervalSeconds is > 0 and <= 5;
        var values = ReadValues(sample, process);
        foreach (var (name, value, unit) in values)
        {
            AddTo(_total, name, valid ? value : null, Math.Max(0, finish - start), unit);
            for (var i = 0; i < _buckets.Length; i++)
            {
                var overlap = Math.Max(0, Math.Min(finish, (i + 1) * interval) - Math.Max(start, i * interval));
                AddTo(_buckets[i], name, valid ? value : null, overlap, unit);
            }
        }
    }

    // Preserve the caller's JIT optimization of the short-lived metric array.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (string Name, double? Value, string Unit)[] ReadValues(MonitorSample sample, ProcessUsage? process)
    {
        var r = sample.Resources;
        return
        [
            ("cpuPercent", sample.TotalCpuPercent, "percentOfMachineCapacity"),
            ("memoryUsedBytes", r.UsedMemoryBytes, "bytes"),
            ("memoryPercent", r.MemoryPercent, "percent"),
            ("gpuPercent", r.GpuPercent, "percentOfBusiestEngine"),
            ("diskActivePercent", r.DiskActivePercent, "percent"),
            ("diskReadBytesPerSecond", r.DiskReadBytesPerSecond, "bytesPerSecond"),
            ("diskWriteBytesPerSecond", r.DiskWriteBytesPerSecond, "bytesPerSecond"),
            ("receiveBytesPerSecond", r.ReceiveBytesPerSecond, "bytesPerSecond"),
            ("sendBytesPerSecond", r.SendBytesPerSecond, "bytesPerSecond"),
            ("processCpuPercent", process?.ObservedCpuPercent, "percentOfMachineCapacity"),
            ("processWorkingSetBytes", process?.WorkingSetBytes, "bytes"),
            ("processPrivateBytes", process?.PrivateBytes, "bytes"),
            ("processIoBytesPerSecond", process?.IoBytesPerSecond, "bytesPerSecond"),
            ("processGpuPercent", process?.GpuPercent, "percentOfBusiestEngine"),
            ("processThreads", process?.ThreadCount, "count"),
            ("processHandles", process?.HandleCount, "count"),
            ("processGpuMemoryBytes", process?.GpuMemoryBytes, "bytes")
        ];
    }

    public Dictionary<string, MetricSummary> Summary()
    {
        return Summarize(_total, duration);
    }

    public PerformanceBucket[] Trend(double actualDuration)
    {
        return _buckets
            .TakeWhile((_, i) => actualDuration > i * interval)
            .Select((bucket, i) =>
            {
                var start = i * interval;
                var elapsed = Math.Min(actualDuration - start, interval);
                return new PerformanceBucket(start, elapsed, Summarize(bucket, elapsed));
            }).ToArray();
    }

    private static void AddTo(Dictionary<string, Accumulator> target, string name, double? value, double seconds,
        string unit)
    {
        if (!target.TryGetValue(name, out var metric)) target.Add(name, metric = new Accumulator(unit));
        if (value is not { } number || !double.IsFinite(number) || seconds <= 0) return;
        metric.Count++;
        metric.Seconds += seconds;
        metric.Weighted += number * seconds;
        metric.Minimum = metric.Minimum is { } min ? Math.Min(min, number) : number;
        metric.Maximum = metric.Maximum is { } max ? Math.Max(max, number) : number;
    }

    private static Dictionary<string, MetricSummary> Summarize(Dictionary<string, Accumulator> metrics, double seconds)
    {
        return metrics.ToDictionary(pair => pair.Key, pair => new MetricSummary(pair.Value.Minimum,
            pair.Value.Seconds > 0 ? pair.Value.Weighted / pair.Value.Seconds : null,
            pair.Value.Maximum, pair.Value.Count, pair.Value.Seconds,
            seconds > 0 ? Math.Clamp(pair.Value.Seconds / seconds, 0, 1) : 0, pair.Value.Unit));
    }

    private sealed class Accumulator(string unit)
    {
        internal string Unit { get; } = unit;
        internal int Count;
        internal double Seconds;
        internal double Weighted;
        internal double? Minimum;
        internal double? Maximum;
    }
}
