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
        DiskTestResult[] rates = [new(4864.11, 3292.64), new(4300, 3600), new(5180, 3000), new(4700, 2800), new(4600, 3400)];
        var attempts = 0;
        var pauseAt = 0;
        TaskCompletionSource? paused = null;
        var window = new DiskSpeedTestWindow(preferences, Measure);
        window.Loaded -= window.OnLoaded;
        var root = Path.GetPathRoot(output)!;
        window.SetDrives([new(root, $"{root} · Windows SSD")]);
        Application.Current.MainWindow = window;
        window.Show();
        try
        {
            if (!window.RunButton.IsEnabled || window.CopyButton.IsEnabled || attempts != 0 ||
                window.Passes.SelectedItem is not 3 || !window.Passes.Items.Cast<int>().SequenceEqual([1, 3, 5]) ||
                window.ChartPass.IsVisible ||
                window.RunLabel.Text != Strings.StressStart || !UsesPrimaryColors())
                throw new InvalidOperationException("The test must default to three passes and wait for an explicit start.");
            await CaptureAsync("ready-dark.png");

            await window.RunAsync().WaitAsync(token);
            if (attempts != 3 || !window.CopyButton.IsEnabled || !window.RunButton.IsEnabled ||
                window.RunLabel.Text != Strings.SpeedTestRunAgain || !UsesPrimaryColors() ||
                window.Status.Text != Outcome(Strings.DiskTestComplete, 3, 3))
                throw new InvalidOperationException("The default run did not complete three passes and offer Copy results.");
            CheckResults(3, 4864.11, 3292.64, (4300, 5180), (3000, 3600));
            for (var index = 0; index < 3; index++) CheckChart(index);
            CheckChart(0);
            if (window.Chart.GetTimeAxis() != (0.1, 4) || window.Chart.GetRateAxis() != (2000, 3))
                throw new InvalidOperationException("The axes did not fit the short run with readable ticks.");
            await CaptureAsync("result-dark.png");

            ApplicationTheme.Apply(preferences with { Theme = "Light" });
            window.Chart.InvalidateVisual();
            if (!UsesPrimaryColors())
                throw new InvalidOperationException("Run again must follow the theme accent after a palette change.");
            await CaptureAsync("result-light.png");

            window.Passes.SelectedItem = 1;
            if (window.CopyButton.IsEnabled || window.ChartPass.IsVisible || window.Chart.Reads.Count != 0)
                throw new InvalidOperationException("Changing settings must clear the previous results.");
            attempts = 0;
            await window.RunAsync().WaitAsync(token);
            CheckResults(1, 4864.11, 3292.64, (4864.11, 4864.11), (3292.64, 3292.64));
            if (attempts != 1) throw new InvalidOperationException("The one-pass test measured more than one pass.");

            window.Passes.SelectedItem = 5;
            attempts = 0;
            await window.RunAsync().WaitAsync(token);
            CheckResults(5, 4700, 3292.64, (4300, 5180), (2800, 3600));
            if (attempts != 5) throw new InvalidOperationException("The five-pass test measured the wrong number of passes.");

            await CancelDuringAsync(3);
            if (window.Status.Text != Outcome(Strings.StressStopped, 2, 5))
                throw new InvalidOperationException("Stopping did not show the completed pass count.");
            CheckResults(2, (4864.11 + 4300) / 2, (3292.64 + 3600) / 2, (4300, 4864.11), (3292.64, 3600));
            CheckChart(1);
            await CaptureAsync("stopped-light.png");

            await CancelDuringAsync(1);
            if (window.Status.Text != Outcome(Strings.StressStopped, 0, 5) || window.CopyButton.IsEnabled ||
                window.ChartPass.IsVisible || window.Chart.Reads.Count != 0 || window.Chart.Writes.Count != 0)
                throw new InvalidOperationException("Stopping before the first pass completes must leave no result.");

            await File.WriteAllTextAsync(Path.Combine(output, "disk-speed-smoke.txt"),
                "Passed one-, three-, and five-pass runs, medians and ranges, chart selection, copy text, Stop, and scratch cleanup.", token);
        }
        finally
        {
            window.Close();
        }

        async Task CancelDuringAsync(int pass)
        {
            attempts = 0;
            pauseAt = pass;
            paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = window.RunAsync();
            await paused.Task.WaitAsync(token);
            if (window._run is not { } running || window.Drives.IsEnabled || window.Sizes.IsEnabled ||
                window.Passes.IsEnabled || window.ChartPass.IsVisible || window.CopyButton.IsEnabled ||
                window.RunLabel.Text != Strings.StressStop ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Raised")))
                throw new InvalidOperationException("The running test must lock setup and offer Stop.");
            window.Stop(running);
            await cancelled.WaitAsync(token);
            if (!window.RunButton.IsEnabled || !window.Drives.IsEnabled || !window.Sizes.IsEnabled || !window.Passes.IsEnabled)
                throw new InvalidOperationException("Stop must return to a runnable state.");
        }

        void CheckResults(int completed, double medianRead, double medianWrite,
            (double Min, double Max) readRange, (double Min, double Max) writeRange)
        {
            if (window.ChartPass.Items.Count != completed || window.ChartPass.SelectedIndex != completed - 1 ||
                !window.ChartPass.IsVisible || !window.CopyButton.IsEnabled ||
                window.ReadValue.Text != FormatRate(medianRead) || window.WriteValue.Text != FormatRate(medianWrite) ||
                window.ReadRange.Text != Strings.Format(Strings.DiskTestMinMax, readRange.Min, readRange.Max) ||
                window.WriteRange.Text != Strings.Format(Strings.DiskTestMinMax, writeRange.Min, writeRange.Max))
                throw new InvalidOperationException("The result does not show the expected summary and completed passes.");

            var rows = rates.Take(completed).Select((pass, index) =>
                $"{PassLabel(index + 1)}\t{FormatRate(pass.ReadMegabytesPerSecond)}\t{FormatRate(pass.WriteMegabytesPerSecond)}");
            var lines = window._report?.Split(Environment.NewLine);
            if (lines is null || !lines.Contains(window.Status.Text, StringComparer.Ordinal) ||
                !lines.TakeLast(completed + 1).SequenceEqual(new[]
                {
                    $"{Strings.DiskTestPasses}\t{Strings.DiskTestSequentialRead}\t{Strings.DiskTestSequentialWrite}"
                }.Concat(rows)))
                throw new InvalidOperationException("The copy text does not contain exactly the completed passes in order.");
        }

        void CheckChart(int index)
        {
            window.ChartPass.SelectedIndex = index;
            var read = window.Chart.Reads;
            var write = window.Chart.Writes;
            if (read.Count != 7 || write.Count != 7 || read[0].Seconds != 0 || write[0].Seconds != 0 ||
                read[0].MegabytesPerSecond != rates[index].ReadMegabytesPerSecond - 40 ||
                write[0].MegabytesPerSecond != rates[index].WriteMegabytesPerSecond - 40)
                throw new InvalidOperationException("The chart does not show both series from the selected pass.");
        }

        static string Outcome(string status, int completed, int requested) =>
            $"{status} · {Strings.Format(Strings.DiskTestPassesCompleted, completed, requested)}";

        bool UsesPrimaryColors() =>
            ReferenceEquals(window.RunButton.Background, window.FindResource("Accent")) &&
            ReferenceEquals(window.RunButton.Foreground, window.FindResource("AccentButtonText"));

        DiskTestResult Measure(string directory, long bytes, IProgress<DiskTestUpdate> progress, CancellationToken cancellation)
        {
            var attempt = Interlocked.Increment(ref attempts);
            var result = rates[attempt - 1];

            foreach (var phase in new[] { DiskTestPhase.Write, DiskTestPhase.Read })
            {
                progress.Report(new(phase));
                var read = phase == DiskTestPhase.Read;
                for (var sample = 0; sample <= 6; sample++)
                    progress.Report(new(phase, new(sample * (read ? 0.037 : 0.055),
                        (read ? result.ReadMegabytesPerSecond : result.WriteMegabytesPerSecond) + (sample % 3 - 1) * 40)));
                if (attempt == pauseAt)
                {
                    paused!.TrySetResult();
                    cancellation.WaitHandle.WaitOne();
                    cancellation.ThrowIfCancellationRequested();
                }
            }

            return result;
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

}
