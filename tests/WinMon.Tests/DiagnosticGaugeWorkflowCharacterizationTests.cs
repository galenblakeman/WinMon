using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void ArcReadoutsStayCenteredInFullAndCompactColumns(
        [Values(1000d, 836d)] double width, [Values] bool compact,
        [Values] bool secondaryDrive, [Values("Dark", "Light")] string theme,
        [Values(GaugeStyle.Bowl, GaugeStyle.Needle, GaugeStyle.SegmentedArc)]
        GaugeStyle style)
    {
        using var fixture = new PinsDiagnosticScope(_directory);
        var window = new MainWindow(true)
        {
            Preferences = new MonitorPreferences
            {
                Theme = theme, GaugeStyle = style, PrimaryDrive = "C:",
                SecondaryDrive = secondaryDrive ? "D:" : null
            }
        };
        window.Session.History.Add(new MonitorSample(DateTimeOffset.UnixEpoch, 50, [], 0)
        {
            Resources = new ResourceSample
            {
                TotalMemoryBytes = 1000, UsedMemoryBytes = 500,
                DiskName = "C:", DiskActivePercent = 50,
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = 50,
                GpuPercent = 50
            }
        });
        window.ApplyTheme();
        window.SetCompactView(compact);
        window.RefreshVisiblePresentation();
        var readouts = window.CompactTiles
            .Where(tile => secondaryDrive || tile.Source != window.SecondaryDiskMetric)
            .Select(tile => compact ? tile.Readout : tile.Source).ToArray();
        foreach (var readout in readouts)
        {
            readout.ShowValue("50", "%");
            readout.ShowGauge(50, 80, 100);
        }

        var visual = (FrameworkElement)window.Content;
        visual.Measure(new Size(width, compact ? MainWindow.CompactHeight : 840));
        visual.Arrange(new Rect(0, 0, width, compact ? MainWindow.CompactHeight : 840));
        visual.UpdateLayout();
        Assert.That(readouts, Has.Length.EqualTo(secondaryDrive ? 6 : 5));
        foreach (var readout in readouts)
        {
            var tile = compact ? (FrameworkElement)readout.Parent : readout;
            var strip = (Grid)tile.Parent;
            var column = Grid.GetColumn(tile);
            var center = strip.ColumnDefinitions.Take(column).Sum(part => part.ActualWidth) +
                         strip.ColumnDefinitions[column].ActualWidth / 2;
            var gaugeCenter = readout.Gauge.TranslatePoint(readout.Gauge.ArcBounds().Center, strip).X;
            var valueCenter = readout.ValueLabel.TranslatePoint(
                new Point(readout.ValueLabel.ActualWidth / 2, 0), strip).X;
            Assert.Multiple(() =>
            {
                Assert.That(readout.ActualWidth, Is.GreaterThan(0), readout.Label);
                Assert.That(gaugeCenter, Is.EqualTo(center).Within(0.5 + 1e-9), readout.Label + " gauge");
                Assert.That(valueCenter, Is.EqualTo(center).Within(0.5 + 1e-9), readout.Label + " value");
            });
        }

        Assert.That(window.SamplingTask, Is.Null);
        Assert.That(window.IsVisible, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void HistoryGaugesChartThePeakWindowWithGapsAndOtherDevicesLeftOut(bool compact)
    {
        using var fixture = new PinsDiagnosticScope(_directory);
        var window = new MainWindow(true)
        {
            Preferences = new MonitorPreferences
            {
                GaugeStyle = GaugeStyle.HistoryLine, GaugePeakWindowSeconds = 60, PrimaryDrive = "C:"
            }
        };
        for (var i = 0; i <= 90; i++)
            window.Session.History.Add(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(i), i, [], 0, i == 50)
            {
                Resources = new ResourceSample { DiskName = i < 80 ? "E:" : "C:", DiskActivePercent = 40 }
            });
        window.ApplyTheme();
        window.SetCompactView(compact);
        window.RefreshVisiblePresentation();
        MetricReadout Shown(MetricReadout source)
        {
            return compact ? window.CompactTiles.Single(tile => tile.Source == source).Readout : source;
        }

        var cpu = Shown(window.CpuMetric).Gauge.History;
        var disk = Shown(window.DiskMetric).Gauge.History;
        Assert.Multiple(() =>
        {
            Assert.That(cpu, Has.Count.EqualTo(61));
            Assert.That(cpu[0].Level, Is.EqualTo(0.3));
            Assert.That(cpu[^1].Level, Is.EqualTo(0.9));
            Assert.That(cpu[^1].Seconds - cpu[0].Seconds, Is.EqualTo(60).Within(1e-6));
            Assert.That(cpu[20].Level, Is.Null, "A sampling gap breaks the chart.");
            Assert.That(disk.Count(point => point.Level is not null), Is.EqualTo(11), "Only drive C: is charted.");
            Assert.That(Shown(window.GpuMetric).Gauge.Visibility, Is.EqualTo(Visibility.Hidden));
        });
    }
}