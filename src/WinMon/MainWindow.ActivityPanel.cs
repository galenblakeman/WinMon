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
        MemoryMetric.Toggle.Visibility = NetworkMetric.Toggle.Visibility = temperature ? Visibility.Collapsed : Visibility.Visible;
        var relevant = _preferences.ResourceChartType != ResourceChartType.LogicalProcessors;
        ChartResourcesToggle.Visibility = relevant ? Visibility.Visible : Visibility.Collapsed;
        ChartResourcesToggle.IsEnabled = !_preferences.ChartPanelCollapsed;
        if (!relevant || _preferences.ChartPanelCollapsed || CompactMode)
            ChartResourcesPopup.IsOpen = false;

        var focusCpu = _preferences.ResourceChartType == ResourceChartType.Focus && _preferences.FocusMetric == 0 &&
                       (_preferences.SeriesMask & 1) != 0;
        var visibility = focusCpu && !CompactMode && !_preferences.ChartPanelCollapsed && SelectedSample is null &&
                         SensorSetupBroker.Supported && !_preferences.CpuTemperatureMonitoringEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (SensorSetupBanner.Visibility != visibility)
        {
            var moveFocus = SensorSetupBanner.IsKeyboardFocusWithin;
            SensorSetupBanner.Visibility = visibility;
            if (moveFocus) ChartTypeSelector.Focus();
        }

        UpdateChartMinimumHeight();
    }

    private void OnSensorSetupBannerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 640;
        Grid.SetColumnSpan(SensorSetupText, narrow ? 2 : 1);
        Grid.SetRow(EnableSensorsButton, narrow ? 1 : 0);
        Grid.SetColumn(EnableSensorsButton, narrow ? 0 : 1);
        EnableSensorsButton.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        EnableSensorsButton.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        UpdateChartMinimumHeight();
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
        var moveFocus = collapsed && (ActivityBody.IsKeyboardFocusWithin || ChartProcessDivider.IsKeyboardFocusWithin);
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
        ProcessesAreaRow.MinHeight = collapsed ? 0 : 344;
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
