using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.MemorySpeedTest;

internal partial class MemorySpeedTestWindow
{
    internal const string Argument = "--memory-speed-test";
    internal const string InstanceMutex = @"Local\WinMon.MemorySpeedTest";
    internal const string ActivationEvent = @"Local\WinMon.MemorySpeedTest.Show";

    private readonly MonitorPreferences _preferences;
    private readonly List<MemoryBandwidth> _points = [];
    private CancellationTokenSource? _run;
    private bool _closed;

    internal MemorySpeedTestWindow(MonitorPreferences preferences)
    {
        _preferences = preferences;
        InitializeComponent();
        Chart.Points = _points;
        RunDetails.Text = Strings.Format(Strings.MemoryTestDetails, MemoryBenchmark.BufferMiB, MemoryBenchmark.PassCount);
        Status.Text = Strings.SpeedTestReady;
        ResetReadings();
        SetRunning(false);
        WindowTheme.Attach(this);
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
    }

    internal void Restore()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        _run?.Cancel();
        base.OnClosed(e);
    }

    private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            ApplicationTheme.Apply(_preferences);
            Chart.InvalidateVisual();
        });

    private async void OnRunOrStop(object sender, RoutedEventArgs e)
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
            LatencyValue.Text = Strings.Format(Strings.MemoryTestNanoseconds, Median(passes.Select(pass => pass.Latency)));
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

    private void SetRunning(bool active)
    {
        RunLabel.Text = active ? Strings.StressStop : Strings.StressStart;
        RunButton.SetResourceReference(Control.BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(Control.ForegroundProperty, active ? "Text" : "AccentButtonText");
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
            MessageDialog.ShowNotice(this, Strings.TheClipboardIsUnavailableTryCopyAgain, Strings.CopyResult);
        }
    }

    private string ResultText() => string.Join(Environment.NewLine, AppInfo.ToolResultTitle(Strings.MemoryTestTitle), RunDetails.Text,
        $"{ReadLabel.Text}\t{ReadValue.Text}", $"{WriteLabel.Text}\t{WriteValue.Text}",
        $"{CopyLabel.Text}\t{CopyValue.Text}", $"{LatencyLabel.Text}\t{LatencyValue.Text}");

    private static string FormatRate(double value) => Strings.Format(Strings.MemoryTestRate, value, Strings.GigabytesPerSecond);

    private static double Median(IEnumerable<double> values)
    {
        var ordered = values.Order().ToArray();
        return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
    }
}
