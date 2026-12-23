using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SetUICulture("en")]
public sealed class ResourceTrendViewTests
{
    [Test]
    public void TrendRefresh_PreservesTheSelectedMinuteAndReportsClockBreak()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var first = Bucket(end.AddMinutes(-2), 10);
        var selected = Bucket(end.AddMinutes(-1), 20, ResourceTrendBreak.ClockChanged);
        var window = new FlightRecorderWindow([]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, [first, selected]));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(selected.StartUtc);
            window.UpdateTrends(new(1, end.AddSeconds(10), [first, selected, Bucket(end, 30)]));
            Assert.Multiple(() =>
            {
                Assert.That(window.TrendSelection.Text, Does.Contain(Strings.FlightRecorderTrendClockChanged));
                Assert.That(window.TrendGraph.IsVisible, Is.True);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ShowTime_OpensTheDetailedReadingOrItsTrendMinute()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var old = Bucket(end.AddDays(-2), 64);
        MonitorSample[] samples = [.. Enumerable.Range(1, 3).Select(second => new MonitorSample(end.AddSeconds(second), 10 * second, [], 0))];
        var window = new FlightRecorderWindow(samples);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, [old, Bucket(end.AddMinutes(-1), 20)]));

            window.ShowTime(old.StartUtc.AddSeconds(20), CaptureMetric.Cpu, detailed: false);
            Assert.That(window.HistoryMode.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.TrendRange.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.TrendSelection.Text, Does.Contain("64"));

            window.ShowTime(samples[1].Timestamp, CaptureMetric.Cpu, detailed: true);
            Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
            Assert.That(window.Selection, Is.SameAs(samples[1]));
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase("saved")]
    [TestCase("cancelled")]
    [TestCase("failed")]
    [TestCase("empty")]
    public void TrendExport_WritesTheShownRangeAndReportsTheResult(string outcome)
    {
        var folder = Directory.CreateTempSubdirectory("WinMon-trend-export-");
        // A directory cannot be replaced by the exported file.
        var path = outcome == "failed" ? folder.FullName : Path.Combine(folder.FullName, "trends.csv");
        var end = Minute(DateTimeOffset.UtcNow);
        using var operations = new OwnedCsvExportOperations(path, null);
        if (outcome == "cancelled") operations.SaveAction = (_, _) => false;
        using var replacement = CsvExportOperations.OverrideForTests(operations);
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        // The notice is a separate window, so it finds its brushes in the application.
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var added = new[] { "Surface", "Text" }.Where(key => !app.Resources.Contains(key)).ToArray();
        foreach (var key in added) app.Resources[key] = Brushes.Gray;
        var window = new FlightRecorderWindow([]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, outcome == "empty"
                ? [] : [Bucket(end.AddDays(-2), 64), Bucket(end.AddMinutes(-1), 20)]));
            window.HistoryMode.SelectedIndex = 1;
            var notices = new List<string>();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
            timer.Tick += (_, _) =>
            {
                foreach (var dialog in window.OwnedWindows.OfType<MessageDialog>().ToArray())
                {
                    notices.Add(string.Join("\n", TestTree.Logical<TextBlock>(dialog).Select(text => text.Text)));
                    dialog.Close();
                }
            };
            timer.Start();
            try
            {
                window.ExportTrends.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (outcome == "cancelled") Assert.That(window.ExportTrends.IsEnabled, Is.True);
                else TestDispatcher.PumpUntil(() => notices.Count > 0);
            }
            finally
            {
                timer.Stop();
            }

            Assert.That(operations.Saves, Has.Count.EqualTo(outcome == "empty" ? 0 : 1));
            if (outcome != "empty")
                Assert.That(operations.Saves.Single().InitialName, Does.StartWith("winmon-trends-24h-"));
            Assert.That(File.Exists(path), Is.EqualTo(outcome == "saved"));
            if (outcome == "saved")
            {
                Assert.That(notices.Single(), Does.Contain(Strings.Format(Strings.ExportSaved, path)));
                Assert.That(File.ReadAllText(path), Does.Contain("20").And.Not.Contain("64"), "The older minute is out of range.");
            }
            else if (outcome == "empty")
            {
                Assert.That(notices.Single(), Does.Contain(Strings.ExportNoData));
            }
            else if (outcome == "failed")
            {
                Assert.That(notices.Single(), Does.Contain(Strings.Format(Strings.ExportFailed, "")));
            }
        }
        finally
        {
            window.Close();
            foreach (var key in added) app.Resources.Remove(key);
            SynchronizationContext.SetSynchronizationContext(previous);
            folder.Delete(true);
        }
    }

    [Test]
    public void EmptyTrend_ShowsTheRecordingGuidanceWithoutEnablingNavigation()
    {
        var window = new FlightRecorderWindow([]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, DateTimeOffset.UtcNow, []));
            window.HistoryMode.SelectedIndex = 1;
            Assert.Multiple(() =>
            {
                Assert.That(window.TrendCoverage.Text, Is.EqualTo(Strings.FlightRecorderTrendEmpty));
                Assert.That(window.TrendPrevious.IsEnabled, Is.False);
                Assert.That(window.OpenTrendDetail.IsEnabled, Is.False);
                Assert.That(window.ExportTrends.IsEnabled, Is.False);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void TrendSelection_UsesNoReadingForAnEmptyMinute()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var window = new FlightRecorderWindow([]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end,
            [
                new ResourceTrendBucket(end.AddMinutes(-1), new Dictionary<ResourceTrendMetric, ResourceTrendValue>())
            ]));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(end.AddMinutes(-1));
            Assert.That(window.TrendSelection.Text, Does.Contain(Strings.FlightRecorderTrendNoReading));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void TrendDetailLink_RequiresARelevantNonGapSampleInTheSelectedMinute()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var timestamp = end.AddMinutes(-1).AddSeconds(30);
        var valid = Sample(timestamp, false, 40);
        var gap = Sample(timestamp, true, 40);
        Assert.Multiple(() =>
        {
            Assert.That(DetailEnabled([valid], end), Is.True);
            Assert.That(DetailEnabled([gap], end), Is.False);
            Assert.That(DetailEnabled([], end), Is.False);
        });
    }

    [Test]
    public void TrendDetailLink_OpensTheNearestDetailedObservation()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var sample = Sample(end.AddMinutes(-1).AddSeconds(30), false, 40);
        var window = new FlightRecorderWindow([sample]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, [Bucket(end.AddMinutes(-1), 40)]));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(end.AddMinutes(-1));
            window.OpenTrendDetail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Multiple(() =>
            {
                Assert.That(window.HistoryMode.SelectedIndex, Is.Zero);
                Assert.That(window.Selection, Is.SameAs(sample));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(ResourceTrendMetric.PrimaryDiskActive, "c:", true)]
    [TestCase(ResourceTrendMetric.PrimaryDiskLatency, "C:", true)]
    [TestCase(ResourceTrendMetric.PrimaryDiskActive, "", false)]
    [TestCase(ResourceTrendMetric.Receive, "net", true)]
    [TestCase(ResourceTrendMetric.Receive, "different", false)]
    [TestCase(ResourceTrendMetric.Gpu, "gpu", true)]
    [TestCase(ResourceTrendMetric.Cpu, "", true)]
    [TestCase(ResourceTrendMetric.Cpu, "unexpected", false)]
    public void MachineTrendRequiresTheIdentityForItsOwnResource(ResourceTrendMetric metric,
        string archivedDevice, bool expected)
    {
        var resources = new ResourceSample { DiskName = "C:", NetworkId = "NET", GpuId = "GPU" };
        Assert.That(FlightRecorderWindow.MatchesTrendDevice(resources, metric, archivedDevice), Is.EqualTo(expected));
    }

    [Test]
    public void MachineDiskTrendOpensMatchingDeviceEvenWhenAnotherDiskIsCloser()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var near = Sample(end.AddSeconds(-30), false, 40) with
        {
            Resources = new ResourceSample { DiskName = "D:", DiskActivePercent = 80 }
        };
        var match = Sample(end.AddSeconds(-25), false, 30) with
        {
            Resources = new ResourceSample { DiskName = "C:", DiskActivePercent = 30 }
        };
        var minute = end.AddMinutes(-1);
        var window = new FlightRecorderWindow([near, match]);
        try
        {
            Show(window);
            window.ConfigureTrendSources(defaultToMachine: true);
            var disk = new ResourceTrendValue(1800, 60, 30, 30, "c:", ResourceTrendBreak.None)
                { DeviceId = "c:" };
            window.UpdateTrends(new(3, end, [new ResourceTrendBucket(minute,
                new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [ResourceTrendMetric.PrimaryDiskActive] = disk })]));
            window.HistoryMode.SelectedIndex = 1;
            window.TrendMetric.SelectedItem = Strings.FlightRecorderTrendPrimaryDisk;
            window.SelectTrendMinuteForFixture(minute);
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.True);
            window.OpenTrendDetail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(window.Selection, Is.SameAs(match));
        }
        finally { window.Close(); }
    }

    [Test]
    public void TrendDetailLink_IsDisabledForAnOpenedIncident()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var sample = Sample(end.AddMinutes(-1).AddSeconds(30), false, 40);
        var window = new FlightRecorderWindow([sample]);
        try
        {
            Show(window);
            window.OpenRecording(new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                [new IncidentObservation(sample, null, [], null, null)], CaptureMetric.Cpu, 0), "saved.wmincident");
            window.UpdateTrends(new(1, end, [Bucket(end.AddMinutes(-1), 40)]));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(end.AddMinutes(-1));
            Assert.That(window.OpenTrendDetail.IsEnabled, Is.False);
        }
        finally
        {
            window.Close();
        }
    }

    private static ResourceTrendBucket Bucket(DateTimeOffset start, double value,
        ResourceTrendBreak trendBreak = ResourceTrendBreak.None)
    {
        return new ResourceTrendBucket(start, new Dictionary<ResourceTrendMetric, ResourceTrendValue>
        {
            [ResourceTrendMetric.Cpu] = new(value * 60, 60, value, value, "", trendBreak)
        });
    }

    [Test]
    public void TrendRefresh_KeepsSevenDayRangeResourceAndSelectedGap()
    {
        var end = Minute(DateTimeOffset.UtcNow);
        var gap = end.AddDays(-2);
        var window = new FlightRecorderWindow([]);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, [Bucket(end.AddDays(-3), 10), Bucket(end.AddMinutes(-1), 20)]));
            window.HistoryMode.SelectedIndex = 1;
            window.TrendRange.SelectedIndex = 1;
            window.TrendMetric.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(gap);
            window.UpdateTrends(new(1, end.AddSeconds(10), [Bucket(end.AddDays(-3), 10), Bucket(end, 30)]));
            Assert.Multiple(() =>
            {
                Assert.That(window.TrendRange.SelectedIndex, Is.EqualTo(1));
                Assert.That(window.TrendMetric.SelectedIndex, Is.EqualTo(1));
                Assert.That(window.TrendSelection.Text, Does.Contain(gap.ToLocalTime().ToString("G")));
                Assert.That(window.TrendSelection.Text, Does.Contain(Strings.FlightRecorderTrendNoReading));
            });
        }
        finally
        {
            window.Close();
        }
    }

    private static bool DetailEnabled(IReadOnlyList<MonitorSample> samples, DateTimeOffset end)
    {
        var window = new FlightRecorderWindow(samples);
        try
        {
            Show(window);
            window.UpdateTrends(new(1, end, [Bucket(end.AddMinutes(-1), 40)]));
            window.HistoryMode.SelectedIndex = 1;
            window.SelectTrendMinuteForFixture(end.AddMinutes(-1));
            return window.OpenTrendDetail.IsEnabled;
        }
        finally
        {
            window.Close();
        }
    }

    private static MonitorSample Sample(DateTimeOffset timestamp, bool gap, double cpu)
    {
        return new MonitorSample(timestamp, cpu, [], 0, gap)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample { UsedMemoryBytes = 1 }
        };
    }

    private static void Show(Window window)
    {
        window.Resources["Surface"] = Brushes.Black;
        window.Resources["Text"] = Brushes.White;
        window.Show();
        window.UpdateLayout();
    }

    private static DateTimeOffset Minute(DateTimeOffset value)
    {
        return new DateTimeOffset(value.UtcDateTime.AddTicks(
            -(value.UtcDateTime.Ticks % TimeSpan.TicksPerMinute)));
    }
}
