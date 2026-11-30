using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Stress;

internal partial class StressTestWindow
{
    internal const string ActivationEvent = @"Local\WinMon.StressTest.Show";
    private readonly MonitorPreferences _preferences;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<StressPoint> _points = [];
    private CancellationTokenSource? _run;
    private StressOutcome? _stopReason, _outcome;
    private double? _cpuLimit, _gpuLimit, _cpuPeak, _gpuPeak, _cpuUsagePeak, _gpuUsagePeak;
    private double? _cpuPercent, _gpuPercent, _cpuTemperature, _gpuTemperature;
    private long _lastSample;
    private int _duration;
    private bool _closed;
    private bool _initialized;

    internal StressTestWindow(MonitorPreferences preferences)
    {
        _preferences = preferences;
        InitializeComponent();
        var processors = Environment.ProcessorCount;
        Workers.ItemsSource = Enumerable.Range(1, processors)
            .Select(count => new Choice(count, Strings.Format(Strings.StressWorkerCount, count, processors))).ToArray();
        Workers.SelectedIndex = Math.Max(1, processors / 2) - 1;
        Durations.ItemsSource = new[] { 1, 3, 5, 10, 15, 30 }
            .Select(minutes => new Choice(minutes * 60, Strings.Format(Strings.StressMinutes, minutes))).ToArray();
        Durations.SelectedIndex = 0;
        var unit = preferences.TemperatureUnit == TemperatureUnit.Fahrenheit ? "°F" : "°C";
        CpuLimitLabel.Text = Strings.Format(Strings.StressLimitLabel, Strings.CPU, unit);
        GpuLimitLabel.Text = Strings.Format(Strings.StressLimitLabel, Strings.GPU, unit);
        Chart.Points = _points;
        Chart.UseSeriesPatterns = preferences.ChartPalette == "Colorblind";
        WindowTheme.Attach(this);
        _initialized = true;
        UpdateSelection();
        SetStatus(Strings.StressReady);
        SetRunButton(Strings.StressStart, active: false);
        _watchdog.Tick += OnWatchdog;
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private bool UsesCpu => GpuMode.IsChecked != true;
    private bool UsesGpu => CpuMode.IsChecked != true;
    private WindowsGpuDevice? Adapter => Adapters.SelectedItem as WindowsGpuDevice;

    internal void Restore()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        var token = _lifetime.Token;
        using var telemetry = new WindowsStressTelemetry();
        await using var sensors = new CpuTemperatureClient();
        _watchdog.Start();
        try
        {
            var devices = await Task.Run(() => WindowsGpuDevices.Discover()
                .Where(device => device.Adapter.EndsWith("/0", StringComparison.Ordinal) &&
                                 WindowsStressGraphics.SupportsAdapter(device.Adapter)).ToArray(), token);
            if (token.IsCancellationRequested) return;
            Adapters.ItemsSource = devices;
            Adapters.SelectedItem = devices.FirstOrDefault(device => device.Id == _preferences.GpuDeviceId) ??
                                    devices.FirstOrDefault();
            GpuMode.IsEnabled = BothMode.IsEnabled = devices.Length != 0;
            if (devices.Length == 0)
                GpuMode.ToolTip = BothMode.ToolTip = Strings.StressGpuUnavailable;

            var restore = sensors.RestoreAsync(_preferences.CpuTemperatureMonitoringEnabled, token);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                var adapter = UsesGpu ? Adapter : null;
                var cpu = UsesCpu;
                var metrics = await Task.Run(() => telemetry.Read(cpu, adapter), token);
                if (token.IsCancellationRequested) break;
                if (cpu != UsesCpu || adapter != (UsesGpu ? Adapter : null)) continue;
                UpdateReadings(metrics.Cpu, metrics.Gpu, cpu ? sensors.Reading?.Celsius : null,
                    metrics.GpuTemperature);
            } while (await timer.WaitForNextTickAsync(token));

            await restore;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Trace.TraceWarning("Stress test telemetry failed: {0}", ex);
            if (!_closed) UpdateReadings(null, null, null, null);
        }
        finally
        {
            _lifetime.Dispose();
        }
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

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _watchdog.Stop();
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        if (!_lifetime.IsCancellationRequested)
        {
            try { _lifetime.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        _run?.Cancel();
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return;
        ClearResult();
        _lastSample = 0;
        UpdateReadings(null, null, null, null);
        UpdateSelection();
        SetStatus(Strings.StressReady);
    }

    private void UpdateSelection()
    {
        WorkersField.Visibility = CpuLimitField.Visibility = CpuLabel.Visibility = CpuUsage.Visibility =
            CpuTemperature.Visibility = CpuPeak.Visibility = UsesCpu ? Visibility.Visible : Visibility.Collapsed;
        AdapterField.Visibility = GpuLimitField.Visibility = GpuLabel.Visibility = GpuUsage.Visibility =
            GpuTemperature.Visibility = GpuPeak.Visibility = UsesGpu ? Visibility.Visible : Visibility.Collapsed;
        UtilizationHeader.Text = Strings.StressUtilization;
        GpuMode.IsEnabled = BothMode.IsEnabled = Adapter is not null;
        UpdateLimitFields();
        RunButton.IsEnabled = !UsesGpu || Adapter is not null;
    }

    private void UpdateLimitFields()
    {
        CpuLimit.IsEnabled = HasFreshSample && _cpuTemperature is not null || !string.IsNullOrWhiteSpace(CpuLimit.Text);
        GpuLimit.IsEnabled = HasFreshSample && _gpuTemperature is not null || !string.IsNullOrWhiteSpace(GpuLimit.Text);
    }

    private bool HasFreshSample => _lastSample != 0 && Stopwatch.GetElapsedTime(_lastSample) < TimeSpan.FromSeconds(4);

    private async void OnRunOrStop(object sender, RoutedEventArgs e) => await RunOrStopAsync();

    private async Task RunOrStopAsync()
    {
        if (_run is not null)
        {
            Stop(StressOutcome.Stopped);
            return;
        }

        if (!TryLimit(CpuLimit, UsesCpu, _cpuTemperature, out _cpuLimit) ||
            !TryLimit(GpuLimit, UsesGpu, _gpuTemperature, out _gpuLimit))
            return;

        var workers = UsesCpu ? ((Choice)Workers.SelectedItem).Value : 0;
        var adapter = UsesGpu ? Adapter?.Adapter : null;
        _duration = ((Choice)Durations.SelectedItem).Value;
        if (!StressWorker.ValidSettings(workers, _duration, adapter) || UsesGpu && adapter is null) return;

        ClearResult();
        Settings.IsEnabled = false;
        SetRunButton(Strings.StressStop, active: true);
        SetStatus(Strings.StressStarting);
        using var run = new CancellationTokenSource();
        _run = run;
        StressOutcome outcome;
        try
        {
            outcome = await Task.Run(() => StressWorker.SuperviseAsync(workers, _duration, adapter, () =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed || run.IsCancellationRequested) return;
                    _elapsed.Restart();
                    UpdateRunningStatus();
                }), run.Token));
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            outcome = _stopReason ?? StressOutcome.Stopped;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Stress test worker failed: {0}", ex);
            outcome = StressOutcome.Failed;
        }
        finally
        {
            _elapsed.Stop();
            _run = null;
        }

        if (_closed) return;
        _outcome = _stopReason ?? outcome;
        Chart.Seconds = _outcome == StressOutcome.Completed ? _duration : _elapsed.Elapsed.TotalSeconds;
        Chart.InvalidateVisual();
        Settings.IsEnabled = true;
        RunButton.IsEnabled = true;
        SetRunButton(Strings.StressAgain, active: false);
        UtilizationHeader.Text = Strings.StressPeakUtilization;
        RefreshReadouts();
        SetStatus(Strings.Format(Strings.StressEndStatus, OutcomeText(_outcome.Value),
            FormatTime(_outcome == StressOutcome.Completed ? TimeSpan.FromSeconds(_duration) : _elapsed.Elapsed)));
    }

    private bool TryLimit(TextBox input, bool applies, double? temperature, out double? limit)
    {
        limit = null;
        if (!applies || string.IsNullOrWhiteSpace(input.Text)) return true;
        if (!HasFreshSample || temperature is null)
        {
            SetStatus(Strings.StressSensorRequired);
            input.Focus();
            return false;
        }

        if (StressLimits.TryParse(input.Text, _preferences.TemperatureUnit, CultureInfo.CurrentCulture, out var value))
        {
            limit = value;
            if (temperature.Value < value) return true;
            SetStatus(Strings.StressLimitReached);
            input.Focus();
            return false;
        }

        SetStatus(Strings.StressInvalidLimit);
        input.Focus();
        return false;
    }

    private void OnWatchdog(object? sender, EventArgs e)
    {
        if (!HasFreshSample) UpdateLimitFields();
        if (_run is not { IsCancellationRequested: false }) return;
        if (!HasFreshSample && (_cpuLimit is not null || _gpuLimit is not null))
            Stop(StressOutcome.SensorLost);
        else if (_elapsed.IsRunning)
            UpdateRunningStatus();
    }

    private void UpdateReadings(double? cpu, double? gpu, double? cpuTemperature, double? gpuTemperature)
    {
        _lastSample = Stopwatch.GetTimestamp();
        (_cpuPercent, _gpuPercent, _cpuTemperature, _gpuTemperature) = (cpu, gpu, cpuTemperature, gpuTemperature);
        if (_run is { IsCancellationRequested: false })
        {
            if (StressLimits.Check(_cpuLimit, _gpuLimit, cpuTemperature, gpuTemperature) is { } reason)
                Stop(reason);

            if (_elapsed.IsRunning)
            {
                (_cpuPeak, _gpuPeak) = (Peak(_cpuPeak, cpuTemperature), Peak(_gpuPeak, gpuTemperature));
                (_cpuUsagePeak, _gpuUsagePeak) = (Peak(_cpuUsagePeak, cpu), Peak(_gpuUsagePeak, gpu));
                Chart.Seconds = _elapsed.Elapsed.TotalSeconds;
                _points.Add(new StressPoint(Chart.Seconds, cpu, gpu));
                ChartPlaceholder.Visibility = Visibility.Collapsed;
                Chart.InvalidateVisual();
            }
        }

        UpdateLimitFields();
        if (_outcome is null) RefreshReadouts();
    }

    private void RefreshReadouts()
    {
        CpuUsage.Text = Percent(_outcome is null ? _cpuPercent : _cpuUsagePeak);
        GpuUsage.Text = Percent(_outcome is null ? _gpuPercent : _gpuUsagePeak);
        CpuTemperature.Text = _outcome is null ? Temperature(_cpuTemperature) : "—";
        GpuTemperature.Text = _outcome is null ? Temperature(_gpuTemperature) : "—";
        CpuPeak.Text = Temperature(_cpuPeak);
        GpuPeak.Text = Temperature(_gpuPeak);
    }

    private void ClearResult()
    {
        _outcome = _stopReason = null;
        _cpuPeak = _gpuPeak = _cpuUsagePeak = _gpuUsagePeak = null;
        _elapsed.Reset();
        _points.Clear();
        Chart.Seconds = 0;
        Chart.InvalidateVisual();
        ChartPlaceholder.Visibility = Visibility.Visible;
        UtilizationHeader.Text = Strings.StressUtilization;
        SetRunButton(Strings.StressStart, active: false);
        RefreshReadouts();
    }

    private void Stop(StressOutcome reason)
    {
        if (_run is not { IsCancellationRequested: false } run) return;
        _stopReason = reason;
        RunButton.IsEnabled = false;
        SetStatus(Strings.StressStopping);
        run.Cancel();
    }

    private void UpdateRunningStatus() => Status.Text = Strings.Format(Strings.StressRunning,
        FormatTime(_elapsed.Elapsed), FormatTime(TimeSpan.FromSeconds(Math.Max(0, _duration - _elapsed.Elapsed.TotalSeconds))));

    private void SetStatus(string status) => Status.Text = status;

    private void SetRunButton(string label, bool active)
    {
        RunLabel.Text = label;
        RunButton.SetResourceReference(Control.BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(Control.ForegroundProperty, active ? "Text" : "AccentButtonText");
    }

    private string Temperature(double? value) => value is null ? Strings.Unavailable :
        GaugeReadoutText.Temperature(value, _preferences.TemperatureUnit);

    private static string Percent(double? value) => value is { } percent
        ? (percent / 100).ToString("P0", CultureInfo.CurrentCulture)
        : Strings.Unavailable;

    private static double? Peak(double? maximum, double? value) =>
        value is null ? maximum : maximum is null ? value : Math.Max(value.Value, maximum.Value);

    private static string FormatTime(TimeSpan duration) => duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    private static string OutcomeText(StressOutcome result) => result switch
    {
        StressOutcome.Completed => Strings.StressCompleted,
        StressOutcome.Stopped => Strings.StressStopped,
        StressOutcome.TemperatureLimit => Strings.StressLimitReached,
        StressOutcome.SensorLost => Strings.StressSensorLost,
        StressOutcome.GpuUnavailable => Strings.StressGpuUnavailable,
        StressOutcome.GpuDeviceLost => Strings.StressGpuLost,
        _ => Strings.StressFailed
    };

    private sealed record Choice(int Value, string Label)
    {
        public override string ToString() => Label;
    }
}
