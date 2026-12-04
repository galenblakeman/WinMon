using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    private SnapshotReport? _snapshotReport;
    private MonitorSample? _selectedSample;
    private bool _viewPaused;
    private DateTimeOffset? _pausedAt;
    private MonitorSample? _heldChartEnd;
    private readonly DispatcherTimer _snapshotCopiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private void OnCopySnapshot(object sender, RoutedEventArgs e)
    {
        CopySnapshot();
    }

    internal void CopySnapshot(Action<string>? copyToClipboard = null)
    {
        // Never substitute the live sample when the selected sample has expired.
        if (_snapshotReport is not { } report || !ReferenceEquals(report.Sample, SelectedSample) ||
            !Session.History.Samples.Contains(report.Sample)) return;
        try
        {
            var text = SnapshotText.Format(report);
            var capture = Session.Connections.Find(report.Sample);
            var settings = ConnectionView.Settings;
            text += CaptureReportText.ConnectionLeaders(capture, CaptureReportText.AppLimit,
                new ConnectionQueryOptions((ConnectionSortMetric)settings.Sort, settings.AppsOnly,
                    ActivitySearchBox.Text.Trim(), capture?.Network is not null, settings.TrafficSeconds),
                null, false,
                Session.Connections.Captures
                    .Where(past => CpuGraph.Moment(past.Sample) <= CpuGraph.Moment(report.Sample))
                    .ToArray(), SelectedCapture()?.Fired.Process);
            if (ServicesTab.IsChecked == true)
                text += Environment.NewLine + ServiceView.CaptureReport();
            else if (UsageTab.IsChecked == true)
                text += Environment.NewLine + UsageView.CaptureReport(CurrentUsageFrame());
            if (copyToClipboard is null) Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true);
            else copyToClipboard(text);
            SnapshotCopyButton.Content = Strings.Copied;
            _snapshotCopiedTimer.Stop();
            _snapshotCopiedTimer.Tick -= OnSnapshotCopiedTimeout;
            _snapshotCopiedTimer.Tick += OnSnapshotCopiedTimeout;
            _snapshotCopiedTimer.Start();
        }
        catch (ExternalException ex)
        {
            Trace.TraceWarning("Could not copy snapshot: {0}", ex.Message);
            ResetSnapshotCopyCaption();
            MessageDialog.ShowNotice(this, Strings.TheClipboardIsUnavailableTryCopyAgain, Strings.CopySnapshot);
        }
    }

    private void OnSnapshotCopiedTimeout(object? sender, EventArgs e)
    {
        ResetSnapshotCopyCaption();
    }

    internal void ResetSnapshotCopyCaption()
    {
        _snapshotCopiedTimer.Stop();
        SnapshotCopyButton.SetBinding(ContentProperty,
            new Binding("[CopySnapshot]") { Source = Strings.Text, Mode = BindingMode.OneWay });
    }

    private void OnToggleChartView(object sender, RoutedEventArgs e)
    {
        ToggleChartView();
    }

    private void ToggleChartView()
    {
        SetChartPanelCollapsed(false);
        if (SelectedSample is not null)
        {
            ReturnToLive();
        }
        else if (Session.History.Latest is { } latest)
        {
            SelectedSample = latest;
            _viewPaused = true;
            _pausedAt = latest.Timestamp;
            RefreshPresentation();
        }
    }

    private void UpdateSnapshot(MonitorSample? retained)
    {
        var selected = SelectedSample;
        var paused = _viewPaused;
        UpdateSnapshotChartStatus(retained, selected, paused);
        SnapshotLayer.Visibility = selected is not null && (!paused || retained is null)
            ? Visibility.Visible
            : Visibility.Collapsed;
        SnapshotCopyButton.IsEnabled = retained is not null;
        if (!ReferenceEquals(_snapshotReport?.Sample, retained)) ResetSnapshotCopyCaption();
        if (retained is null) _snapshotReport = null;
        if (SelectedSample is not { } selection) return;
        SnapshotTitle.Text = Strings.Format(Strings.Snapshot, selection.Timestamp);
        SnapshotNote.Text = retained is null
            ? Strings.HistoryExpiredThisSampleHasLeftTheRecordingWindow
            : Strings.IntervalReadingsTopReadoutsStayLive;
        SnapshotReadings.Visibility = retained is null ? Visibility.Collapsed : Visibility.Visible;
        if (retained is not null) UpdateSnapshotReadings(retained);
        SnapshotPanel.ToolTip = retained is null ? SnapshotNote.Text : CpuGraph.DescribeSample(retained);
        PositionSnapshot();
    }

    private void UpdateSnapshotChartStatus(MonitorSample? retained, MonitorSample? selected, bool paused)
    {
        var action = selected is null ? Strings.PauseChartView : Strings.ReturnToLive;
        var pauseTime = _pausedAt is { } timestamp ? Strings.Format(Strings.ChartPausedAt, timestamp) : "";
        var status = selected is null
            ? ""
            : paused
                ? retained is null ? "" : Strings.ChartPauseHint
                : Strings.Format(Strings.ChartReviewingAt, selected.Timestamp);
        UpdateChartViewAction(action, selected is null);
        if (ChartPauseTime.Text != pauseTime) ChartPauseTime.Text = pauseTime;
        ChartPauseTime.Visibility = _pausedAt is null ? Visibility.Collapsed : Visibility.Visible;
        ChartViewStatus.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ChartCollectionStatus.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateChartViewAnnouncement(status, pauseTime, paused);
    }

    private void UpdateChartViewAnnouncement(string status, string pauseTime, bool paused)
    {
        if (ChartViewStatus.Text != status)
        {
            ChartViewStatus.Text = status;
            AutomationProperties.SetName(ChartViewStatus,
                paused && status.Length > 0 ? $"{pauseTime}. {status}" : status);
            if (status.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(ChartViewStatus)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void UpdateChartViewAction(string action, bool live)
    {
        ChartViewButton.IsEnabled = Session.History.Latest is not null || !live;
        if (Equals(ChartViewButton.Content, action)) return;
        ChartViewButton.Content = action;
        ChartViewButton.ToolTip = Strings.Format(Strings.ChartViewShortcut, action);
        ButtonIcon.SetData(ChartViewButton, live ? ButtonIcon.Pause : ButtonIcon.Start);
        ChartViewButton.SetResourceReference(BorderBrushProperty, live ? "Line" : "SnapshotAccent");
    }

    private void UpdateSnapshotReadings(MonitorSample retained)
    {
        var resource = retained.Resources;
        SnapshotCpu.Text = Percent(retained.TotalCpuPercent);
        SnapshotMemory.Text = Percent(resource.MemoryPercent);
        SnapshotGpu.Text = Percent(resource.GpuPercent);
        SnapshotDiskName.Text = resource.DiskName.Length == 0
            ? Strings.Disk
            : Strings.Format(Strings.DiskLabel, resource.DiskName);
        SnapshotDisk.Text = Percent(resource.DiskActivePercent);
        SnapshotSecondaryDiskName.Text = Strings.Format(Strings.DiskLabel, resource.SecondaryDiskName);
        SnapshotDisk2.Text = Percent(resource.SecondaryDiskActivePercent);
        SnapshotSecondaryDisk.Visibility =
            resource.SecondaryDiskName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SnapshotNetwork.Text = Rate(resource);
    }

    private void OnSnapshotChartSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PositionSnapshot();
    }

    private void PositionSnapshot()
    {
        if (SelectedSample is null || SnapshotLayer is null) return;
        var plot = OverallGraph.PlotBounds;
        if (SnapshotReadings.Visibility == Visibility.Visible)
            SnapshotNote.Text = OverallGraph.SelectionInPlot
                ? Strings.IntervalReadingsTopReadoutsStayLive
                : Strings.OutsideChartRangeTopReadoutsStayLive;
        var bounds = SnapshotPlacement.Calculate(plot, OverallGraph.SelectionAnchor,
            new Size(320, CaptureBanner.Visibility == Visibility.Visible ? 250 : 216));
        SnapshotPanel.Width = bounds.Width;
        SnapshotPanel.Height = bounds.Height;
        Canvas.SetLeft(SnapshotPanel, bounds.Left);
        Canvas.SetTop(SnapshotPanel, bounds.Top);
        var anchor = OverallGraph.SelectionAnchor;
        var left = anchor.X < bounds.Left;
        SnapshotPointer.Visibility = left || anchor.X > bounds.Right ? Visibility.Visible : Visibility.Collapsed;
        var side = left ? bounds.Left : bounds.Right;
        var tip = Math.Clamp(side + (left ? -10 : 10), plot.Left, plot.Right);
        var y = Math.Clamp(anchor.Y, bounds.Top + Math.Min(12, bounds.Height / 2),
            bounds.Bottom - Math.Min(12, bounds.Height / 2));
        var half = Math.Min(7, bounds.Height / 2);
        SnapshotPointer.Points =
        [
            new Point(side, y - half), new Point(tip, y), new Point(side, y + half)
        ];
    }
}