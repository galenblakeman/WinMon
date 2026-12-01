using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using WinMon;
using WinMon.Diagnostics;

internal static partial class Program
{
    // Use the real window and its Windows frame source, with isolated diagnostic preferences.
    private static void MeasureNativeSampling(MainWindow window, PerformanceRecorder recorder, string output,
        int seconds, bool recording, bool stallDispatcher, bool minimize)
    {
        if (seconds is < 5 or > 600)
            throw new ArgumentOutOfRangeException(nameof(seconds), "The native run must last 5 to 600 seconds.");
        if (minimize) window.WindowState = WindowState.Minimized;
        Flush();

        if (recording && !recorder.StartAsync().GetAwaiter().GetResult())
            throw new InvalidOperationException("The native probe could not start performance recording.");

        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var timer = Stopwatch.StartNew();
        var startedAt = Stopwatch.GetTimestamp();
        var didStall = false;
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            if (stallDispatcher && !didStall && timer.Elapsed.TotalSeconds >= seconds / 2d)
            {
                didStall = true;
                Thread.Sleep(TimeSpan.FromMilliseconds(1500));
            }
            Flush();
            Thread.Sleep(15);
        }
        var elapsed = timer.Elapsed;
        process.Refresh();
        var cpuTime = process.TotalProcessorTime - cpuBefore;
        var samples = window.Session.History.Samples.Where(sample => sample.MonotonicTimestamp >= startedAt).ToArray();

        if (recording && !recorder.StopAsync(PerformanceStopReason.User).GetAwaiter().GetResult())
            throw new InvalidOperationException("The native probe could not finalize performance recording.");

        var gaps = samples.Count(sample => sample.IsGap);
        var timestamps = samples.Where(sample => !sample.IsGap).Select(sample => sample.MonotonicTimestamp).ToArray();
        double[] intervals = timestamps.Zip(timestamps.Skip(1), (first, second) =>
            Stopwatch.GetElapsedTime(first, second).TotalMilliseconds).Order().ToArray();
        var status = recorder.GetStatus();
        var latestLog = recording && status.Folder is { } folder
            ? Directory.EnumerateFiles(folder, "performance-*-*.jsonl").Max(StringComparer.Ordinal)
            : null;
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            Runtime = Environment.Version.ToString(), NativeSampling = true, PerformanceRecordingEnabled = recording,
            DispatcherStallMs = didStall ? 1500 : 0, Minimized = minimize, ElapsedMs = elapsed.TotalMilliseconds,
            ProcessCpuMs = cpuTime.TotalMilliseconds, WorkingSetBytes = process.WorkingSet64, RealFrames = timestamps.Length,
            SyntheticGaps = gaps, IntervalsOver2500Ms = intervals.Count(interval => interval > 2500),
            StartIntervalP50Ms = Percentile(intervals, 0.50), StartIntervalP95Ms = Percentile(intervals, 0.95),
            StartIntervalP99Ms = Percentile(intervals, 0.99), status.DroppedRecords,
            LogBytes = latestLog is null ? 0 : new FileInfo(latestLog).Length,
            Limitation = "Isolated desktop options. Timings can vary with system load. Raw stages are in the recording."
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static double? Percentile(double[] sorted, double percentile) =>
        sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
}
