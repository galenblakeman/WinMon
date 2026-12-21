using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void ReviewingSecondaryReadingsUseOnlyTheSelectedInterval()
    {
        using var fixture = new UpdateUi(_directory, true);
        var window = fixture.Window;
        window.Preferences = window.Preferences with { TemperatureUnit = TemperatureUnit.Fahrenheit };
        var resource = new ResourceSample
        {
            CpuClockMhz = 4200,
            CpuTemperature = new(Guid.NewGuid(), "cpu", "CPU", "package", "Package", 58, "fixture"),
            UsedMemoryBytes = 9_126_805_504, TotalMemoryBytes = 34_359_738_368,
            GpuId = "selected", GpuGraphicsClockMhz = 420,
            GpuThermals = [new("other", "Other GPU", 90, null, null, null, null),
                new("selected", "Selected GPU", 46, null, null, null, null)],
            DiskName = "C:", DiskBytesPerSecond = 1_200_000,
            SecondaryDiskName = "D:", SecondaryDiskBytesPerSecond = 84_000,
            ReceiveBytesPerSecond = 2_040, SendBytesPerSecond = 3_100
        };
        var selected = new MonitorSample(DateTimeOffset.UtcNow, 10.2, [], 0) { Resources = resource };
        var partial = selected with
        {
            Timestamp = selected.Timestamp.AddSeconds(1),
            Resources = new ResourceSample { CpuTemperature = resource.CpuTemperature, DiskBytesPerSecond = 0 }
        };
        var live = selected with
        {
            Timestamp = selected.Timestamp.AddSeconds(2),
            Resources = new ResourceSample { CpuClockMhz = 5100 }
        };
        window.Session.Record(selected);
        window.Session.Record(partial);
        window.Session.Record(live);
        window.SelectedSample = selected;
        window.RefreshVisiblePresentation();

        Assert.Multiple(() =>
        {
            Assert.That(window.SnapshotCpuDetail.Text, Is.EqualTo("4.20 GHz · 136 °F"));
            Assert.That(window.SnapshotMemoryDetail.Text, Is.EqualTo("8.5 / 32 GiB"));
            Assert.That(window.SnapshotGpuDetail.Text, Is.EqualTo("420 MHz · 115 °F"));
            Assert.That(window.SnapshotDiskDetail.Text, Is.EqualTo("1.2 MB/s"));
            Assert.That(window.SnapshotDisk2Detail.Text, Is.EqualTo("84 KB/s"));
            Assert.That(window.SnapshotNetwork.Text, Is.EqualTo("↓ 2.04 KB/s"));
            Assert.That(window.SnapshotNetworkDetail.Text, Is.EqualTo("↑ 3.1 KB/s"));
        });

        window.SelectedSample = partial;
        window.RefreshVisiblePresentation();

        Assert.Multiple(() =>
        {
            Assert.That(window.SnapshotCpuDetail.Text, Is.EqualTo("136 °F"));
            Assert.That(window.SnapshotDiskDetail.Text, Is.EqualTo("0 KB/s"));
            Assert.That(window.SnapshotMemoryDetail.Text, Is.Empty);
            Assert.That(window.SnapshotGpuDetail.Text, Is.Empty);
            Assert.That(window.SnapshotDisk2Detail.Text, Is.Empty);
            Assert.That(window.SnapshotNetworkDetail.Text, Is.Empty);
        });
    }

    [Test]
    public void SnapshotDiagnosticAcceptsContainedActionsWithoutChangingGeometry()
    {
        using var fixture = new SnapshotContainmentDiagnostic(_directory);
        fixture.Verify(false);
        fixture.Verify(false);
    }

    private sealed class SnapshotContainmentDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        internal Canvas Layer => _ui.Window.SnapshotLayer;
        internal Border Panel => _ui.Window.SnapshotPanel;
        internal Button Live => _ui.Window.LiveButton;
        internal Button Copy => _ui.Window.SnapshotCopyButton;
        internal Rect Plot => _ui.Window.OverallGraph.PlotBounds;
        internal Action Check { get; }

        internal SnapshotContainmentDiagnostic(string directory)
        {
            _ui = new UpdateUi(directory, true);
            try
            {
                var graph = _ui.Window.OverallGraph;
                graph.Measure(new Size(800, 400));
                graph.Arrange(new Rect(0, 0, 800, 400));
                graph.UpdateLayout();
                Assert.That(Plot.Width, Is.GreaterThan(400));
                Assert.That(Plot.Height, Is.GreaterThan(200));
                foreach (var button in new[] { Live, Copy })
                {
                    ((Panel)button.Parent).Children.Remove(button);
                    button.Style = null;
                    button.Content = null;
                    button.MinWidth = button.MinHeight = 0;
                    button.Margin = new Thickness(0);
                    button.Width = 60;
                    button.Height = 24;
                }

                Panel.Child = null;
                Panel.Padding = Panel.BorderThickness = new Thickness(0);
                Panel.Margin = new Thickness(0);
                Panel.Width = 200;
                Panel.Height = 100;
                Layer.Children.Clear();
                Layer.Children.Add(Panel);
                Layer.Children.Add(Live);
                Layer.Children.Add(Copy);
                Layer.Visibility = Visibility.Visible;
                Layer.UseLayoutRounding = false;
                Place(Panel, Plot.Left + 20, Plot.Top + 20);
                Place(Live, Plot.Left + 30, Plot.Top + 30);
                Place(Copy, Plot.Left + 120, Plot.Top + 30);
                var check = (typeof(WindowDiagnostics).GetMethod("AssertDesignSnapshotContained",
                                 BindingFlags.NonPublic | BindingFlags.Static)
                             ?? throw new InvalidOperationException("Missing design snapshot validation"))
                    .CreateDelegate<Action<MainWindow>>();
                Check = () => check(_ui.Window);
            }
            catch
            {
                _ui.Dispose();
                throw;
            }
        }

        internal Rect Bounds(FrameworkElement element)
        {
            return element.TransformToAncestor(Layer).TransformBounds(new Rect(element.RenderSize));
        }

        internal void Layout()
        {
            Layer.Measure(new Size(800, 400));
            Layer.Arrange(new Rect(0, 0, 800, 400));
            Layer.UpdateLayout();
        }

        internal void Place(FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            Layout();
        }

        internal void Verify(bool rejected)
        {
            var before = new[] { Bounds(Panel), Bounds(Live), Bounds(Copy), Plot };
            if (rejected)
            {
                var error = Assert.Throws<InvalidOperationException>(Check);
                Assert.That(error!.Message,
                    Is.EqualTo(
                        $"Snapshot panel or live action escaped the chart: {before[0]}, button {before[1]}, plot {before[3]}."));
            }
            else
            {
                Assert.DoesNotThrow(Check);
            }

            Assert.That(new[] { Bounds(Panel), Bounds(Live), Bounds(Copy), Plot }, Is.EqualTo(before));
        }

        public void Dispose()
        {
            _ui.Dispose();
        }
    }
}
