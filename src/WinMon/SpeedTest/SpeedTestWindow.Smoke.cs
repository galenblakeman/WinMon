using System.Net.WebSockets;
using System.Windows;
using System.Windows.Threading;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.SpeedTest;

internal partial class SpeedTestWindow
{
    internal static async Task RunSmokeAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var preferences = new MonitorPreferences { Theme = "Dark" };
        ApplicationTheme.Apply(preferences);
        var attempts = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new SpeedTestWindow(preferences, MeasureAsync);
        Application.Current.MainWindow = window;
        window.Show();
        try
        {
            if (window.RunButton.IsEnabled || attempts != 0)
                throw new InvalidOperationException("The speed test must wait for consent and an explicit start.");
            await CaptureAsync("ready-dark.png");
            window.Consent.IsChecked = true;
            await window.RunAsync().WaitAsync(token);
            if (window._points.Count(point => point.Phase == SpeedTestPhase.Download) != 11 ||
                window._points.Count(point => point.Phase == SpeedTestPhase.Upload) != 8 ||
                window._points.First(point => point.Phase == SpeedTestPhase.Upload).Seconds != 1 ||
                window.DownloadValue.Text != FormatRate(482) || window.UploadValue.Text != FormatRate(94) ||
                window.LatencyValue.Text != Strings.Format(Strings.SpeedTestLatencyReading, 12) ||
                window.RunButton.Content as string != Strings.SpeedTestRunAgain)
                throw new InvalidOperationException("The completed run did not retain its chart and results.");
            await CaptureAsync("result-dark.png");
            ApplicationTheme.Apply(new MonitorPreferences { Theme = "Light" });
            window.Chart.InvalidateVisual();
            await CaptureAsync("result-light.png");

            var cancelled = window.RunAsync();
            await started.Task.WaitAsync(token);
            if (window._points.Count != 0 || window.Consent.IsEnabled ||
                window.RunButton.Content as string != Strings.StressStop || window._run is not { } run)
                throw new InvalidOperationException("A rerun did not clear the results and enter the running state.");
            window.Stop(run);
            await cancelled.WaitAsync(token);
            if (window.Status.Text != Strings.StressStopped || !window.Consent.IsEnabled || !window.RunButton.IsEnabled)
                throw new InvalidOperationException("Stopping did not return the window to a runnable state.");
            window.Consent.IsChecked = false;
            if (window.RunButton.IsEnabled)
                throw new InvalidOperationException("Withdrawing consent did not disable the test.");
            await File.WriteAllTextAsync(Path.Combine(output, "network-speed-smoke.txt"),
                "Passed consent, completion with results, rerun, stop and consent withdrawal.", token);
        }
        finally
        {
            window.Close();
        }

        async Task<SpeedTestResult> MeasureAsync(IProgress<SpeedTestUpdate> progress, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref attempts) == 2)
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
                }
            }

            progress.Report(new(SpeedTestPhase.Download, "example.test"));
            for (var second = 1; second <= 10; second++)
                progress.Report(new(SpeedTestPhase.Download, Point:
                    new SpeedTestPoint(second, second == 1 ? 360 : 480 + second % 3 * 12, SpeedTestPhase.Download)));
            progress.Report(new(SpeedTestPhase.Download, Point: new SpeedTestPoint(10.25, 420, SpeedTestPhase.Download)));
            progress.Report(new(SpeedTestPhase.Upload));
            for (var second = 1; second <= 8; second++)
                progress.Report(new(SpeedTestPhase.Upload, Point:
                    new SpeedTestPoint(second, second == 1 ? 52 : 88 + second % 4 * 3, SpeedTestPhase.Upload)));
            // Drain the UI progress callbacks before returning the completed result.
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
            return new SpeedTestResult(482, 94, 12, 720_000_000);
        }

        Task CaptureAsync(string file) => WindowDiagnostics.CaptureVisualAsync((FrameworkElement)window.Content,
            Path.Combine(output, file), 1, token);
    }
}
