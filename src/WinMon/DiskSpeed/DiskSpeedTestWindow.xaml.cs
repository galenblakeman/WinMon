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
    private CancellationTokenSource? _run;
    private bool _closePending;
    private bool _closed;
    private bool _canRun;
    private string? _report;

    internal DiskSpeedTestWindow(MonitorPreferences preferences,
        Func<string, long, IProgress<DiskTestUpdate>, CancellationToken, DiskTestResult>? measure = null)
    {
        _preferences = preferences;
        _measure = measure ?? DiskBenchmark.Run;
        InitializeComponent();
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
        if (Drives.SelectedItem is null) RefreshSelection();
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
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        _canRun = false;
        FreeSpace.Text = Missing;
        SpaceWarning.Visibility = Visibility.Collapsed;
        if (Drives.SelectedItem is DriveChoice drive && Sizes.SelectedItem is TestSize size)
        {
            try
            {
                var available = new DriveInfo(drive.Root).AvailableFreeSpace;
                FreeSpace.Text = Strings.Format(Strings.CapacityGiB, available / (double)GiB);
                _canRun = available >= size.Bytes;
                SpaceWarning.Visibility = _canRun ? Visibility.Collapsed : Visibility.Visible;
                Status.Text = _canRun ? Strings.SpeedTestReady : string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status.Text = Strings.DiskTestDriveUnavailable;
            }
        }
        else
        {
            Status.Text = Strings.DiskTestNoDrives;
        }

        SetRunButton(Strings.StressStart, active: false);
        RunButton.IsEnabled = _canRun;
    }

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
        RefreshSelection();
        if (!_canRun || Drives.SelectedItem is not DriveChoice drive || Sizes.SelectedItem is not TestSize size)
            return;

        using var run = new CancellationTokenSource();
        _run = run;
        ResetResults();
        Drives.IsEnabled = Sizes.IsEnabled = false;
        SetRunButton(Strings.StressStop, active: true);
        Status.Text = Strings.DiskTestWriting;
        var progress = new Progress<DiskTestUpdate>(update =>
        {
            if (_run != run || run.IsCancellationRequested) return;
            var read = update.Phase == DiskTestPhase.Read;
            if (update.Sample is { } sample)
            {
                (read ? Chart.Reads : Chart.Writes).Add(sample);
                Chart.InvalidateVisual();
            }
            else
            {
                Status.Text = read ? Strings.DiskTestReading : Strings.DiskTestWriting;
            }
        });

        string outcome;
        try
        {
            var result = await Task.Run(() => _measure(drive.Root, size.Bytes, progress, run.Token));
            run.Token.ThrowIfCancellationRequested();
            ReadValue.Text = FormatRate(result.ReadMegabytesPerSecond);
            WriteValue.Text = FormatRate(result.WriteMegabytesPerSecond);
            _report = string.Join(Environment.NewLine, Strings.DiskTestTitle,
                $"{Strings.DiskTestDrive} — {drive.Label}", $"{Strings.DiskTestFileSize} — {size.Label}",
                $"{Strings.DiskTestSequentialRead} — {ReadValue.Text}",
                $"{Strings.DiskTestSequentialWrite} — {WriteValue.Text}");
            outcome = Strings.DiskTestComplete;
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            ResetResults();
            outcome = Strings.StressStopped;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            ResetResults();
            Trace.TraceWarning("DiskSpeedTest.RunFailed: {0}", ex);
            outcome = Strings.DiskTestFailed;
        }
        finally
        {
            _run = null;
            Drives.IsEnabled = Sizes.IsEnabled = true;
        }

        RefreshSelection();
        if (_report is not null) SetRunButton(Strings.SpeedTestRunAgain, active: false);
        CopyButton.IsEnabled = _report is not null;
        Status.Text = outcome;
        if (_closePending) Close();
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
        _report = null;
        CopyButton.IsEnabled = false;
        Chart.Reads.Clear();
        Chart.Writes.Clear();
        Chart.InvalidateVisual();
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

    private sealed record DriveChoice(string Root, string Label);
    private sealed record TestSize(long Bytes, string Label);
}
