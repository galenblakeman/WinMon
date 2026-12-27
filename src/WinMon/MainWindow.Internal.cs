using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Shortcuts;
using WinMon.Updates;
using Forms = System.Windows.Forms;

namespace WinMon;

// Fixture-facing properties intentionally forward to fields shared with the live window code.
// ReSharper disable ConvertToAutoProperty
/// <summary>
/// Members that diagnostics and <c>tools/WinMon.Performance</c> drive the window through, instead of its private
/// fields. Add a named member here when a fixture needs more; never reach the window by reflection.
/// </summary>
public partial class MainWindow
{
    /// <summary>Show a picture without storing it in the settings folder; null returns to the plain theme.</summary>
    internal void ShowBackgroundPictureForFixture(BitmapSource? picture, int opacity = BackgroundPicture.DefaultOpacity)
    {
        const string name = "fixture";
        _loadedPicture = picture is null ? null : (name, picture);
        _preferences = _preferences with
        {
            BackgroundPicture = picture is null ? null : name, BackgroundPictureOpacity = opacity
        };
        ApplyTheme();
    }

    /// <summary>Clears the user's Start menu hotkey; fixtures replace it to leave that shortcut alone.</summary>
    internal Action ClearLegacyHotkey { get; set; } = StartMenuShortcut.ClearHotkey;

    /// <summary>Installs ResourceMon and removes WinMon; tests replace every step that would touch this PC.</summary>
    internal ResourceMonBridge ResourceMon { get; set; } = new();

    internal Task BackgroundRecentCatchupTask => _backgroundRecentCatchup;

    internal Task RestoreBackgroundRecentHistoryForFixtureAsync(string path) => RestoreBackgroundRecentHistoryAsync(path);

    internal void QueueBackgroundRecentCatchupForFixture(MonitorSample sample) => QueueBackgroundRecentCatchup(sample);

    internal void PublishBackgroundRecentCatchupForFixture(IReadOnlyList<MonitorSample> samples) =>
        PublishBackgroundRecentCatchup(samples);

    internal Func<DateTimeOffset, DateTimeOffset, CancellationToken, ReliabilityEventResult>?
        ReliabilityReaderForFixture { get; set; }
    internal Func<StartupInventoryResult>? StartupInventoryReaderForFixture { get; set; }
    internal Func<IEnumerable<string>, CancellationToken, IReadOnlyDictionary<string, ServiceStartup>>?
        ServiceStartupReaderForFixture { get; set; }
    internal Func<int, CancellationToken, Task<BackgroundAppTrafficResult>>? BackgroundTrafficReaderForFixture { get; set; }

    internal Task RefreshStartupAppsForFixtureAsync() => RefreshStartupAppsAsync();

    internal void ReturnFromStartupSettingsForFixture()
    {
        _startupSettingsOpened = true;
        OnStartupSettingsReturned();
    }

    /// <summary>Dispatch a diagnostic key with observed modifiers; the event binding retains native reads.</summary>
    internal void DispatchWindowKeyForFixture(KeyEventArgs e, ModifierKeys modifiers)
    {
        HandleWindowKeyDown(e, modifiers);
    }

    /// <summary>Optional synthetic Windows event source for diagnostics; null uses the Windows reader.</summary>
    internal Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<IncidentEventResult>>?
        FlightRecorderEventReader { get; set; }

    internal UsageArchive? DailyUsageArchive
    {
        get => _usageArchive;
        set => _usageArchive = value;
    }

    internal TimeProvider UsageArchiveClock { get; set; } = TimeProvider.System;
    internal RollingUsageArchive RollingUsageForFixture
    {
        get => _rollingUsage;
        set => _rollingUsage = value;
    }
    internal void SetMemoryGrowthForFixture(MemoryGrowth growth)
    {
        _memoryGrowth = growth;
        _memoryGrowthWritable = true;
    }
    internal CpuTemperatureReading? HeldCpuTemperatureForFixture { get; set; }
    internal double? CpuPackageWattsForFixture { get; set; }
    internal IReadOnlyList<HardwareSensorReading> HardwareSensorsForFixture { get; set; } = [];

    internal Task LoadUsageArchiveForFixtureAsync()
    {
        return LoadUsageArchiveAsync();
    }

    internal Task SaveUsageArchiveForFixtureAsync()
    {
        return SaveUsageArchiveAsync();
    }

    internal Task UsageArchiveWriteForFixture
    {
        get => _usageArchiveWrite;
        set => _usageArchiveWrite = value;
    }

    internal ResourceTrendArchive ResourceTrendsForFixture => _resourceTrends;
    internal Func<string, CancellationToken, Task<ResourceTrendArchive>>? ResourceTrendLoaderForFixture { get; set; }
    internal string? ResourceTrendNoticeForFixture => ResourceTrendNotice;

    internal Task LoadResourceTrendsForFixtureAsync()
    {
        return LoadResourceTrendsAsync();
    }

    internal Task SaveResourceTrendsForFixtureAsync()
    {
        return SaveResourceTrendsAsync();
    }

    internal Task ClearResourceTrendsForFixtureAsync()
    {
        return ClearResourceTrendsAsync();
    }

    internal void RecordResourceTrendForFixture(MonitorSample sample)
    {
        RecordResourceTrend(sample);
    }

    internal void SetResourceTrendWriteForFixture(Task write)
    {
        _resourceTrendWrite = write;
    }

    internal void SetConnectionsForFixture(NetworkConnectionsFrame frame)
    {
        _connections = frame;
        RefreshConnections();
    }

    internal void SetBackgroundTrafficForFixture(BackgroundTrafficFrame frame)
    {
        if (!_diagnosticMode) throw new InvalidOperationException("Synthetic traffic requires diagnostic mode.");
        _backgroundTraffic = frame;
        RefreshConnections();
    }

    internal void SetProcessNetworkForFixture(ProcessNetworkFrame? frame)
    {
        if (!_diagnosticMode) throw new InvalidOperationException("Synthetic traffic requires diagnostic mode.");
        _networkForFixture = frame;
        RefreshConnections();
    }

    internal void RememberWindowPositionForFixture()
    {
        RememberWindowPosition();
    }

    internal void NotifyDisplayChangeForFixture()
    {
        OnDisplaySettingsChanged(null, EventArgs.Empty);
    }

    /// <summary>The historical sample being inspected, or null for the live view. Set without refreshing.</summary>
    internal MonitorSample? SelectedSample
    {
        get => _selectedSample;
        set
        {
            _selectedSample = value;
            _viewPaused = false;
            if (value is null)
            {
                _heldChartEnd = null;
                _pausedAt = null;
            }
            else if (_heldChartEnd is null || CpuGraph.Moment(value) > CpuGraph.Moment(_heldChartEnd))
            {
                _heldChartEnd = Session.History.Latest ?? value;
            }

            UpdateActivityTopAvailability();
        }
    }

    /// <summary>End the window lifetime and wait for the capture loop, so a fixture can record its own samples.</summary>
    // ReSharper disable once UnusedMember.Global -- used by tools/WinMon.Performance, outside this solution.
    internal Task StopForFixtureAsync()
    {
        Lifetime.Cancel();
        return SamplingTask?.ContinueWith(_ => { }, TaskScheduler.Default) ?? Task.CompletedTask;
    }

    /// <summary>Close without the shutdown sequence, for a fixture that never saved preferences or started updates.</summary>
    internal void CloseForFixture()
    {
        _usageArchiveLock?.Dispose();
        ReleaseResourceTrendLock();
        _allowClose = true;
        Close();
    }

    internal bool AllowClose
    {
        set => _allowClose = value;
    }

    internal bool CloseAfterServiceAction { get; set; }

    internal bool IsClosing { get; set; }

    /// <summary>Supply a delayed report write so diagnostics can check shutdown waits for it.</summary>
    internal Task WriteCaptureForFixtureAsync(CaptureMarker marker, Task<string> write)
    {
        return WriteCaptureAsync(marker, "", write);
    }

    internal Task FinishCaptureWritesForFixtureAsync()
    {
        return WhenCapturesFinishAsync();
    }

    /// <summary>Seed a diagnostic capture without starting a report write or notification.</summary>
    internal void AddCaptureMarkerForFixture(CaptureMarker marker)
    {
        _captureMarkers.Add(marker);
    }

    internal bool CompactMode { get; set; }

    internal CancellationTokenSource Lifetime { get; } = new();

    internal MonitorPreferences Preferences
    {
        get => _preferences;
        set
        {
            var previous = _preferences;
            _preferences = value;
            if (value.Ai != previous.Ai) AskAi.ApplyAskAiPreferenceChanges(previous.Ai);
            if (value.DataMode != previous.DataMode) AskAi.UpdateAskAiDataMode(previous.DataMode);
            if (!Equals(ActivityTopSelector.SelectedValue, value.TopProcessCount))
                ApplyActivityTopCount(value.TopProcessCount);
        }
    }

    internal PreferenceStore Store => _preferenceStore;

    internal MonitorSample? PresentedSample => _presentedSample;

    internal SamplingError? ShownSamplingError
    {
        get => _samplingError;
        set => _samplingError = value;
    }

    internal Task? SamplingTask { get; set; }

    /// <summary>Mark preferences ready for a fixture that skipped <c>OnLoaded</c>.</summary>
    internal bool PreferencesLoaded
    {
        set => _preferencesLoaded = value;
    }

    /// <summary>Start an Ask AI resize at a given pointer position, so a test need not move the real mouse.</summary>
    internal (double VisibleWidth, double X) AskAiDragStart
    {
        set => _askAiDragStart = value;
    }

    internal void InitializeNetworkMonitoringForFixture()
    {
        InitializeNetworkMonitoring();
    }

    internal NetworkMonitoringController? NetworkMonitoringForFixture => _networkMonitoring;
    internal Task? NetworkRestoreForFixture => _networkRestore;

    internal Task<NetworkMonitoringChangeResult> ChangeNetworkMonitoringForFixtureAsync(bool enabled,
        CancellationToken cancellationToken)
    {
        return ChangeNetworkMonitoringAsync(enabled, cancellationToken);
    }

    internal Task ShutdownNetworkMonitoringForFixtureAsync()
    {
        return ShutdownNetworkMonitoringAsync();
    }

    internal bool ServiceActionBusy
    {
        set => _serviceActionBusy = value;
    }

    internal DispatcherTimer SnapshotCopiedTimer => _snapshotCopiedTimer;

    internal SnapshotReport? SnapshotReport => _snapshotReport;

    internal List<(MetricReadout Source, Border Box, MetricReadout Readout)> CompactTiles => _compactTiles;

    internal Forms.NotifyIcon? Tray
    {
        get => _tray;
        set => _tray = value;
    }

    internal bool Wide
    {
        get => _wide;
        set => _wide = value;
    }
}
