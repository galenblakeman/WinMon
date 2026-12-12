using System.Diagnostics;
using System.IO;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    internal async Task CaptureRecentBackfillAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        // A synthetic six-minute recording must not depend on the CI runner's uptime.
        var stamp = 1200L * Stopwatch.Frequency;
        var clock = new RestartClock(() => stamp, () => 1_200_000, Stopwatch.Frequency);
        var machine = Enumerable.Range(0, 135).Select(index =>
            new MonitorSample(now.AddSeconds(-360 + index * 2), 25 + index % 40, [], 0, false,
                stamp + (-360 + index * 2) * Stopwatch.Frequency)
            {
                IntervalSeconds = 2, ResourceOnly = true,
                Resources = new() { TotalMemoryBytes = 32UL << 30, UsedMemoryBytes = 12UL << 30 }
            }).ToArray();
        var desktop = Enumerable.Range(0, 60).Select(index =>
            new MonitorSample(now.AddSeconds(-60 + index), 20 + index % 20,
                [new ProcessUsage(123, 123, "desktop-worker", 5)], 0, false,
                stamp + (-60 + index) * Stopwatch.Frequency) { IntervalSeconds = 1 }).ToArray();
        var merged = RecentResourceHistory.Merge(desktop, machine, clock, now, 600);
        if (!merged.Samples[135].IsGap || SampleKey.Of(merged.Samples[135]) != SampleKey.Of(desktop[0]))
            throw new InvalidOperationException("The service-to-desktop gap must preserve the desktop observation key.");
        var recorder = new FlightRecorderWindow(merged.Samples) { Owner = fixture, Width = 1100, Height = 760 };
        try
        {
            recorder.Show();
            recorder.Select(50);
            recorder.UpdateLayout();
            if (recorder.Selection is not { ResourceOnly: true } || recorder.Processes.Items.Count != 0 ||
                recorder.Changes.Text != Resources.Strings.FlightRecorderChangesUnavailable)
                throw new InvalidOperationException("Backfilled resources must not claim process attribution or lifecycle changes.");
            await CaptureGalleryWindowAsync(recorder, Path.Combine(output, "flight-recorder-recent-backfill.png"),
                cancellationToken);
        }
        finally { recorder.Close(); }
    }
}
