using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.DiskSpeed;

internal partial class DiskSpeedTestWindow
{
    internal const string Argument = "--disk-speed-test";
    internal const string InstanceMutex = @"Local\WinMon.DiskSpeedTest";
    internal const string ActivationEvent = @"Local\WinMon.DiskSpeedTest.Show";
    private const string Missing = "—";
    private const long MiB = 1024 * 1024;
    private const long GiB = 1024 * MiB;

    private readonly MonitorPreferences _preferences;
    private readonly Func<string, long, IProgress<DiskTestUpdate>, CancellationToken, DiskTestResult> _measure;
    private readonly List<DiskPass> _completedPasses = [];
    private CancellationTokenSource? _run;
    private bool _closePending;
    private bool _closed;
    private bool _canRun;
    private int _selectionVersion;
    private Task _selectionRefresh = Task.CompletedTask;
    private string? _report;

    internal DiskSpeedTestWindow(MonitorPreferences preferences,
        Func<string, long, IProgress<DiskTestUpdate>, CancellationToken, DiskTestResult>? measure = null)
    {
        _preferences = preferences;
        _measure = measure ?? DiskBenchmark.Run;
        InitializeComponent();
        ReadHeading.Text = Strings.Format(Strings.DiskTestMedian, Strings.DiskTestSequentialRead);
        WriteHeading.Text = Strings.Format(Strings.DiskTestMedian, Strings.DiskTestSequentialWrite);
        Passes.ItemsSource = new[] { 1, 3, 5 };
        Passes.SelectedItem = 3;
        Sizes.ItemsSource = new[]
        {
            new TestSize(256 * MiB, Strings.Format(Strings.CapacityMiB, 256)),
            new TestSize(GiB, Strings.Format(Strings.CapacityGiB, 1)),
            new TestSize(2 * GiB, Strings.Format(Strings.CapacityGiB, 2))
        };
        Sizes.SelectedIndex = 1;
        ResetResults();
        WindowTheme.Attach(this);
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        Loaded += OnLoaded;
    }

    internal void Restore()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_run is not { } run) return;

        e.Cancel = true;
        _closePending = true;
        Stop(run);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        base.OnClosed(e);
    }

    private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            ApplicationTheme.Apply(_preferences);
            Chart.InvalidateVisual();
        });

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        Status.Text = Strings.DiskTestFindingDrives;
        try
        {
            var drives = await Task.Run(FindDrives);
            if (!_closed) SetDrives(drives);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_closed) Status.Text = Strings.DiskTestNoDrives;
        }
    }

    private void SetDrives(DriveChoice[] drives)
    {
        Drives.ItemsSource = drives;
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        Drives.SelectedItem = drives.FirstOrDefault(drive =>
            string.Equals(drive.Root, systemRoot, StringComparison.OrdinalIgnoreCase)) ?? drives.FirstOrDefault();
        if (Drives.SelectedItem is null) _selectionRefresh = RefreshSelectionAsync();
    }

    private static DriveChoice[] FindDrives() => DriveInfo.GetDrives().Select(DescribeDrive)
        .OfType<DriveChoice>().ToArray();

    private static DriveChoice? DescribeDrive(DriveInfo drive)
    {
        try
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) return null;
            var root = drive.RootDirectory.FullName;
            var name = drive.VolumeLabel;
            return new(root, string.IsNullOrWhiteSpace(name) ? root : $"{root} · {name}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RunButton is null || _run is not null) return;
        ResetResults();
        _selectionRefresh = RefreshSelectionAsync();
    }

    private async Task RefreshSelectionAsync()
    {
        var version = ++_selectionVersion;
        _canRun = false;
        SetRunButton(Strings.StressStart, active: false);
        RunButton.IsEnabled = false;
        FreeSpace.Text = Missing;
        SpaceWarning.Visibility = Visibility.Collapsed;
        if (Drives.SelectedItem is DriveChoice drive && Sizes.SelectedItem is TestSize size)
        {
            try
            {
                var available = await Task.Run(() => AvailableSpace(drive));
                if (_closed || version != _selectionVersion) return;
                FreeSpace.Text = Strings.Format(Strings.CapacityGiB, available / (double)GiB);
                _canRun = available >= size.Bytes;
                SpaceWarning.Visibility = _canRun ? Visibility.Collapsed : Visibility.Visible;
                Status.Text = _canRun ? Strings.SpeedTestReady : string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_closed || version != _selectionVersion) return;
                Status.Text = Strings.DiskTestDriveUnavailable;
            }
        }
        else
        {
            Status.Text = Strings.DiskTestNoDrives;
        }

        RunButton.IsEnabled = _canRun;
    }

    private static long AvailableSpace(DriveChoice drive) => new DriveInfo(drive.Root).AvailableFreeSpace;

    private async void OnRunOrStop(object sender, RoutedEventArgs e)
    {
        if (_run is { } running)
        {
            Stop(running);
            return;
        }

        await RunAsync();
    }

    private async Task RunAsync()
    {
        if (!_canRun || Drives.SelectedItem is not DriveChoice drive || Sizes.SelectedItem is not TestSize size ||
            Passes.SelectedItem is not int passCount)
            return;

        using var run = new CancellationTokenSource();
        _run = run;
        ResetResults();
        Drives.IsEnabled = Sizes.IsEnabled = Passes.IsEnabled = false;
        SetRunButton(Strings.StressStop, active: true);

        string outcome;
        try
        {
            Status.Text = Strings.DiskTestFindingDrives;
            var available = await Task.Run(() => AvailableSpace(drive)).WaitAsync(run.Token);
            FreeSpace.Text = Strings.Format(Strings.CapacityGiB, available / (double)GiB);
            _canRun = available >= size.Bytes;
            SpaceWarning.Visibility = _canRun ? Visibility.Collapsed : Visibility.Visible;
            if (!_canRun)
            {
                Status.Text = string.Empty;
                return;
            }
            while (_completedPasses.Count < passCount)
            {
                run.Token.ThrowIfCancellationRequested();
                _completedPasses.Add(await RunPassAsync(drive, size, passCount, run));
            }
            outcome = Strings.DiskTestComplete;
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            outcome = Strings.StressStopped;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            Trace.TraceWarning("DiskSpeedTest.RunFailed: {0}", ex);
            outcome = Strings.DiskTestFailed;
        }
        finally
        {
            _run = null;
            Drives.IsEnabled = Sizes.IsEnabled = Passes.IsEnabled = true;
            SetRunButton(Strings.StressStart, active: false);
            RunButton.IsEnabled = _canRun;
            if (_closePending) Close();
        }

        if (_closed) return;
        var completed = Strings.Format(Strings.DiskTestPassesCompleted, _completedPasses.Count, passCount);
        Status.Text = $"{outcome} · {completed}";
        ShowResults(drive, size);
    }

    private async Task<DiskPass> RunPassAsync(DriveChoice drive, TestSize size, int passCount, CancellationTokenSource run)
    {
        var number = _completedPasses.Count + 1;
        var reads = new List<DiskTestSample>();
        var writes = new List<DiskTestSample>();
        Chart.SetPasses([new(reads, writes)]);
        SetPhase(DiskTestPhase.Write);
        IProgress<DiskTestUpdate> progress = new Progress<DiskTestUpdate>(update =>
        {
            if (_run != run || run.IsCancellationRequested || _completedPasses.Count >= number) return;
            if (update.Sample is { } sample)
            {
                (update.Phase == DiskTestPhase.Read ? reads : writes).Add(sample);
                Chart.InvalidateVisual();
            }
            else
            {
                SetPhase(update.Phase);
            }
        });

        // Retain the full pass even if the UI has pending progress messages when the worker finishes.
        return await Task.Run(() =>
        {
            var finalReads = new List<DiskTestSample>();
            var finalWrites = new List<DiskTestSample>();
            var result = _measure(drive.Root, size.Bytes, new InlineProgress(update =>
            {
                if (update.Sample is { } sample)
                    (update.Phase == DiskTestPhase.Read ? finalReads : finalWrites).Add(sample);
                progress.Report(update);
            }), run.Token);
            return new DiskPass(result, new(finalReads, finalWrites));
        }, run.Token);

        void SetPhase(DiskTestPhase phase) => Status.Text = Strings.Format(Strings.DiskTestPassProgress, number,
            passCount, phase == DiskTestPhase.Read ? Strings.DiskTestReading : Strings.DiskTestWriting);
    }

    private void ShowResults(DriveChoice drive, TestSize size)
    {
        if (_completedPasses.Count == 0)
        {
            Chart.SetPasses([]);
            return;
        }

        (ReadValue.Text, ReadRange.Text) = Summarize(_completedPasses.Select(pass => pass.Result.ReadMegabytesPerSecond));
        (WriteValue.Text, WriteRange.Text) = Summarize(_completedPasses.Select(pass => pass.Result.WriteMegabytesPerSecond));
        var labels = Enumerable.Range(1, _completedPasses.Count).Select(PassLabel).ToArray();
        PassLegend.Items.Add(new ListBoxItem { Content = Strings.AllEntries });
        for (var index = 0; index < labels.Length; index++)
        {
            var item = new ListBoxItem { Content = labels[index], Tag = "Pass" };
            item.SetResourceReference(Control.ForegroundProperty, DiskSpeedChart.PassBrushKey(index));
            PassLegend.Items.Add(item);
        }
        ChartPass.ItemsSource = new[] { Strings.DiskTestAllPasses }.Concat(labels).ToArray();
        ChartPass.SelectedIndex = 0;
        ChartPass.Visibility = Visibility.Visible;
        _report = string.Join(Environment.NewLine,
            new[]
            {
                AppInfo.ToolResultTitle(Strings.DiskTestTitle), $"{Strings.DiskTestDrive} — {drive.Label}",
                $"{Strings.DiskTestFileSize} — {size.Label}", Status.Text,
                $"{ReadHeading.Text}\t{ReadValue.Text}\t{ReadRange.Text}",
                $"{WriteHeading.Text}\t{WriteValue.Text}\t{WriteRange.Text}", string.Empty,
                $"{Strings.DiskTestPasses}\t{Strings.DiskTestSequentialRead}\t{Strings.DiskTestSequentialWrite}"
            }.Concat(_completedPasses.Select((pass, index) => $"{PassLabel(index + 1)}\t" +
                $"{FormatRate(pass.Result.ReadMegabytesPerSecond)}\t{FormatRate(pass.Result.WriteMegabytesPerSecond)}")));
        SetRunButton(Strings.SpeedTestRunAgain, active: false);
        CopyButton.IsEnabled = true;
    }

    private void OnChartPassChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = ChartPass.SelectedIndex;
        if (index < 0 || index > _completedPasses.Count) return;
        var overlay = index == 0;
        Chart.SetPasses(overlay
            ? _completedPasses.Select(pass => pass.Traces).ToArray()
            : [_completedPasses[index - 1].Traces], overlay);
        PassLegend.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
        PassLegend.SelectedIndex = 0;
        ReadLegend.SetResourceReference(TextBlock.ForegroundProperty, overlay ? "Muted" : "DiskChartAccent");
        WriteLegend.SetResourceReference(TextBlock.ForegroundProperty, overlay ? "Muted" : "MemoryChartAccent");
    }

    private void OnLegendPassChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChartPass.SelectedIndex == 0)
            Chart.HighlightPass(Math.Max(-1, PassLegend.SelectedIndex - 1));
    }

    private void Stop(CancellationTokenSource run)
    {
        RunButton.IsEnabled = false;
        Status.Text = Strings.StressStopping;
        run.Cancel();
    }

    private void SetRunButton(string label, bool active)
    {
        RunLabel.Text = label;
        RunButton.SetResourceReference(Control.BackgroundProperty, active ? "Raised" : "Accent");
        RunButton.SetResourceReference(Control.ForegroundProperty, active ? "Text" : "AccentButtonText");
    }

    private void ResetResults()
    {
        ReadValue.Text = WriteValue.Text = Missing;
        ReadRange.Text = WriteRange.Text = string.Empty;
        _report = null;
        CopyButton.IsEnabled = false;
        _completedPasses.Clear();
        ChartPass.ItemsSource = null;
        ChartPass.Visibility = Visibility.Collapsed;
        PassLegend.Items.Clear();
        PassLegend.Visibility = Visibility.Collapsed;
        ReadLegend.SetResourceReference(TextBlock.ForegroundProperty, "DiskChartAccent");
        WriteLegend.SetResourceReference(TextBlock.ForegroundProperty, "MemoryChartAccent");
        Chart.SetPasses([]);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_report is not { } report) return;
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, report), true);
            Status.Text = Strings.DiskTestCopied;
        }
        catch (ExternalException)
        {
            Status.Text = Strings.DiskTestCopyFailed;
        }
    }

    private static string FormatRate(double rate) => Strings.Format(Strings.DiskTestRate, rate);

    private static string PassLabel(int pass) => Strings.Format(Strings.DiskTestPassNumber, pass);

    private static (string Median, string Range) Summarize(IEnumerable<double> rates)
    {
        var sorted = rates.Order().ToArray();
        var median = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        return (FormatRate(median), Strings.Format(Strings.DiskTestMinMax, sorted[0], sorted[^1]));
    }

    private sealed class InlineProgress(Action<DiskTestUpdate> report) : IProgress<DiskTestUpdate>
    {
        public void Report(DiskTestUpdate value) => report(value);
    }

    private sealed record DiskPass(DiskTestResult Result, DiskPassTraces Traces);
    private sealed record DriveChoice(string Root, string Label);
    private sealed record TestSize(long Bytes, string Label);
}
