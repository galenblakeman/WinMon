using System.Windows;
using System.Windows.Threading;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.MemorySpeedTest;
using WinMon.PerformanceTests;
using WinMon.Preferences;

namespace WinMon.DiskSpeed;

internal partial class DiskSpeedTestView
{
    internal static async Task RunSmokeAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        await Task.Run(VerifyFileIo, token);

        var preferences = new MonitorPreferences { Theme = "Dark" };
        ApplicationTheme.Apply(preferences);
        DiskTestResult[] rates =
            [new(4864.11, 3292.64), new(4300, 3600), new(7180, 3000), new(4700, 2800), new(4600, 3400)];
        double[] writeIntervals = [0.055, 0.115, 0.075, 0.06, 0.05];
        var attempts = 0;
        var pauseAt = 0;
        TaskCompletionSource? paused = null;
        TaskCompletionSource? allowCleanup = null;
        var window = new DiskSpeedTestView(Measure);
        window.Loaded -= window.OnLoaded;
        var root = Path.GetPathRoot(output)!;
        window.SetDrives([new(root, $"{root} · Windows SSD")]);
        await window._selectionRefresh.WaitAsync(token);
        var host = new PerformanceTestsWindow(preferences, PerformanceTestKind.Disk, window);
        Application.Current.MainWindow = host;
        var hostClosed = false;
        host.Closed += (_, _) => hostClosed = true;
        host.Show();
        try
        {
            VerifyReady();
            await CaptureAsync("ready-dark.png");
            await VerifyDefaultPassesAsync();
            await VerifyLightPaletteAsync();
            await VerifyOnePassAsync();
            await VerifyFivePassesAsync();
            await VerifyStoppedPassesAsync();
            await VerifyCloseDuringRunAsync();

            await File.WriteAllTextAsync(Path.Combine(output, "disk-speed-smoke.txt"),
                "Passed one-, three-, and five-pass runs, shared chart axes and pass highlighting, individual charts, copy text, exclusive runs across pages, Stop, close confirmation, and scratch cleanup.",
                token);
        }
        finally
        {
            if (!hostClosed) host.Close();
        }

        void VerifyReady()
        {
            if (window.Passes.SelectedItem is not 3 || !window.Passes.Items.Cast<int>().SequenceEqual([1, 3, 5]))
                throw new InvalidOperationException("The pass selector must offer one, three, and five passes and default to three.");
            if (attempts != 0 || !window.RunButton.IsEnabled || window.RunLabel.Text != Strings.StressStart ||
                !UsesPrimaryColors())
                throw new InvalidOperationException("The test must wait for an explicit start and show the Start action.");
            VerifyResultsCleared("Opening the Disk page");
        }

        void VerifyResultsCleared(string action)
        {
            if (window.CopyButton.IsEnabled || window.ChartPass.IsVisible || window.Chart.Passes.Count != 0)
                throw new InvalidOperationException($"{action} must leave no result.");
        }

        async Task VerifyDefaultPassesAsync()
        {
            await window.RunAsync().WaitAsync(token);
            VerifyDefaultPassesOutcome();
            CheckResults(3, 4864.11, 3292.64, (4300, 7180), (3000, 3600));
            CheckOverlay(3);
            await CaptureAsync("result-dark.png");
            window.PassLegend.SelectedIndex = 2;
            await CaptureAsync("highlight-dark.png");
            for (var index = 0; index < 3; index++) CheckChart(index);
            CheckChart(0);
            if (window.Chart.GetTimeAxis() != (0.1, 4) || window.Chart.GetRateAxis() != (2000, 3))
                throw new InvalidOperationException("The axes did not fit the short run with readable ticks.");
            await CaptureAsync("individual-dark.png");
        }

        void VerifyDefaultPassesOutcome()
        {
            if (attempts != 3 || window.Status.Text != Outcome(Strings.DiskTestComplete, 3, 3))
                throw new InvalidOperationException("The default run did not complete three passes.");
            if (!window.CopyButton.IsEnabled || !window.RunButton.IsEnabled ||
                window.RunLabel.Text != Strings.SpeedTestRunAgain || !UsesPrimaryColors())
                throw new InvalidOperationException("A completed run must offer Copy results and Run again.");
        }

        async Task VerifyLightPaletteAsync()
        {
            ApplicationTheme.Apply(preferences with { Theme = "Light" });
            window.Chart.InvalidateVisual();
            if (!UsesPrimaryColors())
                throw new InvalidOperationException("Run again must follow the theme accent after a palette change.");
            window.ChartPass.SelectedIndex = 0;
            CheckOverlay(3);
            await CaptureAsync("result-light.png");
        }

        async Task VerifyOnePassAsync()
        {
            window.Passes.SelectedItem = 1;
            await window._selectionRefresh.WaitAsync(token);
            VerifyResultsCleared("Changing settings");
            attempts = 0;
            await window.RunAsync().WaitAsync(token);
            CheckResults(1, 4864.11, 3292.64, (4864.11, 4864.11), (3292.64, 3292.64));
            if (attempts != 1) throw new InvalidOperationException("The one-pass test measured more than one pass.");
        }

        async Task VerifyFivePassesAsync()
        {
            window.Passes.SelectedItem = 5;
            await window._selectionRefresh.WaitAsync(token);
            attempts = 0;
            await window.RunAsync().WaitAsync(token);
            CheckResults(5, 4700, 3292.64, (4300, 7180), (2800, 3600));
            CheckOverlay(5);
            await CaptureAsync("five-passes-light.png");
            if (attempts != 5)
                throw new InvalidOperationException("The five-pass test measured the wrong number of passes.");
        }

        async Task VerifyStoppedPassesAsync()
        {
            await CancelDuringAsync(3);
            if (window.Status.Text != Outcome(Strings.StressStopped, 2, 5))
                throw new InvalidOperationException("Stopping did not show the completed pass count.");
            CheckResults(2, (4864.11 + 4300) / 2, (3292.64 + 3600) / 2, (4300, 4864.11), (3292.64, 3600));
            CheckChart(1);
            await CaptureAsync("stopped-light.png");

            await CancelDuringAsync(1);
            if (window.Status.Text != Outcome(Strings.StressStopped, 0, 5) || window.PassLegend.IsVisible)
                throw new InvalidOperationException("Stopping before the first pass completes must show zero completed passes.");
            VerifyResultsCleared("Stopping before the first pass completes");
        }

        async Task CancelDuringAsync(int pass)
        {
            attempts = 0;
            pauseAt = pass;
            paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = host.RunOrStopAsync(PerformanceTestKind.Disk);
            await paused.Task.WaitAsync(token);
            VerifyRunningDiskSetup();
            var memory = await VerifyMemoryPageWhileDiskRunsAsync(cancelled);
            if (pass == 3)
            {
                await CaptureAsync("memory-while-disk-running-light.png");
                host.Restore(PerformanceTestKind.Disk);
                await CaptureAsync("disk-running-light.png");
                host.Restore(PerformanceTestKind.Memory);
            }

            await host.RunOrStopAsync(PerformanceTestKind.Disk);
            await cancelled.WaitAsync(token);
            await VerifyDiskRestoredAfterStopAsync(memory);
        }

        void VerifyRunningDiskSetup()
        {
            if (window._run is null || window.Drives.IsEnabled || window.Sizes.IsEnabled || window.Passes.IsEnabled)
                throw new InvalidOperationException("The running test must lock setup.");
            if (window.ChartPass.IsVisible || window.CopyButton.IsEnabled || window.RunLabel.Text != Strings.StressStop ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Raised")))
                throw new InvalidOperationException("The running test must offer Stop and hide the result actions.");
        }

        async Task<MemorySpeedTestView> VerifyMemoryPageWhileDiskRunsAsync(Task diskRun)
        {
            host.Restore(PerformanceTestKind.Memory);
            await host.RunOrStopAsync(PerformanceTestKind.Memory);
            if (host.PageContent.Content is not MemorySpeedTestView memory ||
                memory.Footer.Status.Text != Strings.SpeedTestReady)
                throw new InvalidOperationException("Switching pages must leave Memory ready without starting it.");
            if (!ReferenceEquals(host.FooterContent.Content, window.Footer) ||
                window.Footer.RunHeading.Visibility != Visibility.Visible || diskRun.IsCompleted)
                throw new InvalidOperationException("Switching pages must preserve the active Disk run and its actions.");
            return memory;
        }

        async Task VerifyDiskRestoredAfterStopAsync(MemorySpeedTestView memory)
        {
            if (!ReferenceEquals(host.FooterContent.Content, memory.Footer))
                throw new InvalidOperationException(
                    "Stopping the Disk run must restore the selected Memory page's actions.");
            host.Restore(PerformanceTestKind.Disk);
            await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, token);
            if (!ReferenceEquals(host.PageContent.Content, window))
                throw new InvalidOperationException("Returning to Disk must reuse the page that owns the result.");
            if (!window.RunButton.IsEnabled || !window.Drives.IsEnabled || !window.Sizes.IsEnabled ||
                !window.Passes.IsEnabled)
                throw new InvalidOperationException("Stop must return to a runnable state.");
        }

        async Task VerifyCloseDuringRunAsync()
        {
            attempts = 0;
            pauseAt = 1;
            paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            allowCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = host.RunOrStopAsync(PerformanceTestKind.Disk);
            try
            {
                await paused.Task.WaitAsync(token);
                await ReplyToCloseAsync(false);
                if (hostClosed || run.IsCompleted || window._run?.IsCancellationRequested != false)
                    throw new InvalidOperationException("Cancel must keep the test running and the window open.");

                await ReplyToCloseAsync(true);
                if (hostClosed || run.IsCompleted || window._run?.IsCancellationRequested != true)
                    throw new InvalidOperationException("Stop and close must cancel the run and wait for cleanup.");
            }
            finally
            {
                allowCleanup.TrySetResult();
            }

            await run.WaitAsync(token);
            if (!hostClosed)
                throw new InvalidOperationException("The window must close once the cancelled test finishes cleanup.");
        }

        async Task ReplyToCloseAsync(bool confirm)
        {
            host.Close();
            await host.Dispatcher.InvokeAsync(() =>
            {
                var prompt = Application.Current.Windows.OfType<MessageDialog>().Single(dialog => dialog.Owner == host);
                prompt.DialogResult = confirm;
            }, DispatcherPriority.Background, token);
            await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, token);
        }

        void CheckResults(int completed, double medianRead, double medianWrite,
            (double Min, double Max) readRange, (double Min, double Max) writeRange)
        {
            CheckPassSelection(completed);
            CheckThroughputSummary(medianRead, medianWrite, readRange, writeRange);
            CheckCopyReport(completed);
        }

        void CheckPassSelection(int completed)
        {
            if (window.ChartPass.Items.Count != completed + 1 || window.ChartPass.SelectedIndex != 0 ||
                window.ChartPass.SelectedItem as string != Strings.DiskTestAllPasses || !window.ChartPass.IsVisible)
                throw new InvalidOperationException("The chart selector must default to All passes and list each completed pass.");
            if (!window.PassLegend.IsVisible || window.PassLegend.Items.Count != completed + 1 ||
                window.Chart.Passes.Count != completed || window.Chart.HighlightedPass != -1)
                throw new InvalidOperationException("The chart and legend must start with all completed passes unhighlighted.");
        }

        void CheckThroughputSummary(double medianRead, double medianWrite,
            (double Min, double Max) readRange, (double Min, double Max) writeRange)
        {
            if (window.ReadValue.Text != FormatRate(medianRead) || window.WriteValue.Text != FormatRate(medianWrite) ||
                window.ReadRange.Text != Strings.Format(Strings.DiskTestMinMax, readRange.Min, readRange.Max) ||
                window.WriteRange.Text != Strings.Format(Strings.DiskTestMinMax, writeRange.Min, writeRange.Max))
                throw new InvalidOperationException("The result must show the median and range for both rates.");
        }

        void CheckCopyReport(int completed)
        {
            if (!window.CopyButton.IsEnabled)
                throw new InvalidOperationException("Completed passes must be available to copy.");
            var rows = rates.Take(completed).Select((pass, index) =>
                $"{PassLabel(index + 1)}\t{FormatRate(pass.ReadMegabytesPerSecond)}\t{FormatRate(pass.WriteMegabytesPerSecond)}");
            var lines = window._report?.Split(Environment.NewLine);
            if (lines?.FirstOrDefault() != $"WinMon {AppInfo.Version} - {Strings.DiskTestTitle}")
                throw new InvalidOperationException(
                    "The copied disk result must start with the WinMon version and tool title.");
            if (lines is null || !lines.Contains(window.Status.Text, StringComparer.Ordinal) ||
                !lines.TakeLast(completed + 1).SequenceEqual(new[]
                {
                    $"{Strings.DiskTestPasses}\t{Strings.DiskTestSequentialRead}\t{Strings.DiskTestSequentialWrite}"
                }.Concat(rows)))
                throw new InvalidOperationException(
                    "The copy text does not contain exactly the completed passes in order.");
        }

        void CheckChart(int index)
        {
            window.ChartPass.SelectedIndex = index + 1;
            if (window.PassLegend.IsVisible || window.Chart.Passes.Count != 1 || window.Chart.HighlightedPass != -1)
                throw new InvalidOperationException("An individual view must show only its own pass.");
            CheckTraces(window.Chart.Passes[0], index);
        }

        void CheckOverlay(int completed)
        {
            if (window.PassLegend.SelectedIndex != 0 || window.Chart.HighlightedPass != -1)
                throw new InvalidOperationException("The overlay must start with the All legend entry selected.");
            CheckOverlayAxes();
            for (var index = 0; index < completed; index++)
            {
                CheckTraces(window.Chart.Passes[index], index);
                window.PassLegend.SelectedIndex = index + 1;
                VerifyHighlightedOverlay(index, completed);
            }

            window.PassLegend.SelectedIndex = 0;
            if (window.Chart.HighlightedPass != -1)
                throw new InvalidOperationException("The All legend entry must clear highlighting.");
        }

        void VerifyHighlightedOverlay(int index, int completed)
        {
            if (window.Chart.HighlightedPass != index || window.Chart.Passes.Count != completed)
                throw new InvalidOperationException(
                    "Selecting a pass must highlight its traces and keep the other passes visible.");
            CheckOverlayAxes();
        }

        void CheckOverlayAxes()
        {
            if (window.Chart.GetTimeAxis() != (0.2, 4) || window.Chart.GetRateAxis() != (2000, 4))
                throw new InvalidOperationException("The overlay axes must fit the longest and fastest passes.");
        }

        void CheckTraces(DiskPassTraces pass, int index)
        {
            var (read, write) = pass;
            if (read.Count != 7 || write.Count != 7 || read[0].Seconds != 0 || write[0].Seconds != 0 ||
                read[0].MegabytesPerSecond != rates[index].ReadMegabytesPerSecond - 40 ||
                write[0].MegabytesPerSecond != rates[index].WriteMegabytesPerSecond - 40 ||
                write[^1].Seconds != 6 * writeIntervals[index])
                throw new InvalidOperationException("The chart does not show both series from the selected pass.");
        }

        static string Outcome(string status, int completed, int requested)
        {
            return $"{status} · {Strings.Format(Strings.DiskTestPassesCompleted, completed, requested)}";
        }

        bool UsesPrimaryColors()
        {
            return ReferenceEquals(window.RunButton.Background, window.FindResource("Accent")) &&
                   ReferenceEquals(window.RunButton.Foreground, window.FindResource("AccentButtonText"));
        }

        DiskTestResult Measure(string directory, long bytes, IProgress<DiskTestUpdate> progress,
            CancellationToken cancellation)
        {
            var attempt = Interlocked.Increment(ref attempts);
            var result = rates[attempt - 1];

            foreach (var phase in new[] { DiskTestPhase.Write, DiskTestPhase.Read })
            {
                progress.Report(new(phase));
                var read = phase == DiskTestPhase.Read;
                for (var sample = 0; sample <= 6; sample++)
                    progress.Report(new(phase, new(sample * (read ? 0.037 : writeIntervals[attempt - 1]),
                        (read ? result.ReadMegabytesPerSecond : result.WriteMegabytesPerSecond) +
                        (sample % 3 - 1) * 40)));
                if (attempt == pauseAt)
                {
                    paused!.TrySetResult();
                    cancellation.WaitHandle.WaitOne();
                    allowCleanup?.Task.GetAwaiter().GetResult();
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
                VerifyCompletedFileIo(scratch);
                VerifyCancelledFileIo(scratch);
            }
            finally
            {
                Directory.Delete(scratch);
            }
        }

        void VerifyCompletedFileIo(string scratch)
        {
            var updates = new List<DiskTestUpdate>();
            var result = DiskBenchmark.Run(scratch, 8 * DiskBenchmark.BlockSize,
                new InlineProgress(updates.Add), token);
            if (!double.IsFinite(result.ReadMegabytesPerSecond) || result.ReadMegabytesPerSecond <= 0 ||
                !double.IsFinite(result.WriteMegabytesPerSecond) || result.WriteMegabytesPerSecond <= 0 ||
                !updates.Any(update => update is { Phase: DiskTestPhase.Write, Sample.Seconds: 0 }) ||
                !updates.Any(update => update is { Phase: DiskTestPhase.Read, Sample.Seconds: 0 }) ||
                Directory.EnumerateFileSystemEntries(scratch).Any())
                throw new InvalidOperationException(
                    "The unbuffered benchmark did not measure both phases and clean up.");
        }

        void VerifyCancelledFileIo(string scratch)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                DiskBenchmark.Run(scratch, 8 * DiskBenchmark.BlockSize, new InlineProgress(_ => stop.Cancel()),
                    stop.Token);
                throw new InvalidOperationException("The benchmark ignored cancellation.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested)
            {
                if (Directory.EnumerateFileSystemEntries(scratch).Any())
                    throw new InvalidOperationException("The cancelled benchmark left scratch files behind.");
            }
        }

        Task CaptureAsync(string file)
        {
            return WindowDiagnostics.CaptureVisualAsync((FrameworkElement)host.Content,
                Path.Combine(output, file), 1, token);
        }
    }
}
