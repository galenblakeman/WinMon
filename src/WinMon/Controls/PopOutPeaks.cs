using MonCore.Monitoring;

namespace WinMon.Controls;

internal readonly record struct PopOutChartScales(double Cpu, double Gpu, double IoBytesPerSecond);

internal readonly record struct PopOutPeak<T>(T Value, DateTimeOffset At, bool Incomplete = false)
    where T : struct, IComparable<T>
{
    internal static void Observe(ref PopOutPeak<T>? peak, T? value, DateTimeOffset at, bool incomplete = false)
    {
        // The range is scanned newest first, so an equal reading keeps the most recent timestamp.
        if (value is { } current && (peak is null || current.CompareTo(peak.Value.Value) > 0))
            peak = new(current, at, incomplete);
    }
}

internal readonly record struct PopOutPeaks(
    PopOutPeak<double>? Cpu, PopOutPeak<ulong>? Memory, PopOutPeak<double>? Io,
    PopOutPeak<double>? ReadIo, PopOutPeak<double>? WriteIo,
    PopOutPeak<double>? Receive, PopOutPeak<double>? Send, PopOutPeak<double>? Gpu, int VisibleMetrics)
{
    internal PopOutChartScales ChartScales => new(
        ProcessGraphData.PercentScale(Cpu?.Value ?? 0),
        ProcessGraphData.PercentScale(Gpu?.Value ?? 0),
        NetworkChartScale.RoundUp(Math.Max(1_000, Math.Max(ReadIo?.Value ?? 0, WriteIo?.Value ?? 0))));

    internal static PopOutPeaks Find(IReadOnlyList<PopOutReading> history, int seconds)
    {
        if (history.Count == 0) return default;
        var start = CpuGraph.Moment(history[^1].Chart) - seconds;
        PopOutPeak<double>? cpu = null, io = null, readIo = null, writeIo = null, receive = null, send = null, gpu = null;
        PopOutPeak<ulong>? memory = null;
        var chartMetrics = 0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var reading = history[i];
            var sample = reading.Chart;
            if (CpuGraph.Moment(sample) < start) break;
            if (sample.IsGap) continue;

            var resources = sample.Resources;
            PopOutPeak<double>.Observe(ref cpu, sample.TotalCpuPercent, sample.Timestamp);
            PopOutPeak<ulong>.Observe(ref memory, resources.UsedMemoryBytes, sample.Timestamp);
            PopOutPeak<double>.Observe(ref io, reading.IoRate, sample.Timestamp);
            PopOutPeak<double>.Observe(ref readIo, reading.ReadIoRate, sample.Timestamp);
            PopOutPeak<double>.Observe(ref writeIo, reading.WriteIoRate, sample.Timestamp);
            PopOutPeak<double>.Observe(ref receive, resources.ReceiveBytesPerSecond, sample.Timestamp,
                reading.NetworkIncomplete);
            PopOutPeak<double>.Observe(ref send, resources.SendBytesPerSecond, sample.Timestamp,
                reading.NetworkIncomplete);
            PopOutPeak<double>.Observe(ref gpu, resources.GpuPercent, sample.Timestamp);
            if (NetworkChartScale.BitsPerSecond(resources) is not null) chartMetrics |= 8;
        }

        if (cpu is not null) chartMetrics |= 1;
        if (readIo is not null || writeIo is not null) chartMetrics |= 4;
        if (gpu is not null) chartMetrics |= 16;
        return new(cpu, memory, io, readIo, writeIo, receive, send, gpu, chartMetrics);
    }
}
