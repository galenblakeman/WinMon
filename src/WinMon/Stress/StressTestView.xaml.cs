using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.PerformanceTests;
using WinMon.Preferences;

namespace WinMon.Stress;

internal partial class StressTestView : PerformanceTestPage
{
    internal delegate Task<StressOutcome> StressSupervisor(int workers, int seconds, string? adapter,
        Action<int> ready, Action<byte[]> preview, Action<StressWork> work, CancellationToken token);

    private readonly MonitorPreferences _preferences;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(1) };

    private readonly DispatcherTimer _previewTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(125)
    };

    private readonly List<StressPoint> _points = [];
    private CancellationTokenSource? _run;
    private StressSafety? _safety;
    private StressOutcome? _stopReason, _outcome;
    private double? _cpuLimit, _gpuLimit, _cpuPeak, _gpuPeak, _cpuUsagePeak, _gpuUsagePeak;
    private double? _cpuPercent, _gpuPercent, _cpuTemperature, _gpuTemperature;
    private double? _cpuTemperatureForDisplay;
    private long _lastSample;
    private int _duration;
    private int? _worker;
    private StressWork? _resultWork;
    private string? _resultText;
    private byte[]? _previewFrame;
    private bool _closed;
    private readonly bool _initialized;

    internal StressTestView(MonitorPreferences preferences)
    {
        _preferences = preferences;
        InitializeComponent();
        EnableCopy(OnCopy);
        Durations.ItemsSource = new[] { 1, 3, 5, 10, 15, 30 }
            .Select(minutes => new Choice(minutes * 60, Strings.Format(Strings.StressMinutes, minutes))).ToArray();
        Durations.SelectedIndex = 0;
        GpuWorkloads.ItemsSource = new[]
        {
            new Choice((int)WindowsStressPhase.Automatic, Strings.StressGpuAutomatic),
            new Choice((int)WindowsStressPhase.Shader, Strings.StressGpuShader),
            new Choice((int)WindowsStressPhase.Geometry, Strings.StressGpuGeometry),
            new Choice((int)WindowsStressPhase.Texture, Strings.StressGpuTexture)
        };
        GpuWorkloads.SelectedIndex = 0;
        var unit = preferences.TemperatureUnit == TemperatureUnit.Fahrenheit ? "°F" : "°C";
        CpuLimitLabel.Text = Strings.Format(Strings.StressLimitLabel, Strings.CPU, unit);
        GpuLimitLabel.Text = Strings.Format(Strings.StressLimitLabel, Strings.GPU, unit);
        Chart.Points = _points;
        Chart.TemperatureUnit = preferences.TemperatureUnit;
        Chart.UseSeriesPatterns = preferences.ChartPalette == "Colorblind";
        _initialized = true;
        UpdateSelection();
        SetStatus(Strings.StressReady);
        SetRunButton(Strings.StressStart, false);
        _watchdog.Tick += OnWatchdog;
        _previewTimer.Tick += ShowPreview;
        Loaded += OnLoaded;
    }

    private WindowsStressPhase GpuWorkload => (WindowsStressPhase)((Choice)GpuWorkloads.SelectedItem).Value;

    private static string PhaseName(WindowsStressPhase phase) => phase switch
    {
        WindowsStressPhase.Shader => Strings.StressGpuShader,
        WindowsStressPhase.Geometry => Strings.StressGpuGeometry,
        WindowsStressPhase.Texture => Strings.StressGpuTexture,
        _ => Strings.StressGpuAutomatic
    };

    private bool UsesCpu => GpuMode.IsChecked != true;
    private bool UsesGpu => CpuMode.IsChecked != true;
    private WindowsGpuDevice? Adapter => Adapters.SelectedItem as WindowsGpuDevice;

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
            SetAdapters(devices);

            var restore = sensors.RestoreAsync(_preferences.CpuTemperatureMonitoringEnabled, token);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                var adapter = UsesGpu ? Adapter : null;
                var cpu = UsesCpu;
                var worker = _worker;
                var safety = _safety;
                var (metrics, temperatures, timestamp) = await Task.Run(() =>
                {
                    var metrics = telemetry.Read(cpu, adapter, worker);
                    var timestamp = Stopwatch.GetTimestamp();
                    var temperatures = cpu ? sensors.GetReadings(timestamp) : default;
                    safety?.Observe(timestamp, temperatures.Fresh?.Celsius, metrics.GpuTemperature);
                    return (metrics, temperatures, timestamp);
                }, token);
                if (token.IsCancellationRequested) break;
                if (!MatchesSelection(cpu, adapter)) continue;
                UpdateReadings(metrics.Cpu, metrics.Gpu, temperatures.Fresh?.Celsius, metrics.GpuTemperature,
                    worker == _worker ? metrics.WorkerGpu : null, metrics.Processors, temperatures.Display?.Celsius,
                    timestamp);
            } while (await timer.WaitForNextTickAsync(token));

            await restore;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Stress test telemetry failed: {0}", ex);
            if (!_closed)
            {
                if (Adapter is null) CpuMode.IsChecked = true;
                UpdateReadings(null, null, null, null);
            }
        }
        finally
        {
            _lifetime.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool MatchesSelection(bool cpu, WindowsGpuDevice? adapter)
    {
        return cpu == UsesCpu && adapter == (UsesGpu ? Adapter : null);
    }

    private void SetAdapters(WindowsGpuDevice[] devices)
    {
        Adapters.ItemsSource = devices;
        WindowsGpuDevice? preferred = null;
        foreach (var device in devices)
        {
            if (device.Id != _preferences.GpuDeviceId) continue;
            preferred = device;
            break;
        }

        Adapters.SelectedItem = preferred ?? devices.FirstOrDefault();
        GpuMode.IsEnabled = BothMode.IsEnabled = devices.Length != 0;
        if (devices.Length == 0)
        {
            GpuMode.ToolTip = BothMode.ToolTip = Strings.StressGpuUnavailable;
            CpuMode.IsChecked = true;
        }
    }

    internal override void RefreshChart()
    {
        Chart.InvalidateVisual();
    }

    internal override void ClosePage()
    {
        _closed = true;
        _watchdog.Stop();
        _previewTimer.Stop();
        if (!_lifetime.IsCancellationRequested)
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

        _run?.Cancel();
    }

    internal void StartRunForFixture(CancellationTokenSource run, int duration)
    {
        _run = run;
        _duration = duration;
        _elapsed.Start();
    }

    internal void TickWatchdogForFixture()
    {
        OnWatchdog(this, EventArgs.Empty);
    }

    internal string CompleteRunForFixture(StressOutcome outcome, StressWork work)
    {
        _outcome = outcome;
        _resultWork = work;
        ShowThroughput();
        RefreshReadouts();
        return FormatResult();
    }

    internal bool IsLifetimeCancellationRequestedForFixture => _lifetime.IsCancellationRequested;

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
        CpuLimitField.Visibility = CpuLabel.Visibility = CpuUsage.Visibility =
            CpuTemperature.Visibility = CpuPeak.Visibility = UsesCpu ? Visibility.Visible : Visibility.Collapsed;
        GpuPreviewPanel.Visibility = AdapterField.Visibility = GpuLimitField.Visibility = GpuLabel.Visibility =
            GpuUsage.Visibility =
                GpuTemperature.Visibility = GpuPeak.Visibility = UsesGpu ? Visibility.Visible : Visibility.Collapsed;
        GpuAdvanced.Visibility = GpuPhaseLabel.Visibility = UsesGpu ? Visibility.Visible : Visibility.Collapsed;
        GpuPhaseLabel.Text = UsesGpu ? PhaseName(GpuWorkload) : "";
        CpuPreviewPanel.Visibility = UsesGpu ? Visibility.Collapsed : Visibility.Visible;
        PreviewLabel.Text = UsesGpu ? Strings.StressGpuPreview : Strings.ChartLogicalProcessors;
        UtilizationHeader.Text = Strings.StressUtilization;
        GpuMode.IsEnabled = BothMode.IsEnabled = Adapter is not null;
        UpdateLimitFields();
        RunButton.IsEnabled = !UsesGpu || Adapter is not null;
    }

    private void UpdateLimitFields()
    {
        CpuLimit.IsEnabled =
            (HasFreshSample && _cpuTemperature is not null) || !string.IsNullOrWhiteSpace(CpuLimit.Text);
        GpuLimit.IsEnabled =
            (HasFreshSample && _gpuTemperature is not null) || !string.IsNullOrWhiteSpace(GpuLimit.Text);
    }

    private bool HasFreshSample => _lastSample != 0 && Stopwatch.GetElapsedTime(_lastSample) < StressSafety.Freshness;

    internal override Task RunOrStopAsync()
    {
        return RunOrStopAsync(null);
    }

    internal async Task RunOrStopAsync(StressSupervisor? supervise)
    {
        if (_run is not null)
        {
            Stop(StressOutcome.Stopped);
            return;
        }

        if (!TryReadLimits()) return;

        var workload = GpuWorkload;
        var workers = UsesCpu ? Environment.ProcessorCount : 0;
        var adapter = UsesGpu ? Adapter?.Adapter : null;
        _duration = ((Choice)Durations.SelectedItem).Value;
        if (!StressWorker.ValidSettings(workers, _duration, adapter) || (UsesGpu && adapter is null)) return;

        ClearResult();
        Chart.CpuLimit = _cpuLimit;
        Chart.GpuLimit = _gpuLimit;
        Settings.IsEnabled = false;
        SetRunButton(Strings.StressStop, true);
        SetStatus(Strings.StressStarting);
        using var run = new CancellationTokenSource();
        _run = run;
        var safety = _safety = CreateSafety(run);
        if (adapter is not null) _previewTimer.Start();
        StressOutcome outcome;
        StressWork? work = null;
        try
        {
            outcome = await Task.Run(() =>
            {
                Action<int> ready = worker => Dispatcher.BeginInvoke(() =>
                {
                    if (_closed || run.IsCancellationRequested) return;
                    _worker = worker;
                    _elapsed.Restart();
                    UpdateRunningStatus();
                });
                Action<byte[]> preview = frame => Interlocked.Exchange(ref _previewFrame, frame);
                Action<StressWork> record = sample => work = sample;
                return supervise is null
                    ? StressWorker.SuperviseAsync(workers, _duration, adapter, ready, preview, record, run.Token,
                        workload: workload)
                    : supervise(workers, _duration, adapter, ready, preview, record, run.Token);
            });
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
            safety?.Dispose();
            _safety = null;
            _elapsed.Stop();
            _previewTimer.Stop();
            _worker = null;
            _run = null;
        }

        if (_closed) return;
        PublishResult(safety, outcome, work);
    }

    private bool TryReadLimits()
    {
        return TryLimit(CpuLimit, UsesCpu, _cpuTemperature, out _cpuLimit) &&
               TryLimit(GpuLimit, UsesGpu, _gpuTemperature, out _gpuLimit);
    }

    private StressSafety? CreateSafety(CancellationTokenSource run)
    {
        return _cpuLimit is not null || _gpuLimit is not null
            ? new StressSafety(run, _cpuLimit, _gpuLimit, _lastSample)
            : null;
    }

    private void PublishResult(StressSafety? safety, StressOutcome outcome, StressWork? work)
    {
        if (safety is not null)
        {
            var (cpu, gpu) = safety.StopTemperatures;
            (_cpuPeak, _gpuPeak) = (Peak(_cpuPeak, cpu), Peak(_gpuPeak, gpu));
        }

        ShowPreview(null, EventArgs.Empty);
        _outcome = safety?.Reason ?? _stopReason ?? outcome;
        _resultWork = work;
        ShowThroughput();
        Chart.Seconds = _outcome == StressOutcome.Completed ? _duration : _elapsed.Elapsed.TotalSeconds;
        Chart.InvalidateVisual();
        Settings.IsEnabled = true;
        RunButton.IsEnabled = true;
        SetRunButton(Strings.StressAgain, false);
        UtilizationHeader.Text = Strings.StressPeakUtilization;
        RefreshReadouts();
        SetStatus(Strings.Format(Strings.StressEndStatus, OutcomeText(_outcome.Value),
            FormatTime(_outcome == StressOutcome.Completed ? TimeSpan.FromSeconds(_duration) : _elapsed.Elapsed)));
        _resultText = FormatResult();
        CopyButton.IsEnabled = true;
    }

    private string FormatResult()
    {
        var workload = BothMode.IsChecked == true ? Strings.StressBoth : UsesGpu ? Strings.GPU : Strings.CPU;
        var lines = new List<string>
            { AppInfo.ToolResultTitle(Strings.StressTitle), Status.Text, $"{Strings.StressWorkload}\t{workload}" };
        if (UsesGpu && Adapter is { } adapter)
        {
            lines.Add($"{Strings.GPU}\t{adapter.Name}");
            lines.Add($"{Strings.StressGpuWorkload}\t{PhaseName(GpuWorkload)}");
        }

        lines.Add($"{Strings.StressWorkload}\t{Strings.StressPeakUtilization}\t{Strings.StressPeakTemperature}");
        if (UsesCpu) lines.Add($"{Strings.CPU}\t{CpuUsage.Text}\t{CpuPeak.Text}");
        if (UsesGpu) lines.Add($"{Strings.StressGpu3D}\t{GpuUsage.Text}\t{GpuPeak.Text}");

        if (ThroughputHeader.Visibility == Visibility.Visible)
        {
            lines.Add(ThroughputHeader.Text);
            if (CpuThroughput.Visibility == Visibility.Visible) lines.Add($"{Strings.CPU}\t{CpuThroughput.Text}");
            if (GpuThroughput.Visibility == Visibility.Visible) lines.Add($"{Strings.GPU}\t{GpuThroughput.Text}");
        }

        return string.Join(Environment.NewLine, lines);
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
            Trace.TraceWarning("StressTest.ClipboardFailed: {0}", ex.ErrorCode);
            MessageDialog.ShowNotice(Window.GetWindow(this), Strings.TheClipboardIsUnavailableTryCopyAgain,
                Strings.CopyResult);
        }
    }

    internal bool TryLimit(TextBox input, bool applies, double? temperature, out double? limit)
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
        if (_elapsed.IsRunning)
            UpdateRunningStatus();
    }

    internal void UpdateReadings(double? cpu, double? gpu, double? cpuTemperature, double? gpuTemperature,
        double? workerGpu = null, IReadOnlyList<double?>? processors = null, double? cpuTemperatureForDisplay = null,
        long timestamp = 0)
    {
        _lastSample = timestamp;
        (_cpuPercent, _gpuPercent, _cpuTemperature, _gpuTemperature) = (cpu, gpu, cpuTemperature, gpuTemperature);
        _cpuTemperatureForDisplay = cpuTemperatureForDisplay ?? cpuTemperature;
        if (_run is { IsCancellationRequested: false })
            if (_elapsed.IsRunning)
            {
                (_cpuPeak, _gpuPeak) = (Peak(_cpuPeak, cpuTemperature), Peak(_gpuPeak, gpuTemperature));
                (_cpuUsagePeak, _gpuUsagePeak) = (Peak(_cpuUsagePeak, cpu), Peak(_gpuUsagePeak, gpu));
                Chart.Seconds = _elapsed.Elapsed.TotalSeconds;
                _points.Add(new StressPoint(Chart.Seconds, cpu, gpu, workerGpu, _cpuTemperatureForDisplay,
                    gpuTemperature));
                ChartPlaceholder.Visibility = Visibility.Collapsed;
                Chart.InvalidateVisual();
            }

        UpdateLimitFields();
        if (_outcome is null)
        {
            RefreshReadouts();
            if (!UsesGpu) UpdateCpuPreview(processors);
        }
    }

    private void UpdateCpuPreview(IReadOnlyList<double?>? processors)
    {
        CpuPreviewUnavailable.Visibility = processors is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        var readings = processors?.Select((percent, index) =>
        {
            var rounded = percent is { } value ? Math.Round(value) : (double?)null;
            return new ProcessorReading(Strings.Format(Strings.LogicalProcessorLabel, index),
                rounded is null ? "—" : Percent(rounded), rounded);
        }).ToArray();
        if (ProcessorPreview.ItemsSource is ProcessorReading[] previous && readings is not null &&
            previous.AsSpan().SequenceEqual(readings)) return;
        ProcessorPreview.ItemsSource = readings;
    }

    private void RefreshReadouts()
    {
        CpuUsage.Text = Percent(_outcome is null ? _cpuPercent : _cpuUsagePeak);
        GpuUsage.Text = Percent(_outcome is null ? _gpuPercent : _gpuUsagePeak);
        CpuTemperature.Text = _outcome is null ? Temperature(_cpuTemperatureForDisplay) : "—";
        GpuTemperature.Text = _outcome is null ? Temperature(_gpuTemperature) : "—";
        CpuPeak.Text = Temperature(_cpuPeak);
        GpuPeak.Text = Temperature(_gpuPeak);
    }

    private void ClearResult()
    {
        _resultText = null;
        CopyButton.IsEnabled = false;
        _outcome = _stopReason = null;
        _resultWork = null;
        ShowThroughput();
        _cpuPeak = _gpuPeak = _cpuUsagePeak = _gpuUsagePeak = null;
        _elapsed.Reset();
        _points.Clear();
        Chart.Seconds = 0;
        Chart.CpuLimit = Chart.GpuLimit = null;
        Chart.InvalidateVisual();
        ChartPlaceholder.Visibility = Visibility.Visible;
        ClearPreview();
        UpdateCpuPreview(null);
        UtilizationHeader.Text = Strings.StressUtilization;
        SetRunButton(Strings.StressStart, false);
        RefreshReadouts();
    }

    private void ShowThroughput()
    {
        var cpu = _resultWork is { CpuIterations: > 0 } && UsesCpu;
        var gpu = _resultWork is { GpuPixels: > 0 } && UsesGpu;
        ThroughputColumn.Width = cpu || gpu ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);
        ThroughputHeader.Visibility = cpu || gpu ? Visibility.Visible : Visibility.Collapsed;
        CpuThroughput.Visibility = cpu ? Visibility.Visible : Visibility.Collapsed;
        GpuThroughput.Visibility = gpu ? Visibility.Visible : Visibility.Collapsed;
        if (_resultWork is not { } work) return;

        ThroughputHeader.Text = Strings.Format(_outcome == StressOutcome.Completed
            ? Strings.StressThroughput
            : Strings.StressPartialThroughput, StressWork.Version);
        if (cpu) CpuThroughput.Text = Strings.Format(Strings.StressCpuThroughput, work.CpuMillionsPerMinute);
        if (gpu)
        {
            GpuThroughput.Text = work.Phases is { } phases
                ? string.Join(Environment.NewLine, phases.Where(phase => phase.MeasurementTicks > 0)
                    .Select(phase => $"{PhaseName(phase.Phase)}" +
                        (phase.Phase == WindowsStressPhase.Texture && work.TextureBytes > 0
                            ? $" ({Strings.Format(Strings.MiB, work.TextureBytes / (1024d * 1024))})" : "") +
                        $" — {Strings.Format(Strings.StressGpuThroughput, phase.BillionsPerMinute)}"))
                : Strings.Format(Strings.StressGpuThroughput, work.GpuBillionsPerMinute);
        }
    }

    private void ShowPreview(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _previewFrame, null) is not { } frame) return;
        GpuPreview.Source = BitmapSource.Create(WindowsStressGraphics.PreviewWidth, WindowsStressGraphics.PreviewHeight,
            96, 96, PixelFormats.Bgr32, null, frame, WindowsStressGraphics.PreviewWidth * 4);
        GpuPreview.Visibility = Visibility.Visible;
        PreviewPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void ClearPreview()
    {
        Interlocked.Exchange(ref _previewFrame, null);
        GpuPreview.Source = null;
        GpuPreview.Visibility = Visibility.Collapsed;
        PreviewPlaceholder.Visibility = Visibility.Visible;
    }

    private void Stop(StressOutcome reason)
    {
        if (_run is not { IsCancellationRequested: false } run) return;
        _stopReason = reason;
        RunButton.IsEnabled = false;
        SetStatus(Strings.StressStopping);
        run.Cancel();
    }

    private void UpdateRunningStatus()
    {
        var elapsed = _elapsed.Elapsed;
        if (UsesGpu)
            GpuPhaseLabel.Text = PhaseName(StressWorker.PhaseAt(elapsed.TotalSeconds, _duration, GpuWorkload));
        var phase = UsesCpu && Environment.ProcessorCount > 1 && elapsed < StressWorker.RampDuration(_duration)
            ? Strings.StressRamping
            : Strings.StressRunning;
        Status.Text = Strings.Format(phase, FormatTime(elapsed),
            FormatTime(TimeSpan.FromSeconds(Math.Max(0, _duration - elapsed.TotalSeconds))));
    }

    private void SetStatus(string status)
    {
        Status.Text = status;
    }

    private void SetRunButton(string label, bool active)
    {
        RunLabel.Text = label;
        RunButton.SetResourceReference(BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(ForegroundProperty, active ? "Text" : "AccentButtonText");
    }

    private string Temperature(double? value)
    {
        return value is null ? Strings.Unavailable : GaugeReadoutText.Temperature(value, _preferences.TemperatureUnit);
    }

    private static string Percent(double? value)
    {
        return value is { } percent
            ? (percent / 100).ToString("P0", CultureInfo.CurrentCulture)
            : Strings.Unavailable;
    }

    private static double? Peak(double? maximum, double? value)
    {
        return value is null ? maximum : maximum is null ? value : Math.Max(value.Value, maximum.Value);
    }

    private static string FormatTime(TimeSpan duration)
    {
        return duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    internal static string OutcomeText(StressOutcome result)
    {
        return result switch
        {
            StressOutcome.Completed => Strings.StressCompleted,
            StressOutcome.Stopped => Strings.StressStopped,
            StressOutcome.TemperatureLimit => Strings.StressLimitReached,
            StressOutcome.SensorLost => Strings.StressSensorLost,
            StressOutcome.GpuUnavailable => Strings.StressGpuUnavailable,
            StressOutcome.GpuDeviceLost => Strings.StressGpuLost,
            _ => Strings.StressFailed
        };
    }

    private sealed record ProcessorReading(string Label, string Display, double? Value);

    private sealed record Choice(int Value, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }
}
