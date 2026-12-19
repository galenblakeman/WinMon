using System.Windows;
using MonCore.Monitoring;

namespace WinMon.Controls;

internal partial class FlightRecorderWindow
{
    private IncidentDiskTrace? _diskTrace;

    private void SetDiskTrace(IncidentDiskTrace? trace)
    {
        _diskTrace = trace;
        if (trace is null && Views.SelectedItem == DiskTraceTab) Views.SelectedIndex = 1;
        DiskTraceTab.Visibility = trace is null ? Visibility.Collapsed : Visibility.Visible;
        DiskTraceSummary.Text = "";
        DiskTraceCoverage.Text = "";
        DiskTraceProcesses.ItemsSource = null;
        if (trace is null) return;

        if (trace.Status is not (IncidentDiskTraceStatus.Recorded or IncidentDiskTraceStatus.Shortened))
        {
            DiskTraceSummary.Text = Strings.Format(trace.Status switch
            {
                IncidentDiskTraceStatus.RequiresAdministrator => Strings.DiskTraceRequiresAdministrator,
                IncidentDiskTraceStatus.VolumeUnavailable => Strings.DiskTraceVolumeUnavailable,
                IncidentDiskTraceStatus.Busy => Strings.DiskTraceBusy,
                _ => Strings.DiskTraceUnavailable
            }, trace.Volume);
            return;
        }

        ShowRecordedDiskTrace(trace);
    }

    private void ShowRecordedDiskTrace(IncidentDiskTrace trace)
    {
        DiskTraceSummary.Text = Strings.Format(Strings.DiskTraceSummary, trace.Volume,
            trace.StartUtc?.ToLocalTime(), trace.EndUtc?.ToLocalTime(), trace.Processes.Sum(row => row.Operations),
            trace.ObservedOperations);
        var attributed = trace.Processes.Sum(row => row.ReadBytes + row.WriteBytes);
        DiskTraceCoverage.Text = Strings.Format(Strings.DiskTraceCoverage, UsageText.Bytes(attributed),
            UsageText.Bytes(trace.ObservedBytes), trace.BoundaryOperations, trace.EventsLost);
        if (trace.Status == IncidentDiskTraceStatus.Shortened || trace.LimitsReached || trace.EventsLost > 0)
            DiskTraceCoverage.Text += " · " + Strings.DiskTracePartial;
        DiskTraceProcesses.ItemsSource = trace.Processes.Select(row => new
        {
            row.Name, row.ProcessId, row.Operations,
            Read = UsageText.Bytes(row.ReadBytes), Write = UsageText.Bytes(row.WriteBytes)
        }).ToArray();
    }

    private IncidentDiskTrace? DiskTraceInRecording(IncidentObservation[] observations, bool entire)
    {
        if (entire) return _diskTrace;
        return _diskTrace is { StartUtc: { } start, EndUtc: { } end } && observations.Length > 0 &&
               observations.Min(row => row.Sample.Timestamp) <= start &&
               observations.Max(row => row.Sample.Timestamp) >= end
            ? _diskTrace
            : null;
    }
}
