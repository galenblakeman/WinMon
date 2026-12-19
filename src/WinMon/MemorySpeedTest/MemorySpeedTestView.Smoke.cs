using System.Windows;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.PerformanceTests;
using WinMon.Preferences;

namespace WinMon.MemorySpeedTest;

internal partial class MemorySpeedTestView
{
    internal static async Task RunSmokeAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var preferences = new MonitorPreferences { Theme = "Dark" };
        ApplicationTheme.Apply(preferences);
        var window = new MemorySpeedTestView();
        var host = new PerformanceTestsWindow(preferences, PerformanceTestKind.Memory, window);
        Application.Current.MainWindow = host;
        host.Show();
        try
        {
            VerifyReady();
            await CaptureAsync("memory-ready-dark.png");
            await VerifyLatencyCancellationAsync();
            await window.RunAsync().WaitAsync(deadline.Token);
            VerifyMeasurement();
            VerifyCopiedResult();
            await CaptureAsync("memory-result-dark.png");
            ApplicationTheme.Apply(new MonitorPreferences { Theme = "Light" });
            window.Chart.InvalidateVisual();
            await CaptureAsync("memory-result-light.png");

            await File.WriteAllTextAsync(Path.Combine(output, "memory-result.txt"), window.ResultText(),
                deadline.Token);
        }
        finally
        {
            host.Close();
        }

        void VerifyReady()
        {
            if (window.CopyButton.IsEnabled || window._points.Count != 0 ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Accent")) ||
                !ReferenceEquals(window.RunLabel.Foreground, window.FindResource("AccentButtonText")))
                throw new InvalidOperationException("The test must wait for an explicit start.");
        }

        async Task VerifyLatencyCancellationAsync()
        {
            var latencyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var continueLatency = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var latencyPasses = 0;
            var cancelled = window.RunAsync(() =>
            {
                latencyPasses++;
                latencyStarted.TrySetResult();
                continueLatency.Task.GetAwaiter().GetResult();
            });
            try
            {
                await latencyStarted.Task.WaitAsync(deadline.Token);
                await window.RunOrStopAsync();
            }
            finally
            {
                continueLatency.TrySetResult();
            }

            await cancelled.WaitAsync(deadline.Token);
            VerifyCancellationResult(latencyPasses);
        }

        void VerifyCancellationResult(int latencyPasses)
        {
            if (window.Status.Text != Strings.StressStopped || window.CopyButton.IsEnabled ||
                window._points.Count != 0 || !window.RunButton.IsEnabled || latencyPasses != 1)
                throw new InvalidOperationException(
                    "Stopping during latency must skip the remaining passes and re-enable Start test.");
        }

        void VerifyMeasurement()
        {
            if (!window.CopyButton.IsEnabled || window._points.Count != MemoryBenchmark.PassCount ||
                window._points.Any(point => !Valid(point.Read) || !Valid(point.Write) || !Valid(point.Copy)) ||
                window.LatencyValue.Text == "—")
                throw new InvalidOperationException($"The test did not produce valid readings. {window.Status.Text}");
        }

        void VerifyCopiedResult()
        {
            var result = window.ResultText();
            if (!result.Contains(window.LatencyValue.Text, StringComparison.Ordinal))
                throw new InvalidOperationException($"The copied result did not include latency. {window.Status.Text}");
            if (!result.StartsWith(
                    $"WinMon {AppInfo.Version} - {Strings.MemoryTestTitle}{Environment.NewLine}",
                    StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "The copied memory result must start with the WinMon version and tool title.");
        }

        Task CaptureAsync(string file)
        {
            return WindowDiagnostics.CaptureVisualAsync((FrameworkElement)host.Content,
                Path.Combine(output, file), 1, deadline.Token);
        }

        static bool Valid(double value)
        {
            return value > 0 && double.IsFinite(value);
        }
    }
}
