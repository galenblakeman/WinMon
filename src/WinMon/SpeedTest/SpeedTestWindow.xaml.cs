using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Navigation;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.SpeedTest;

internal partial class SpeedTestWindow
{
    internal const string Argument = "--network-speed-test";
    internal const string InstanceMutex = @"Local\WinMon.NetworkSpeedTest";
    internal const string ActivationEvent = @"Local\WinMon.NetworkSpeedTest.Show";

    private const string Missing = "—";
    private readonly MonitorPreferences _preferences;
    private readonly Func<IProgress<SpeedTestUpdate>, CancellationToken, Task<SpeedTestResult>> _measure;
    private readonly List<SpeedTestPoint> _points = [];
    private CancellationTokenSource? _run;
    private bool _closed;

    internal SpeedTestWindow(MonitorPreferences preferences,
        Func<IProgress<SpeedTestUpdate>, CancellationToken, Task<SpeedTestResult>>? measure = null)
    {
        _preferences = preferences;
        _measure = measure ?? Ndt7Client.RunAsync;
        InitializeComponent();
        Chart.Points = _points;
        ResetReadings();
        Status.Text = Strings.SpeedTestReady;
        WindowTheme.Attach(this);
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
    }

    internal void Restore()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        _run?.Cancel();
        base.OnClosed(e);
    }

    private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            ApplicationTheme.Apply(_preferences);
            Chart.InvalidateVisual();
        });
    }

    private void OnConsentChanged(object sender, RoutedEventArgs e)
    {
        if (RunButton is not null) RunButton.IsEnabled = Consent.IsChecked == true;
    }

    private void OnPolicyNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("SpeedTest.PolicyOpenFailed: {0}", ex.NativeErrorCode);
            MessageDialog.ShowNotice(this, Strings.SpeedTestOpenPolicyFailed, Strings.SpeedTestTitle);
        }
    }

    private async void OnRunOrStop(object sender, RoutedEventArgs e)
    {
        if (_run is { } running)
        {
            Stop(running);
            return;
        }
        if (Consent.IsChecked == true) await RunAsync();
    }

    private void Stop(CancellationTokenSource running)
    {
        Status.Text = Strings.StressStopping;
        RunButton.IsEnabled = false;
        running.Cancel();
    }

    private async Task RunAsync()
    {
        using var run = new CancellationTokenSource();
        _run = run;
        ResetReadings();
        Consent.IsEnabled = false;
        RunButton.Content = Strings.StressStop;
        Status.Text = Strings.SpeedTestFinding;
        SpeedTestPhase? phase = null;
        var progress = new Progress<SpeedTestUpdate>(update =>
        {
            if (_closed || _run != run || run.IsCancellationRequested) return;
            if (phase != update.Phase)
            {
                Status.Text = update.Phase switch
                {
                    SpeedTestPhase.Download => Strings.SpeedTestDownloading,
                    SpeedTestPhase.Upload => Strings.SpeedTestUploading,
                    _ => Strings.SpeedTestFinding
                };
                phase = update.Phase;
            }

            if (update.Server is { } server) ServerUsed.Text = server;
            if (update.Point is { } point)
            {
                _points.Add(point);
                ChartPlaceholder.Visibility = Visibility.Collapsed;
                Chart.InvalidateVisual();
            }

            if (update.Mbps is { } mbps)
            {
                var readout = update.Phase == SpeedTestPhase.Download ? DownloadValue : UploadValue;
                readout.Text = FormatRate(mbps);
            }
        });

        try
        {
            var result = await Task.Run(() => _measure(progress, run.Token), run.Token);
            if (_closed) return;
            run.Token.ThrowIfCancellationRequested();
            DownloadValue.Text = FormatRate(result.DownloadMbps);
            UploadValue.Text = FormatRate(result.UploadMbps);
            var milliseconds = result.LatencyMs?.ToString("0.#", CultureInfo.CurrentCulture);
            LatencyValue.Text = milliseconds is null ? Strings.Unavailable :
                Strings.Format(Strings.SpeedTestLatencyReading, milliseconds);
            Status.Text = Strings.Format(Strings.SpeedTestComplete, result.Bytes / 1_000_000d);
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or IOException or InvalidDataException or
                                   JsonException or OperationCanceledException or SpeedTestUnavailableException)
        {
            if (_closed) return;
            if (run.IsCancellationRequested)
            {
                // Cancelling a WebSocket can surface as a transport error.
                Status.Text = Strings.StressStopped;
            }
            else if (ex is SpeedTestUnavailableException)
            {
                Status.Text = Strings.SpeedTestNoServer;
            }
            else
            {
                // Exception messages and endpoint URLs can include the provider token.
                Trace.TraceWarning("SpeedTest.RunFailed: {0}", ex.GetType().Name);
                Status.Text = Strings.SpeedTestFailed;
            }
        }
        finally
        {
            _run = null;
            if (!_closed)
            {
                Chart.InvalidateVisual();
                Consent.IsEnabled = true;
                RunButton.Content = Strings.SpeedTestRunAgain;
                RunButton.IsEnabled = Consent.IsChecked == true;
            }
        }
    }

    private void ResetReadings()
    {
        _points.Clear();
        Chart.InvalidateVisual();
        ChartPlaceholder.Visibility = Visibility.Visible;
        ServerUsed.Text = DownloadValue.Text = UploadValue.Text = LatencyValue.Text = Missing;
    }

    private static string FormatRate(double mbps) => Strings.Format(Strings.SpeedTestRate,
        mbps.ToString(mbps < 10 ? "0.#" : "N0", CultureInfo.CurrentCulture));
}
