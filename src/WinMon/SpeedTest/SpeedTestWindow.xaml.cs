using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.SpeedTest;

internal enum SpeedTestProvider { MLab, Cloudflare }

internal partial class SpeedTestWindow
{
    internal const string Argument = "--network-speed-test";
    internal const string InstanceMutex = @"Local\WinMon.NetworkSpeedTest";
    internal const string ActivationEvent = @"Local\WinMon.NetworkSpeedTest.Show";

    private const string Missing = "—";
    private readonly MonitorPreferences _preferences;
    private readonly Func<SpeedTestProvider, IProgress<SpeedTestUpdate>, CancellationToken, Task<SpeedTestResult>> _measure;
    private readonly List<SpeedTestPoint> _points = [];
    private CancellationTokenSource? _run;
    private string? _resultText;
    private bool _closed;

    internal SpeedTestWindow(MonitorPreferences preferences,
        Func<SpeedTestProvider, IProgress<SpeedTestUpdate>, CancellationToken, Task<SpeedTestResult>>? measure = null)
    {
        _preferences = preferences;
        _measure = measure ?? ((provider, progress, token) => provider == SpeedTestProvider.Cloudflare
            ? CloudflareSpeedTestClient.RunAsync(progress, token)
            : Ndt7Client.RunAsync(progress, token));
        InitializeComponent();
        Chart.Points = _points;
        Provider.SelectedIndex = 0;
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

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Provider.SelectedItem is not ComboBoxItem { Tag: SpeedTestProvider provider }) return;

        var cloudflare = provider == SpeedTestProvider.Cloudflare;
        Consent.IsChecked = false;
        ProviderDetails.Text = cloudflare ? Strings.SpeedTestCloudflareDetails : Strings.SpeedTestMLabDetails;
        Chart.UseAdaptiveTimeAxis = cloudflare;
        ConsentText.Text = cloudflare ? Strings.SpeedTestCloudflareConsent : Strings.SpeedTestConsent;
        PrivacyText.Text = cloudflare ? Strings.SpeedTestCloudflarePrivacy : Strings.SpeedTestPrivacy;
        PrivacyLink.NavigateUri = new(cloudflare
            ? "https://www.cloudflare.com/privacypolicy/"
            : "https://www.measurementlab.net/privacy/");
        TermsText.Text = cloudflare ? Strings.SpeedTestCloudflareTerms : Strings.SpeedTestTerms;
        TermsLink.NavigateUri = new(cloudflare
            ? "https://www.cloudflare.com/website-terms/"
            : "https://www.measurementlab.net/aup/");
        LatencyLabel.Text = cloudflare ? Strings.SpeedTestHttpLatency : Strings.SpeedTestLatency;
        LatencyReading.ToolTip = cloudflare ? Strings.SpeedTestHttpLatencyHelp : Strings.SpeedTestLatencyHelp;
        SetRunButton(Strings.StressStart, active: false);
        Status.Text = Strings.SpeedTestReady;
        ResetReadings();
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
        if (Consent.IsChecked != true ||
            Provider.SelectedItem is not ComboBoxItem { Tag: SpeedTestProvider provider } providerItem) return;

        using var run = new CancellationTokenSource();
        _run = run;
        ResetReadings();
        Provider.IsEnabled = false;
        Consent.IsEnabled = false;
        SetRunButton(Strings.StressStop, active: true);
        Status.Text = provider == SpeedTestProvider.Cloudflare
            ? Strings.SpeedTestMeasuringLatency : Strings.SpeedTestFinding;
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
                    SpeedTestPhase.Latency => Strings.SpeedTestMeasuringLatency,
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
            var result = await Task.Run(() => _measure(provider, progress, run.Token), run.Token);
            if (_closed) return;
            run.Token.ThrowIfCancellationRequested();
            DownloadValue.Text = result.DownloadMbps is { } download ? FormatRate(download) : Missing;
            UploadValue.Text = result.UploadMbps is { } upload ? FormatRate(upload) : Missing;
            var milliseconds = result.LatencyMs?.ToString("0.#", CultureInfo.CurrentCulture);
            LatencyValue.Text = milliseconds is null ? Strings.Unavailable :
                Strings.Format(Strings.SpeedTestLatencyReading, milliseconds);
            Status.Text = Strings.Format(result.Interrupted ? Strings.SpeedTestInterrupted : Strings.SpeedTestComplete,
                result.Bytes / 1_000_000d);
            _resultText = string.Join(Environment.NewLine, AppInfo.ToolResultTitle(Strings.SpeedTestTitle),
                $"{Strings.SpeedTestProvider}\t{providerItem.Content}",
                $"{Strings.SpeedTestServerUsed}\t{ServerUsed.Text}",
                $"{Strings.SpeedTestDownload}\t{DownloadValue.Text}",
                $"{Strings.SpeedTestUpload}\t{UploadValue.Text}",
                $"{LatencyLabel.Text}\t{LatencyValue.Text}",
                Status.Text);
            CopyButton.IsEnabled = true;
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
                Trace.TraceWarning($"SpeedTest.RunFailed: {provider} {phase ?? SpeedTestPhase.FindingServer} {ex.GetType().Name}");
                Status.Text = Strings.SpeedTestFailed;
            }
        }
        finally
        {
            _run = null;
            if (!_closed)
            {
                Chart.InvalidateVisual();
                Provider.IsEnabled = true;
                Consent.IsEnabled = true;
                SetRunButton(Strings.SpeedTestRunAgain, active: false);
                RunButton.IsEnabled = Consent.IsChecked == true;
            }
        }
    }

    private void ResetReadings()
    {
        _resultText = null;
        CopyButton.IsEnabled = false;
        _points.Clear();
        Chart.InvalidateVisual();
        ChartPlaceholder.Visibility = Visibility.Visible;
        ServerUsed.Text = DownloadValue.Text = UploadValue.Text = LatencyValue.Text = Missing;
    }

    private void SetRunButton(string label, bool active)
    {
        RunLabel.Text = label;
        RunButton.SetResourceReference(Control.BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(Control.ForegroundProperty, active ? "Text" : "AccentButtonText");
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_resultText is not { } result) return;
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, result), true);
        }
        catch (ExternalException ex)
        {
            Trace.TraceWarning("SpeedTest.ClipboardFailed: {0}", ex.ErrorCode);
            MessageDialog.ShowNotice(this, Strings.TheClipboardIsUnavailableTryCopyAgain, Strings.CopyResult);
        }
    }

    private static string FormatRate(double mbps) => Strings.Format(Strings.SpeedTestRate,
        mbps.ToString(mbps < 10 ? "0.#" : "N0", CultureInfo.CurrentCulture));
}
