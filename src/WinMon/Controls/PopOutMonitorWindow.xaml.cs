using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MonCore.Monitoring;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

internal partial class PopOutMonitorWindow : Window
{
    private const int MaximumSeconds = 1800;
    private readonly List<MonitorSample> _history = [];
    private MonitorSample? _lastObserved;
    private MonitorSample? _heldEnd;
    private MonitorSample? _selection;
    private PopOutReading? _current;
    private bool _ready;

    internal PopOutMonitorWindow(PopOutTarget target, bool useSeriesPatterns)
    {
        Target = target;
        InitializeComponent();
        WindowTheme.Attach(this);
        Title = PopOutTarget.JoinDetails(Strings.PopOutMonitor, target.Name);
        TargetName.Text = target.Name;
        TargetDetails.Text = target.Detail;
        Chart.MetricLabels = [Strings.CPU, Strings.Memory, Strings.Disk, Strings.Network, Strings.GPU];
        Chart.UseSeriesPatterns = useSeriesPatterns;
        Chart.SampleDescription = DescribeSample;
        Chart.SampleSelected += (_, sample) =>
        {
            if (_history.Count == 0 || sample.IsGap) return;
            _heldEnd ??= _history[^1];
            _selection = sample;
            RefreshChart();
        };
        Chart.LiveRequested += (_, _) => Resume();
        foreach (var box in new[] { CpuSeries, MemorySeries, NetworkSeries, GpuSeries })
        {
            AutomationProperties.SetName(box, Strings.Format(Strings.ShowOnChart, box.Content));
            box.Checked += OnChartOptionsChanged;
            box.Unchecked += OnChartOptionsChanged;
        }
        SetRangeLabel(TwoMinutes, 2);
        SetRangeLabel(TenMinutes, 10);
        SetRangeLabel(ThirtyMinutes, 30);
        Layout.SelectedIndex = 0;
        TwoMinutes.IsChecked = true;
        _ready = true;
    }

    internal PopOutTarget Target { get; }
    internal double? LastMoment { get; private set; }
    internal bool Exited => _current?.Exited == true;

    internal void Add(PopOutReading reading)
    {
        LastMoment = CpuGraph.Moment(reading.Chart);
        _current = reading;
        if (reading.Exited && _lastObserved is not null)
        {
            // Keep the last lifetime's trace in view even if the dashboard continues recording another PID owner.
            _history.RemoveAll(sample => CpuGraph.Moment(sample) > CpuGraph.Moment(_lastObserved));
            return;
        }

        _history.Add(reading.Chart);
        if (reading.ProcessCount is > 0) _lastObserved = reading.Chart;
        var start = LastMoment.Value - MaximumSeconds;
        var end = 0;
        while (end < _history.Count && (CpuGraph.Moment(_history[end]) < start ||
                                       _history.Count - end > MaximumSeconds + 1)) end++;
        if (end > 0) _history.RemoveRange(0, end);
    }

    internal void Refresh()
    {
        var reading = _current;
        var resources = reading?.Chart.Resources;
        TargetDetails.Text = Details(reading);
        TargetStatus.Text = Status(reading);
        CpuValue.Text = Percent(reading?.Chart.TotalCpuPercent);
        MemoryValue.Text = Percent(resources?.MemoryPercent);
        MemoryDetail.Text = resources?.UsedMemoryBytes is { } bytes
            ? resources.TotalMemoryBytes is > 0 and var limit
                ? Strings.Format(Strings.PopOutMemoryCommit, TableMetricText.Memory(bytes), TableMetricText.Memory(limit))
                : TableMetricText.Memory(bytes)
            : "";
        MemoryDetail.ToolTip = MemoryDetail.Text;
        IoDetail.Text = reading?.IoRate is { } io
            ? Strings.Format(Strings.PopOutIoRate, TableMetricText.IoRate(io))
            : "";
        IoDetail.ToolTip = IoDetail.Text;
        NetworkValue.Text = resources?.ReceiveBytesPerSecond is { } rx
            ? $"↓ {RateText.Format(rx * 8)}"
            : Strings.MissingReading;
        NetworkDetail.Text = resources?.SendBytesPerSecond is { } send ? $"↑ {RateText.Format(send * 8)}" : "";
        GpuValue.Text = Percent(resources?.GpuPercent);
        RefreshChart();
    }

    private string Details(PopOutReading? reading)
    {
        if (Target.Kind == PopOutTargetKind.App && reading?.ProcessCount is { } count)
            return PopOutTarget.JoinDetails(Target.Detail, Strings.Format(Strings.PopOutProcessCount, count));
        if (reading?.Service is not { ProcessId: > 0 } service) return Target.Detail;
        var details = PopOutTarget.JoinDetails(Target.Detail, Strings.Format(Strings.PID, service.ProcessId));
        if (Target.IncludeWorkers && reading.ProcessCount is > 1 and var members)
            return PopOutTarget.JoinDetails(details, members == 2
                ? Strings.ServiceHostWorker
                : Strings.Format(Strings.ServiceHostWorkers, members - 1));
        return details;
    }

    private static string Status(PopOutReading? reading)
    {
        if (reading?.Exited == true) return Strings.ProcessExited;
        if (reading?.SharedHost == true) return Strings.PopOutSharedHost;
        if (reading?.Service is { } service) return ServiceDisplayRow.StateText(service.State);
        if (reading?.ProcessCount == 0) return Strings.PopOutInactive;
        return reading?.ProcessCount is > 0 ? Strings.LiveMode : Strings.Unavailable;
    }

    private void RefreshChart()
    {
        if (!_ready) return;
        var seconds = ThirtyMinutes.IsChecked == true ? MaximumSeconds : TenMinutes.IsChecked == true ? 600 : 120;
        var mask = (CpuSeries.IsChecked == true ? 1 : 0) | (MemorySeries.IsChecked == true ? 2 : 0) |
                   (NetworkSeries.IsChecked == true ? 8 : 0) | (GpuSeries.IsChecked == true ? 16 : 0);
        var end = _heldEnd ?? _history.LastOrDefault();
        var start = end is null ? 0 : CpuGraph.Moment(end) - seconds;
        var available = 0;
        if (end is not null)
        {
            var endMoment = CpuGraph.Moment(end);
            for (var i = _history.Count - 1; i >= 0; i--)
            {
                var sample = _history[i];
                var moment = CpuGraph.Moment(sample);
                if (moment < start) break;
                if (moment > endMoment) continue;
                if (sample.TotalCpuPercent is not null) available |= 1;
                if (sample.Resources.MemoryPercent is not null) available |= 2;
                if (CpuGraph.NetworkBitsPerSecond(sample.Resources) is not null) available |= 8;
                if (sample.Resources.GpuPercent is not null) available |= 16;
                if (available == 27) break;
            }
        }

        if (_selection is not null && (CpuGraph.Moment(_selection) < start || !_history.Contains(_selection)))
            _selection = null;
        Chart.VisibleMetrics = mask & available;
        Chart.ChartType = Layout.SelectedIndex == 1 ? ResourceChartType.SmallMultiples : ResourceChartType.Overlay;
        // CpuGraph keeps its data through render. Only replace this snapshot when samples or the held edge change.
        if (_chartHistory is null || !ReferenceEquals(_chartTail, _history.LastOrDefault()))
        {
            _chartHistory = _history.ToArray();
            _chartTail = _history.LastOrDefault();
        }
        Chart.SetResourceData(_chartHistory, seconds, _selection, _heldEnd);
        EmptyChart.Visibility = Chart.VisibleMetrics == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyChart.Text = available != 0 ? Strings.PopOutSelectSeries : Strings.PopOutNoHistory;
        PauseButton.IsEnabled = _history.Count > 0;
        PauseButton.Content = _heldEnd is null ? Strings.PauseChartView : Strings.ReturnToLive;
        ReviewTime.Text = _selection is not null ? Strings.Format(Strings.ChartReviewingAt, _selection.Timestamp.ToLocalTime())
            : _heldEnd is not null ? Strings.Format(Strings.ChartPausedAt, _heldEnd.Timestamp.ToLocalTime()) : "";
    }

    private MonitorSample[]? _chartHistory;
    private MonitorSample? _chartTail;

    private void OnChartOptionsChanged(object sender, RoutedEventArgs e) => RefreshChart();

    private void OnPause(object sender, RoutedEventArgs e) => TogglePause();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.F8) return;
        if (!e.IsRepeat) TogglePause();
        e.Handled = true;
    }

    private void TogglePause()
    {
        if (_heldEnd is not null) Resume();
        else if (_history.Count > 0)
        {
            _heldEnd = _history[^1];
            RefreshChart();
        }
    }

    private void Resume()
    {
        _heldEnd = null;
        _selection = null;
        RefreshChart();
    }

    private static void SetRangeLabel(RadioButton button, int minutes)
    {
        button.Content = Strings.Format(Strings.M, minutes);
        button.ToolTip = Strings.Format(Strings.ShowTheLastMinutes, minutes);
        AutomationProperties.SetName(button, Strings.Format(Strings.ShowTheLastMinutes, minutes));
    }

    private static string Percent(double? value)
    {
        return value is { } percent ? Strings.Format(Strings.PercentOneDecimal, percent) : Strings.MissingReading;
    }

    private static string DescribeSample(MonitorSample sample)
    {
        if (sample.IsGap) return Strings.NoSampleInThisInterval;
        var resources = sample.Resources;
        var network = resources.ReceiveBytesPerSecond is { } rx && resources.SendBytesPerSecond is { } tx
            ? RateText.Pair(rx * 8, tx * 8)
            : Strings.MissingReading;
        return string.Join("\n",
            sample.Timestamp.ToLocalTime().ToString("T"),
            PopOutTarget.JoinDetails(Strings.CPU, Percent(sample.TotalCpuPercent)),
            PopOutTarget.JoinDetails(Strings.Memory, Percent(resources.MemoryPercent)),
            PopOutTarget.JoinDetails(Strings.Network, network),
            PopOutTarget.JoinDetails(Strings.GPU, Percent(resources.GpuPercent)));
    }
}
