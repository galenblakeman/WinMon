using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    internal const double NarrowDashboardWidth = 900;
    private bool _narrowDashboard;

    private void UpdateProcessCountsVisibility() =>
        Processes.SystemCounts.Visibility = !_narrowDashboard && ProcessesTab.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;

    private void OnActivityHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        Processes.UseNarrowColumns(e.NewSize.Width < 720, e.NewSize.Width < 810);
        var narrow = e.NewSize.Width < NarrowDashboardWidth;
        if (_narrowDashboard == narrow) return;
        _narrowDashboard = narrow;

        var restoreSearchFocus = !narrow && ActivitySearchButton.IsKeyboardFocused;
        ActivitySearchColumn.MinWidth = narrow ? 0 : 120;
        ActivitySearchColumn.Width = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(ActivitySearchBorder, narrow ? 1 : 0);
        Grid.SetColumn(ActivitySearchBorder, narrow ? 0 : 3);
        Grid.SetColumnSpan(ActivitySearchBorder, narrow ? 5 : 1);
        ActivitySearchBorder.Margin = narrow ? new Thickness(8, 0, 8, 4) : new Thickness(8, 0, 8, 0);
        ActivitySearchBorder.Visibility = !narrow || ActivitySearchBorder.IsKeyboardFocusWithin
            ? Visibility.Visible : Visibility.Collapsed;
        if (restoreSearchFocus) FocusActivitySearch();
        ActivitySearchButton.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;

        UpdateProcessCountsVisibility();
        foreach (var metric in Metrics)
            metric.HidePeakLabel = narrow;
    }

    private void InitializeActivityToolbar()
    {
        BuildActivityTopChoices();
        ApplyActivityTopCount(_preferences.TopProcessCount);
        ActivityTopSelector.SelectionChanged += OnActivityTopChanged;
        ActivityTopSelector.GotKeyboardFocus += (_, _) => SetActivityPanelCollapsed(false);
        UsageView.ShowAllRequested += ShowAllActivityRows;
        ConnectionView.ShowAllRequested += ShowAllActivityRows;
        InitializeActivitySearch();
    }

    private void BuildActivityTopChoices()
    {
        ActivityTopSelector.ItemsSource = TopCountChoices.Counts.Select(count => new ComboBoxItem
        {
            Tag = count,
            Content = count == 0 ? Strings.AllEntries : Strings.Format(Strings.ActivityTopCountFormat, count)
        }).ToArray();
        ActivityTopSelector.SelectedValue = _preferences.TopProcessCount;
    }

    private void OnActivityTopChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActivityTopSelector.SelectedValue is not int count || count == _preferences.TopProcessCount || IsClosing)
            return;
        ApplyActivityTopCount(count);
        Processes.ProcessScroll.ScrollToTop();
        RefreshPresentation();
    }

    private void ShowAllActivityRows()
    {
        if (ActivityTopSelector.IsEnabled) ActivityTopSelector.SelectedValue = 0;
    }

    private void ApplyActivityTopCount(int count)
    {
        // Keep legacy serialized fields aligned. Older profiles start from the Processes count.
        _preferences = _preferences with
        {
            TopProcessCount = count, TopServiceCount = count, TopConnectionCount = count, TopUsageCount = count
        };
        ActivityTopSelector.SelectedValue = count;
        ServiceView.TopServiceCount = count;
        ConnectionView.SetTopCount(count);
        UsageView.TopLimit = count;
    }

    internal void UpdateActivityTopAvailability()
    {
        ActivityTopSelector.Visibility = StartupAppsTab.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        // Processes and Connections use a fixed limit in Capture. Services and Usage still use the shared choice.
        var fixedCaptureLimit = SelectedSample is not null &&
                                (ProcessesTab.IsChecked == true || ConnectionsTab.IsChecked == true);
        // A tree lists every process, because a limit would cut branches off from their parents.
        var tree = SelectedSample is null && ProcessesTab.IsChecked == true &&
                   ProcessListSettings.From(_preferences).Tree;
        ActivityTopSelector.IsEnabled = !fixedCaptureLimit && !tree && SettingsMenuItem.IsEnabled;
    }

    private void InitializeActivitySearch()
    {
        Processes.SearchRequested += SetActivitySearch;
        UsageView.SearchRequested += SetActivitySearch;
        ConnectionView.SearchRequested += SetActivitySearch;
        ConnectionView.FocusSearchRequested = FocusActivitySearch;
        ActivitySearchBox.TextChanged += (_, _) =>
        {
            var hasText = ActivitySearchBox.Text.Length > 0;
            ActivitySearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            ApplyActivitySearch();
            // Capture reports include Processes even when another tab is visible.
            if (ProcessesTab.IsChecked == true || SelectedSample is not null) RefreshPresentation();
        };
        ActivitySearchBox.GotKeyboardFocus += (_, _) => SetActivityPanelCollapsed(false);
    }

    private void SetActivitySearch(string query)
    {
        ActivitySearchBox.Text = query;
    }

    private void ApplyActivitySearch()
    {
        var query = ActivitySearchBox.Text;
        Processes.SearchText = query;
        if (ServicesTab.IsChecked == true) ServiceView.SearchText = query;
        else if (ConnectionsTab.IsChecked == true) ConnectionView.SearchText = query;
        else if (UsageTab.IsChecked == true) UsageView.SearchText = query;
        else if (StartupAppsTab.IsChecked == true) StartupAppsView.SearchText = query;
    }

    private void FocusActivitySearch()
    {
        if (ActivitySearchBorder.Visibility == Visibility.Collapsed)
        {
            ActivitySearchBorder.Visibility = Visibility.Visible;
            ActivitySearchBorder.UpdateLayout();
        }
        ActivitySearchBox.Focus();
        ActivitySearchBox.SelectAll();
    }

    private void OnOpenActivitySearch(object sender, RoutedEventArgs e)
    {
        RevealActivityPanel();
        FocusActivitySearch();
    }

    private void OnActivitySearchFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_narrowDashboard && e.NewValue is false)
            ActivitySearchBorder.Visibility = Visibility.Collapsed;
    }

    private void RevealActivityPanel()
    {
        var restoringFullView = CompactMode;
        if (restoringFullView) SetCompactView(false);
        SetActivityPanelCollapsed(false);
        if (restoringFullView) UpdateLayout();
    }

    private void CycleActivityTab(bool backward)
    {
        var keepSearchFocus = ActivitySearchBox.IsKeyboardFocusWithin;
        RadioButton[] tabs = [ProcessesTab, ServicesTab, ConnectionsTab, UsageTab, StartupAppsTab];
        var current = Array.FindIndex(tabs, tab => tab.IsChecked == true);
        var next = current < 0
            ? backward ? tabs.Length - 1 : 0
            : (current + (backward ? tabs.Length - 1 : 1)) % tabs.Length;
        RevealActivityPanel();
        tabs[next].IsChecked = true;
        if (!keepSearchFocus) tabs[next].Focus();
    }

    private void OnClearActivitySearch(object sender, RoutedEventArgs e)
    {
        ActivitySearchBox.Clear();
        FocusActivitySearch();
    }

    private void OnToggleChartResources(object sender, RoutedEventArgs e)
    {
        if (ChartResourcesToggle.IsEnabled && ChartResourcesToggle.IsVisible)
            ChartResourcesPopup.IsOpen = !ChartResourcesPopup.IsOpen;
    }

    private void OnChartResourcesOpened(object? sender, EventArgs e)
    {
        UpdateChartResourcesButton();
        ChartLegend.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnChartResourcesClosed(object? sender, EventArgs e)
    {
        UpdateChartResourcesButton();
    }

    private void OnChartResourcesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ChartResourcesPopup.IsOpen = false;
        ChartResourcesToggle.Focus();
    }

    private void UpdateChartResourcesButton()
    {
        var open = ChartResourcesPopup.IsOpen;
        var help = open ? Strings.HideChartResources : Strings.ShowChartResources;
        ChartResourcesToggle.ToolTip = help;
        AutomationProperties.SetHelpText(ChartResourcesToggle, help);
        ChartResourcesToggle.SetExpanded(open);
    }

    private void UpdateChartControls()
    {
        var temperature = _preferences.ResourceChartType == ResourceChartType.Temperature;
        MemoryMetric.Toggle.Visibility =
            NetworkMetric.Toggle.Visibility = temperature ? Visibility.Collapsed : Visibility.Visible;
        // Logical processors is CPU only and Top processes follows the Processes sort, so neither has resource choices.
        var relevant = _preferences.ResourceChartType is not (ResourceChartType.LogicalProcessors
            or ResourceChartType.TopProcesses);
        ChartResourcesToggle.Visibility = relevant ? Visibility.Visible : Visibility.Collapsed;
        ChartResourcesToggle.IsEnabled = !_preferences.ChartPanelCollapsed;
        if (!relevant || _preferences.ChartPanelCollapsed || CompactMode)
            ChartResourcesPopup.IsOpen = false;

        UpdateSensorSetupBanner();
        UpdateChartMinimumHeight();
    }

    private void UpdateSensorSetupBanner()
    {
        var focusCpu = _preferences.ResourceChartType == ResourceChartType.Focus && _preferences.FocusMetric == 0 &&
                       (_preferences.SeriesMask & 1) != 0;
        var visibility = focusCpu && !CompactMode && !_preferences.ChartPanelCollapsed && SelectedSample is null &&
                         SensorSetupBroker.Supported && !_preferences.CpuTemperatureMonitoringEnabled &&
                         !_preferences.SensorSetupBannerDismissed
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (SensorSetupBanner.Visibility != visibility)
        {
            var moveFocus = SensorSetupBanner.IsKeyboardFocusWithin;
            SensorSetupBanner.Visibility = visibility;
            if (moveFocus) ChartTypeSelector.Focus();
        }
    }

    private void OnSensorSetupBannerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateChartMinimumHeight();
    }

    private void OnDismissSensorSetup(object sender, RoutedEventArgs e)
    {
        _preferences = _preferences with { SensorSetupBannerDismissed = true };
        UpdateChartControls();
    }

    // WPF requires a void event handler; ShowSettingsAsync handles operation failures.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    private async void OnEnableChartSensors(object sender, RoutedEventArgs e)
    {
        await ShowSettingsAsync(section: SettingsSection.HardwareSensors);
        if (IsClosing) return;
        if (EnableSensorsButton.IsVisible) EnableSensorsButton.Focus();
        else ChartTypeSelector.Focus();
    }

    internal void SetActivityPanelCollapsed(bool collapsed)
    {
        if (_preferences.ActivityPanelCollapsed == collapsed) return;
        if (collapsed) RememberActivityPanelSize();
        var moveFocus = collapsed && (ActivityBody.IsKeyboardFocusWithin ||
                                      ActivitySearchBorder.IsKeyboardFocusWithin ||
                                      ActivityTopSelector.IsKeyboardFocusWithin ||
                                      ChartProcessDivider.IsKeyboardFocusWithin);
        _preferences = _preferences with { ActivityPanelCollapsed = collapsed };
        ApplyActivityPanel();
        if (moveFocus) ActivityPanelToggle.Focus();
    }

    internal void SetChartPanelCollapsed(bool collapsed)
    {
        if (_preferences.ChartPanelCollapsed == collapsed) return;
        if (collapsed) RememberActivityPanelSize();
        var moveFocus = collapsed && (ChartBody.IsKeyboardFocusWithin || ChartProcessDivider.IsKeyboardFocusWithin ||
                                      ChartResourcesPopup.IsOpen);
        _preferences = _preferences with { ChartPanelCollapsed = collapsed };
        ApplyActivityPanel();
        if (moveFocus) ChartPanelToggle.Focus();
    }

    private void OnToggleChartPanel(object sender, RoutedEventArgs e)
    {
        SetChartPanelCollapsed(!_preferences.ChartPanelCollapsed);
    }

    private void OnToggleActivityPanel(object sender, RoutedEventArgs e)
    {
        SetActivityPanelCollapsed(!_preferences.ActivityPanelCollapsed);
    }

    private void RememberActivityPanelSize()
    {
        if (_preferences.ActivityPanelCollapsed || _preferences.ChartPanelCollapsed || CompactMode ||
            !ChartAreaRow.Height.IsStar ||
            !ProcessesAreaRow.Height.IsStar || ChartAreaRow.Height.Value <= 0) return;
        _preferences = _preferences with
        {
            ActivityPanelRatio = ProcessesAreaRow.Height.Value / ChartAreaRow.Height.Value
        };
    }

    internal void ApplyActivityPanel()
    {
        var collapsed = _preferences.ActivityPanelCollapsed;
        var chartCollapsed = _preferences.ChartPanelCollapsed;
        ActivityBody.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        ChartBody.Visibility = chartCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ChartProcessDivider.Visibility = collapsed || chartCollapsed ? Visibility.Collapsed : Visibility.Visible;
        UpdateChartControls();
        ProcessesAreaRow.MinHeight = collapsed ? 0 : 200;
        ChartAreaRow.Height = chartCollapsed ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        ProcessesAreaRow.Height =
            collapsed ? GridLength.Auto : new GridLength(_preferences.ActivityPanelRatio, GridUnitType.Star);
        UpdateActivityPanelButton();
        UpdateChartPanelButton();
    }

    private void UpdateChartPanelButton()
    {
        var collapsed = _preferences.ChartPanelCollapsed;
        var text = collapsed ? Strings.ExpandChartPanel : Strings.CollapseChartPanel;
        ChartPanelToggle.ToolTip = text;
        AutomationProperties.SetName(ChartPanelToggle, text);
        ButtonIcon.SetData(ChartPanelToggle, collapsed ? ButtonIcon.ChevronDown : ButtonIcon.ChevronUp);
        ChartPanelToggle.SetExpanded(!collapsed);
    }

    private void UpdateChartMinimumHeight()
    {
        ChartAreaRow.MinHeight = _preferences.ChartPanelCollapsed
            ? 0
            : 160 +
              (SensorSetupBanner.Visibility == Visibility.Visible
                  ? SensorSetupBanner.ActualHeight + SensorSetupBanner.Margin.Top + SensorSetupBanner.Margin.Bottom
                  : 0);
    }

    private void UpdateActivityPanelButton()
    {
        var collapsed = _preferences.ActivityPanelCollapsed;
        var text = collapsed ? Strings.ExpandActivityPanel : Strings.CollapseActivityPanel;
        ActivityPanelToggle.ToolTip = text;
        AutomationProperties.SetName(ActivityPanelToggle, text);
        ButtonIcon.SetData(ActivityPanelToggle, collapsed ? ButtonIcon.ChevronUp : ButtonIcon.ChevronDown);
        ActivityPanelToggle.SetExpanded(!collapsed);
    }
}
