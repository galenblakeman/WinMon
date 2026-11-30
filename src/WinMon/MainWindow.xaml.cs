using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Shortcuts;
using WinMon.Updates;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Forms = System.Windows.Forms;
using SystemColors = System.Windows.SystemColors;

// ReSharper disable ConvertIfStatementToSwitchStatement
namespace WinMon;

/// <summary>A chart menu choice, with a metric only for a focused resource.</summary>
internal readonly record struct ResourceChartChoice(ResourceChartType Type, int? Metric = null);

/// <summary>Present a shared CPU recording session in compact and investigation layouts.</summary>
public partial class MainWindow
{
    private readonly bool _diagnosticMode;
    private readonly PreferenceStore _preferenceStore;
    private readonly MonitorPreferences? _initialPreferences;
    private readonly ProcessRow _otherRow = new() { Visibility = Visibility.Collapsed };

    private Func<ProcessUsage, bool>? _retainPinned;
    private MonitorPreferences _preferences = new();
    private Task _settingsWriteTask = Task.CompletedTask;
    private SettingsSection _lastSettingsSection = SettingsSection.General;
    private GuideWindow.Position? _guidePosition;
    private bool _preferencesLoaded;
    internal bool BackdropActive { get; private set; }
    private bool _updatingChartSelectors;
    private bool _restoringSeries;
    private Forms.NotifyIcon? _tray;
    private Icon? _trayIcon;

    // The newest sample the visible presentation last drew; diagnostics check it stays put while hidden.
    private MonitorSample? _presentedSample;

    // The error the presentation shows, copied from the session after each drain; diagnostics set it directly.
    private SamplingError? _samplingError;
    private bool _wide;
    private const double WideWidth = 800;
    internal const double InlineProcessToolbarWidth = 700;
    private bool _inlineProcessToolbar;
    private bool _allowClose;
    private bool _preparingUpdateExit;
    private bool _updateReadySignaled;
    private WindowState _restoreState = WindowState.Normal;
    private GlobalHotkey? _hotkey;
    private HotkeyStatus _hotkeyStatus;
    private DispatcherTimer? _hotkeyRetry;
    private TextBlock CpuValue => CpuMetric.ValueLabel;

    private MetricReadout[] Metrics =>
        [CpuMetric, MemoryMetric, DiskMetric, NetworkMetric, GpuMetric, SecondaryDiskMetric];

    /// <summary>Create the CPU monitor and its shared live/history presentation.</summary>
    public MainWindow() : this(false)
    {
    }

    /// <summary>Create a monitor with isolated preferences for diagnostic validation.</summary>
    /// <param name="diagnosticMode">Whether to avoid reading or saving user preferences.</param>
    /// <param name="initialPreferences">Preferences already read before choosing the startup UI language.</param>
    /// <param name="preferenceStore">The store selected at startup, preserving the portable or installed storage mode.</param>
    internal MainWindow(bool diagnosticMode, MonitorPreferences? initialPreferences = null,
        PreferenceStore? preferenceStore = null)
    {
        _diagnosticMode = diagnosticMode;
        _initialPreferences = initialPreferences;
        _preferenceStore = preferenceStore ?? new PreferenceStore();
        Session = new MonitorSession(() => new WindowsFrameSource(), CurrentSamplingOptions,
            drain => Dispatcher.BeginInvoke(drain, DispatcherPriority.Background), retainUsageHistory: true);
        Session.Recorded += OnSamplesRecorded;
        InitializeComponent();
        InitializeMetricDetails();
        InitializeCompactView();
        FullGaugeDetails.DetailsHeightRequested += SetGaugeDetailsHeight;
        CompactGaugeDetails.DetailsHeightRequested += SetGaugeDetailsHeight;
        InitializeServices();
        InitializeUsage();
        Session.LiveSampleRecorded += RecordResourceTrend;
        InitializeConnections();
        InitializeCaptures();
        InitializeProcesses();
        ApplyActionsHidden();
        VersionRun.Text = $" {AppInfo.Version}";
        WindowTheme.Attach(this);
        foreach (var metric in Metrics)
        {
            metric.Toggle.FontSize = 12;
            metric.Toggle.Checked += OnSeriesChanged;
            metric.Toggle.Unchecked += OnSeriesChanged;
        }

        UpdateChartResourcesButton();
        BuildRangeChips();
        BuildChartSelectors();
        // The process-type line gains a PID in a wide window; there is no separate expanded mode.
        SizeChanged += (_, _) => AlignTitleBar();
        DpiChanged += (_, _) => AlignTitleBar();
        TitleBarArea.SizeChanged += (_, _) => UpdateTitleBarLabels();
        SizeChanged += (_, _) =>
        {
            var wide = ActualWidth >= WideWidth;
            var inlineProcessToolbar = ActualWidth >= InlineProcessToolbarWidth;
            if ((wide == _wide && inlineProcessToolbar == _inlineProcessToolbar &&
                 inlineProcessToolbar == InlinePinToolbar) || IsClosing) return;
            _wide = wide;
            _inlineProcessToolbar = inlineProcessToolbar;
            InlinePinToolbar = inlineProcessToolbar;
            RefreshPresentation();
        };
        OverallGraph.SampleSelected += (_, sample) =>
        {
            SelectedSample = sample;
            RefreshPresentation();
        };
        OverallGraph.LiveRequested += (_, _) => ReturnToLive();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !IsClosing) RefreshPresentation();
        };
        StateChanged += (_, _) => OnWindowStateChanged();
    }

    internal async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _preferences = _diagnosticMode
                ? new MonitorPreferences()
                : _initialPreferences ?? await _preferenceStore.LoadAsync(Lifetime.Token);
            _preferences = PreferenceStore.Validate(_preferences with { CompactMode = _preferences.StartCompact });
            _preferencesLoaded = true;
            BuildChartSelectors();
            ApplyActionsHidden();
            Processes.Load(ProcessListSettings.From(_preferences), _preferences.PinnedProcesses);
            ServiceView.TopServiceCount = _preferences.TopServiceCount;
            ServiceView.RestoreFilters(_preferences.ServiceSortColumn, _preferences.ServiceStatusFilter,
                _preferences.ServiceIncludeWorkers);
            ServiceView.RestorePins(_preferences.PinnedServices);
            ServiceView.PinnedOnly = _preferences.ServicePinnedOnly;
            UsageView.Load(UsageSettings(_preferences));
            ConnectionView.RestorePins(_preferences.PinnedConnections);
            ConnectionView.Load(ConnectionSettings(_preferences));
            RestoreActivityTab();
            Width = Math.Max(MinWidth, _preferences.Width);
            Height = Math.Max(MinHeight, _preferences.Height);
            ApplyActivityPanel();
            RestoreChartControls();
            if (_preferences is { Left: { } left, Top: { } top })
            {
                Left = left;
                Top = top;
            }
            else
            {
                Left = SystemParameters.WorkArea.Left + 40;
                Top = SystemParameters.WorkArea.Top + 40;
            }

            EnsureVisible();
            Topmost = _preferences.AlwaysOnTop;
            Session.History.Resize(_preferences.RetentionSeconds);
            await RestoreRestartHistoryAsync();
            if (!_diagnosticMode)
            {
                if (UpdateRuntime.RestartHistory is null) await RestoreNormalHistoryAsync();
                else RestartHistory.DeleteNormal(_preferenceStore.NormalHistoryPath);
            }

            Lifetime.Token.ThrowIfCancellationRequested();
            ApplyTheme();
            if (_preferences.CompactMode) SetCompactView(true);
            BuildRangeChips();
            UpdatePinButton();
            AlignTitleBar();
            if (!_diagnosticMode)
            {
                CreateTray();
                _hotkey = new GlobalHotkey(this, ShowRequested);
                ApplyShortcut();
            }

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            InitializeWindowPosition();
            await LoadUsageArchiveAsync();
            await LoadResourceTrendsAsync();
            SamplingTask = Session.Run(Lifetime.Token);
            Trace.TraceInformation("Startup.SamplingStarted");
            InitializeUpdates();
            InitializeNetworkMonitoring();
            InitializeCpuTemperatureMonitoring();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon initialization failed: {0}", ex);
            ShowError(Strings.InitializationFailedCloseAndRestartWinMon);
        }
    }

    /// <summary>Samples, the service history and the capture loop; the window only presents them.</summary>
    internal MonitorSession Session { get; }

    // Read once per capture on the sampling thread: one immutable preferences snapshot, so drives and the
    // retain-all choice always come from the same moment.
    internal SamplingOptions CurrentSamplingOptions()
    {
        var preferences = Volatile.Read(ref _preferences);
        var network = preferences.ProcessNetworkMonitoringEnabled && NetworkSetupBroker.Supported
            ? _networkMonitoring?.Sample
            : null;
        return new SamplingOptions(preferences.PrimaryDrive, preferences.SecondaryDrive,
            Volatile.Read(ref _retainPinned),
            preferences.TopProcessCount == 0, preferences.NetworkInterfaceId)
        {
            ProcessNetwork = network?.Snapshot,
            ProcessNetworkSessionId = network?.SessionId ?? Guid.Empty,
            CpuTemperature = CurrentCpuTemperature(),
            HardwareFans = _cpuTemperature?.Fans ?? [],
            IncludeDiskTemperatures = !_diagnosticMode,
            GpuDeviceId = preferences.GpuDeviceId,
            IncludeGpuDeviceIdentity = preferences.CpuTemperatureMonitoringEnabled && preferences.GpuFanChannels.Count > 0
        };
    }

    private void OnSamplesRecorded()
    {
        _samplingError = Session.Error;
        // Only a live capture proves the new version healthy: samples restored after an update set Latest too.
        if (!_diagnosticMode && !_updateReadySignaled && Session.IsHealthy)
        {
            _updateReadySignaled = true;
            Trace.TraceInformation("Startup.FirstHealthySample");
            UpdateRuntime.SignalReady();
            ShowCompletedUpdateNotice();
        }

        RefreshPresentation();
    }

    internal void RefreshPresentation()
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            _gaugePeaks = default; // Do not retain old samples after hidden history evicts them.
            UpdateTrayText();
            return;
        }

        RefreshVisiblePresentation();
    }

    internal void RefreshVisiblePresentation()
    {
        Processes.ArrangeToolbar(_inlineProcessToolbar, InlinePinToolbar);
        var samples = Session.History.Samples;
        var latest = samples.Count == 0 ? null : samples[^1];
        var visible = SelectedSample is null
            ? latest
            : samples.FirstOrDefault(s => ReferenceEquals(s, SelectedSample));
        var range = _preferences.EffectiveChartRange;
        CpuValue.Text = _samplingError is null && latest?.TotalCpuPercent is { } total
            ? Strings.Format(Strings.PercentOneDecimal, total)
            : Strings.MissingReading;
        var allUnavailable = _samplingError == SamplingError.ReadingsUnavailable;
        UpdateResources(allUnavailable ? null : latest);
        UpdateSystemCounts(allUnavailable && SelectedSample is null ? null : visible?.Resources);
        UpdateMetricGauges(samples, latest);
        if (_temperatureChartOptionsEnabled != _preferences.TemperatureChartsEnabled ||
            (_preferences.ResourceChartType == ResourceChartType.Temperature && !_preferences.TemperatureChartsEnabled))
            BuildChartSelectors();
        OverallGraph.ChartType = _preferences.ResourceChartType;
        UpdateChartControls();
        OverallGraph.FocusMetric = _preferences.FocusMetric;
        OverallGraph.TemperatureUnit = _preferences.TemperatureUnit;
        OverallGraph.MetricLabels = Metrics.Select(metric => metric.Label).ToArray();
        OverallGraph.SetData(samples, range, SelectedSample);
        AutomationProperties.SetName(OverallGraph,
            _preferences.ResourceChartType == ResourceChartType.LogicalProcessors
                ? Strings.LogicalProcessorHistoryHelp + " " +
                  string.Join(", ", (visible?.LogicalProcessorPercents ?? []).Select((value, index) =>
                      Strings.Format(Strings.LogicalProcessorLabel, index) + " " +
                      (value is { } percent && visible?.IsGap != true
                          ? Strings.Format(Strings.PercentInteger, Math.Round(percent))
                          : Strings.MissingReading)))
                : _preferences.ResourceChartType == ResourceChartType.Temperature
                    ? Strings.DetailTemperature + " · " + (visible is null ? Strings.Unavailable :
                        string.Join(", ", new[] { MonCore.Monitoring.CaptureMetric.CpuTemperature, MonCore.Monitoring.CaptureMetric.GpuTemperature,
                            MonCore.Monitoring.CaptureMetric.PrimaryDiskTemperature, MonCore.Monitoring.CaptureMetric.SecondaryDiskTemperature }.Select(metric =>
                            CaptureReportText.MetricName(metric, visible.Resources) + " " + GaugeReadoutText.Temperature(
                                visible.IsGap ? null : MonCore.Monitoring.ThermalMetrics.Value(metric, visible.Resources), _preferences.TemperatureUnit))))
                    : OverallGraph.FocusTemperatureDescription(visible) is { } temperature
                        ? Strings.CPUMemoryConfiguredDisksNetworkAndGPUOverlayHistoryClick + " " + temperature
                        : Strings.CPUMemoryConfiguredDisksNetworkAndGPUOverlayHistoryClick);
        RefreshCompactView();
        RefreshServices();
        RefreshUsage();
        RefreshConnections();
        RefreshHistoryCoverage();
        RefreshCaptures(samples);
        UpdateSnapshot(SelectedSample is null ? null : visible);
        // A hidden live process list is refreshed when its tab is selected. Historical capture
        // reports still need current process rows for Copy capture on any tab.
        if (!CompactMode && (ProcessesTab.IsChecked == true || SelectedSample is not null) &&
            Processes.Update(new ProcessListFrame(samples, latest, visible, SelectedSample, Session.LatestFull,
                Session.Latest, Session.History.WasMemoryLimited, _samplingError, _wide,
                ProcessListSettings.From(_preferences), SelectedCapture()?.Fired.Process)) is { } report)
            _snapshotReport = report;
        LiveCaption.Text = allUnavailable ? Strings.SystemResourcesUnavailable : Strings.SystemResources;
        ChartTooltipStatus.Text =
            SelectedSample is not null ? Strings.SystemResourcesInspectingSnapshot :
            allUnavailable ? Strings.SystemResourcesUnavailable : Strings.ChartTypes;
        ShowError(_samplingError switch
        {
            SamplingError.CpuUnavailable or SamplingError.CpuUnsupported =>
                Strings.CPUUnavailableOtherResourcesContinueRecording,
            SamplingError.ReadingsUnavailable => Strings.ReadingsUnavailableRetryingEachSecond,
            _ => null
        });
        _presentedSample = latest;
        UpdateTrayText(latest);
    }


    private void ShowError(string? message)
    {
        ErrorLabel.Text = message ?? "";
        ErrorLabel.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }


    private void UpdateTrayText(MonitorSample? latest = null)
    {
        if (_tray is null) return;
        latest ??= Session.History.Latest;
        _tray.Text = Strings.Format(Strings.TrayStatus,
                         _samplingError is not null
                             ? Strings.Unavailable
                             : Percent(latest?.TotalCpuPercent) + Strings.CpuTraySuffix) +
                     (_hotkeyStatus is HotkeyStatus.InUse or HotkeyStatus.Failed ? Strings.ShortcutUnavailable : "");
    }

    private void OnSeriesChanged(object sender, RoutedEventArgs e)
    {
        if (_restoringSeries) return;
        var required = _preferences.RequiredFocusSeries;
        if (required != 0 && Metrics[_preferences.FocusMetric].Toggle.IsChecked != true)
        {
            RestoreChartControls();
            return;
        }
        var mask = 0;
        for (var i = 0; i < Metrics.Length; i++)
            if (Metrics[i].Toggle.IsChecked == true)
                mask |= 1 << i;
        // Preserve the stored choice underneath the required Focus checkbox.
        mask = (mask & ~required) | (_preferences.ConfiguredSeriesMask & required);
        // The hidden second-disk toggle has no series without a second drive, so it must not become the focus.
        if (_preferences.SecondaryDrive is null) mask &= ~32;
        var focusMetric = required == 0 && mask != 0 && (mask & (1 << _preferences.FocusMetric)) == 0
            ? Enumerable.Range(0, Metrics.Length).First(i => (mask & (1 << i)) != 0)
            : _preferences.FocusMetric;
        var focusChanged = focusMetric != _preferences.FocusMetric;
        _preferences = _preferences with
        {
            VisibleMetrics = mask & 15, ShowGpu = (mask & 16) != 0,
            FocusMetric = focusMetric,
            ShowSecondaryDisk = _preferences.SecondaryDrive is null
                ? _preferences.ShowSecondaryDisk
                : (mask & 32) != 0
        };
        OverallGraph.VisibleMetrics = _preferences.SeriesMask;
        OverallGraph.FocusMetric = _preferences.FocusMetric;
        OverallGraph.TemperatureUnit = _preferences.TemperatureUnit;
        if (focusChanged) BuildChartSelectors();
        OverallGraph.InvalidateVisual();
    }


    private void UpdateResources(MonitorSample? latest)
    {
        var resource = latest?.Resources;
        GpuMetric.ValueLabel.Text = Percent(resource?.GpuPercent);
        var gpuThermal = PairedGpuThermal(resource);
        GpuMetric.DetailLabel.Text = GaugeReadoutText.GpuDetail(resource?.GpuGraphicsClockMhz,
            gpuThermal?.TemperatureCelsius, _preferences.TemperatureUnit);
        UpdateGaugeDetails(resource, gpuThermal);
        CpuMetric.DetailLabel.Text = GaugeReadoutText.CpuDetail(resource?.CpuClockMhz,
            CpuTemperatureForDisplay(resource)?.Celsius, _preferences.TemperatureUnit);
        UpdateTemperatureMarkers(latest, gpuThermal);
        MemoryMetric.ValueLabel.Text = Percent(resource?.MemoryPercent);
        MemoryMetric.DetailLabel.Text = GaugeReadoutText.Memory(
            resource?.UsedMemoryBytes, resource?.TotalMemoryBytes);
        ConfigureDiskLayout();
        UpdateDiskMetric(DiskMetric, _preferences.PrimaryDrive,
            resource?.DiskName == _preferences.PrimaryDrive ? resource.DiskActivePercent : null,
            resource?.DiskName == _preferences.PrimaryDrive ? resource.DiskBytesPerSecond : null,
            resource?.DiskName == _preferences.PrimaryDrive ? resource.DiskTemperatureCelsius : null);
        if (_preferences.SecondaryDrive is { } secondary)
            UpdateDiskMetric(SecondaryDiskMetric, secondary,
                resource?.SecondaryDiskName == secondary ? resource.SecondaryDiskActivePercent : null,
                resource?.SecondaryDiskName == secondary ? resource.SecondaryDiskBytesPerSecond : null,
                resource?.SecondaryDiskName == secondary ? resource.SecondaryDiskTemperatureCelsius : null);
        // Throughput leads: link utilization is almost always near 0% and says little on its own.
        if (resource?.ReceiveBytesPerSecond is { } receive)
        {
            var (number, unit) = RateText.Parts(receive * 8);
            NetworkMetric.ShowValue("↓" + number, unit);
        }
        else
        {
            NetworkMetric.ValueLabel.Text = Strings.MissingReading;
        }

        NetworkMetric.DetailLabel.Text = resource?.SendBytesPerSecond is { } tx
            ? "↑" + RateText.Format(tx * 8)
            : Strings.CollectingDisconnected;
        UpdateMetricDetails(latest);
        OverallGraph.VisibleMetrics = _preferences.SeriesMask;
    }

    internal static GpuThermalReading? PairedGpuThermal(ResourceSample? resource)
    {
        return resource is { GpuId.Length: > 0 }
            ? resource.GpuThermals.FirstOrDefault(reading => reading.AdapterId == resource.GpuId)
            : null;
    }

    private void UpdateTemperatureMarkers(MonitorSample? latest, GpuThermalReading? gpuThermal)
    {
        var cpuLimited = CpuPerformanceLimitDuration(latest) is not null;
        var gpuLimited = GpuThermalLimited(gpuThermal);
        CpuMetric.SetLimitMarker(cpuLimited ? MetricLimitMarker.Performance : MetricLimitMarker.None);
        GpuMetric.SetLimitMarker(gpuLimited ? MetricLimitMarker.Thermal : MetricLimitMarker.None);
        CpuMetricHost.BorderBrush = cpuLimited ? CpuMetric.LimitBrush : System.Windows.Media.Brushes.Transparent;
        foreach (var (source, box, _) in _compactTiles)
            if (source == CpuMetric)
            {
                box.BorderThickness = cpuLimited ? new Thickness(1) : new Thickness(0, 0, 1, 0);
                if (cpuLimited)
                    box.BorderBrush = CpuMetric.LimitBrush;
                else
                    box.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Line");
            }
    }

    internal static bool GpuThermalLimited(GpuThermalReading? thermal)
    {
        return thermal is { TemperatureCelsius: { } temperature, WarningCelsius: { } warning } && temperature >= warning;
    }

    private void ConfigureDiskLayout()
    {
        var dual = _preferences.SecondaryDrive is not null;
        SecondaryDiskColumn.Width = dual ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SecondaryDiskMetric.Visibility =
            SecondaryDiskDivider.Visibility = dual ? Visibility.Visible : Visibility.Collapsed;
        MinWidth = 836;
        if (Width < MinWidth) Width = MinWidth;
    }

    private void UpdateDiskMetric(MetricReadout metric, string name, double? active, double? bytes, double? celsius)
    {
        metric.Label = Strings.Format(Strings.DiskLabel, name);
        metric.ValueLabel.Text = Percent(active);
        metric.DetailLabel.Text = GaugeReadoutText.DiskDetail(bytes, celsius, _preferences.TemperatureUnit);
    }

    internal static string Percent(double? value)
    {
        return value is { } number ? Strings.Format(Strings.PercentOneDecimal, number) : Strings.MissingReading;
    }

    private static string Rate(ResourceSample resources)
    {
        return CpuGraph.NetworkBitsPerSecond(resources) is { } bits ? RateText.Format(bits) : Strings.MissingReading;
    }

    internal void OnPin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinButton();
    }

    private void UpdatePinButton()
    {
        // Keep the active toggle distinct from the surrounding title bar in every theme.
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "SelectedText" : "Text");
        if (Topmost)
        {
            PinButton.SetResourceReference(BackgroundProperty, "SelectedSurface");
            PinButton.SetResourceReference(BorderBrushProperty, "Accent");
        }
        else
        {
            PinButton.ClearValue(BackgroundProperty);
            PinButton.ClearValue(BorderBrushProperty);
        }

        PinButton.ToolTip =
            Topmost ? Strings.KeptOnTopOfOtherWindowsClickToStop : Strings.KeepThisWindowOnTopOfOtherWindows;
        AutomationProperties.SetName(PinButton, Topmost ? Strings.KeepOnTopOn : Strings.KeepOnTopOff);
    }

    /// <summary>Align title-bar actions with the native caption buttons at each DPI.</summary>
    private void AlignTitleBar()
    {
        if (WindowTheme.CaptionButtonBounds(this) is not { } buttons || ActualWidth <= 0) return;
        var height = Math.Max(36, buttons.Bottom);
        TitleRow.Height = new GridLength(height);
        TitleBarArea.Margin = new Thickness(0, 0, Math.Max(0, ActualWidth - buttons.Left), 0);
        CaptionButtonFiller.Width = TitleBarArea.Margin.Right;
        CaptionButtonFiller.Height = height - buttons.Bottom;
        PinButton.Height = buttons.Height;
        PinButton.Margin = new Thickness(0, buttons.Top, 0, 0);
        if (WindowChrome.GetWindowChrome(this) is not { } chrome ||
            !(Math.Abs(chrome.CaptionHeight - height) > 0.5)) return;
        chrome.CaptionHeight = height;
        chrome.GlassFrameThickness = BackdropActive ? new Thickness(-1) : new Thickness(0, height, 0, 0);
    }

    private void UpdateTitleBarLabels()
    {
        var availableWidth = TitleBarArea.ActualWidth - TitleBarArea.Padding.Left - TitleBarArea.Padding.Right;
        if (availableWidth <= 0) return;

        var text = (DataTemplate)TitleBarArea.Resources["TitleBarButtonText"];
        var iconOnly = (DataTemplate)TitleBarArea.Resources["TitleBarIconOnly"];
        Button[] optionalLabels = [ExportButton, FlightRecorderButton, PinButton, CompactViewButton];
        foreach (var button in optionalLabels) button.ContentTemplate = text;
        if (CompactMode) return;

        var unbounded = new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var button in optionalLabels)
        {
            TitleBarActions.Measure(unbounded);
            if (TitleBarActions.DesiredSize.Width <= availableWidth) break;
            button.ContentTemplate = iconOnly;
        }
        TitleBarActions.InvalidateMeasure();
    }

    /// <summary>Rebuild the range chips; choices longer than the retention setting are left out.</summary>
    internal void BuildRangeChips()
    {
        RangeSelector.Children.Clear();
        foreach (var seconds in _preferences.ChartRanges)
        {
            var chip = new RadioButton
            {
                Content = Strings.Format(Strings.M, seconds / 60),
                Tag = seconds,
                GroupName = "ChartRange",
                IsChecked = seconds == _preferences.EffectiveChartRange,
                Style = (Style)FindResource("RangeChip"),
                ToolTip = Strings.Format(Strings.ShowTheLastMinutes, seconds / 60)
            };
            AutomationProperties.SetName(chip, Strings.Format(Strings.ShowTheLastMinutes, seconds / 60));
            chip.Checked += OnRangeChecked;
            RangeSelector.Children.Add(chip);
        }
    }

    private bool _temperatureChartOptionsEnabled;

    internal void BuildChartSelectors()
    {
        _temperatureChartOptionsEnabled = _preferences.TemperatureChartsEnabled;
        if (_preferences.ResourceChartType == ResourceChartType.Temperature && !_temperatureChartOptionsEnabled)
            _preferences = _preferences.SelectChart(ResourceChartType.Overlay);
        _flightRecorder?.ConfigureTemperatureCharts(_temperatureChartOptionsEnabled);
        var visible = _preferences.SeriesMask;
        if (visible != 0 && (visible & (1 << _preferences.FocusMetric)) == 0)
            _preferences = _preferences with
            {
                FocusMetric = Enumerable.Range(0, Metrics.Length).First(i => (visible & (1 << i)) != 0)
            };
        _updatingChartSelectors = true;
        try
        {
            ChartTypeSelector.Items.Clear();
            foreach (var (type, label) in new[]
                     {
                         (ResourceChartType.Overlay, Strings.ChartOverlay),
                         (ResourceChartType.SmallMultiples, Strings.ChartSmallMultiples),
                         (ResourceChartType.Heatmap, Strings.ChartHeatmap),
                         (ResourceChartType.LogicalProcessors, Strings.ChartLogicalProcessors),
                         (ResourceChartType.Temperature, Strings.DetailTemperature)
                     })
            {
                if (type == ResourceChartType.Temperature && !_temperatureChartOptionsEnabled) continue;
                ChartTypeSelector.Items.Add(new ComboBoxItem
                {
                    Content = label, Tag = new ResourceChartChoice(type), ToolTip = label
                });
            }
            ChartTypeSelector.Items.Add(new Separator());
            foreach (var metric in new[] { 0, 1, 2, 5, 3, 4 })
            {
                if (metric == 5 && _preferences.SecondaryDrive is null) continue;
                var resourceLabel = metric switch
                {
                    2 => Strings.Format(Strings.DiskLabel, _preferences.PrimaryDrive),
                    5 => Strings.Format(Strings.DiskLabel, _preferences.SecondaryDrive!),
                    _ => Metrics[metric].Label
                };
                var label = Strings.Format(Strings.ChartFocusResourceChoice, resourceLabel);
                ChartTypeSelector.Items.Add(new ComboBoxItem
                {
                    Content = label, Tag = new ResourceChartChoice(ResourceChartType.Focus, metric),
                    ToolTip = label
                });
            }

            var selected = ChartTypeSelector.Items.OfType<ComboBoxItem>().First(item =>
                item.Tag is ResourceChartChoice choice && choice.Type == _preferences.ResourceChartType &&
                (choice.Type != ResourceChartType.Focus || choice.Metric == _preferences.FocusMetric));
            ChartTypeSelector.SelectedItem = selected;
            AutomationProperties.SetName(ChartTypeSelector, Strings.ChartDisplay);
        }
        finally
        {
            _updatingChartSelectors = false;
        }
    }

    private void OnChartTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingChartSelectors || !_preferencesLoaded || IsClosing ||
            ChartTypeSelector.SelectedItem is not ComboBoxItem { Tag: ResourceChartChoice choice }) return;
        _preferences = _preferences.SelectChart(choice.Type, choice.Metric);
        SetChartPanelCollapsed(false);
        RestoreChartControls();
        BuildRangeChips();
        BuildChartSelectors();
        RefreshPresentation();
    }

    private void RestoreChartControls()
    {
        _restoringSeries = true;
        try
        {
            var mask = _preferences.SeriesMask;
            var required = _preferences.RequiredFocusSeries;
            for (var i = 0; i < Metrics.Length; i++)
            {
                Metrics[i].Toggle.IsChecked = (mask & (1 << i)) != 0;
                Metrics[i].Toggle.IsEnabled = (required & (1 << i)) == 0;
            }
            OverallGraph.VisibleMetrics = mask;
        }
        finally
        {
            _restoringSeries = false;
        }

        UpdateChartControls();
    }

    private void OnRangeChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: int seconds } || IsClosing) return;
        if (seconds != _preferences.EffectiveChartRange) SetChartPanelCollapsed(false);
        _preferences = _preferences with { ChartRangeSeconds = seconds };
        RefreshPresentation();
    }

    private void OnReturnLive(object sender, RoutedEventArgs e)
    {
        ReturnToLive();
    }

    private void OnHardwareInfo(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;
        var dialog = new HardwareInfoWindow { Owner = this };

        void RefreshInfoUpdate()
        {
            dialog.SetUpdateState(
                _updateDownloading ? UpdateStatusText.Text :
                _updateChecksPending > 0 ? Strings.UpdateChecking :
                Strings.Format(Strings.Text[_updateCheckStatusKey], _updateOffer?.Version),
                _updateOffer is not null, _updateDownloading || _updateChecksPending > 0);
        }

        RefreshInfoUpdate();
        UpdateCheckChanged += RefreshInfoUpdate;
        dialog.CheckForUpdatesRequested += async () =>
        {
            await CheckForUpdatesAsync(true, Lifetime.Token);
            RefreshInfoUpdate();
        };
        dialog.UpdateRequested += () => OnUpdateNow(this, new RoutedEventArgs());
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            UpdateCheckChanged -= RefreshInfoUpdate;
        }
    }

    private void OnGuide(object sender, RoutedEventArgs e) => OpenGuide(GuideButton);

    private void OpenGuide(IInputElement? returnFocus)
    {
        if (IsClosing) return;

        var dialog = new GuideWindow(_guidePosition) { Owner = this };
        dialog.ShowDialog();
        _guidePosition = dialog.LastPosition;
        if (IsClosing) return;

        if (dialog.SelectedAction == "History")
            OpenFlightRecorder();
        else if (dialog.SelectedAction is { } action)
            ShowGuideTarget(action);
        else if (returnFocus is not null)
            Keyboard.Focus(returnFocus);
    }

    /// <summary>The dashboard control associated with a Guide action tag.</summary>
    internal FrameworkElement? GuideTarget(string topic) => topic switch
    {
        "Charts" => ChartTypeSelector,
        "Processes" => ProcessesTab,
        "Services" => ServicesTab,
        "Usage" => UsageTab,
        "Connections" => ConnectionsTab,
        "Capture" => SnapshotModeButton,
        "Export" => ExportButton,
        "History" => FlightRecorderButton,
        "Automatic" => SettingsButton,
        "Compact" => CompactViewButton,
        "Walkthrough" => ChartBody,
        _ => null
    };

    internal void ShowGuideTarget(string topic)
    {
        if (GuideTarget(topic) is not { } target) return;
        if (target != CompactViewButton) SetCompactView(false);
        if (target is RadioButton { GroupName: "ActivityView" } tab)
        {
            SetActivityPanelCollapsed(false);
            tab.IsChecked = true;
        }
        else if (target == ChartTypeSelector || target == ChartBody || target == SnapshotModeButton)
        {
            SetChartPanelCollapsed(false);
        }

        UpdateLayout();
        target.BringIntoView();
        target.Focus();
        if (!SystemParameters.ClientAreaAnimation) return;
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(250))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop });
    }


    internal void ReturnToLive()
    {
        SelectedSample = null;
        RefreshPresentation();
    }

    private void CreateTray()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/WinMon.ico"))
                       ?? throw new InvalidOperationException(Strings.TheEmbeddedTrayIconIsUnavailable);
        using (var stream = resource.Stream)
        using (var sourceIcon = new Icon(stream, Forms.SystemInformation.SmallIconSize))
        {
            _trayIcon = (Icon)sourceIcon.Clone();
        }

        _tray = new Forms.NotifyIcon { Text = Strings.WinMonCPUMonitor, Icon = _trayIcon, Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(Strings.ShowWinMon, null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add(Strings.Exit, null, (_, _) => Dispatcher.Invoke(Close));
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(RestoreFromTray);
        };
    }

    private void OnWindowStateChanged()
    {
        if (IsClosing) return;
        if (WindowState != WindowState.Minimized)
        {
            _restoreState = WindowState;
            if (IsVisible) RefreshPresentation();
        }
        else if (_preferences.MinimizeToTray && _tray is not null)
        {
            Hide();
        }
    }

    /// <summary>Show the window for the shortcut or another launch; minimize it instead when it is already in front.</summary>
    internal void ShowRequested()
    {
        if (IsClosing) return;
        if (IsVisible && WindowState != WindowState.Minimized && IsActive) WindowState = WindowState.Minimized;
        else RestoreFromTray();
        // A modal dialog such as Settings keeps the focus.
        if (OwnedWindows.Count > 0) OwnedWindows[0]?.Activate();
    }

    /// <summary>Release any legacy Explorer hotkey and register the show shortcut directly.</summary>
    private void ApplyShortcut()
    {
        if (_hotkey is null) return;
        _hotkeyRetry?.Stop();
        var gesture = _preferences.ShowGesture;
        try
        {
            StartMenuShortcut.ClearHotkey();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException
                                       or InvalidOperationException)
        {
            Trace.TraceError("WinMon legacy Start menu hotkey could not be cleared: {0}", ex);
        }

        // A cleanup failure must not prevent direct registration or conflict reporting.
        RegisterShortcut(gesture);
        UpdateTrayText();
    }

    private void RegisterShortcut(HotkeyGesture? gesture)
    {
        var hotkey = _hotkey!;
        _hotkeyStatus = hotkey.Register(gesture);
        if (_hotkeyStatus != HotkeyStatus.InUse) return;
        // Explorer may briefly retain a cleared legacy hotkey, so keep trying during the handoff.
        var attempts = 0;
        _hotkeyRetry = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (!IsClosing) _hotkeyStatus = hotkey.Register(gesture);
            if (IsClosing || _hotkeyStatus != HotkeyStatus.InUse || ++attempts >= 10) _hotkeyRetry?.Stop();
            UpdateTrayText();
        }, Dispatcher);
    }

    private bool IsShortcutAvailable(HotkeyGesture gesture)
    {
        return gesture == _hotkey?.Current || GlobalHotkey.IsAvailable(gesture);
    }

    private string ShortcutStatus => _hotkeyStatus switch
    {
        HotkeyStatus.Registered => Strings.WorksFromAnyAppWhileWinMonIsRunning,
        HotkeyStatus.InUse => Strings.AnotherAppIsUsingThisShortcutChooseAnother,
        HotkeyStatus.Failed => Strings.ThisShortcutCouldNotBeRegisteredChooseAnother,
        _ => ""
    };

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        EnsureVisible();
        Activate();
    }

    // WPF requires a void event handler; ShowSettingsAsync handles operation failures.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    private async void OnSettings(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async Task ShowSettingsAsync((bool IsService, string Target)? captureTarget = null,
        SettingsSection? section = null)
    {
        if (IsClosing || !SettingsButton.IsEnabled) return;
        try
        {
            var dialog = new SettingsWindow(
                _preferences with { AlwaysOnTop = Topmost, StartWithWindows = !_diagnosticMode && StartupRegistration.IsEnabled },
                IsShortcutAvailable, ShortcutStatus, async () =>
                {
                    await CheckForUpdatesAsync(true, Lifetime.Token);
                    return UpdateStatusText.Text;
                }, _preferenceStore.DefaultCaptureFolder, _lastUpdateCheck,
                Session.History.Latest?.Resources.NetworkName,
                ChangeNetworkMonitoringAsync,
                RemoveNetworkMonitoringAsync,
                _networkMonitoring?.State ?? (NetworkSetupBroker.Supported
                    ? NetworkMonitoringState.Disabled
                    : NetworkMonitoringState.StoreUnavailable),
                ChangeCpuTemperatureMonitoringAsync,
                RemoveCpuTemperatureServiceAsync,
                _cpuTemperature?.State ?? (SensorSetupBroker.Supported
                    ? SensorMonitoringState.Disabled
                    : SensorMonitoringState.StoreUnavailable))
            {
                Owner = this,
                GetGpuSample = () => Session.LatestFull?.Resources
            };
            var gpuAtOpen = Session.LatestFull?.Resources;
            dialog.ConfigureFanSelection(gpuAtOpen,
                () => (_cpuTemperature?.Fans ?? [], _cpuTemperature?.HardwareSensors ?? []));
            ObserveNetworkMonitoring(dialog);
            ObserveCpuTemperatureMonitoring(dialog);
            dialog.ClearResourceTrendsRequested += ClearResourceTrendsAsync;
            if (captureTarget is { } capture) dialog.ShowCaptureRuleEditor(capture.IsService, capture.Target);
            else dialog.ShowSection(section ?? _lastSettingsSection);
            if (section == SettingsSection.HardwareSensors)
                dialog.Loaded += (_, _) => dialog.CpuTemperatureMonitoringCheckBox.Focus();
            // Let the shortcut recorder receive WinMon's own combination; Save or the finally block takes it back.
            _hotkeyRetry?.Stop();
            _hotkey?.Unregister();
            var saved = dialog.ShowDialog();
            _lastSettingsSection = dialog.Section;
            if (saved != true || dialog.Result is not { } result || IsClosing) return;
            SettingsButton.IsEnabled = false;
            Processes.RankingEnabled = false;
            _settingsWriteTask = ApplyPreferencesAsync(result, dialog.ResetChartPreferencesRequested);
            await _settingsWriteTask;
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon preferences could not be saved: {0}", ex);
            if (!IsClosing)
                MessageDialog.ShowNotice(this, Strings.SettingsCouldNotBeSavedCheckAccessToYourLocal,
                    Strings.WinMonSettings);
        }
        finally
        {
            if (!IsClosing)
            {
                await RestoreNetworkMonitoringPreferenceAsync();
                await RestoreCpuTemperatureMonitoringPreferenceAsync();
                SettingsButton.IsEnabled = true;
                Processes.RankingEnabled = true;
                if (_hotkey is { Current: null }) ApplyShortcut();
            }
        }
    }

    internal async Task ApplyPreferencesAsync(MonitorPreferences result, bool resetChartPreferences = false)
    {
        var wasEnabled = !_diagnosticMode && StartupRegistration.IsEnabled;
        var startupChanged = !_diagnosticMode && wasEnabled != result.StartWithWindows;
        try
        {
            if (startupChanged) StartupRegistration.SetEnabled(result.StartWithWindows);
            await _preferenceStore.SaveAsync(result, Lifetime.Token);
        }
        catch
        {
            if (!startupChanged) throw;
            try
            {
                StartupRegistration.SetEnabled(wasEnabled);
            }
            catch (Exception rollbackError)
            {
                Trace.TraceError("WinMon startup registration rollback failed: {0}", rollbackError);
            }

            throw;
        }

        // Choices made in the window while the file was written, such as grouping or a new pin, stay in effect.
        var wasKeepingResourceTrends = _preferences.KeepResourceTrends;
        _preferences =
            PreferenceStore.Validate(SettingsWindow.ApplySettings(_preferences, result, resetChartPreferences));
        if (wasKeepingResourceTrends != _preferences.KeepResourceTrends) _resourceTrends.BreakContinuity();
        RefreshResourceTrends();
        if (!_preferences.KeepHistoryAcrossRestarts)
            RestartHistory.DeleteNormal(_preferenceStore.NormalHistoryPath);
        RestoreChartControls();
        ConfigureDiskLayout();
        Session.History.Resize(_preferences.RetentionSeconds);
        ApplyTheme();
        ApplyLanguage();
        ApplyShortcut();
        RefreshPresentation();
    }

    internal void ApplyLanguage()
    {
        AppLanguages.Apply(_preferences.Language);
        Processes.ApplyLanguage(ProcessListSettings.From(_preferences));
        UpdatePinButton();
        BuildRangeChips();
        BuildChartSelectors();
        foreach (var metric in Metrics) metric.RefreshLanguage();
        RefreshMetricDetailsLanguage();
        UpdateCompactButton();
        ApplyActionsHidden();
        UpdateActivityPanelButton();
        UpdateChartPanelButton();
        UpdateChartResourcesButton();
        UpdateChartControls();
        _systemCounts = null;
        _serviceCounts = null;
        _usageCounts = null;
        _connectionCounts = null;
        if (_tray?.ContextMenuStrip is { } menu)
        {
            menu.Items[0].Text = Strings.ShowWinMon;
            menu.Items[1].Text = Strings.Exit;
        }

        OverallGraph.RefreshLanguage();
        RefreshUpdateText();
        RefreshPresentation();
    }


    internal void ApplyTheme()
    {
        ApplyTheme(null, null);
    }

    /// <summary>Supply observed appearance state for diagnostics; null retains each native read at its normal point.</summary>
    internal void ApplyTheme(bool? highContrast, bool? backdropActive)
    {
        var light = _preferences.Theme == "Light" || (_preferences.Theme == "System" && IsSystemLight());
        var finish = ThemeFinishes.IsFinish(_preferences.Theme) ? ThemeFinishes.For(_preferences.Theme) : null;
        light |= finish?.Light == true;
        ApplyGaugeStyle();
        var app = Application.Current;
        if (app is null) return;
        BackdropActive = backdropActive ?? WindowTheme.SetBackdrop(this, finish?.Backdrop ?? ThemeFinishes.BackdropKind.None);
        OverallGraph.UseSeriesPatterns = _preferences.ChartPalette == "Colorblind";
        if (highContrast ?? SystemParameters.HighContrast)
            ApplyHighContrastTheme(app);
        else
        {
            ApplyThemeSurfaces(app, light, finish);
            ApplyThemeChrome(app, light, finish);
            ApplyThemeSelection(light, finish);
            ApplyThemeText(light, finish);
            ApplyThemeAccents(light, finish);
        }

        foreach (Window window in app.Windows) WindowTheme.Apply(window);
        foreach (var row in Processes.Rows) row.InvalidateVisual();
        _otherRow.InvalidateVisual();
        OverallGraph.InvalidateVisual();
    }

    private static void ApplyHighContrastTheme(Application app)
    {
        app.Resources["Surface"] = SystemColors.WindowBrush;
        app.Resources["PanelSurface"] = SystemColors.WindowBrush;
        app.Resources["Raised"] = SystemColors.ControlBrush;
        app.Resources["TitleBarSurface"] = SystemColors.WindowBrush;
        app.Resources["SectionHeaderSurface"] = SystemColors.WindowBrush;
        app.Resources["PlotSurface"] = SystemColors.WindowBrush;
        app.Resources["SearchSurface"] = SystemColors.WindowBrush;
        app.Resources["SelectedSurface"] = SystemColors.HighlightBrush;
        app.Resources["SelectedText"] = SystemColors.HighlightTextBrush;
        app.Resources["SegmentSelectedSurface"] = SystemColors.HighlightBrush;
        app.Resources["ChipText"] = SystemColors.WindowTextBrush;
        app.Resources["ChipSelectedText"] = SystemColors.HighlightTextBrush;
        app.Resources["SnapshotAccent"] = SystemColors.HighlightBrush;
        app.Resources["ProcessPinAccent"] = SystemColors.WindowTextBrush;
        app.Resources["SnapshotAccentText"] = SystemColors.HighlightTextBrush;
        app.Resources["Text"] = SystemColors.WindowTextBrush;
        app.Resources["TitleText"] = SystemColors.WindowTextBrush;
        app.Resources["TitleMuted"] = SystemColors.WindowTextBrush;
        app.Resources["TitleStatus"] = SystemColors.WindowTextBrush;
        app.Resources["Muted"] = SystemColors.WindowTextBrush;
        app.Resources["InactiveTabText"] = SystemColors.WindowTextBrush;
        app.Resources["Line"] = SystemColors.WindowTextBrush;
        // Resource colors are all WindowText here, so a gauge's empty part needs a different system color.
        app.Resources["GaugeTrack"] = SystemColors.GrayTextBrush;
        app.Resources["Accent"] = SystemColors.HighlightBrush;
        app.Resources["AccentButtonText"] = SystemColors.HighlightTextBrush;
        foreach (var key in new[]
                 {
                     "CpuAccent", "MemoryAccent", "DiskAccent", "NetworkAccent", "GpuAccent", "SecondaryDiskAccent",
                     "CpuChartAccent", "MemoryChartAccent", "DiskChartAccent", "NetworkChartAccent",
                     "GpuChartAccent", "SecondaryDiskChartAccent", "TemperatureOverlayAccent"
                 }) app.Resources[key] = SystemColors.WindowTextBrush;
    }

    private void ApplyThemeSurfaces(Application app, bool light, ThemeFinishes.Finish? finish)
    {
        SetBrush("Surface", finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"));
        if (finish is null || !finish.Brushed)
            SetBrush("PanelSurface", finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"),
                BackdropActive ? finish?.PanelOpacity ?? byte.MaxValue : byte.MaxValue);
        else
            app.Resources["PanelSurface"] = ThemeFinishes.PanelBrush(finish);
        SetBrush("Raised", finish?.Raised ?? (light ? "#FFFFFF" : "#20262D"));
    }

    private void ApplyThemeChrome(Application app, bool light, ThemeFinishes.Finish? finish)
    {
        if (finish is null || !finish.Brushed)
        {
            SetBrush("TitleBarSurface", finish?.Chrome ?? (light ? "#DCE7F1" : "#30343B"),
                BackdropActive ? finish?.ChromeOpacity ?? byte.MaxValue : byte.MaxValue);
            if (finish is { GlassSheen: true })
                app.Resources["SectionHeaderSurface"] = ThemeFinishes.GlassHeaderBrush(finish,
                    BackdropActive ? finish.HeaderOpacity : byte.MaxValue);
            else
                SetBrush("SectionHeaderSurface", finish?.Header ?? (light ? "#E5EEF7" : "#252A31"),
                    BackdropActive ? finish?.HeaderOpacity ?? byte.MaxValue : byte.MaxValue);
        }
        else
        {
            app.Resources["TitleBarSurface"] = ThemeFinishes.ChromeBrush(finish, false);
            app.Resources["SectionHeaderSurface"] = ThemeFinishes.ChromeBrush(finish, true);
        }
    }

    private static void ApplyThemeSelection(bool light, ThemeFinishes.Finish? finish)
    {
        SetBrush("PlotSurface", finish?.Plot ?? (light ? "#FFFFFF" : "#15191E"));
        SetBrush("SearchSurface", finish?.Search ?? (light ? "#FFFFFF" : "#15191E"));
        SetBrush("SelectedSurface", finish?.Selected ?? (light ? "#1469B5" : "#20262D"));
        SetBrush("SelectedText", finish?.SelectedText ?? (light ? "#FFFFFF" : "#EDF2F6"));
        SetBrush("SegmentSelectedSurface", finish?.SegmentSelected ?? (light ? "#1469B5" : "#3D4855"));
        SetBrush("ChipText", finish?.Text ?? (light ? "#20334A" : "#EDF2F6"));
        SetBrush("ChipSelectedText", finish is null
            ? light ? "#FFFFFF" : "#EDF2F6"
            : ThemeFinishes.SelectedChipText(finish));
        SetBrush("SnapshotAccentText", "#07171B");
    }

    private void ApplyThemeText(bool light, ThemeFinishes.Finish? finish)
    {
        SetBrush("Text", finish?.Text ?? (light ? "#20334A" : "#EDF2F6"));
        SetBrush("TitleText", finish?.TitleText ?? finish?.Text ?? (light ? "#20334A" : "#EDF2F6"));
        SetBrush("TitleMuted", finish?.TitleText ?? finish?.Muted ?? (light ? "#465D78" : "#B3BDC8"));
        SetBrush("Muted", finish?.Muted ?? (light ? "#465D78" : "#B3BDC8"));
        SetBrush("InactiveTabText", finish is null
            ? light ? "#465D78" : "#B3BDC8"
            : ThemeFinishes.InactiveTabText(_preferences.Theme, finish));
        SetBrush("Line", finish?.Line ?? (light ? "#CCD9E5" : "#35404B"));
        SetBrush("GaugeTrack", finish?.GaugeTrack ?? (light ? "#CCD9E5" : "#35404B"));
    }

    private void ApplyThemeAccents(bool light, ThemeFinishes.Finish? finish)
    {
        var palette = _preferences.ChartPalette;
        var custom = _preferences.CustomPalette;
        var colors = ChartPalettes.ColorsForTheme(palette, light, finish, custom);
        var chartColors = ChartPalettes.ChartColorsForTheme(palette, light, finish, custom);
        var keys = new[]
            { "CpuAccent", "MemoryAccent", "DiskAccent", "NetworkAccent", "GpuAccent", "SecondaryDiskAccent" };
        for (var i = 0; i < keys.Length; i++)
        {
            SetBrush(keys[i], colors[i]);
            SetBrush(keys[i].Replace("Accent", "ChartAccent", StringComparison.Ordinal), chartColors[i]);
        }
        SetBrush("TemperatureOverlayAccent", ChartPalettes.TemperatureOverlayColor(palette, light, finish, custom));

        var uiAccent = ChartPalettes.InterfaceAccent(palette, light, finish, colors[0]);
        SetBrush("Accent", uiAccent);
        SetBrush("AccentButtonText", ChartPalettes.ContrastRatio(
            (Color)ColorConverter.ConvertFromString(uiAccent), Colors.Black) >= 4.5
            ? "#000000"
            : "#FFFFFF");
        SetBrush("SnapshotAccent", uiAccent);
        SetBrush("ProcessPinAccent", uiAccent);
        SetBrush("TitleStatus", finish?.TitleText ?? uiAccent);
    }

    internal static bool IsSystemLight()
    {
        try
        {
            using var key =
                Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (SecurityException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void SetBrush(string key, string color, byte opacity = byte.MaxValue)
    {
        if (Application.Current is { } app)
        {
            var value = (Color)ColorConverter.ConvertFromString(color);
            app.Resources[key] = new SolidColorBrush(Color.FromArgb(opacity, value.R, value.G, value.B));
        }
    }

    private void EnsureVisible()
    {
        // Keep any window that intersects a display; recover disconnected-monitor bounds to the primary work area.
        var handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out var nativeBounds)) return;
        var bounds = Rectangle.FromLTRB(nativeBounds.Left, nativeBounds.Top, nativeBounds.Right, nativeBounds.Bottom);
        var visible = Forms.Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, bounds) is
        {
            Width: >= 100, Height: >= 80
        } && bounds.Top >= s.WorkingArea.Top && bounds.Top < s.WorkingArea.Bottom - 30);
        if (visible) return;
        var area = SystemParameters.WorkArea;
        Left = area.Left + 20;
        Top = area.Top + 20;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width - 40));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height - 40));
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!IsClosing)
            Dispatcher.BeginInvoke(() =>
            {
                ApplyTheme();
                RefreshPresentation();
            });
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        QueueWindowPositionRecovery();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        HandleWindowKeyDown(e, null);
    }

    private void HandleWindowKeyDown(KeyEventArgs e, ModifierKeys? modifiers)
    {
        var activeModifiers = modifiers ?? Keyboard.Modifiers;
        if (e.Key == Key.F1 && activeModifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) OpenGuide(Keyboard.FocusedElement);
            return;
        }

        if (e.Key == Key.F && activeModifiers == ModifierKeys.Control)
        {
            if (CompactMode) SetCompactView(false);
            SetActivityPanelCollapsed(false);
            if (ServicesTab.IsChecked == true)
            {
                ServiceView.FocusSearch();
                e.Handled = true;
                return;
            }

            if (UsageTab.IsChecked == true)
            {
                UsageView.FocusSearch();
                e.Handled = true;
                return;
            }

            if (ConnectionsTab.IsChecked == true)
            {
                ConnectionView.FocusSearch();
                e.Handled = true;
                return;
            }

            Processes.FocusSearch();
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Escape && ServicesTab.IsChecked == true && ServiceView.ClearSearch()) ||
            (e.Key == Key.Escape && ConnectionsTab.IsChecked == true && ConnectionView.ClearSearch()) ||
            (e.Key == Key.Escape && UsageTab.IsChecked == true && UsageView.ClearSearch()) ||
            (e.Key == Key.Escape && Processes.ClearFocusedSearch()))
        {
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape || SelectedSample is null || Processes.HasOpenDropDown ||
            (ConnectionsTab.IsChecked == true && ConnectionView.HasOpenDropDown)) return;
        ReturnToLive();
        e.Handled = true;
    }

    // WPF requires a void event handler; shutdown failures are caught and logged below.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    internal async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (IsClosing || _preparingUpdateExit) return;
        // A restart may already have stopped its service. Let the bounded control operation finish
        // before cancelling the monitor lifetime or exiting its helper owner.
        if (_serviceActionBusy)
        {
            CloseAfterServiceAction = true;
            return;
        }

        if (!ResolveSuspendedProcessesBeforeClose()) return;

        if (_updateRestartPending)
        {
            _preparingUpdateExit = true;
            IsEnabled = false;
            try
            {
                // An earlier failed Settings save was already reported; only this exit save decides the update.
                try
                {
                    await _settingsWriteTask;
                }
                catch (Exception settingsError)
                {
                    Trace.TraceError("WinMon earlier preference save failed: {0}", settingsError);
                }

                await _preferenceStore.SaveAsync(ExitPreferences(), CancellationToken.None);
            }
            catch (Exception saveError)
            {
                Trace.TraceError("WinMon update cancelled because preferences could not be saved: {0}", saveError);
                AbortPendingUpdate();
                UpdateLauncher.Dispose();
                IsEnabled = true;
                ShowUpdateStatus(Strings.UpdateFailed, true);
                _preparingUpdateExit = false;
                return;
            }

            _preparingUpdateExit = false;
        }

        IsClosing = true;
        Session.Close();
        Processes.Close();
        _snapshotCopiedTimer.Stop();
        IsEnabled = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        CloseWindowPosition();
        try
        {
            await Lifetime.CancelAsync();
            await ShutdownNetworkMonitoringAsync();
            await ShutdownCpuTemperatureMonitoringAsync();
            try
            {
                if (SamplingTask is not null) await SamplingTask;
            }
            catch (Exception samplingError)
            {
                // Sampling has stopped either way; a fault must not skip the saves below.
                Trace.TraceError("WinMon sampling ended with an error: {0}", samplingError);
            }

            await ProcessDumpDialog.WhenWritesFinishAsync();
            await WhenExportsFinishAsync();
            await WhenCapturesFinishAsync();
            await SaveUsageArchiveAsync();
            await SaveResourceTrendsAsync();
            // History no longer changes, and the helper waits for Commit below before replacing the executable.
            if (_updateRestartPending) await SaveRestartHistoryAsync();
            try
            {
                await _settingsWriteTask;
            }
            catch (Exception settingsError)
            {
                Trace.TraceError("WinMon pending preference save failed during shutdown: {0}", settingsError);
            }

            if (!_diagnosticMode && !_updateRestartPending)
            {
                await _preferenceStore.SaveAsync(ExitPreferences(), CancellationToken.None);
                await SaveNormalHistoryAsync();
            }
        }
        catch (Exception ex)
        {
            AbortPendingUpdate();
            Trace.TraceError("WinMon shutdown or preference save failed: {0}", ex);
        }
        finally
        {
            _usageArchiveLock?.Dispose();
            ReleaseResourceTrendLock();
            await ShutdownUpdatesAsync();
            _hotkeyRetry?.Stop();
            _hotkey?.Dispose();
            _tray?.ContextMenuStrip?.Dispose();
            _tray?.Dispose();
            _trayIcon?.Dispose();
            if (_updateRestartPending) UpdateLauncher.Commit();
            Lifetime.Dispose();
            _allowClose = true;
            // Completed awaits can leave the original Closing event on the stack.
            // Let that cancelled event return before requesting the final close.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    /// <summary>The preferences to persist on exit, including the window's bounds and keep-on-top state.</summary>
    private MonitorPreferences ExitPreferences()
    {
        RememberActivityPanelSize();
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var size = SavedFullViewSize(bounds);
        return _preferences with
        {
            Width = size.Width, Height = size.Height, Left = bounds.Left, Top = bounds.Top, AlwaysOnTop = Topmost
        };
    }

    /// <summary>Save preferences synchronously while Windows signs out or shuts down.</summary>
    /// <remarks>
    /// WPF does not raise Closing when the session ends, and the process may end as soon as this returns, so the
    /// asynchronous save in <see cref="OnClosing"/> never runs. The save runs on the thread pool: blocking the UI
    /// thread on a continuation that needs it would deadlock.
    /// </remarks>
    internal void SaveForSessionEnd()
    {
        // Before OnLoaded has read them, the in-memory preferences are defaults that must not replace the saved ones.
        if (_diagnosticMode || !_preferencesLoaded || IsClosing || _preparingUpdateExit ||
            _updateRestartPending) return;
        var preferences = ExitPreferences();
        SaveResourceTrendsForSessionEnd();
        try
        {
            if (!QueueFinalUsageArchiveCheckpoint().Wait(TimeSpan.FromSeconds(3)))
                Trace.TraceWarning("Usage archive save reached the session-end deadline.");
        }
        catch (AggregateException ex) { Trace.TraceError("Usage archive session-end save failed: {0}", ex.InnerException); }
        try
        {
            if (!Task.Run(() => _preferenceStore.SaveAsync(preferences, CancellationToken.None))
                    .Wait(TimeSpan.FromSeconds(3)))
                Trace.TraceWarning("WinMon preferences were still saving when the session ended.");
        }
        catch (AggregateException ex)
        {
            Trace.TraceError("WinMon session-end preference save failed: {0}", ex.InnerException);
        }

        if (preferences.KeepHistoryAcrossRestarts)
        {
            var samples = Session.History.Samples;
            try
            {
                var investigation = Session.CaptureInvestigation();
                if (!Task.Run(() => RestartHistory.SaveNormal(_preferenceStore.NormalHistoryPath,
                        AppInfo.Version, samples, RestartClock.System, investigation)).Wait(RestartHistory.Budget))
                    Trace.TraceWarning("WinMon session-end history was still saving at its deadline.");
            }
            catch (AggregateException ex)
            {
                Trace.TraceError("WinMon session-end history save failed: {0}", ex.InnerException);
            }
        }
    }

    private async Task SaveNormalHistoryAsync()
    {
        if (!_preferences.KeepHistoryAcrossRestarts)
        {
            RestartHistory.DeleteNormal(_preferenceStore.NormalHistoryPath);
            return;
        }

        var samples = Session.History.Samples;
        try
        {
            var investigation = Session.CaptureInvestigation();
            await Task.Run(() => RestartHistory.SaveNormal(_preferenceStore.NormalHistoryPath,
                AppInfo.Version, samples, RestartClock.System, investigation)).WaitAsync(RestartHistory.Budget);
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning("WinMon normal history was still saving at its deadline.");
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon normal history save failed: {0}", ex);
        }
    }

    private async Task RestoreNormalHistoryAsync()
    {
        var path = _preferenceStore.NormalHistoryPath;
        if (!_preferences.KeepHistoryAcrossRestarts)
        {
            RestartHistory.DeleteNormal(path);
            return;
        }

        try
        {
            var restored = await Task.Run(() => RestartHistory.ReadNormal(path, RestartClock.System,
                DateTimeOffset.Now, _preferences.RetentionSeconds));
            if (restored is not { } history) return;
            Session.SetHistoryClockOffset(history.LiveOffset);
            foreach (var sample in history.Samples) Session.Record(sample);
            Session.RestoreInvestigation(history.Investigation);
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon normal history restore failed: {0}", ex);
        }
    }
}
