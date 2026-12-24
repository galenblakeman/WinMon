using System.Text.Json.Serialization;
using MonCore.Monitoring;
using WinMon.Ai;
using WinMon.Monitoring;
using WinMon.Shortcuts;

namespace WinMon.Preferences;

/// <summary>
/// Stores user-configurable monitoring and window preferences.
/// </summary>
public sealed record MonitorPreferences
{
    /// <summary>Keep the History events rail collapsed between investigations.</summary>
    public bool HistoryEventsCollapsed { get; init; } = true;

    /// <summary>History events width relative to the process detail pane.</summary>
    public double HistoryEventsRatio { get; init; } = 0.5;

    /// <summary>Display unit for temperature readings; collection and history remain Celsius.</summary>
    public TemperatureUnit TemperatureUnit { get; init; } = TemperatureUnit.Celsius;

    /// <summary>Open the compact resource gauges while retaining full-view window dimensions.</summary>
    public bool CompactMode { get; init; }

    /// <summary>Choose a fixed startup view or reopen the last view used.</summary>
    public StartupViewMode StartupView { get; init; }

    internal bool StartCompact => StartupView switch
    {
        StartupViewMode.Full => false,
        StartupViewMode.Compact => true,
        _ => CompactMode
    };

    /// <summary>Gets the compact window width in device-independent pixels.</summary>
    public double Width { get; init; } = 600;

    /// <summary>Gets the compact window height in device-independent pixels.</summary>
    public double Height { get; init; } = 840;

    /// <summary>Visible chart series: CPU=1, memory=2, disk=4, network=8.</summary>
    public int VisibleMetrics { get; init; } = 15;

    /// <summary>Show GPU utilization; separate from the legacy mask so existing settings enable it by default.</summary>
    public bool ShowGpu { get; init; } = true;

    public string PrimaryDrive { get; init; } = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
    public string? SecondaryDrive { get; init; }
    public bool ShowSecondaryDisk { get; init; } = true;

    /// <summary>A specific network adapter ID, or null to select one automatically.</summary>
    public string? NetworkInterfaceId { get; init; }

    /// <summary>Persistent GPU hardware identity; null selects the busiest GPU automatically.</summary>
    public string? GpuDeviceId { get; init; }

    public FanChannelPreference? CpuFanChannel { get; init; }

    public IReadOnlyDictionary<string, FanChannelPreference> GpuFanChannels { get; init; } =
        new Dictionary<string, FanChannelPreference>(StringComparer.OrdinalIgnoreCase);

    internal int ConfiguredSeriesMask => VisibleMetrics | (ShowGpu ? 16 : 0) | (ShowSecondaryDisk ? 32 : 0);

    internal int SeriesMask => (ConfiguredSeriesMask & ~(SecondaryDrive is null ? 32 : 0)) | RequiredFocusSeries;

    internal int RequiredFocusSeries => ResourceChartType == ResourceChartType.Focus ? 1 << FocusMetric : 0;

    /// <summary>Maximum ranked processes to display; zero shows all available entries.</summary>
    public int TopProcessCount { get; init; } = 5;

    /// <summary>Maximum ranked service groups to display; zero shows all matching groups.</summary>
    public int TopServiceCount { get; init; } = 20;

    /// <summary>Services ranking: CPU, memory, I/O, or name (when showing all).</summary>
    public int ServiceSortColumn { get; init; }

    /// <summary>Services status filter: all, running, or stopped.</summary>
    public int ServiceStatusFilter { get; init; }

    /// <summary>Startup status filter: all, enabled, disabled, or unknown.</summary>
    public int StartupStatusFilter { get; init; }

    public bool ServiceIncludeWorkers { get; init; } = true;

    /// <summary>SCM service names pinned independently of their current host process.</summary>
    public string[] PinnedServices { get; init; } = [];

    public bool ServicePinnedOnly { get; init; }

    /// <summary>Maximum apps the Usage tab lists; zero shows all matching apps.</summary>
    public int TopUsageCount { get; init; } = 20;

    /// <summary>The Usage tab's ranking column, by position: CPU time, I/O, GPU time, processes, last active.</summary>
    public int UsageSortColumn { get; init; }

    /// <summary>Gets a value indicating whether the Usage tab lists only apps observed with a window.</summary>
    public bool UsageAppsOnly { get; init; }

    /// <summary>Maximum executable groups ranked in Connections; zero shows all.</summary>
    public int TopConnectionCount { get; init; } = 10;

    /// <summary>Connections ranking: receive rate, send rate, TCP count or UDP count.</summary>
    public int ConnectionSortColumn { get; init; }

    /// <summary>Limit Connections to owners observed with an application window.</summary>
    public bool ConnectionAppsOnly { get; init; }

    public SavedProcessPin[] PinnedConnections { get; init; } = [];
    public bool ConnectionPinnedOnly { get; init; }
    public int ConnectionTrafficSeconds { get; init; } = 300;

    /// <summary>Hours of recorded background traffic Connections shows; zero shows live connections.</summary>
    public int ConnectionBackgroundHours { get; init; }

    /// <summary>Gets the column that ranks the process rows.</summary>
    public ProcessSort ProcessSort { get; init; }

    /// <summary>Gets a value indicating whether processes of the same executable share one row.</summary>
    public bool GroupProcesses { get; init; }

    /// <summary>Gets a value indicating whether processes are listed under their parents; grouping takes precedence.</summary>
    public bool ProcessTree { get; init; }

    /// <summary>Show only rows classified as apps at the live or selected historical sample.</summary>
    public bool AppsOnly { get; init; }

    /// <summary>Individual process lifetimes and executable groups pinned in insertion order.</summary>
    public SavedProcessPin[] PinnedProcesses { get; init; } = [];

    /// <summary>Restore the pinned-only process filter on startup.</summary>
    public bool PinnedOnly { get; init; }

    /// <summary>Keep both process and service action bars collapsed between launches. Retains the original JSON key.</summary>
    public bool ProcessActionsHidden { get; init; }

    /// <summary>Keep the activity tabs visible while hiding their content.</summary>
    public bool ActivityPanelCollapsed { get; init; }

    /// <summary>Activity tab: Processes=0, Services=1, Usage=2, Connections=3.</summary>
    public int SelectedActivityTab { get; init; }

    /// <summary>Keep the chart header visible while hiding the plot and snapshot.</summary>
    public bool ChartPanelCollapsed { get; init; }

    /// <summary>Expanded activity height relative to the chart, preserving the resizable split.</summary>
    public double ActivityPanelRatio { get; init; } = 1.25;

    /// <summary>Legacy GPU-ranking flag, read once and migrated to <see cref="ProcessSort"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SortByGpu { get; init; }

    /// <summary>Gets the saved window left position, or <see langword="null"/> when no position is saved.</summary>
    public double? Left { get; init; }

    /// <summary>Gets the saved window top position, or <see langword="null"/> when no position is saved.</summary>
    public double? Top { get; init; }

    /// <summary>The short chart range and the process sparkline duration, in seconds.</summary>
    internal const int ShortRangeSeconds = 120;

    /// <summary>Gets the chosen chart range in seconds; anything outside <see cref="ChartRanges"/> means the short range.</summary>
    public int ChartRangeSeconds { get; init; }

    /// <summary>Full-view resource history layout.</summary>
    public ResourceChartType ResourceChartType { get; init; }

    /// <summary>Resource enlarged in the focus layout, in chart metric order.</summary>
    public int FocusMetric { get; init; }

    public bool ChartResourcesCollapsed { get; init; } = true;

    /// <summary>Use the seven-day History range when retained from a guided tour.</summary>
    public bool HistoryTrendSevenDays { get; init; }

    public ResourceChartPreferences[] ChartConfigurations { get; init; } = [];

    /// <summary>Configurations for each focused resource, in chart metric order once normalized.</summary>
    public ResourceChartPreferences[] FocusChartConfigurations { get; init; } = [];

    /// <summary>Snapshot the active chart, seeding missing types from the legacy shared settings.</summary>
    internal MonitorPreferences RememberChartConfiguration()
    {
        var current = new ResourceChartPreferences
        {
            Type = ResourceChartType,
            // Preserve the second disk's selection even while that disk is not configured.
            VisibleMetrics = ConfiguredSeriesMask,
            RangeSeconds = ChartRangeSeconds,
            ControlsCollapsed = ChartResourcesCollapsed,
            FocusMetric = FocusMetric
        }.Normalized();
        // Saved settings may contain a null array or null entries despite their annotations.
        // ReSharper disable ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        var sharedFocus = ResourceChartType != ResourceChartType.Focus &&
                          FocusChartConfigurations is null or { Length: 0 }
            ? ChartConfigurations?.FirstOrDefault(item => item?.Type == ResourceChartType.Focus)?.Normalized()
            : null;
        var focusConfigurations = Enumerable.Range(0, 6).Select(metric =>
        {
            if (ResourceChartType == ResourceChartType.Focus && current.FocusMetric == metric) return current;
            if (sharedFocus?.FocusMetric == metric) return sharedFocus;
            var saved = FocusChartConfigurations?.FirstOrDefault(item =>
                item is { Type: ResourceChartType.Focus } && item.FocusMetric == metric);
            return saved?.Normalized() ?? new ResourceChartPreferences
                { Type = ResourceChartType.Focus, FocusMetric = metric, VisibleMetrics = 0 };
        }).ToArray();
        return this with
        {
            ChartConfigurations = Enum.GetValues<ResourceChartType>().Select(type => type == ResourceChartType
                ? current
                : (ChartConfigurations?.FirstOrDefault(item => item?.Type == type)
                   ?? current with
                   {
                       Type = type, ControlsCollapsed = true,
                       FocusMetric = type == ResourceChartType.Focus ? 0 : current.FocusMetric
                   }).Normalized()).ToArray(),
            FocusChartConfigurations = focusConfigurations
        };
        // ReSharper restore ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
    }

    internal MonitorPreferences SelectChart(ResourceChartType type, int? focusMetric = null)
    {
        if (type == ResourceChartType.Temperature && !TemperatureChartsEnabled) type = ResourceChartType.Overlay;
        var remembered = RememberChartConfiguration();
        var chart = remembered.ChartConfigurations.Single(item => item.Type == type);
        var focus = Math.Clamp(focusMetric ?? chart.FocusMetric, 0, 5);
        if (SecondaryDrive is null && focus == 5) focus = 0;
        if (type == ResourceChartType.Focus)
            chart = remembered.FocusChartConfigurations[focus];
        var mask = chart.VisibleMetrics;
        if (type == ResourceChartType.LogicalProcessors) mask |= 1;
        return remembered with
        {
            ResourceChartType = type, VisibleMetrics = mask & 15,
            ShowGpu = (mask & 16) != 0, ShowSecondaryDisk = (mask & 32) != 0,
            ChartRangeSeconds = chart.RangeSeconds, ChartResourcesCollapsed = chart.ControlsCollapsed,
            FocusMetric = focus
        };
    }

    internal MonitorPreferences ResetChartPreferences()
    {
        return (this with
        {
            ResourceChartType = ResourceChartType.Overlay, VisibleMetrics = 15, ShowGpu = true,
            ShowSecondaryDisk = true, ChartRangeSeconds = ShortRangeSeconds, ChartResourcesCollapsed = true,
            FocusMetric = 0, ChartConfigurations = [], FocusChartConfigurations = []
        }).RememberChartConfiguration();
    }

    /// <summary>Chart range choices: 2, 10, 30 and 60 minutes, up to the retained history.</summary>
    internal int[] ChartRanges =>
    [
        .. new[] { ShortRangeSeconds, 600, 1800, 3600 }.Where(seconds => seconds <= RetentionSeconds)
    ];

    internal int EffectiveChartRange => ChartRanges.Contains(ChartRangeSeconds) ? ChartRangeSeconds : ShortRangeSeconds;

    /// <summary>Gets a value indicating whether the monitor stays above other windows.</summary>
    public bool AlwaysOnTop { get; init; }

    /// <summary>Gets the selected application theme identifier.</summary>
    public string Theme { get; init; } = "Dark";

    /// <summary>File name of the stored background picture beside the settings file, or null for none.</summary>
    public string? BackgroundPicture { get; init; }

    /// <summary>Background picture opacity behind the chart, in percent; gauges and lists show it fainter.</summary>
    public int BackgroundPictureOpacity { get; init; } = Controls.BackgroundPicture.DefaultOpacity;

    /// <summary>UI language identifier, or System to follow the Windows display language on startup.</summary>
    public string Language { get; init; } = AppLanguages.SystemDefault;

    /// <summary>Resource chart colors, independent of the light/dark appearance.</summary>
    public string ChartPalette { get; init; } = "Classic";

    /// <summary>The legacy single custom palette, read for migration.</summary>
    [JsonConverter(typeof(CustomChartPaletteConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CustomChartPalette? CustomPalette { get; init; }

    /// <summary>The saved custom chart palettes. Null identifies preferences using the legacy format.</summary>
    [JsonConverter(typeof(NamedChartPaletteCollectionConverter))]
    public NamedChartPalette[]? CustomPalettes { get; init; }

    /// <summary>Full-view resource gauge drawing; settings saved before the choice existed load as the bowl.</summary>
    public GaugeStyle GaugeStyle { get; init; }

    /// <summary>The elapsed window, in seconds, from which resource-gauge peaks are selected.</summary>
    public int GaugePeakWindowSeconds { get; init; } = ShortRangeSeconds;

    /// <summary>Gets the duration, in seconds, retained for historical inspection.</summary>
    public int RetentionSeconds { get; init; } = 1800;

    /// <summary>Save retained resource and process samples across ordinary exits.</summary>
    public bool KeepHistoryAcrossRestarts { get; init; }

    /// <summary>Start a performance recording each time WinMon starts.</summary>
    public bool RecordPerformanceLog { get; init; }

    /// <summary>Keep one-minute machine resource averages while WinMon runs.</summary>
    public bool KeepResourceTrends { get; init; } = true;

    public bool NetworkProbesEnabled { get; init; }
    public string[] NetworkProbeTargets { get; init; } = [];

    /// <summary>Collect network send and receive throughput for individual processes when the optional service is active.</summary>
    public bool ProcessNetworkMonitoringEnabled { get; init; }

    /// <summary>Hide the setup prompt in Connections.</summary>
    public bool TrafficSetupBannerDismissed { get; init; }

    /// <summary>Read CPU temperature from the optional local sensor service; disabled unless the user enables it.</summary>
    public bool CpuTemperatureMonitoringEnabled { get; init; }

    /// <summary>Hide the setup prompt above the live CPU chart.</summary>
    public bool SensorSetupBannerDismissed { get; init; }

    internal bool TemperatureChartsEnabled => CpuTemperatureMonitoringEnabled && SensorSetupBroker.Supported;

    /// <summary>Gets a value indicating whether minimizing the monitor hides it in the notification area.</summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>Gets a value indicating whether the monitor starts with the current user session.</summary>
    public bool StartWithWindows { get; init; }

    /// <summary>Gets a value indicating whether WinMon checks GitHub for signed releases while it runs.</summary>
    public bool AutomaticallyCheckForUpdates { get; init; } = true;

    /// <summary>Gets the global shortcut that shows the monitor, such as "Ctrl+Shift+M", or "None".</summary>
    public string ShowShortcut { get; init; } = HotkeyGesture.Default.ToString();

    /// <summary>Gets the usable show shortcut, or <see langword="null"/> when it is turned off.</summary>
    internal HotkeyGesture? ShowGesture =>
        HotkeyGesture.TryParse(ShowShortcut, out var gesture) && gesture?.Problem is null ? gesture : null;

    /// <summary>Gets the automatic capture rules and where their reports go; off by default.</summary>
    public AutoCapturePreferences AutoCapture { get; init; } = new();

    public AiPreferences Ai { get; init; } = new();

    internal const double AskAiMinimumWidth = 280;
    internal const double AskAiDefaultWidth = 308;
    internal const double AskAiMaximumWidth = 648;

    /// <summary>Preferred Ask AI panel width in device-independent pixels.</summary>
    public double AskAiPanelWidth { get; init; } = AskAiDefaultWidth;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowWinMonData { get; init; }

    public AiDataSharingPreferences? AiDataSharing { get; init; }

    internal AiDataMode DataMode => AiDataSharing?.For(Ai.Provider) ??
        (Ai.IsCloud ? AiDataMode.Review : DefaultLocalDataMode);

    private AiDataMode DefaultLocalDataMode => AllowWinMonData ? AiDataMode.Review : AiDataMode.Off;

    internal MonitorPreferences WithAiDataMode(AiDataMode mode)
    {
        var local = DefaultLocalDataMode;
        var sharing = AiDataSharing ?? new AiDataSharingPreferences(local, local, AiDataMode.Review, AiDataMode.Review)
        {
            Jan = local, UnslothDesktop = local, LlamaCpp = local
        };
        return this with { AiDataSharing = sharing.With(Ai.Provider, mode) };
    }
}

/// <summary>Automatic capture rules, cooldown, reports folder and notifications.</summary>
public sealed record AutoCapturePreferences
{
    internal const int MaxTargetsPerMetric = CaptureRuleSetting.MaxTargetsPerMetric;

    /// <summary>Gets a value indicating whether any rule may fire; reports contain process names, so off by default.</summary>
    public bool Enabled { get; init; }

    /// <summary>Gets resource and scoped rules in display order.</summary>
    public CaptureRuleSetting[] Rules { get; init; } = CaptureRuleSetting.Defaults;

    /// <summary>Gets the frozen app rule, kept out of <see cref="Rules"/> so an older WinMon can still read the settings.</summary>
    public CaptureRuleSetting NotResponding { get; init; } = CaptureRuleSetting.NotResponding;

    /// <summary>Gets every capture rule, with the frozen app rule last.</summary>
    internal CaptureRuleSetting[] AllRules => [.. Rules, NotResponding];

    /// <summary>Gets the conditions that notify without saving a capture; active only while the feature is on.</summary>
    public AlertSetting[] Alerts { get; init; } = AlertSetting.Defaults;

    /// <summary>Gets the minutes a rule waits after firing before it may fire again.</summary>
    public int CooldownMinutes { get; init; } = 5;

    /// <summary>Gets the reports folder, or <see langword="null"/> for the default beside the settings file.</summary>
    public string? Folder { get; init; }

    /// <summary>Gets a value indicating whether a saved capture also shows a notification.</summary>
    public bool Notify { get; init; }

    public bool TraceDiskIo { get; init; }

    internal static CaptureRuleSetting[] WithRule(IEnumerable<CaptureRuleSetting> rules, CaptureRuleSetting rule)
    {
        var updated = rules.ToList();
        var index = updated.FindIndex(existing => existing.Metric == rule.Metric &&
            (!rule.IsTargeted || string.Equals(existing.Target, rule.Target, StringComparison.OrdinalIgnoreCase)));
        if (rule.IsTargeted && index < 0)
            index = updated.FindIndex(existing => existing.Metric == rule.Metric && string.IsNullOrWhiteSpace(existing.Target));
        if (index >= 0) updated[index] = rule;
        else if (rule.IsTargeted) updated.Add(rule);
        else updated.Insert(0, rule);
        if (rule.IsTargeted)
            updated.RemoveAll(existing => existing.Metric == rule.Metric && string.IsNullOrWhiteSpace(existing.Target));
        return updated.ToArray();
    }

    /// <summary>A copy with distinct scoped targets, missing metrics at their defaults, and the cooldown in range.</summary>
    internal AutoCapturePreferences Normalized()
    {
        // Deserialized settings can contain null despite the non-nullable declarations.
        // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        var rules = Rules ?? [];
        return this with
        {
            Rules = CaptureRuleSetting.NormalizeRules(rules),
            NotResponding = CaptureRuleSetting.NormalizeNotResponding(NotResponding),
            Alerts = AlertSetting.NormalizeAlerts(Alerts),
            CooldownMinutes = Math.Clamp(CooldownMinutes, 1, 1440),
            Folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim()
        };
    }

}
