using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureChartHelpAsync(string outputDirectory, CancellationToken cancellationToken)
    {
        var helpPreferences = window.Preferences;
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = helpPreferences with { Theme = theme };
                window.ApplyTheme();
                foreach (var (target, name) in new FrameworkElement[] { window.LiveCaption, window.ChartTypeSelector }
                             .Select((target, index) => (target, index == 0 ? "header" : "selector")))
                {
                    if (target.ToolTip is not ToolTip { Content: StackPanel panel } tooltip ||
                        panel.Children.OfType<ContentControl>().Single().Content is not StackPanel help)
                        throw new InvalidOperationException("Chart controls did not explain the chart types.");
                    var text = help.Children.OfType<Border>().SelectMany(border =>
                        ((StackPanel)border.Child).Children.OfType<TextBlock>()).Select(block => block.Text);
                    if (!text.SequenceEqual(new[]
                        {
                            Strings.ChartOverlay, Strings.ChartOverlayHelp,
                            Strings.ChartSmallMultiples, Strings.ChartSmallMultiplesHelp,
                            Strings.ChartHeatmap, Strings.ChartHeatmapHelp,
                            Strings.ChartLogicalProcessors, Strings.ChartLogicalProcessorsHelp,
                            Strings.ChartTopProcesses, Strings.ChartTopProcessesHelp,
                            Strings.DetailTemperature, Strings.TemperatureChartHelp,
                            Strings.ChartFocus, Strings.ChartFocusHelp
                        }))
                        throw new InvalidOperationException(
                            "Chart help did not contain seven separate labeled descriptions.");
                    tooltip.PlacementTarget = target;
                    tooltip.Placement = PlacementMode.Bottom;
                    try
                    {
                        tooltip.IsOpen = true;
                        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                        tooltip.UpdateLayout();
                        await CaptureVisualAsync(tooltip,
                            Path.Combine(outputDirectory, $"chart-help-{name}-{theme.ToLowerInvariant()}.png"),
                            1, cancellationToken);
                    }
                    finally
                    {
                        tooltip.IsOpen = false;
                    }
                }
            }
        }
        finally
        {
            window.Preferences = helpPreferences;
            window.ApplyTheme();
        }

        window.ChartTypeSelector.IsDropDownOpen = true;
        try
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
            if (window.ChartTypeSelector.Template.FindName("PART_Popup", window.ChartTypeSelector) is not Popup
                {
                    Child: FrameworkElement menu
                })
                throw new InvalidOperationException("The combined chart menu did not open.");
            menu.UpdateLayout();
            await CaptureVisualAsync(menu, Path.Combine(outputDirectory, "chart-menu.png"), 1, cancellationToken);
        }
        finally
        {
            window.ChartTypeSelector.IsDropDownOpen = false;
        }
    }

    private void ConfigureChartScenario(ResourceChartType chartType)
    {
        window.ChartTypeSelector.SelectedItem = ChartChoiceItem(window, chartType,
            chartType == ResourceChartType.Focus ? 0 : null);
        if (window.Preferences.ResourceChartType != chartType || window.OverallGraph.ChartType != chartType)
            throw new InvalidOperationException($"The {chartType} chart choice did not apply.");
        var expectBanner = chartType == ResourceChartType.Focus && SensorSetupBroker.Supported &&
                           !window.Preferences.CpuTemperatureMonitoringEnabled &&
                           !window.Preferences.SensorSetupBannerDismissed;
        if (window.SensorSetupBanner.IsVisible != expectBanner)
            throw new InvalidOperationException($"The {chartType} sensor setup banner has the wrong visibility.");
        var resourceChoices = chartType is not (ResourceChartType.LogicalProcessors or ResourceChartType.TopProcesses);
        if (window.ChartResourcesToggle.IsVisible != resourceChoices)
            throw new InvalidOperationException($"The {chartType} resource disclosure has the wrong visibility.");
        if (resourceChoices)
            VerifyChartResourceDisclosure();
        VerifyChartResourceControls();
    }

    private void VerifyChartResourceDisclosure()
    {
        var selectedResources = window.Preferences.SeriesMask;
        window.UpdateLayout();
        var plotBounds = window.OverallGraph.TransformToAncestor(window.ChartBody)
            .TransformBounds(new Rect(window.OverallGraph.RenderSize));
        window.ChartResourcesToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.UpdateLayout();
        if (!window.ChartResourcesPopup.IsOpen || window.Preferences.SeriesMask != selectedResources ||
            window.OverallGraph.TransformToAncestor(window.ChartBody)
                .TransformBounds(new Rect(window.OverallGraph.RenderSize)) != plotBounds)
            throw new InvalidOperationException(
                "Opening the resource popover moved the plot or changed the selection.");
        window.ChartResourcesToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (window.ChartResourcesPopup.IsOpen || window.Preferences.SeriesMask != selectedResources)
            throw new InvalidOperationException("Closing the resource popover changed the selected resources.");
    }

    private void VerifyChartResourceControls()
    {
        foreach (var metric in new[]
                 {
                     window.CpuMetric, window.MemoryMetric, window.DiskMetric,
                     window.NetworkMetric, window.GpuMetric
                 })
            if (metric.ShowSeriesToggle || !metric.Toggle.IsDescendantOf(window.ChartLegend) ||
                !metric.Focusable || string.IsNullOrEmpty(AutomationProperties.GetName(metric.Toggle)))
                throw new InvalidOperationException(
                    "Resource controls must belong to the chart, with accessible gauge details.");
    }

    private async Task CaptureChartScenarioAsync(ResourceChartType chartType, string outputDirectory,
        CancellationToken cancellationToken)
    {
        ConfigureChartScenario(chartType);
        if (chartType == ResourceChartType.Focus)
            await CaptureCpuFocusAsync(outputDirectory, cancellationToken);
        if (chartType == ResourceChartType.LogicalProcessors)
            VerifyLogicalProcessorChart();

        window.OverallGraph.SelectLatest();
        if (window.SelectedSample is null || window.SnapshotLayer.Visibility != Visibility.Visible)
            throw new InvalidOperationException($"The {chartType} chart did not support capture inspection.");
        if (window.SensorSetupBanner.IsVisible)
            throw new InvalidOperationException("A captured sample must hide the live sensor setup banner.");
        window.ReturnToLive();
        await CaptureAsync(Path.Combine(outputDirectory, $"chart-{chartType.ToString().ToLowerInvariant()}.png"),
            1, cancellationToken);
        if (window.SensorSetupBanner.IsVisible)
            VerifySetupBannerLayout(window.SensorSetupBanner, window.EnableSensorsButton,
                window.DismissSensorSetupButton);
    }

    private async Task CaptureCpuFocusAsync(string outputDirectory, CancellationToken cancellationToken)
    {
        if (window.CpuMetric.Toggle.IsEnabled || window.CpuMetric.Toggle.IsChecked != true)
            throw new InvalidOperationException("The focused resource must be checked and disabled.");
        window.CpuMetric.Toggle.IsChecked = false;
        if (window.CpuMetric.Toggle.IsChecked != true || window.OverallGraph.FocusMetric != 0)
            throw new InvalidOperationException("The focused resource did not stay visible.");
        CheckBox[] context =
        [
            window.MemoryMetric.Toggle, window.DiskMetric.Toggle, window.NetworkMetric.Toggle,
            window.GpuMetric.Toggle, window.SecondaryDiskMetric.Toggle
        ];
        var checks = context.Select(toggle => toggle.IsChecked).ToArray();
        try
        {
            foreach (var toggle in context) toggle.IsChecked = false;
            if (window.OverallGraph.VisibleMetrics != 1)
                throw new InvalidOperationException("Disabling the context series did not leave only CPU.");
            await CaptureAsync(Path.Combine(outputDirectory, "chart-focus-cpu-only.png"), 1, cancellationToken);
            window.ChartResourcesToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            try
            {
                await window.Dispatcher.InvokeAsync(window.ChartLegend.UpdateLayout, DispatcherPriority.Render,
                    cancellationToken);
                var cpuHost = window.ChartLegend.Children.OfType<ContentControl>()
                    .Single(host => ReferenceEquals(host.Content, window.CpuMetric.Toggle));
                if (cpuHost.Opacity >= 1)
                    throw new InvalidOperationException("The focused checkbox must look disabled.");
                await CaptureVisualAsync((FrameworkElement)window.ChartResourcesPopup.Child,
                    Path.Combine(outputDirectory, "chart-focus-resources.png"), 1, cancellationToken);
            }
            finally
            {
                window.ChartResourcesPopup.IsOpen = false;
            }
        }
        finally
        {
            for (var i = 0; i < context.Length; i++) context[i].IsChecked = checks[i];
        }
    }

    private void VerifyLogicalProcessorChart()
    {
        if (window.Session.History.Latest?.LogicalProcessorPercents is not { Count: > 0 } processors ||
            processors.Count > 64 || !processors.Any(value => value is not null) ||
            processors.Any(value => value is < 0 or > 100))
            throw new InvalidOperationException("Native logical-processor readings did not arrive.");
        window.CpuMetric.Toggle.IsChecked = false;
        window.ChartTypeSelector.SelectedItem = ChartChoiceItem(window, ResourceChartType.Overlay);
        window.ChartTypeSelector.SelectedItem = ChartChoiceItem(window, ResourceChartType.LogicalProcessors);
        if (window.CpuMetric.Toggle.IsChecked != true)
            throw new InvalidOperationException("Selecting logical processors did not restore the CPU series.");
    }

    private static void VerifySetupBannerLayout(Border banner, Button button, Button dismiss)
    {
        if (Math.Abs(banner.ActualHeight - 28) > 0.5 || Math.Abs(button.ActualHeight - 24) > 0.5 ||
            Math.Abs(dismiss.ActualHeight - 24) > 0.5 || Math.Abs(dismiss.ActualWidth - 24) > 0.5)
            throw new InvalidOperationException(
                "The single-line setup banner must measure 28 DIPs with 24-DIP buttons.");
        if (!Equals(button.Background, button.FindResource("Raised")) ||
            !Equals(button.Foreground, button.FindResource("Text")))
            throw new InvalidOperationException("The setup button must use the standard button colors.");

        try
        {
            banner.Width = 320;
            banner.UpdateLayout();
            var buttonBounds = button.TransformToAncestor(banner).TransformBounds(new Rect(button.RenderSize));
            var dismissBounds = dismiss.TransformToAncestor(banner).TransformBounds(new Rect(dismiss.RenderSize));
            var bannerBounds = new Rect(banner.RenderSize);
            if (banner.ActualHeight <= 28 || !bannerBounds.Contains(buttonBounds) ||
                !bannerBounds.Contains(dismissBounds))
                throw new InvalidOperationException(
                    "The setup banner must grow for wrapped text and keep both buttons in bounds.");
        }
        finally
        {
            banner.ClearValue(FrameworkElement.WidthProperty);
            banner.UpdateLayout();
        }
    }
}