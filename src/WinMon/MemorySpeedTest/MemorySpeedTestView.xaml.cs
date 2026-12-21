using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using WinMon.Controls;
using WinMon.PerformanceTests;

namespace WinMon.MemorySpeedTest;

internal partial class MemorySpeedTestView : PerformanceTestPage
{
    private readonly List<MemoryBandwidth> _points = [];
    private CancellationTokenSource? _run;
    private bool _closed;

    internal MemorySpeedTestView()
    {
        InitializeComponent();
        EnableCopy(OnCopy);
        Chart.Points = _points;
        RunDetails.Text =
            Strings.Format(Strings.MemoryTestDetails, MemoryBenchmark.BufferMiB, MemoryBenchmark.PassCount);
        Status.Text = Strings.SpeedTestReady;
        ResetReadings();
        SetRunning(false);
    }

    internal override void RefreshChart()
    {
        Chart.InvalidateVisual();
    }

    internal override void ClosePage()
    {
        _closed = true;
        _run?.Cancel();
    }

    internal override async Task RunOrStopAsync()
    {
        if (_run is { } running)
        {
            Status.Text = Strings.StressStopping;
            RunButton.IsEnabled = false;
            running.Cancel();
            return;
        }

        await RunAsync();
    }

    private async Task RunAsync(Action? beforeLatencyPass = null)
    {
        using var run = new CancellationTokenSource();
        _run = run;
        ResetReadings();
        SetRunning(true);
        Status.Text = Strings.StressStarting;
        var progress = new Progress<MemoryBandwidth>(point =>
        {
            if (_closed || _run != run || run.IsCancellationRequested) return;
            _points.Add(point);
            Chart.InvalidateVisual();
            Status.Text = _points.Count == MemoryBenchmark.PassCount
                ? Strings.SpeedTestMeasuringLatency
                : Strings.Format(Strings.MemoryTestProgress, _points.Count, MemoryBenchmark.PassCount);
        });

        try
        {
            var passes = await Task.Run(() => MemoryBenchmark.Run(progress, run.Token, beforeLatencyPass), run.Token);
            run.Token.ThrowIfCancellationRequested();
            if (_closed) return;
            _points.Clear();
            _points.AddRange(passes.Select(pass => pass.Bandwidth));
            Chart.InvalidateVisual();
            ReadValue.Text = FormatRate(Median(passes.Select(pass => pass.Bandwidth.Read)));
            WriteValue.Text = FormatRate(Median(passes.Select(pass => pass.Bandwidth.Write)));
            CopyValue.Text = FormatRate(Median(passes.Select(pass => pass.Bandwidth.Copy)));
            LatencyValue.Text =
                Strings.Format(Strings.MemoryTestNanoseconds, Median(passes.Select(pass => pass.Latency)));
            Status.Text = Strings.StressCompleted;
            CopyButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            if (_closed) return;
            ResetReadings();
            Status.Text = Strings.StressStopped;
        }
        catch (OutOfMemoryException)
        {
            if (_closed) return;
            ResetReadings();
            Status.Text = Strings.MemoryTestLowMemory;
        }
        finally
        {
            _run = null;
            if (!_closed) SetRunning(false);
        }
    }

    internal void SetRunning(bool active)
    {
        RunLabel.Text = active ? Strings.StressStop : Strings.StressStart;
        RunButton.SetResourceReference(BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(ForegroundProperty, active ? "Text" : "AccentButtonText");
        RunButton.IsEnabled = true;
    }

    private void ResetReadings()
    {
        ReadValue.Text = WriteValue.Text = CopyValue.Text = LatencyValue.Text = "—";
        _points.Clear();
        Chart.InvalidateVisual();
        CopyButton.IsEnabled = false;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, ResultText()), true);
        }
        catch (ExternalException ex)
        {
            Trace.TraceWarning("MemorySpeedTest.ClipboardFailed: {0}", ex.ErrorCode);
            MessageDialog.ShowNotice(Window.GetWindow(this), Strings.TheClipboardIsUnavailableTryCopyAgain,
                Strings.CopyResult);
        }
    }

    private string ResultText()
    {
        return string.Join(Environment.NewLine, AppInfo.ToolResultTitle(Strings.MemoryTestTitle), RunDetails.Text,
            $"{ReadLabel.Text}\t{ReadValue.Text}", $"{WriteLabel.Text}\t{WriteValue.Text}",
            $"{CopyLabel.Text}\t{CopyValue.Text}", $"{LatencyLabel.Text}\t{LatencyValue.Text}");
    }

    private static string FormatRate(double value)
    {
        return Strings.Format(Strings.MemoryTestRate, value, Strings.GigabytesPerSecond);
    }

    private static double Median(IEnumerable<double> values)
    {
        var ordered = values.Order().ToArray();
        return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
    }
}
