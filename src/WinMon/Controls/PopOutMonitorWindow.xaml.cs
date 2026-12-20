using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

internal partial class PopOutMonitorWindow : Window
{
    private const int MaximumSeconds = 1800;
    private readonly List<PopOutReading> _history = [];
    private MonitorSample? _lastObserved;
    private PopOutReading[]? _heldHistory;
    private MonitorSample? _selection;
    private PopOutReading? _current;
    private WindowsGpuDevice[] _gpuDevices = [];
    private long _gpuDiscoveryAt;
    private bool _gpuDiscoveryRunning;
    private bool _ready;

    internal PopOutMonitorWindow(PopOutTarget target, bool useSeriesPatterns)
    {
        Target = target;
        InitializeComponent();
        WindowTheme.Attach(this);
        Title = PopOutTarget.JoinDetails(Strings.PopOutMonitor, target.Name);
        TargetName.Text = target.Name;
        TargetDetails.Text = target.Detail;
        Chart.MetricLabels = [Strings.CPU, Strings.Memory, Strings.PopOutIo, Strings.Network, Strings.GPU];
        Chart.UseSeriesPatterns = useSeriesPatterns;
        Chart.SampleDescription = DescribeSample;
        Chart.SampleSelected += (_, sample) =>
        {
            if (_history.Count == 0 || sample.IsGap) return;
            HoldChart();
            _selection = sample;
            RefreshChart();
        };
        Chart.LiveRequested += (_, _) => Resume();
        SetRangeLabel(TwoMinutes, 2);
        SetRangeLabel(TenMinutes, 10);
        SetRangeLabel(ThirtyMinutes, 30);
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
            _history.RemoveAll(item => CpuGraph.Moment(item.Chart) > CpuGraph.Moment(_lastObserved));
            return;
        }

        _history.Add(reading);
        if (reading.ProcessCount is > 0) _lastObserved = reading.Chart;
        var start = LastMoment.Value - MaximumSeconds;
        var end = 0;
        while (end < _history.Count && (CpuGraph.Moment(_history[end].Chart) < start ||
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
        CpuThreads.Text = PopOutTarget.JoinDetails(Strings.Threads,
            reading?.ThreadCount?.ToString("N0") ?? Strings.MissingReading);
        CpuHandles.Text = PopOutTarget.JoinDetails(Strings.Handles,
            reading?.HandleCount?.ToString("N0") ?? Strings.MissingReading);
        MemoryValue.Text = MemorySize(resources?.UsedMemoryBytes);
        if (resources?.MemoryPercent is { } share && resources.TotalMemoryBytes is { } limit)
        {
            var percent = Percent(share);
            var commitLimit = TableMetricText.Memory(limit);
            MemoryDetail.Text = Strings.Format(Strings.PopOutMemoryCommitShort, percent, commitLimit);
            MemoryDetail.ToolTip = Strings.Format(Strings.PopOutMemoryCommit, percent, commitLimit);
        }
        else
        {
            MemoryDetail.Text = "";
            MemoryDetail.ToolTip = null;
        }
        if (reading?.ResidentBytes is { } resident)
        {
            MemoryResident.Text = PopOutTarget.JoinDetails(Strings.PopOutResidentMemory, TableMetricText.Memory(resident));
            MemoryResident.ToolTip = MemoryResident.Text + "\n" + Strings.ResidentWorkingSetIncludingSharedPages;
            MemoryResident.Visibility = Visibility.Visible;
        }
        else
        {
            MemoryResident.Text = "";
            MemoryResident.ToolTip = null;
            MemoryResident.Visibility = Visibility.Collapsed;
        }
        var totalIo = reading is { ReadIoRate: null, WriteIoRate: null, IoRate: not null };
        IoValue.Text = totalIo
            ? IoReading(Strings.ActivityTotal, reading?.IoRate)
            : IoReading(Strings.DiskTraceRead, reading?.ReadIoRate);
        IoWriteValue.Text = IoReading(Strings.DiskTraceWrite, reading?.WriteIoRate);
        IoWriteValue.Visibility = totalIo ? Visibility.Collapsed : Visibility.Visible;
        var networkIncomplete = reading?.NetworkIncomplete == true;
        NetworkValue.Text = NetworkRate(resources?.ReceiveBytesPerSecond, "↓", networkIncomplete);
        NetworkSendValue.Text = NetworkRate(resources?.SendBytesPerSecond, "↑", networkIncomplete);
        NetworkValue.ToolTip = NetworkSendValue.ToolTip =
            networkIncomplete ? Strings.NetworkProcessMonitoringIncomplete : null;
        GpuValue.Text = Percent(resources?.GpuPercent);
        RefreshGpuDetails();
        if (_heldHistory is null) RefreshChart();
    }

    private void RefreshGpuDetails()
    {
        var resources = _current?.Chart.Resources;
        var engine = resources?.GpuEngine ?? "";
        GpuEngineValue.Text = engine;
        GpuEngineValue.Visibility = engine.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        GpuEngineValue.ToolTip = PopOutTarget.JoinDetails(Strings.DetailBusiestEngine, engine);

        var adapter = resources?.GpuId ?? "";
        var name = resources?.GpuName ?? "";
        // DXGI adapter IDs are local to this boot. Restored samples can only use their recorded name.
        if (name.Length == 0 && adapter.Length > 0 && _current?.HasLiveSample == true)
        {
            name = WindowsGpuDevices.FindByAdapter(_gpuDevices, adapter)?.Name ?? "";
            if (name.Length == 0 && !_gpuDiscoveryRunning &&
                (_gpuDiscoveryAt == 0 || Stopwatch.GetElapsedTime(_gpuDiscoveryAt) >= TimeSpan.FromSeconds(30)))
                _ = DiscoverGpuAdaptersAsync();
        }

        GpuAdapterValue.Text = name.Length == 0 ? Strings.MissingReading : name;
        GpuAdapterValue.Visibility = adapter.Length == 0 && name.Length == 0
            ? Visibility.Collapsed : Visibility.Visible;
        GpuAdapterValue.ToolTip = PopOutTarget.JoinDetails(Strings.DetailAdapterName, GpuAdapterValue.Text);
    }

    private async Task DiscoverGpuAdaptersAsync()
    {
        _gpuDiscoveryAt = Stopwatch.GetTimestamp();
        _gpuDiscoveryRunning = true;
        try
        {
            _gpuDevices = await Task.Run(WindowsGpuDevices.Discover);
        }
        finally
        {
            _gpuDiscoveryRunning = false;
        }

        if (IsVisible) RefreshGpuDetails();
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
        IReadOnlyList<PopOutReading> history = _heldHistory is { } held ? held : _history;
        var end = history.Count == 0 ? null : history[^1].Chart;
        var start = end is null ? 0 : CpuGraph.Moment(end) - seconds;
        if (_chartHistory is null || !ReferenceEquals(_chartTail, end))
        {
            _chartHistory = history.Select(item => item.Chart).ToArray();
            _chartTail = end;
        }
        if (_selection is not null && (CpuGraph.Moment(_selection) < start || !_chartHistory.Contains(_selection)))
            _selection = null;
        var peaks = PopOutPeaks.Find(history, seconds);
        ShowPeak(CpuPeak, peaks.Cpu, Percent);
        ShowPeak(MemoryPeak, peaks.Memory, MemorySize);
        var totalIo = peaks is { ReadIo: null, WriteIo: null, Io: not null };
        if (totalIo) ShowPeak(IoPeak, peaks.Io, value => IoReading(Strings.ActivityTotal, value));
        else ShowPeak(IoPeak, peaks.ReadIo, value => IoReading(Strings.DiskTraceRead, value));
        ShowPeak(IoWritePeak, peaks.WriteIo, value => IoReading(Strings.DiskTraceWrite, value));
        IoWritePeak.Visibility = totalIo ? Visibility.Collapsed : Visibility.Visible;
        ShowPeak(NetworkReceivePeak, peaks.Receive, rate => NetworkRate(rate, "↓"));
        ShowPeak(NetworkSendPeak, peaks.Send, rate => NetworkRate(rate, "↑"));
        ShowPeak(GpuPeak, peaks.Gpu, Percent);

        var heldEnd = _heldHistory is not null ? end : null;
        Chart.VisibleMetrics = peaks.VisibleMetrics;
        Chart.PopOutScales = peaks.ChartScales;
        Chart.SetResourceData(_chartHistory, seconds, _selection, heldEnd);
        EmptyChart.Visibility = peaks.VisibleMetrics == 0 ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.IsEnabled = _history.Count > 0;
        PauseButton.Content = heldEnd is null ? Strings.PauseChartView : Strings.ReturnToLive;
        ReviewTime.Text = _selection is not null ? Strings.Format(Strings.ChartReviewingAt, _selection.Timestamp.ToLocalTime())
            : heldEnd is not null ? Strings.Format(Strings.ChartPausedAt, heldEnd.Timestamp.ToLocalTime()) : "";
    }

    private MonitorSample[]? _chartHistory;
    private MonitorSample? _chartTail;

    private void OnChartRangeChanged(object sender, RoutedEventArgs e) => RefreshChart();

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
        if (_heldHistory is not null) Resume();
        else if (_history.Count > 0)
        {
            HoldChart();
            RefreshChart();
        }
    }

    private void HoldChart()
    {
        // Retain the available ranges at the pause instant while live history continues rolling.
        _heldHistory ??= _history.ToArray();
    }

    private void Resume()
    {
        _heldHistory = null;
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

    private static string MemorySize(ulong? value) =>
        value is { } bytes ? TableMetricText.Memory(bytes) : Strings.MissingReading;

    private static string IoReading(string label, double? value) =>
        label + " " + (value is { } rate ? TableMetricText.IoRate(rate) : Strings.MissingReading);

    private static string NetworkRate(double? value, string direction, bool incomplete = false) =>
        direction + " " + (incomplete ? "≈ " : "") +
        (value is { } rate ? RateText.Format(rate * 8) : Strings.MissingReading);

    private static void ShowPeak<T>(TextBlock label, PopOutPeak<T>? peak, Func<T?, string> format)
        where T : struct, IComparable<T>
    {
        var incomplete = peak?.Incomplete == true;
        var value = (incomplete ? "≈ " : "") + format(peak?.Value);
        label.Text = Strings.Format(Strings.GaugePeakValue, value);
        label.ToolTip = peak is { } observed
            ? Strings.Format(Strings.RowHistoryPeakAt, value, observed.At.ToLocalTime().ToString("G")) +
              (incomplete ? "\n" + Strings.NetworkProcessMonitoringIncomplete : "")
            : null;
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
            PopOutTarget.JoinDetails(Strings.PopOutIo, PopOutTarget.JoinDetails(
                IoReading(Strings.DetailRead, resources.DiskReadBytesPerSecond),
                IoReading(Strings.DetailWrite, resources.DiskWriteBytesPerSecond))),
            PopOutTarget.JoinDetails(Strings.Network, network),
            PopOutTarget.JoinDetails(Strings.GPU, Percent(resources.GpuPercent)));
    }
}
