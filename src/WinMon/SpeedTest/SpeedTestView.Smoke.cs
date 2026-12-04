using System.Net.WebSockets;
using System.Windows;
using System.Windows.Threading;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.PerformanceTests;
using WinMon.Preferences;

namespace WinMon.SpeedTest;

internal partial class SpeedTestView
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
        var stuckStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStuck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = false;
        var hostClosed = false;
        var window = new SpeedTestView(MeasureAsync);
        var host = new PerformanceTestsWindow(preferences, PerformanceTestKind.Network, window);
        Application.Current.MainWindow = host;
        host.Closed += (_, _) => hostClosed = true;
        host.Show();
        try
        {
            if (window.RunButton.IsEnabled || window.CopyButton.IsEnabled || attempts != 0 ||
                window.RunLabel.Text != Strings.StressStart ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Accent")) ||
                window.ProviderDetails.Text != Strings.SpeedTestMLabDetails ||
                window.Chart.GetTimeAxis() != (5, 2d))
                throw new InvalidOperationException("The speed test must wait for consent and an explicit start.");
            await CaptureAsync("ready-dark.png");
            window.Consent.IsChecked = true;
            await window.RunAsync().WaitAsync(token);
            if (window._points.Count(point => point.Phase == SpeedTestPhase.Download) != 11 ||
                window._points.Count(point => point.Phase == SpeedTestPhase.Upload) != 8 ||
                window._points.First(point => point.Phase == SpeedTestPhase.Upload).Seconds != 1 ||
                window.DownloadValue.Text != FormatRate(482) || window.UploadValue.Text != FormatRate(94) ||
                window.LatencyValue.Text != Strings.Format(Strings.SpeedTestLatencyReading, 12) ||
                window.RunLabel.Text != Strings.SpeedTestRunAgain ||
                !window.CopyButton.IsEnabled || window._resultText is not { } result ||
                !result.Contains($"example.test{Environment.NewLine}", StringComparison.Ordinal) ||
                !result.Contains($"{Strings.SpeedTestDownload}\t{FormatRate(482)}", StringComparison.Ordinal) ||
                window.Chart.GetTimeAxis() != (5, 2d))
                throw new InvalidOperationException("The completed run did not retain its chart and results.");
            if (!result.StartsWith($"WinMon {AppInfo.Version} - {Strings.SpeedTestTitle}{Environment.NewLine}",
                    StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "The copied network result must start with the WinMon version and tool title.");
            await CaptureAsync("result-dark.png");
            ApplicationTheme.Apply(new MonitorPreferences { Theme = "Light" });
            window.Chart.InvalidateVisual();
            await CaptureAsync("result-light.png");

            window.Provider.SelectedIndex = 1;
            if (window.Consent.IsChecked != false || window.RunButton.IsEnabled || window._points.Count != 0 ||
                window.CopyButton.IsEnabled || window._resultText is not null ||
                window.ConsentText.Text != Strings.SpeedTestCloudflareConsent ||
                window.PrivacyLink.NavigateUri.Host != "www.cloudflare.com" ||
                window.LatencyLabel.Text != Strings.SpeedTestHttpLatency ||
                window.ProviderDetails.Text != Strings.SpeedTestCloudflareDetails ||
                window.Chart.GetTimeAxis() != (5, 0.2))
                throw new InvalidOperationException(
                    "Changing provider did not reset consent and display the Cloudflare details.");
            await CaptureAsync("cloudflare-ready-light.png");
            window.Consent.IsChecked = true;
            await window.RunAsync().WaitAsync(token);
            if (window.ServerUsed.Text != "speed.cloudflare.com" || window.LatencyValue.Text !=
                Strings.Format(Strings.SpeedTestLatencyReading, 12) || window.Chart.GetTimeAxis() != (4, 0.5))
                throw new InvalidOperationException(
                    "The short Cloudflare run did not show its results on a two-second axis.");
            await CaptureAsync("cloudflare-result-light.png");

            var cancelled = window.RunAsync();
            await started.Task.WaitAsync(token);
            if (window._points.Count != 0 || window.Consent.IsEnabled || window.Provider.IsEnabled ||
                window.RunLabel.Text != Strings.StressStop ||
                !ReferenceEquals(window.RunButton.Background, window.FindResource("Raised")) ||
                window.CopyButton.IsEnabled || window._resultText is not null || window._run is not { } run)
                throw new InvalidOperationException("A rerun did not clear the results and enter the running state.");
            window.Stop(run);
            await cancelled.WaitAsync(token);
            if (window.Status.Text != Strings.StressStopped || !window.Consent.IsEnabled ||
                !window.Provider.IsEnabled || !window.RunButton.IsEnabled || window.CopyButton.IsEnabled)
                throw new InvalidOperationException("Stopping did not return the window to a runnable state.");

            await window.RunAsync().WaitAsync(token);
            if (window.Chart.GetTimeAxis() != (6, 2d) || window._points.Count != 2)
                throw new InvalidOperationException(
                    "A Cloudflare run with points after ten seconds must show both phases.");
            await CaptureAsync("cloudflare-slow-result-light.png");

            window.Provider.SelectedIndex = 0;
            window.Consent.IsChecked = true;
            await window.RunAsync().WaitAsync(token);
            var interrupted = Strings.Format(Strings.SpeedTestInterrupted, 200);
            if (window.Status.Text != interrupted || window.UploadValue.Text != Missing ||
                !window.CopyButton.IsEnabled ||
                window._resultText?.Contains(interrupted, StringComparison.Ordinal) != true)
                throw new InvalidOperationException(
                    "An interrupted run must keep its available results and identify the interruption.");
            await CaptureAsync("mlab-interrupted-result-light.png");

            window.Consent.IsChecked = false;
            if (window.RunButton.IsEnabled)
                throw new InvalidOperationException("Withdrawing consent did not disable the test.");

            await VerifyForcedCloseAsync();
            await File.WriteAllTextAsync(Path.Combine(output, "network-speed-smoke.txt"),
                "Passed provider selection, timing explanations, chart ranges, consent, results, rerun, stop, " +
                "and closing again while a test ignores Stop.",
                token);
        }
        finally
        {
            releaseStuck.TrySetResult();
            if (!hostClosed) host.Close();
        }

        async Task VerifyForcedCloseAsync()
        {
            stuck = true;
            window.Consent.IsChecked = true;
            var run = host.RunOrStopAsync(PerformanceTestKind.Network);
            await stuckStarted.Task.WaitAsync(token);
            host.Close();
            await host.Dispatcher.InvokeAsync(() =>
            {
                var prompt = Application.Current.Windows.OfType<MessageDialog>().Single(dialog => dialog.Owner == host);
                prompt.DialogResult = true;
            }, DispatcherPriority.Background, token);
            await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, token);
            if (hostClosed || run.IsCompleted || window.Status.Text != Strings.StressStopping)
                throw new InvalidOperationException("Stop and close must wait while the test is still stopping.");

            host.Close();
            if (!hostClosed)
                throw new InvalidOperationException("Closing again must close without waiting for the test to stop.");
            releaseStuck.TrySetResult();
            await run.WaitAsync(token);
        }

        async Task<SpeedTestResult> MeasureAsync(SpeedTestProvider provider, IProgress<SpeedTestUpdate> progress,
            CancellationToken cancellationToken)
        {
            if (stuck)
            {
                // Model a measurement that does not observe cancellation.
                stuckStarted.TrySetResult();
                await releaseStuck.Task.ConfigureAwait(false);
                return new SpeedTestResult(1, 1, 1, 1);
            }

            var attempt = Interlocked.Increment(ref attempts);
            if (attempt == 3)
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

            var cloudflare = provider == SpeedTestProvider.Cloudflare;
            var server = cloudflare ? "speed.cloudflare.com" : "example.test";
            if (attempt >= 4)
            {
                if (cloudflare)
                {
                    progress.Report(new(SpeedTestPhase.Download, server, new(10.65, 0.075, SpeedTestPhase.Download)));
                    progress.Report(new(SpeedTestPhase.Upload, Point: new(11.1, 0.072, SpeedTestPhase.Upload)));
                }
                else
                {
                    progress.Report(new(SpeedTestPhase.Download, server, new(2, 482, SpeedTestPhase.Download)));
                }

                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background,
                    cancellationToken);
                return cloudflare ? new(0.075, 0.072, 12, 200_000) : new(482, null, 12, 200_000_000, true);
            }

            if (cloudflare) progress.Report(new(SpeedTestPhase.Latency, server));
            progress.Report(new(SpeedTestPhase.Download, server));
            for (var second = 1; second <= 10; second++)
                progress.Report(new(SpeedTestPhase.Download, Point:
                    new SpeedTestPoint(cloudflare ? second * 0.12 : second,
                        second == 1 ? 360 : 480 + second % 3 * 12, SpeedTestPhase.Download)));
            if (!cloudflare)
                progress.Report(new(SpeedTestPhase.Download,
                    Point: new SpeedTestPoint(10.25, 420, SpeedTestPhase.Download)));
            progress.Report(new(SpeedTestPhase.Upload));
            for (var second = 1; second <= 8; second++)
                progress.Report(new(SpeedTestPhase.Upload, Point:
                    new SpeedTestPoint(cloudflare ? second * 0.2 : second,
                        second == 1 ? 52 : 88 + second % 4 * 3, SpeedTestPhase.Upload)));
            // Drain the UI progress callbacks before returning the completed result.
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background,
                cancellationToken);
            return new SpeedTestResult(482, 94, 12, cloudflare ? 144_400_000 : 720_000_000);
        }

        Task CaptureAsync(string file)
        {
            return WindowDiagnostics.CaptureVisualAsync((FrameworkElement)host.Content,
                Path.Combine(output, file), 1, token);
        }
    }
}