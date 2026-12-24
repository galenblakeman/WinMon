using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Shortcuts;
using WinMon.Updates;
using Brushes = System.Windows.Media.Brushes;
using Forms = System.Windows.Forms;
using Size = System.Windows.Size;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

// ReSharper disable ConvertIfStatementToSwitchStatement
namespace WinMon;

/// <summary>A chart menu choice, with a metric only for a focused resource.</summary>
internal readonly record struct ResourceChartChoice(ResourceChartType Type, int? Metric = null);

/// <summary>Present a shared CPU recording session in compact and investigation layouts.</summary>
public partial class MainWindow
{
    internal readonly bool _diagnosticMode;
    internal readonly PreferenceStore _preferenceStore;
    private readonly MonitorPreferences? _initialPreferences;

    private Func<ProcessUsage, bool>? _retainPinned;
    internal MonitorPreferences _preferences = new();
    internal Task _settingsWriteTask = Task.CompletedTask;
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
    internal SamplingError? _samplingError;
    private bool _wide;
    private const double WideWidth = 800;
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
    /// <param name="performanceRecorder">An optional recorder for isolated diagnostics and benchmarks.</param>
    internal MainWindow(bool diagnosticMode, MonitorPreferences? initialPreferences = null,
        PreferenceStore? preferenceStore = null, PerformanceRecorder? performanceRecorder = null)
    {
        _diagnosticMode = diagnosticMode;
        _initialPreferences = initialPreferences;
        _preferenceStore = preferenceStore ?? new PreferenceStore();
        AskAi = new(this, !diagnosticMode || preferenceStore is not null ? new(_preferenceStore.AiHistoryPath) : null);
        _performanceRecorder = performanceRecorder ?? new PerformanceRecorder(MonitorSession.DefaultInterval);
        Session = new MonitorSession(() => new WindowsFrameSource(), CurrentSamplingOptions,
            drain => Dispatcher.BeginInvoke(drain, DispatcherPriority.Background), retainUsageHistory: true)
        {
            PerformanceLog = _performanceRecorder
        };
        Session.Recorded += OnSamplesRecorded;
        InitializeComponent();
        AskAi.InitializeAskAiRowMenus();
        InitializePopOutMonitors();
        Width = MinWidth = DashboardMinimumWidth;
        OverallGraph.IsDashboardChart = true;
        InitializeMetricDetails();
        InitializeCompactView();
        FullGaugeDetails.DetailsHeightRequested += SetGaugeDetailsHeight;
        CompactGaugeDetails.DetailsHeightRequested += SetGaugeDetailsHeight;
        InitializeServices();
        InitializeStartupLoad();
        InitializeUsage();
        Session.LiveSampleRecorded += RecordResourceTrend;
        Session.LiveSampleRecorded += ObserveGpuFan;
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
            if (wide == _wide || IsClosing) return;
            _wide = wide;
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
            RestoreStartupLayout();
            // The archives are independent of restored history, so read them while it restores.
            var usageLoad = LoadUsageArchiveAsync();
            var trendLoad = LoadResourceTrendsAsync();
            await RestoreRestartHistoryAsync();
            if (!_diagnosticMode)
            {
                if (UpdateRuntime.RestartHistory is null) await RestoreNormalHistoryAsync();
                else RestartHistory.DeleteNormal(_preferenceStore.NormalHistoryPath);
                await RestoreBackgroundRecentHistoryAsync();
            }

            Lifetime.Token.ThrowIfCancellationRequested();
            ApplyStartupAppearance();

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            InitializeWindowPosition();
            await usageLoad;
            await trendLoad;
            SamplingTask = Session.Run(Lifetime.Token);
            Trace.TraceInformation("Startup.SamplingStarted");
            if (_preferences.RecordPerformanceLog) _ = _performanceRecorder.StartAsync();
            InitializeUpdates();
            _ = RestoreServicesAfterUpdateAsync();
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

    private void RestoreStartupLayout()
    {
        BuildChartSelectors();
        ApplyActionsHidden();
        AskAi.UpdateAskAiAvailability();
        Processes.Load(ProcessListSettings.From(_preferences), _preferences.PinnedProcesses);
        ApplyActivityTopCount(_preferences.TopProcessCount);
        ServiceView.RestoreFilters(_preferences.ServiceSortColumn, _preferences.ServiceStatusFilter,
            _preferences.ServiceIncludeWorkers);
        StartupAppsView.RestoreStatusFilter(_preferences.StartupStatusFilter);
        _preferences = _preferences with { ServiceSortColumn = ServiceView.SortColumn };
        ServiceView.RestorePins(_preferences.PinnedServices);
        ServiceView.PinnedOnly = _preferences.ServicePinnedOnly;
        UsageView.Load(UsageSettings(_preferences));
        ConnectionView.RestorePins(_preferences.PinnedConnections);
        ConnectionView.Load(ConnectionSettings(_preferences));
        RestoreActivityTab();
        UpdateActivityTopAvailability();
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
    }

    private void ApplyStartupAppearance()
    {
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
            // The tree lists every process, like Top All, so idle ones need their history too.
            preferences.TopProcessCount == 0 || preferences is { ProcessTree: true, GroupProcesses: false },
            preferences.NetworkInterfaceId)
        {
            ProcessNetwork = network?.Snapshot,
            ProcessNetworkSessionId = network?.SessionId ?? Guid.Empty,
            NetworkProbeTargets = !_diagnosticMode && preferences.NetworkProbesEnabled
                ? preferences.NetworkProbeTargets
                : [],
            CpuTemperature = CurrentCpuTemperature(),
            HardwareFans = _cpuTemperature?.Fans ?? [],
            IncludeDiskTemperatures = !_diagnosticMode,
            GpuDeviceId = preferences.GpuDeviceId,
            IncludeGpuDeviceIdentity =
                preferences.CpuTemperatureMonitoringEnabled && preferences.GpuFanChannels.Count > 0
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

        _ = CheckpointDetailedHistory();
        RefreshSamplePresentation(Session.CurrentPerformanceGeneration, Session.CurrentPerformanceDrainId);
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
        UpdateResourceChart(samples, range, visible);
        RefreshCompactView();
        RefreshServices();
        RefreshUsage();
        RefreshConnections();
        RefreshHistoryCoverage();
        RefreshCaptures(samples);
        UpdateSnapshot(SelectedSample is null ? null : visible);
        RefreshPresentedProcesses(samples, latest, visible);
        UpdatePresentationStatus(allUnavailable);
        _presentedSample = latest;
        UpdateTrayText(latest);
    }

    private void UpdatePresentationStatus(bool allUnavailable)
    {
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
    }

    private void UpdateResourceChart(IReadOnlyList<MonitorSample> samples, int range, MonitorSample? visible)
    {
        if (_temperatureChartOptionsEnabled != _preferences.TemperatureChartsEnabled ||
            (_preferences.ResourceChartType == ResourceChartType.Temperature && !_preferences.TemperatureChartsEnabled))
            BuildChartSelectors();
        OverallGraph.ChartType = _preferences.ResourceChartType;
        UpdateChartControls();
        OverallGraph.FocusMetric = _preferences.FocusMetric;
        OverallGraph.TemperatureUnit = _preferences.TemperatureUnit;
        OverallGraph.TopProcessSort = _preferences.ProcessSort;
        var metrics = Metrics;
        if (!SameLabels(OverallGraph.MetricLabels, metrics))
            OverallGraph.MetricLabels = Array.ConvertAll(metrics, metric => metric.Label);
        OverallGraph.SetResourceData(samples, range, _viewPaused ? null : SelectedSample, _heldChartEnd);
        AutomationProperties.SetName(OverallGraph, ChartAccessibleName(visible));

        static bool SameLabels(string[] labels, MetricReadout[] metrics)
        {
            if (labels.Length != metrics.Length) return false;
            for (var i = 0; i < labels.Length; i++)
                if (labels[i] != metrics[i].Label)
                    return false;
            return true;
        }
    }

    private string ChartAccessibleName(MonitorSample? visible)
    {
        if (_preferences.ResourceChartType == ResourceChartType.LogicalProcessors)
            return Strings.LogicalProcessorHistoryHelp + " " +
                   string.Join(", ", (visible?.LogicalProcessorPercents ?? []).Select((value, index) =>
                       Strings.Format(Strings.LogicalProcessorLabel, index) + " " +
                       (value is { } percent && visible?.IsGap != true
                           ? Strings.Format(Strings.PercentInteger, Math.Round(percent))
                           : Strings.MissingReading)));
        if (_preferences.ResourceChartType == ResourceChartType.TopProcesses)
            return Strings.ChartTopProcesses + " · " +
                   (visible is null ? Strings.Unavailable : OverallGraph.TopProcessesSummary(visible));
        if (_preferences.ResourceChartType == ResourceChartType.Temperature)
            return Strings.DetailTemperature + " · " + (visible is null
                ? Strings.Unavailable
                : string.Join(", ", new[]
                {
                    CaptureMetric.CpuTemperature, CaptureMetric.GpuTemperature,
                    CaptureMetric.PrimaryDiskTemperature, CaptureMetric.SecondaryDiskTemperature
                }.Select(metric =>
                    CaptureReportText.MetricName(metric, visible.Resources) + " " + GaugeReadoutText.Temperature(
                        visible.IsGap ? null : ThermalMetrics.Value(metric, visible.Resources),
                        _preferences.TemperatureUnit))));
        return (ChartTypeSelector.SelectedItem as ComboBoxItem)?.Content + " · " +
               (visible is null ? Strings.Unavailable : OverallGraph.ResourcesSummary(visible)) +
               (OverallGraph.FocusTemperatureDescription(visible) is { } temperature ? ", " + temperature : "");
    }

    private void RefreshPresentedProcesses(IReadOnlyList<MonitorSample> samples, MonitorSample? latest,
        MonitorSample? visible)
    {
        // A hidden live process list is refreshed when its tab is selected. Historical capture
        // reports still need current process rows for Copy capture on any tab.
        if (!CompactMode && (ProcessesTab.IsChecked == true || SelectedSample is not null) &&
            Processes.Update(new ProcessListFrame(samples, latest, visible, SelectedSample, Session.LatestFull,
                Session.Latest, Session.History.WasMemoryLimited, _samplingError, _wide,
                ProcessListSettings.From(_preferences), SelectedCapture()?.Fired.Process)) is { } report)
            _snapshotReport = report;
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
                             : TableMetricText.Percent(latest?.TotalCpuPercent) + Strings.CpuTraySuffix) +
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
        GpuMetric.ValueLabel.Text = TableMetricText.Percent(resource?.GpuPercent);
        var gpuThermal = PairedGpuThermal(resource);
        GpuMetric.DetailLabel.Text = GaugeReadoutText.GpuDetail(resource?.GpuGraphicsClockMhz,
            gpuThermal?.TemperatureCelsius, _preferences.TemperatureUnit);
        UpdateGaugeDetails(resource, gpuThermal);
        CpuMetric.DetailLabel.Text = GaugeReadoutText.CpuDetail(resource?.CpuClockMhz,
            CpuTemperatureForDisplay(resource)?.Celsius, _preferences.TemperatureUnit);
        UpdateTemperatureMarkers(latest, gpuThermal);
        MemoryMetric.ValueLabel.Text = TableMetricText.Percent(resource?.MemoryPercent);
        MemoryMetric.DetailLabel.Text = GaugeReadoutText.Memory(
            resource?.UsedMemoryBytes, resource?.TotalMemoryBytes);
        UpdateDiskReadouts(resource);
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

    private void UpdateDiskReadouts(ResourceSample? resource)
    {
        ConfigureDiskLayout();
        var primary = resource?.DiskName == _preferences.PrimaryDrive ? resource : null;
        UpdateDiskMetric(DiskMetric, _preferences.PrimaryDrive, primary?.DiskActivePercent,
            primary?.DiskBytesPerSecond, primary?.DiskTemperatureCelsius);
        if (_preferences.SecondaryDrive is not { } secondary) return;
        var secondaryReading = resource?.SecondaryDiskName == secondary ? resource : null;
        UpdateDiskMetric(SecondaryDiskMetric, secondary, secondaryReading?.SecondaryDiskActivePercent,
            secondaryReading?.SecondaryDiskBytesPerSecond, secondaryReading?.SecondaryDiskTemperatureCelsius);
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
        var cpuChanged = cpuLimited != (CpuMetric.LimitMarker == MetricLimitMarker.Performance);
        CpuMetric.SetLimitMarker(cpuLimited ? MetricLimitMarker.Performance : MetricLimitMarker.None);
        GpuMetric.SetLimitMarker(gpuLimited ? MetricLimitMarker.Thermal : MetricLimitMarker.None);
        CpuMetricHost.BorderBrush = cpuLimited ? CpuMetric.LimitBrush : Brushes.Transparent;
        foreach (var (source, box, _) in _compactTiles)
            if (source == CpuMetric)
            {
                // The limit brush follows the theme, so it is reapplied each tick; the "Line" reference only on change.
                if (cpuLimited)
                {
                    box.BorderThickness = new Thickness(1);
                    box.BorderBrush = CpuMetric.LimitBrush;
                }
                else if (cpuChanged)
                {
                    box.BorderThickness = new Thickness(0, 0, 1, 0);
                    box.SetResourceReference(Border.BorderBrushProperty, "Line");
                }
            }
    }

    internal static bool GpuThermalLimited(GpuThermalReading? thermal)
    {
        return thermal is { TemperatureCelsius: { } temperature, WarningCelsius: { } warning } &&
               temperature >= warning;
    }

    private void ConfigureDiskLayout()
    {
        var dual = _preferences.SecondaryDrive is not null;
        SecondaryDiskColumn.Width = dual ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SecondaryDiskMetric.Visibility =
            SecondaryDiskDivider.Visibility = dual ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDiskMetric(MetricReadout metric, string name, double? active, double? bytes, double? celsius)
    {
        metric.Label = Strings.Format(Strings.DiskLabel, name);
        metric.ValueLabel.Text = TableMetricText.Percent(active);
        metric.DetailLabel.Text = GaugeReadoutText.DiskDetail(bytes, celsius, _preferences.TemperatureUnit);
    }

    internal void OnPin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinButton();
    }

    private void UpdatePinButton()
    {
        PinMenuItem.IsChecked = Topmost;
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

        PinButton.ContentTemplate = (DataTemplate)TitleBarArea.Resources["TitleBarButtonText"];
        TitleBarActions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (TitleBarActions.DesiredSize.Width > availableWidth)
            PinButton.ContentTemplate = (DataTemplate)TitleBarArea.Resources["TitleBarIconOnly"];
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
                         (ResourceChartType.TopProcesses, Strings.ChartTopProcesses),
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
        if (!_previewingTourChart) PauseTourPlayback();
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
        new HardwareInfoWindow { Owner = this }.ShowDialog();
    }

    private void OnMemoryGrowth(object sender, RoutedEventArgs e)
    {
        if (!IsClosing) CreateMemoryGrowthWindow().ShowDialog();
    }

    internal Window CreateMemoryGrowthWindow() => new ServicePropertiesWindow(Strings.MemoryGrowth,
        MemoryGrowthText.Report(_memoryGrowth.Growers, _memoryGrowthWritable), CopyProcessDetails,
        title: Strings.MemoryGrowth) { Owner = this };

    private void OnAboutWinMon(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;
        var dialog = new AboutWindow { Owner = this };

        void RefreshAboutUpdate()
        {
            dialog.SetUpdateState(
                _updateDownloading ? UpdateStatusText.Text :
                _updateChecksPending > 0 ? Strings.UpdateChecking :
                Strings.Format(Strings.Text[_updateCheckStatusKey], _updateOffer?.Version),
                _updateOffer is not null, _updateDownloading || _updateChecksPending > 0);
        }

        RefreshAboutUpdate();
        UpdateCheckChanged += RefreshAboutUpdate;
        dialog.CheckForUpdatesRequested += async () =>
        {
            await CheckForUpdatesAsync(true, Lifetime.Token);
            RefreshAboutUpdate();
        };
        dialog.UpdateRequested += () => OnUpdateNow(this, new RoutedEventArgs());
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            UpdateCheckChanged -= RefreshAboutUpdate;
        }
    }

    private void OnGuide(object sender, RoutedEventArgs e)
    {
        OpenGuide(HelpMenu);
    }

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

    private static class GuideLinks
    {
        internal static readonly FrozenDictionary<string, Func<MainWindow, FrameworkElement>> Targets =
            new Dictionary<string, Func<MainWindow, FrameworkElement>>(StringComparer.Ordinal)
            {
                ["Charts"] = window => window.ChartTypeSelector,
                ["Processes"] = window => window.ProcessesTab,
                ["Services"] = window => window.ServicesTab,
                ["Usage"] = window => window.UsageTab,
                ["Connections"] = window => window.ConnectionsTab,
                ["Startup"] = window => window.StartupAppsTab,
                ["Capture"] = window => window.ChartViewButton,
                ["Export"] = window => window.ExportMenuItem,
                ["History"] = window => window.FlightRecorderButton,
                ["Automatic"] = window => window.SettingsMenuItem,
                ["Compact"] = window => window.CompactMode ? window.CompactViewButton : window.CompactMenuItem,
                ["Walkthrough"] = window => window.ChartBody
            }.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The dashboard control associated with a Guide action tag.</summary>
    internal FrameworkElement? GuideTarget(string topic)
    {
        return topic is not null && GuideLinks.Targets.TryGetValue(topic, out var target) ? target(this) : null;
    }

    internal void ShowGuideTarget(string topic)
    {
        if (GuideTarget(topic) is not { } target) return;
        if (target != CompactViewButton) SetCompactView(false);
        if (target is MenuItem { Parent: MenuItem menu }) menu.IsSubmenuOpen = true;
        if (target is RadioButton { GroupName: "ActivityView" } tab)
        {
            SetActivityPanelCollapsed(false);
            tab.IsChecked = true;
        }
        else if (target == ChartTypeSelector || target == ChartBody || target == ChartViewButton)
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
            RetryShortcut(hotkey, gesture, ref attempts), Dispatcher);
    }

    private void RetryShortcut(GlobalHotkey hotkey, HotkeyGesture? gesture, ref int attempts)
    {
        if (!IsClosing) _hotkeyStatus = hotkey.Register(gesture);
        if (IsClosing || _hotkeyStatus != HotkeyStatus.InUse || ++attempts >= 10) _hotkeyRetry?.Stop();
        UpdateTrayText();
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
    private async void OnSettings(object sender, RoutedEventArgs e)
    {
        await ShowSettingsAsync();
    }

    internal async Task ShowSettingsAsync((bool IsService, string Target)? captureTarget = null,
        SettingsSection? section = null, CaptureRuleSetting? captureDraft = null)
    {
        if (IsClosing || !SettingsMenuItem.IsEnabled || !_settingsWriteTask.IsCompleted) return;
        FinishGuidedTour();
        try
        {
            var dialog = CreateSettingsDialog(captureTarget, section);
            if (captureDraft is not null) dialog.AutoCapture.PrefillRule(captureDraft);
            // Let the shortcut recorder receive WinMon's own combination; Save or the finally block takes it back.
            _hotkeyRetry?.Stop();
            _hotkey?.Unregister();
            var saved = dialog.ShowDialog();
            _lastSettingsSection = dialog.Section;
            _backgroundTrafficReadAt = null;
            if (saved != true || dialog.Result is not { } result || IsClosing) return;
            SettingsMenuItem.IsEnabled = false;
            UpdateActivityTopAvailability();
            Processes.RankingEnabled = false;
            _settingsWriteTask = ApplyPreferencesAsync(result, dialog.ResetChartPreferencesRequested,
                dialog.AiCredentialChanges, dialog.NewBackgroundPicture);
            await _settingsWriteTask;
            ConfigureBackgroundTrendSource(_flightRecorder);
            if (dialog.PerformanceRecordingRequested is { } recording)
                await ApplyPerformanceRecordingPreferenceAsync(recording);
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
                SettingsMenuItem.IsEnabled = true;
                UpdateActivityTopAvailability();
                Processes.RankingEnabled = true;
                if (_hotkey is { Current: null }) ApplyShortcut();
            }
        }
    }

    private async Task ApplyPerformanceRecordingPreferenceAsync(bool recording)
    {
        var applied = recording
            ? await _performanceRecorder.StartAsync()
            : await _performanceRecorder.StopAsync(PerformanceStopReason.User);
        if (!applied && !IsClosing)
            MessageDialog.ShowNotice(this, Strings.PerformanceLogRequestFailed, Strings.RecordPerformanceLog);
    }

    private SettingsWindow CreateSettingsDialog((bool IsService, string Target)? captureTarget,
        SettingsSection? section)
    {
        var dialog = new SettingsWindow(
            _preferences with
            {
                AlwaysOnTop = Topmost,
                StartWithWindows = !_diagnosticMode && StartupRegistration.IsEnabled
            },
            null,
            IsShortcutAvailable,
            ShortcutStatus,
            async () =>
            {
                await CheckForUpdatesAsync(true, Lifetime.Token);
                return UpdateStatusText.Text;
            },
            _preferenceStore.DefaultCaptureFolder,
            _lastUpdateCheck,
            currentNetworkName: Session.History.Latest?.Resources.NetworkName,
            changeNetworkMonitoring: ChangeNetworkMonitoringAsync,
            removeNetworkService: RemoveNetworkMonitoringAsync,
            networkMonitoringState: _networkMonitoring?.State ?? (NetworkSetupBroker.Supported
                ? NetworkMonitoringState.Disabled
                : NetworkMonitoringState.StoreUnavailable),
            changeCpuTemperatureMonitoring: ChangeCpuTemperatureMonitoringAsync,
            removeCpuTemperatureService: RemoveCpuTemperatureServiceAsync,
            cpuTemperatureMonitoringState: _cpuTemperature?.State ?? (SensorSetupBroker.Supported
                ? SensorMonitoringState.Disabled
                : SensorMonitoringState.StoreUnavailable),
            getPerformanceRecordingStatus: _performanceRecorder.GetStatus)
        {
            Owner = this,
            GetGpuSample = () => Session.LatestFull?.Resources
        };
        dialog.ShowBackgroundPicture(LoadBackgroundPicture());
        var gpuAtOpen = Session.LatestFull?.Resources;
        dialog.ConfigureFanSelection(gpuAtOpen,
            () => (_cpuTemperature?.Fans ?? [], _cpuTemperature?.HardwareSensors ?? []));
        ObserveNetworkMonitoring(dialog);
        ObserveCpuTemperatureMonitoring(dialog);
        dialog.ConfigureBackgroundCollection(!_diagnosticMode);
        dialog.BackgroundCollectionCleared += RefreshResourceTrends;
        dialog.ClearResourceTrendsRequested += ClearResourceTrendsAsync;
        dialog.OpenPerformanceLogsRequested += OpenPerformanceLogsFolder;
        if (captureTarget is { } capture) dialog.ShowCaptureRuleEditor(capture.IsService, capture.Target);
        else dialog.ShowSection(section ?? _lastSettingsSection);
        if (section == SettingsSection.HardwareSensors)
            dialog.Loaded += (_, _) => dialog.CpuTemperatureMonitoringCheckBox.Focus();
        return dialog;
    }

    internal async Task ApplyPreferencesAsync(MonitorPreferences result, bool resetChartPreferences = false,
        Ai.AiCredentialChanges? aiCredentialChanges = null, BitmapSource? newBackgroundPicture = null)
    {
        var oldAi = _preferences.Ai;
        var saved = await SavePreferencesAsync(result, oldAi, aiCredentialChanges, newBackgroundPicture);
        await ApplySavedPreferencesAsync(saved, oldAi, resetChartPreferences);
    }

    private async Task<MonitorPreferences> SavePreferencesAsync(MonitorPreferences result, AiPreferences oldAi,
        Ai.AiCredentialChanges? aiCredentialChanges, BitmapSource? newBackgroundPicture)
    {
        var oldPicture = _preferences.BackgroundPicture;
        var pictureFolder = _preferenceStore.BackgroundPictureFolder;
        string? newPicture = null;
        var wasEnabled = !_diagnosticMode && StartupRegistration.IsEnabled;
        var startupChanged = !_diagnosticMode && wasEnabled != result.StartWithWindows;
        var credentials = new List<(AiProvider Provider, Guid? Id)>();
        try
        {
            foreach (var (provider, key) in aiCredentialChanges?.Entries ?? [])
            {
                var id = Ai.AiCredentials.StageReplacement(provider, key);
                credentials.Add((provider, id));
                result = result with { Ai = result.Ai.WithCredential(provider, id) };
            }

            if (newBackgroundPicture is not null)
            {
                newPicture = await Task.Run(() => BackgroundPicture.Save(newBackgroundPicture, pictureFolder));
                result = result with { BackgroundPicture = newPicture };
            }

            if (startupChanged) StartupRegistration.SetEnabled(result.StartWithWindows);
            await _preferenceStore.SaveAsync(result, Lifetime.Token);
        }
        catch
        {
            foreach (var (provider, id) in credentials)
                Ai.AiCredentials.Delete(provider, id);
            BackgroundPicture.Delete(newPicture, pictureFolder);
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

        foreach (var (provider, _) in credentials)
            Ai.AiCredentials.Delete(provider, oldAi.SavedCredentialId(provider));
        if (oldPicture != result.BackgroundPicture) BackgroundPicture.Delete(oldPicture, pictureFolder);
        return result;
    }

    private async Task ApplySavedPreferencesAsync(MonitorPreferences result, AiPreferences oldAi,
        bool resetChartPreferences)
    {
        // Choices made in the window while the file was written, such as grouping or a new pin, stay in effect.
        var wasKeepingResourceTrends = _preferences.KeepResourceTrends;
        _preferences =
            PreferenceStore.Validate(SettingsWindow.ApplySettings(_preferences, result, resetChartPreferences));
        if (_preferences.Ai != oldAi) AskAi.ApplyAskAiPreferenceChanges(oldAi);
        if (wasKeepingResourceTrends != _preferences.KeepResourceTrends) _resourceTrends.BreakContinuity();
        RefreshResourceTrends();
        if (!_preferences.KeepHistoryAcrossRestarts)
            await ClearDetailedHistoryAsync();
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
        BuildActivityTopChoices();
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
        var (light, finish) = ApplicationTheme.Resolve(_preferences);
        ApplyGaugeStyle();
        if (Application.Current is null) return;
        // The picture covers the desktop, so it replaces a glass finish's system backdrop.
        var picture = highContrast ?? SystemParameters.HighContrast ? null : LoadBackgroundPicture();
        var backdrop = picture is null && finish is not null ? finish.Backdrop : ThemeFinishes.BackdropKind.None;
        BackdropActive = backdropActive ?? WindowTheme.SetBackdrop(this, backdrop);
        OverallGraph.UseSeriesPatterns = _preferences.ChartPalette == "Colorblind";
        ApplicationTheme.Apply(light, finish, BackdropActive, highContrast, () => _preferences);
        ApplyBackgroundPicture(picture, light, finish);
        foreach (var row in Processes.Rows) row.InvalidateVisual();
        OverallGraph.InvalidateVisual();
    }

    private (string Name, BitmapSource? Image)? _loadedPicture;

    /// <summary>Read the stored picture once per file; a missing or damaged one leaves the plain theme.</summary>
    private BitmapSource? LoadBackgroundPicture()
    {
        if (_preferences.BackgroundPicture is not { } name)
        {
            _loadedPicture = null;
            return null;
        }

        if (_loadedPicture is { } loaded && loaded.Name == name) return loaded.Image;
        BitmapSource? image = null;
        try
        {
            image = BackgroundPicture.Read(Path.Combine(_preferenceStore.BackgroundPictureFolder, name));
        }
        catch (Exception ex) when (BackgroundPicture.IsReadError(ex))
        {
            Trace.TraceWarning("WinMon could not read its background picture: {0}", ex.Message);
        }

        _loadedPicture = (name, image);
        return image;
    }

    private void ApplyBackgroundPicture(BitmapSource? picture, bool light, ThemeFinishes.Finish? finish)
    {
        PictureLayer.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        PictureLayer.Background = picture is null ? null : BackgroundPicture.Fill(picture);
        var opacity = _preferences.BackgroundPictureOpacity / 100d;
        OverallGraph.Picture = picture is null ? null : new PlotPicture(picture, opacity, PictureLayer);
        var (panel, header) = ApplicationTheme.PictureSurfaces(light, finish, opacity);
        // Scoped to the two views, so menus, dialogs and the title bar keep their solid theme surfaces.
        foreach (var view in new FrameworkElement[] { FullView, CompactStrip })
            if (picture is null)
            {
                view.Resources.Remove("PanelSurface");
                view.Resources.Remove("SectionHeaderSurface");
            }
            else
            {
                view.Resources["PanelSurface"] = panel;
                view.Resources["SectionHeaderSurface"] = header;
            }

        // The footer overlays the rows in a short window, so it keeps the theme's own surface.
        if (picture is null) UpdateFooter.Resources.Remove("SectionHeaderSurface");
        else UpdateFooter.Resources["SectionHeaderSurface"] = Application.Current.Resources["SectionHeaderSurface"];

        // Process rows paint the window surface themselves, which would hide the picture.
        if (picture is null) Processes.ProcessRows.Resources.Remove("Surface");
        else Processes.ProcessRows.Resources["Surface"] = Brushes.Transparent;
    }

    internal static bool IsSystemLight()
    {
        return ApplicationTheme.IsSystemLight();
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
        if (OnTourEscape(e)) return;
        HandleWindowKeyDown(e, null);
    }

    private void HandleWindowKeyDown(KeyEventArgs e, ModifierKeys? modifiers)
    {
        var activeModifiers = modifiers ?? Keyboard.Modifiers;
        if (TryHandleDesktopMenuShortcut(e, activeModifiers)) return;
        if (activeModifiers == ModifierKeys.None && HandlePlainWindowKey(e)) return;

        if (e.Key == Key.F && activeModifiers == ModifierKeys.Control)
        {
            RevealActivityPanel();
            FocusActivitySearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab && activeModifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            CycleActivityTab(activeModifiers.HasFlag(ModifierKeys.Shift));
            return;
        }

        if (e.Key == Key.Escape) HandleWindowEscape(e);
    }

    private bool HandlePlainWindowKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F1:
                e.Handled = true;
                if (!e.IsRepeat) OpenGuide(Keyboard.FocusedElement);
                return true;
            case Key.F7:
                e.Handled = true;
                if (!e.IsRepeat && !IsClosing) OpenFlightRecorder();
                return true;
            case Key.F8 when !CompactMode && ChartViewButton.IsEnabled:
                e.Handled = true;
                if (!e.IsRepeat) ToggleChartView();
                return true;
            default:
                return false;
        }
    }

    private void HandleWindowEscape(KeyEventArgs e)
    {
        if (ActivitySearchBox.IsKeyboardFocusWithin && ActivitySearchBox.Text.Length > 0)
        {
            ActivitySearchBox.Clear();
            e.Handled = true;
            return;
        }

        if (_narrowDashboard && ActivitySearchBorder.IsKeyboardFocusWithin)
        {
            ActivitySearchButton.Focus();
            e.Handled = true;
            return;
        }

        if (SelectedSample is null || ActivityTopSelector.IsDropDownOpen || Processes.HasOpenDropDown ||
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

        if (_updateRestartPending && !await PrepareUpdateExitAsync()) return;

        IsClosing = true;
        ClosePopOutMonitors();
        var performanceStop = _performanceRecorder.StopAsync(PerformanceStopReason.Exit);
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
            await AskAi.HistoryWrite;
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
                try
                {
                    await _preferenceStore.SaveAsync(ExitPreferences(), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Trace.TraceError("WinMon shutdown preference save failed: {0}", ex);
                }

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
            FinishGuidedTour(offerKeep: false, closing: true);
            await FinishWindowCloseAsync(performanceStop);
        }
    }

    private async Task FinishWindowCloseAsync(Task performanceStop)
    {
        _usageArchiveLock?.Dispose();
        ReleaseResourceTrendLock();
        await ShutdownUpdatesAsync();
        await performanceStop;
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

    private async Task<bool> PrepareUpdateExitAsync()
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
            return false;
        }

        _preparingUpdateExit = false;
        return true;
    }

    /// <summary>The preferences to persist on exit, including the window's bounds and keep-on-top state.</summary>
    private MonitorPreferences ExitPreferences()
    {
        RememberActivityPanelSize();
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var size = SavedFullViewSize(bounds);
        return WithoutTourPreview(_preferences with
        {
            Width = size.Width, Height = size.Height, Left = bounds.Left, Top = bounds.Top, AlwaysOnTop = Topmost
        });
    }

    /// <summary>Save preferences synchronously while Windows signs out or shuts down.</summary>
    /// <remarks>
    /// WPF does not raise Closing when the session ends, and the process may end as soon as this returns, so the
    /// asynchronous save in <see cref="OnClosing"/> never runs. The save runs on the thread pool: blocking the UI
    /// thread on a continuation that needs it would deadlock.
    /// </remarks>
    internal void SaveForSessionEnd()
    {
        _performanceRecorder.StopAsync(PerformanceStopReason.Exit).GetAwaiter().GetResult();
        // Before OnLoaded has read them, the in-memory preferences are defaults that must not replace the saved ones.
        if (_diagnosticMode || !_preferencesLoaded || IsClosing || _preparingUpdateExit ||
            _updateRestartPending) return;
        var preferences = ExitPreferences();
        FinishCaptureIncidents(double.PositiveInfinity);
        SaveResourceTrendsForSessionEnd();
        try
        {
            if (!QueueFinalUsageArchiveCheckpoint().Wait(TimeSpan.FromSeconds(3)))
                Trace.TraceWarning("Usage archive save reached the session-end deadline.");
        }
        catch (AggregateException ex)
        {
            Trace.TraceError("Usage archive session-end save failed: {0}", ex.InnerException);
        }

        // Settings publishes its changes on this dispatcher after writing them. A pending save may
        // already have committed newer preferences, so leave its file alone while the dispatcher is blocked.
        if (_settingsWriteTask.IsCompleted)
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
            try
            {
                if (!QueueDetailedHistorySave().Wait(RestartHistory.Budget))
                    Trace.TraceWarning("WinMon session-end history was still saving at its deadline.");
            }
            catch (AggregateException ex)
            {
                Trace.TraceError("WinMon session-end history save failed: {0}", ex.InnerException);
            }

        WaitForCaptureWritesForSessionEnd();
    }

    private async Task SaveNormalHistoryAsync()
    {
        if (!_preferences.KeepHistoryAcrossRestarts)
        {
            await ClearDetailedHistoryAsync();
            return;
        }

        try
        {
            await QueueDetailedHistorySave().WaitAsync(RestartHistory.Budget);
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
            var restored = await Task.Run(() => RestartHistory.ReadNormalCheckpoint(path, RestartClock.System,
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
