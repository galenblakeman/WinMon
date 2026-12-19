using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    internal const double CompactHeight = 142 + GaugeDetailsStrip.DividerHeight;
    private const double FullMinimumHeight = 160;
    private Size _fullViewSize = new(1000, 840);

    private readonly List<(MetricReadout Source, Border Box, MetricReadout Readout)> _compactTiles = [];
    private readonly Dictionary<MetricReadout, MetricReadout> _compactMetrics = [];

    private void InitializeCompactView()
    {
        foreach (var (source, accent) in new[]
                 {
                     (CpuMetric, "CpuAccent"), (MemoryMetric, "MemoryAccent"),
                     (DiskMetric, "DiskAccent"), (SecondaryDiskMetric, "SecondaryDiskAccent"),
                     (NetworkMetric, "NetworkAccent"), (GpuMetric, "GpuAccent")
                 })
        {
            var column = CompactStrip.ColumnDefinitions.Count;
            CompactStrip.ColumnDefinitions.Add(new ColumnDefinition());
            var readout = new MetricReadout { ShowSeriesToggle = false, Margin = new Thickness(9, 4, 9, 4) };
            readout.AccentKey = accent;
            readout.ScaleLabel.ToolTip = source.ToolTip;
            var box = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 0), Child = readout,
                Focusable = true, ToolTip = source.ToolTip
            };
            KeyboardNavigation.SetTabIndex(box, column);
            box.SetResourceReference(Border.BorderBrushProperty, "Line");
            box.SetResourceReference(FocusVisualStyleProperty, "MetricTileFocusVisual");
            ToolTipService.SetShowsToolTipOnKeyboardFocus(box, true);
            box.ToolTipOpening += (_, _) => OpenDetails(source);
            box.ToolTipClosing += (_, _) => CloseDetails(source);
            Grid.SetColumn(box, column);
            CompactStrip.Children.Add(box);
            _compactTiles.Add((source, box, readout));
            _compactMetrics.Add(source, readout);
        }

        UpdateCompactButton();
    }

    private void OnToggleCompactView(object sender, RoutedEventArgs e)
    {
        SetCompactView(!CompactMode);
        if (!CompactMode) ViewMenu.Focus();
    }

    internal void SetCompactView(bool compact)
    {
        if (compact == CompactMode) return;
        if (compact)
        {
            FinishGuidedTour();
            if (CompactMode) return;
        }
        if (compact)
        {
            RememberActivityPanelSize();
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            _fullViewSize = bounds.Size;
            WindowState = WindowState.Normal;
        }

        CompactMode = compact;
        _flightRecorder?.ShowExplainSpike(_preferences.Ai.Enabled && !compact);
        _preferences = _preferences with { CompactMode = compact };
        FullView.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactStrip.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        CompactStatus.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        MainMenu.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactViewButton.Visibility = PinButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        VersionRun.Text = compact ? "" : $" {AppInfo.Version}";
        if (compact)
        {
            SizeCompactWindow();
        }
        else
        {
            MaxHeight = double.PositiveInfinity;
            MinHeight = FullMinimumHeight + FullGaugeDetails.DetailsHeight;
            Height = Math.Max(MinHeight, _fullViewSize.Height);
        }

        if (!compact) Width = Math.Max(MinWidth, _fullViewSize.Width);
        UpdateCompactButton();
        RefreshPresentation();
        EnsureVisible();
        if (compact) CompactViewButton.Focus();
    }

    private void SizeCompactWindow()
    {
        var height = CompactHeight + CompactGaugeDetails.DetailsHeight;
        MaxHeight = height;
        MinHeight = height;
        Height = height;
    }

    internal void UpdateCompactButton()
    {
        var text = CompactMode ? Strings.FullView : Strings.CompactView;
        CompactViewButton.Content = CompactMode ? Strings.FullViewButtonLabel : Strings.CompactViewButtonLabel;
        CompactViewButton.ToolTip = text;
        AutomationProperties.SetName(CompactViewButton, text);
        ButtonIcon.SetData(CompactViewButton, CompactMode ? ButtonIcon.Expand : ButtonIcon.Compact);
        UpdateTitleBarLabels();
    }

    private void RefreshCompactView()
    {
        if (!CompactMode) return;
        CompactStatus.Text = _samplingError is null ? Strings.LiveMode : Strings.Unavailable;
        CompactStatus.ToolTip =
            _samplingError is null ? Strings.LiveMode : Strings.ReadingsUnavailableRetryingEachSecond;
        foreach (var (source, box, readout) in _compactTiles)
        {
            var visible = source != SecondaryDiskMetric || _preferences.SecondaryDrive is not null;
            box.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            CompactStrip.ColumnDefinitions[Grid.GetColumn(box)].Width = visible
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
            readout.CopyReadingFrom(source);
            var value = new TextRange(readout.ValueLabel.ContentStart, readout.ValueLabel.ContentEnd).Text;
            var name = $"{readout.Label} {value}";
            if (AutomationProperties.GetName(box) != name) AutomationProperties.SetName(box, name);
            var details = _metricDetails[source];
            var definition = details.Definition + "\n" + details.Peak;
            if (AutomationProperties.GetHelpText(box) != definition)
                AutomationProperties.SetHelpText(box, definition);
        }
    }

    internal Size SavedFullViewSize(Rect bounds)
    {
        return CompactMode ? _fullViewSize : bounds.Size;
    }
}
