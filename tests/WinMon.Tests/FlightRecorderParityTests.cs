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
