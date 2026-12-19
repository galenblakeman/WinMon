using System.Diagnostics;
using System.Globalization;
using System.Windows;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class FlightRecorderParityTests
{
    [TestCase(IncidentDiskTraceStatus.Recorded, false)]
    [TestCase(IncidentDiskTraceStatus.Shortened, true)]
    public void SwitchingRecordingsClearsDiskTraceRowsAndCoverage(IncidentDiskTraceStatus status, bool partial)
    {
        var first = new MonitorSample(DateTimeOffset.UnixEpoch, 10, [], 0);
        var end = first with { Timestamp = first.Timestamp.AddSeconds(8) };
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(first, null, [], null, null), new(end, null, [], null, null)], CaptureMetric.Cpu, 0)
        {
            DiskTrace = new("C:", status, first.Timestamp, end.Timestamp, 3, 8_192, 0, 0, false,
                [new(12, 4, "Example process", 2, 1_024, 2_048)])
        };
        var window = new FlightRecorderWindow([first, end]);
        try
        {
            window.OpenRecording(recording, "recorded.wmincident");
            Assert.That(window.DiskTraceTab.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(window.DiskTraceProcesses.Items.Count, Is.EqualTo(1));
            Assert.That(window.DiskTraceCoverage.Text.Contains(Strings.DiskTracePartial, StringComparison.Ordinal),
                Is.EqualTo(partial));
            Assert.That(window.Recording().DiskTrace, Is.EqualTo(recording.DiskTrace));
            window.Views.SelectedItem = window.DiskTraceTab;

            window.OpenRecording(recording with
            {
                DiskTrace = IncidentDiskTrace.Missing("C:", IncidentDiskTraceStatus.Busy)
            }, "busy.wmincident");
            Assert.That(window.DiskTraceSummary.Text, Is.EqualTo(Strings.Format(Strings.DiskTraceBusy, "C:")));
            Assert.That(window.DiskTraceCoverage.Text, Is.Empty);
            Assert.That(window.DiskTraceProcesses.Items, Is.Empty);

            window.Views.SelectedItem = window.DiskTraceTab;
            window.Update([first, end]);
            Assert.That(window.Views.SelectedItem, Is.Not.SameAs(window.DiskTraceTab));
            Assert.That(window.DiskTraceTab.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(window.DiskTraceSummary.Text, Is.Empty);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void FrozenHistoryUsesRecordingEndAcrossSelectionReopenAndRefresh()
    {
        var first = new MonitorSample(DateTimeOffset.UnixEpoch, 10, [], 0);
        var end = first with { Timestamp = first.Timestamp.AddSeconds(60), TotalCpuPercent = 80 };
        var window = new FlightRecorderWindow([first, end]);
        try
        {
            AssertEnd(end);
            window.Select(0);
            AssertEnd(end);
            var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                new[] { first, end }.Select(sample => new IncidentObservation(sample, null, [], null, null)).ToArray(),
                CaptureMetric.Cpu, 0);
            window.OpenRecording(recording, "saved.wmincident");
            AssertEnd(end);
            var next = end with { Timestamp = end.Timestamp.AddSeconds(60) };
            window.Update([end, next]);
            AssertEnd(next);
        }
        finally
        {
            window.Close();
        }

        void AssertEnd(MonitorSample sample)
        {
            Assert.That(window.Graph.TimeAxisLabel(0),
                Is.EqualTo(sample.Timestamp.ToString("T", CultureInfo.CurrentCulture)).And.Not.EqualTo(Strings.Now));
        }
    }
}
