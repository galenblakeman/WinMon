using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class TrendDetailCharacterizationTests
{
    private static readonly DateTimeOffset Start = new(2025, 2, 11, 12, 0, 0, TimeSpan.Zero);

    private static readonly ResourceTrendMetric[] Metrics =
    [
        ResourceTrendMetric.Cpu, ResourceTrendMetric.MemoryBytes,
        ResourceTrendMetric.CommitUtilizationPercent, ResourceTrendMetric.PagingReadsPerSecond,
        ResourceTrendMetric.PrimaryDiskActive, ResourceTrendMetric.SecondaryDiskActive, ResourceTrendMetric.Receive,
        ResourceTrendMetric.Gpu
    ];

    private static MonitorSample Sample(double second, ResourceTrendMetric metric, double? value)
    {
        var resources = new ResourceSample
        {
            UsedMemoryBytes = 99, TotalMemoryBytes = 1000, DiskActivePercent = 99,
            SecondaryDiskActivePercent = 99, ReceiveBytesPerSecond = 99, GpuPercent = 99
        };
        resources = metric switch
        {
            ResourceTrendMetric.MemoryBytes => resources with
            {
                UsedMemoryBytes = value is { } used ? (ulong)used : null
            },
            ResourceTrendMetric.CommitUtilizationPercent => resources with
            {
                CommittedBytes = value is { } commit ? (ulong)commit : null, CommitLimitBytes = 100
            },
            ResourceTrendMetric.PagingReadsPerSecond => resources with { PagingReadsPerSecond = value },
            ResourceTrendMetric.PrimaryDiskActive => resources with { DiskActivePercent = value },
            ResourceTrendMetric.SecondaryDiskActive => resources with { SecondaryDiskActivePercent = value },
            ResourceTrendMetric.Receive => resources with { ReceiveBytesPerSecond = value },
            ResourceTrendMetric.Gpu => resources with { GpuPercent = value },
            _ => resources
        };
        return new(Start.AddSeconds(second), metric == ResourceTrendMetric.Cpu ? value : 99, [], 0,
                MonotonicTimestamp: (long)((100 + second) * Stopwatch.Frequency))
            { Resources = resources, IntervalSeconds = 1 };
    }

    private static void SelectMinute(FlightRecorderWindow window, ResourceTrendMetric metric)
    {
        var values = Metrics.ToDictionary(item => item,
            _ => new ResourceTrendValue(600, 60, 10, 10, "", ResourceTrendBreak.None));
        window.UpdateTrends(new(1, Start.AddMinutes(1), [new ResourceTrendBucket(Start, values)]));
        window.HistoryMode.SelectedIndex = 1;
        window.TrendMetric.SelectedIndex = Array.IndexOf(Metrics, metric);
        window.SelectTrendMinuteForFixture(Start);
    }

    private static void Open(FlightRecorderWindow window)
    {
        window.OpenTrendDetail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [Test]
    public void RecordedPeakOpensExactSampleInsteadOfMinuteMidpoint()
    {
        var peak = Sample(5, ResourceTrendMetric.Cpu, 98);
        var midpoint = Sample(30, ResourceTrendMetric.Cpu, 4);
        var archive = new ResourceTrendArchive();
        archive.Add(peak);
        archive.Add(midpoint);
        var window = new FlightRecorderWindow([peak, midpoint]);
        try
        {
            window.UpdateTrends(archive.Snapshot(Start.AddMinutes(1)));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(Start);
            Assert.That(window.TrendSelection.Text, Does.Contain("Peak 98.0%"));
            Open(window);
            Assert.That(window.Selection, Is.SameAs(peak));
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(ResourceTrendMetric.CommitUtilizationPercent, "96.0%")]
    [TestCase(ResourceTrendMetric.PagingReadsPerSecond, "96.0/s")]
    public void MemoryPressureTrendsShowTheirOwnUnitsAndOpenTheirExactPeak(ResourceTrendMetric metric, string peakText)
    {
        var peak = Sample(5, metric, 96);
        var midpoint = Sample(30, metric, 4);
        var archive = new ResourceTrendArchive();
        archive.Add(peak);
        archive.Add(midpoint);
        var window = new FlightRecorderWindow([peak, midpoint]);
        try
        {
            window.UpdateTrends(archive.Snapshot(Start.AddMinutes(1)));
            window.HistoryMode.SelectedIndex = 1;
            Assert.That(window.TrendMetric.Items.Cast<string>(),
                Does.Contain(Strings.FlightRecorderTrendPhysicalMemory));
            window.TrendMetric.SelectedItem = metric == ResourceTrendMetric.CommitUtilizationPercent
                ? Strings.FlightRecorderTrendCommitUtilization
                : Strings.DetailPagingReads;
            window.SelectTrendMinuteForFixture(Start);
            Assert.That(window.TrendSelection.Text, Does.Contain(peakText));
            Open(window);
            Assert.That(window.Selection, Is.SameAs(peak));
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NetworkDetailUsesTheHigherSendPeakUnlessTheReceivePeakWasClicked(bool clickReceivePeak)
    {
        var receive = Sample(5, ResourceTrendMetric.Receive, 150);
        var send = Sample(30, ResourceTrendMetric.Receive, 10);
        send = send with { Resources = send.Resources with { SendBytesPerSecond = 300 } };
        var bucket = new ResourceTrendBucket(Start, new Dictionary<ResourceTrendMetric, ResourceTrendValue>
        {
            [ResourceTrendMetric.Receive] = new(160, 2, 10, 150, "", ResourceTrendBreak.None)
                { PeakUtcTicks = receive.Timestamp.UtcTicks },
            [ResourceTrendMetric.Send] = new(310, 2, 10, 300, "", ResourceTrendBreak.None)
                { PeakUtcTicks = send.Timestamp.UtcTicks }
        });
        var window = new FlightRecorderWindow([receive, send]);
        try
        {
            window.UpdateTrends(new(3, Start.AddMinutes(1), [bucket]));
            window.HistoryMode.SelectedIndex = 1;
            window.TrendMetric.SelectedIndex = Array.IndexOf(Metrics, ResourceTrendMetric.Receive);
            if (clickReceivePeak)
            {
                var graph = window.TrendGraph;
                graph.SetData([bucket], ResourceTrendMetric.Receive, Start, Start.AddMinutes(1), null);
                graph.Measure(new Size(400, 200));
                graph.Arrange(new Rect(0, 0, 400, 200));
                var plot = graph.PlotBounds();
                graph.SelectAt(new Point(plot.Left + 1, plot.Top + plot.Height / 2));
            }
            else
            {
                window.SelectTrendMinuteForFixture(Start);
            }

            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);

            Assert.That(window.Selection, Is.SameAs(clickReceivePeak ? receive : send));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void HistoryShowsProbeRepliesAndTimeoutsAlongsideNetworkTraffic()
    {
        var reply = WithProbe(5, NetworkProbeOutcome.Reply, 24);
        var timeout = WithProbe(10, NetworkProbeOutcome.Timeout, null);
        var archive = new ResourceTrendArchive();
        archive.Add(reply);
        archive.Add(timeout);
        var window = new FlightRecorderWindow([reply, timeout]);
        try
        {
            window.Metric.SelectedItem = Strings.Network;
            window.Select(0);
            Assert.That(window.SelectedProbe.Text, Does.Contain("router.example").And.Contain("24 ms"));
            window.Select(1);
            Assert.That(window.SelectedProbe.Text, Does.Contain(Strings.NetworkProbeTimedOut));
            Assert.That(window.Graph.Markers.Select(marker => marker.Tag), Does.Contain(timeout));

            window.UpdateTrends(archive.Snapshot(Start.AddMinutes(1)));
            window.HistoryMode.SelectedIndex = 1;
            window.TrendMetric.SelectedItem = Strings.Network;
            window.SelectTrendMinuteForFixture(Start);
            Assert.Multiple(() =>
            {
                Assert.That(window.TrendProbeDetails.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(window.TrendProbeSummary.Text,
                    Does.Contain("router.example").And.Contain("24 ms").And.Contain("Timeouts 1"));
                Assert.That(window.TrendLegend.Text, Does.Contain(Strings.NetworkProbeTimeoutLegend));
            });
            window.TrendMetric.SelectedItem = Strings.CPU;
            Assert.That(window.TrendProbeDetails.Visibility, Is.EqualTo(Visibility.Collapsed));
        }
        finally
        {
            window.Close();
        }

        static MonitorSample WithProbe(int second, NetworkProbeOutcome outcome, long? latency)
        {
            var sample = Sample(second, ResourceTrendMetric.Receive, 4000);
            return sample with
            {
                Resources = sample.Resources with
                {
                    NetworkId = "eth", NetworkName = "Ethernet", NetworkProbe = new("router.example", outcome, latency)
                }
            };
        }
    }

    [Test]
    public void SavedIncidentOnlyAttributesAnExactPeakAndRetainsItsContributors()
    {
        var peak = Sample(5, ResourceTrendMetric.Cpu, 98) with { Processes = [new(72, 123, "worker", 90)] };
        var trigger = Sample(8, ResourceTrendMetric.Cpu, 80);
        var folder = Path.Combine(Path.GetTempPath(), "WinMon.TrendIncident." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var id = Guid.NewGuid();
            var report = CaptureReports.Write(folder, trigger.Timestamp, CaptureMetric.Memory,
                CaptureReports.FirstLine(id) + "\n");
            var path = CaptureReports.IncidentPath(report, id.ToString("N"));
            new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                    [new(peak, null, [], null, null), new(trigger, null, [], null, null)], CaptureMetric.Memory, 1)
                .Save(path);
            var point = new ResourceTrendValue(98, 1, 98, 98, "", ResourceTrendBreak.None)
                { PeakUtcTicks = peak.Timestamp.UtcTicks };

            var found = FlightRecorderWindow.FindTrendIncident(folder, ResourceTrendMetric.Cpu, point);

            Assert.That(found, Is.Not.Null);
            var recording = found!.Value.Recording;
            Assert.Multiple(() =>
            {
                Assert.That(recording.Metric, Is.EqualTo(CaptureMetric.Cpu));
                Assert.That(recording.Observations[recording.SelectedIndex].Sample.Processes.Single().Name,
                    Is.EqualTo("worker"));
                Assert.That(
                    FlightRecorderWindow.FindTrendIncident(folder, ResourceTrendMetric.Cpu,
                        point with { Maximum = 99 }), Is.Null);
                Assert.That(FlightRecorderWindow.FindTrendIncident(folder, ResourceTrendMetric.Cpu,
                    point with { PeakUtcTicks = peak.Timestamp.AddSeconds(1).UtcTicks }), Is.Null);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TrendDetailUsesSavedIncidentsWhenThePeakIsOutsideRetainedHistory(bool saveIncident)
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.TrendDetail.");
        var peak = Sample(5, ResourceTrendMetric.Cpu, 98);
        var previousContext = SynchronizationContext.Current;
        FlightRecorderWindow? window = null;
        try
        {
            if (saveIncident)
            {
                var id = Guid.NewGuid();
                var report = CaptureReports.Write(folder.FullName, peak.Timestamp, CaptureMetric.Cpu,
                    CaptureReports.FirstLine(id) + Environment.NewLine);
                new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                        [new IncidentObservation(peak, null, [], null, null)], CaptureMetric.Memory, 0)
                    .Save(CaptureReports.IncidentPath(report, id.ToString("N")));
            }

            var archive = new ResourceTrendArchive();
            archive.Add(peak);
            window = new FlightRecorderWindow([]) { CaptureFolder = () => folder.FullName };
            window.UpdateTrends(archive.Snapshot(Start.AddMinutes(1)));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(Start);
            Assert.That(window.OpenTrendDetail.Content, Is.EqualTo(Strings.FlightRecorderTrendFindIncident));
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);

            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            Open(window);
            PumpUntil(() => saveIncident ? window.HistoryMode.SelectedIndex == 0 : window.OpenTrendDetail.IsEnabled);

            if (saveIncident)
            {
                Assert.That(window.Selection?.Timestamp, Is.EqualTo(peak.Timestamp));
                Assert.That(window.Recording().Metric, Is.EqualTo(CaptureMetric.Cpu));
            }
            else
            {
                Assert.That(window.HistoryMode.SelectedIndex, Is.EqualTo(1));
                Assert.That(window.TrendSelection.Text, Does.EndWith(Strings.FlightRecorderTrendIncidentMissing));
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            window?.Close();
            folder.Delete(true);
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        if (condition()) return;
        var frame = new DispatcherFrame();
        var deadline = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => frame.Continue = !condition() && deadline.Elapsed < TimeSpan.FromSeconds(5);
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        Assert.That(condition(), Is.True, "The background incident lookup did not finish.");
    }

    [Test]
    public void EachMetricRequiresItsOwnReadingAndAcceptsZero(
        [Values(ResourceTrendMetric.Cpu, ResourceTrendMetric.MemoryBytes, ResourceTrendMetric.PrimaryDiskActive,
            ResourceTrendMetric.SecondaryDiskActive, ResourceTrendMetric.Receive, ResourceTrendMetric.Gpu)]
        ResourceTrendMetric metric,
        [Values(null, 0d, 42d)] double? value)
    {
        var farther = Sample(10, metric, 7);
        var center = Sample(30, metric, value);
        var window = new FlightRecorderWindow([farther, center]);
        try
        {
            SelectMinute(window, metric);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
            Assert.That(window.Selection, Is.SameAs(value is null ? farther : center));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void NetworkDetailUsesUploadWhenDownloadIsMissing([Values(null, 0d, 42d)] double? upload)
    {
        var farther = Sample(10, ResourceTrendMetric.Receive, 7);
        var center = Sample(30, ResourceTrendMetric.Receive, null);
        center = center with { Resources = center.Resources with { SendBytesPerSecond = upload } };
        var window = new FlightRecorderWindow([farther, center]);
        try
        {
            SelectMinute(window, ResourceTrendMetric.Receive);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);
            Assert.That(window.Selection, Is.SameAs(upload is null ? farther : center));
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void UnavailableMetricDisablesDetailUntilReadingArrives(
        [Values(ResourceTrendMetric.Cpu, ResourceTrendMetric.MemoryBytes, ResourceTrendMetric.PrimaryDiskActive,
            ResourceTrendMetric.SecondaryDiskActive, ResourceTrendMetric.Receive, ResourceTrendMetric.Gpu)]
        ResourceTrendMetric metric)
    {
        var missing = Sample(30, metric, null);
        var available = Sample(30, metric, 0);
        var window = new FlightRecorderWindow([missing]);
        try
        {
            SelectMinute(window, metric);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.False);
            Open(window);
            Assert.That(window.HistoryMode.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.Selection, Is.SameAs(missing));
            window.Update([available]);
            SelectMinute(window, metric);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);
            Assert.That(window.Selection, Is.SameAs(available));
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(-1L, false)]
    [TestCase(0L, true)]
    [TestCase(TimeSpan.TicksPerMinute - 1, true)]
    [TestCase(TimeSpan.TicksPerMinute, false)]
    public void MinuteBoundsAreHalfOpenAfterConvertingToUtc(long ticks, bool enabled)
    {
        var sample = Sample(30, ResourceTrendMetric.Cpu, 42) with
        {
            Timestamp = Start.AddTicks(ticks).ToOffset(TimeSpan.FromMinutes(330))
        };
        var window = new FlightRecorderWindow([sample]);
        try
        {
            SelectMinute(window, ResourceTrendMetric.Cpu);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.EqualTo(enabled));
            Open(window);
            Assert.That(window.HistoryMode.SelectedIndex, Is.EqualTo(enabled ? 0 : 1));
            Assert.That(window.Selection, Is.SameAs(sample));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void NearestReadingSkipsGapsAndKeepsTheFirstEqualDistance([Values(false, true)] bool centerIsGap)
    {
        var early = Sample(10, ResourceTrendMetric.Cpu, 1);
        var before = Sample(29, ResourceTrendMetric.Cpu, 2);
        var center = Sample(30, ResourceTrendMetric.Cpu, 3) with { IsGap = centerIsGap };
        var after = Sample(31, ResourceTrendMetric.Cpu, 4);
        var late = Sample(59, ResourceTrendMetric.Cpu, 5);
        var window = new FlightRecorderWindow([early, before, center, after, late]);
        try
        {
            SelectMinute(window, ResourceTrendMetric.Cpu);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);
            Assert.That(window.Selection, Is.SameAs(centerIsGap ? before : center));
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void OpenedRecordingCannotLinkUntilLiveHistoryReplacesIt()
    {
        var sample = Sample(30, ResourceTrendMetric.Cpu, 42);
        var window = new FlightRecorderWindow([sample]);
        try
        {
            SelectMinute(window, ResourceTrendMetric.Cpu);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            window.OpenRecording(new(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                [new IncidentObservation(sample, null, [], null, null)], CaptureMetric.Cpu, 0), "saved.wmincident");
            SelectMinute(window, ResourceTrendMetric.Cpu);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.False);
            Open(window);
            Assert.That(window.HistoryMode.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.Selection, Is.SameAs(sample));
            window.Update([sample]);
            SelectMinute(window, ResourceTrendMetric.Cpu);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            Open(window);
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
            Assert.That(window.Selection, Is.SameAs(sample));
        }
        finally
        {
            window.Close();
        }
    }
}