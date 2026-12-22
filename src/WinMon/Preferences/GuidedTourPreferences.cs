namespace WinMon.Preferences;

/// <summary>Copies tour adjustments separately from navigation and unrelated settings.</summary>
internal static class GuidedTourPreferences
{
    internal static MonitorPreferences Restore(MonitorPreferences current, MonitorPreferences baseline) =>
        RestoreLayout(CopyAdjustments(current, baseline), baseline);

    internal static MonitorPreferences RestoreLayout(MonitorPreferences current, MonitorPreferences baseline) =>
        current with
        {
            CompactMode = baseline.CompactMode,
            SelectedActivityTab = baseline.SelectedActivityTab,
            ChartPanelCollapsed = baseline.ChartPanelCollapsed,
            ActivityPanelCollapsed = baseline.ActivityPanelCollapsed,
            ActivityPanelRatio = baseline.ActivityPanelRatio
        };

    internal static bool SameAdjustments(MonitorPreferences baseline, MonitorPreferences current) =>
        CopyAdjustments(baseline, current) with
        {
            ChartConfigurations = baseline.ChartConfigurations,
            FocusChartConfigurations = baseline.FocusChartConfigurations,
            PinnedProcesses = baseline.PinnedProcesses,
            PinnedServices = baseline.PinnedServices,
            PinnedConnections = baseline.PinnedConnections
        } == baseline &&
        baseline.ChartConfigurations.SequenceEqual(current.ChartConfigurations) &&
        baseline.FocusChartConfigurations.SequenceEqual(current.FocusChartConfigurations) &&
        baseline.PinnedProcesses.SequenceEqual(current.PinnedProcesses) &&
        baseline.PinnedServices.SequenceEqual(current.PinnedServices) &&
        baseline.PinnedConnections.SequenceEqual(current.PinnedConnections);

    private static MonitorPreferences CopyAdjustments(MonitorPreferences current, MonitorPreferences source) =>
        current with
        {
            GaugeStyle = source.GaugeStyle,
            GaugePeakWindowSeconds = source.GaugePeakWindowSeconds,
            ResourceChartType = source.ResourceChartType,
            FocusMetric = source.FocusMetric,
            ChartRangeSeconds = source.ChartRangeSeconds,
            ChartResourcesCollapsed = source.ChartResourcesCollapsed,
            VisibleMetrics = source.VisibleMetrics,
            ShowGpu = source.ShowGpu,
            ShowSecondaryDisk = source.ShowSecondaryDisk,
            ChartConfigurations = source.ChartConfigurations,
            FocusChartConfigurations = source.FocusChartConfigurations,
            TopProcessCount = source.TopProcessCount,
            TopConnectionCount = source.TopConnectionCount,
            TopServiceCount = source.TopServiceCount,
            TopUsageCount = source.TopUsageCount,
            ProcessSort = source.ProcessSort,
            GroupProcesses = source.GroupProcesses,
            ProcessTree = source.ProcessTree,
            AppsOnly = source.AppsOnly,
            PinnedOnly = source.PinnedOnly,
            PinnedProcesses = source.PinnedProcesses,
            ProcessActionsHidden = source.ProcessActionsHidden,
            ServiceSortColumn = source.ServiceSortColumn,
            ServiceStatusFilter = source.ServiceStatusFilter,
            ServiceIncludeWorkers = source.ServiceIncludeWorkers,
            ServicePinnedOnly = source.ServicePinnedOnly,
            PinnedServices = source.PinnedServices,
            StartupStatusFilter = source.StartupStatusFilter,
            UsageSortColumn = source.UsageSortColumn,
            UsageAppsOnly = source.UsageAppsOnly,
            ConnectionSortColumn = source.ConnectionSortColumn,
            ConnectionAppsOnly = source.ConnectionAppsOnly,
            ConnectionPinnedOnly = source.ConnectionPinnedOnly,
            PinnedConnections = source.PinnedConnections,
            ConnectionTrafficSeconds = source.ConnectionTrafficSeconds,
            ConnectionBackgroundHours = source.ConnectionBackgroundHours,
            HistoryEventsCollapsed = source.HistoryEventsCollapsed,
            HistoryEventsRatio = source.HistoryEventsRatio,
            HistoryTrendSevenDays = source.HistoryTrendSevenDays
        };
}
