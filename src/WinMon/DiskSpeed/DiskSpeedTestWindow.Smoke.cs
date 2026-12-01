using System.Windows;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.DiskSpeed;

internal partial class DiskSpeedTestWindow
{
    internal static async Task RunSmokeAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        await Task.Run(VerifyFileIo, token);

        var preferences = new MonitorPreferences { Theme = "Dark" };
        ApplicationTheme.Apply(preferences);
        var attempts = 0;
        var window = new DiskSpeedTestWindow(preferences, Measure);
        window.Loaded -= window.OnLoaded;
        var root = Path.GetPathRoot(output)!;
        window.SetDrives([new(root, $"{root} · Windows SSD")]);
        Application.Current.MainWindow = window;
        window.Show();
        try
        {
            if (!window.RunButton.IsEnabled || window.CopyButton.IsEnabled || attempts != 0 ||
                window.RunLabel.Text != Strings.StressStart || !UsesPrimaryColors())
                throw new InvalidOperationException("The test must wait for an explicit start.");
            await CaptureAsync("ready-dark.png");

            await window.RunAsync().WaitAsync(token);
            if (window.Chart.Reads.Count != 7 || window.Chart.Reads[0].Seconds != 0 ||
                window.Chart.Writes.Count != 7 || window.Chart.Writes[0].Seconds != 0 ||
                window.ReadValue.Text != FormatRate(4864.11) || window.WriteValue.Text != FormatRate(3292.64) ||
                !window.CopyButton.IsEnabled || !window.RunButton.IsEnabled ||
                window.RunLabel.Text != Strings.SpeedTestRunAgain || !UsesPrimaryColors() ||
                window.Status.Text != Strings.DiskTestComplete)
                throw new InvalidOperationException("The completed run must retain both series starting at zero.");
            if (window.Chart.GetTimeAxis() != (0.1, 4) || window.Chart.GetRateAxis() != (2000, 3))
                throw new InvalidOperationException("The axes did not fit the short run with readable ticks.");
            await CaptureAsync("result-dark.png");

            ApplicationTheme.Apply(preferences with { Theme = "Light" });
            window.Chart.InvalidateVisual();
            if (!UsesPrimaryColors())
                throw new InvalidOperationException("Run again must follow the theme accent after a palette change.");
            await CaptureAsync("result-light.png");

            var cancelled = window.RunAsync();
            if (window._run is not { } running || window.Drives.IsEnabled || window.Sizes.IsEnabled ||
                window.RunLabel.Text != Strings.StressStop ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Raised")))
                throw new InvalidOperationException("The running test must lock setup and offer Stop.");
            window.Stop(running);
            await cancelled.WaitAsync(token);
            if (window.Status.Text != Strings.StressStopped || !window.RunButton.IsEnabled ||
                !window.Drives.IsEnabled || window.CopyButton.IsEnabled)
                throw new InvalidOperationException("Stop must return to a runnable state without stale results.");
            await File.WriteAllTextAsync(Path.Combine(output, "disk-speed-smoke.txt"),
                "Passed unbuffered I/O and scratch cleanup, initial state, dual-axis results, rerun and Stop.", token);
        }
        finally
        {
            window.Close();
        }

        bool UsesPrimaryColors() =>
            ReferenceEquals(window.RunButton.Background, window.FindResource("Accent")) &&
            ReferenceEquals(window.RunButton.Foreground, window.FindResource("AccentButtonText"));

        DiskTestResult Measure(string directory, long bytes, IProgress<DiskTestUpdate> progress, CancellationToken cancellation)
        {
            if (Interlocked.Increment(ref attempts) == 2)
            {
                cancellation.WaitHandle.WaitOne();
                cancellation.ThrowIfCancellationRequested();
            }

            foreach (var phase in new[] { DiskTestPhase.Write, DiskTestPhase.Read })
            {
                progress.Report(new(phase));
                var read = phase == DiskTestPhase.Read;
                for (var sample = 0; sample <= 6; sample++)
                    progress.Report(new(phase, new(sample * (read ? 0.037 : 0.055),
                        (read ? 4864.11 : 3292.64) + (sample % 3 - 1) * 40)));
            }

            return new(4864.11, 3292.64);
        }

        void VerifyFileIo()
        {
            var scratch = Path.Combine(output, $"io-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            try
            {
                var updates = new List<DiskTestUpdate>();
                var result = DiskBenchmark.Run(scratch, 8 * DiskBenchmark.BlockSize,
                    new InlineProgress(updates.Add), token);
                if (!double.IsFinite(result.ReadMegabytesPerSecond) || result.ReadMegabytesPerSecond <= 0 ||
                    !double.IsFinite(result.WriteMegabytesPerSecond) || result.WriteMegabytesPerSecond <= 0 ||
                    !updates.Any(update => update is { Phase: DiskTestPhase.Write, Sample.Seconds: 0 }) ||
                    !updates.Any(update => update is { Phase: DiskTestPhase.Read, Sample.Seconds: 0 }) ||
                    Directory.EnumerateFileSystemEntries(scratch).Any())
                    throw new InvalidOperationException("The unbuffered benchmark did not measure both phases and clean up.");

                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    DiskBenchmark.Run(scratch, 8 * DiskBenchmark.BlockSize, new InlineProgress(_ => stop.Cancel()), stop.Token);
                    throw new InvalidOperationException("The benchmark ignored cancellation.");
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    if (Directory.EnumerateFileSystemEntries(scratch).Any())
                        throw new InvalidOperationException("The cancelled benchmark left scratch files behind.");
                }
            }
            finally
            {
                Directory.Delete(scratch);
            }
        }

        Task CaptureAsync(string file) => WindowDiagnostics.CaptureVisualAsync((FrameworkElement)window.Content,
            Path.Combine(output, file), 1, token);
    }

    private sealed class InlineProgress(Action<DiskTestUpdate> report) : IProgress<DiskTestUpdate>
    {
        public void Report(DiskTestUpdate value) => report(value);
    }
}
