using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

internal partial class FlightRecorderWindow
{
    private CancellationTokenSource? _savedIncidentListRead;
    private CancellationTokenSource? _savedIncidentDetailRead;
    private readonly SemaphoreSlim _savedIncidentDetailSlot = new(1, 1);

    internal sealed record SavedIncidentRow(string Path, DateTime LastWriteUtc)
    {
        public string FileName => System.IO.Path.GetFileName(Path);

        public string Label
        {
            get
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(Path);
                var suffix = name.LastIndexOf('.');
                if (suffix >= 0 && name.StartsWith("WinMon-capture_", StringComparison.Ordinal) &&
                    Guid.TryParseExact(name.AsSpan(suffix + 1), "N", out _))
                    name = name[..suffix];
                return $"{LastWriteUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}  ·  {name}";
            }
        }
    }

    internal static SavedIncidentRow[] ListSavedIncidents(string folder, CancellationToken token)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*.wmincident", new EnumerationOptions
                {
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false
                })
                .Where(file =>
                {
                    token.ThrowIfCancellationRequested();
                    return file.Extension.Equals(".wmincident", StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Take(CaptureReports.Keep).Select(file => new SavedIncidentRow(file.FullName, file.LastWriteTimeUtc))
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    private async Task RefreshSavedIncidentsAsync()
    {
        CancelSavedIncidentReads();
        var previous = (SavedIncidentList.SelectedItem as SavedIncidentRow)?.Path;
        SavedIncidentList.ItemsSource = null;
        SavedIncidentStatus.Text = Strings.SavedIncidentsLoading;
        using var cancellation = new CancellationTokenSource();
        _savedIncidentListRead = cancellation;
        try
        {
            var folder = CaptureFolder?.Invoke();
            var rows = folder is null
                ? []
                : await Task.Run(() => ListSavedIncidents(folder, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            SavedIncidentList.ItemsSource = rows;
            SavedIncidentStatus.Text = rows.Length == 0 ? Strings.SavedIncidentsEmpty : Strings.SavedIncidentsNewest;
            if (previous is not null)
                SavedIncidentList.SelectedItem = rows.FirstOrDefault(row => row.Path == previous);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (IsSavedIncidentReadError(ex))
        {
            if (!cancellation.IsCancellationRequested)
                SavedIncidentStatus.Text = Strings.SavedIncidentsFolderUnavailable;
        }
        finally
        {
            if (ReferenceEquals(_savedIncidentListRead, cancellation)) _savedIncidentListRead = null;
        }
    }

    private async void OnSavedIncidentSelected(object sender, SelectionChangedEventArgs e)
    {
        _savedIncidentDetailRead?.Cancel();
        var row = SavedIncidentList.SelectedItem as SavedIncidentRow;
        OpenSavedIncidentButton.IsEnabled = !_fileBusy && row is not null;
        SavedIncidentDetail.Text = "";
        if (row is null) return;

        using var cancellation = new CancellationTokenSource();
        _savedIncidentDetailRead = cancellation;
        try
        {
            await _savedIncidentDetailSlot.WaitAsync(cancellation.Token);
            try
            {
                var recording = await Task.Run(() => IncidentRecording.Load(row.Path), cancellation.Token);
                if (!cancellation.IsCancellationRequested) SavedIncidentDetail.Text = SavedIncidentSummary(recording);
            }
            finally
            {
                _savedIncidentDetailSlot.Release();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (IsSavedIncidentReadError(ex))
        {
            if (!cancellation.IsCancellationRequested) SavedIncidentDetail.Text = Strings.SavedIncidentUnavailable;
        }
        finally
        {
            if (ReferenceEquals(_savedIncidentDetailRead, cancellation)) _savedIncidentDetailRead = null;
        }
    }

    private string SavedIncidentSummary(IncidentRecording recording)
    {
        if (recording.SelectedIndex < 0) return Strings.FlightRecorderEmpty;
        var sample = recording.Observations[recording.SelectedIndex].Sample;
        var trigger = recording.Trigger;
        var metric = CaptureReportText.MetricName(trigger?.Metric ?? recording.Metric, sample.Resources);
        var target = trigger is { Target.Length: > 0 } ? trigger.Target : trigger?.ProcessName;
        var rule = trigger is { ConsecutiveProbes: { } probes }
            ? CaptureReportText.ProbeRule(new CaptureRuleSetting(trigger.Metric, true, trigger.Threshold, probes)
                { Target = trigger.Target }, includeTarget: true)
            : string.IsNullOrWhiteSpace(target) ? metric : $"{metric} · {target}";
        if (trigger is { Metric: CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond })
            rule += " · " + CaptureReportText.Value(trigger.Metric, trigger.Value);
        var selection = Strings.Format(Strings.SavedIncidentSelection, sample.Timestamp.ToLocalTime());
        var coverage = FormatEventCoverage(recording.WindowsEvents, false);
        return string.Join(Environment.NewLine, new[] { selection, rule, coverage }.Where(line => line.Length > 0));
    }

    private void CancelSavedIncidentReads()
    {
        _savedIncidentListRead?.Cancel();
        _savedIncidentDetailRead?.Cancel();
    }

    private async void OnOpenSavedIncident(object sender, RoutedEventArgs e)
    {
        await OpenSelectedSavedIncidentAsync();
    }

    private async void OnSavedIncidentDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SavedIncidentList, source) is ListBoxItem)
            await OpenSelectedSavedIncidentAsync();
    }

    private async void OnSavedIncidentKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !OpenSavedIncidentButton.IsEnabled) return;
        e.Handled = true;
        await OpenSelectedSavedIncidentAsync();
    }

    internal async Task OpenSelectedSavedIncidentAsync()
    {
        if (_fileBusy || SavedIncidentList.SelectedItem is not SavedIncidentRow row) return;
        try
        {
            await OpenRecordingAsync(row.Path);
            Graph.Focus();
        }
        catch (Exception ex) when (IsSavedIncidentReadError(ex))
        {
            FileError(ex);
        }
    }

    internal static bool IsSavedIncidentReadError(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or ArgumentException or NotSupportedException or OverflowException;
    }
}
