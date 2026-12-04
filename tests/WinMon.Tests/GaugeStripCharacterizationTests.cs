using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
public sealed class GaugeStripCharacterizationTests
{
    [Test]
    public void CollapsedStripDoesNotPopulateColumns()
    {
        using var fixture = new PreparedGaugeDetails("collapsed");
        fixture.Run();
        Assert.That(fixture.Strip.Cpu.Content, Is.Null);
        Assert.That(fixture.Strip.Gpu.Content, Is.Null);
    }

    [Test]
    public void ExpandedStripShowsProcessCountsCommitAndDriveSpecificReadings()
    {
        using var fixture = new PreparedGaugeDetails("basic");
        fixture.Run();
        var strip = fixture.Strip;
        Assert.Multiple(() =>
        {
            Assert.That(Column(strip.Cpu).First.Value, Is.EqualTo("231"));
            Assert.That(Column(strip.Cpu).Second.Value, Is.EqualTo("900"));
            Assert.That(Column(strip.Memory).First.Value, Is.EqualTo("75.0%"));
            Assert.That(Column(strip.Memory).Third.Value, Is.EqualTo("3.5/s"));
            Assert.That(Column(strip.Disk).First.Value, Is.EqualTo("12.0 ms"));
            Assert.That(Column(strip.Disk).Third.Value, Is.EqualTo("1.0 TiB"));
            Assert.That(Column(strip.SecondaryDisk).First.Value, Is.EqualTo("25.0 ms"));
            Assert.That(Column(strip.Network).Third.Value, Is.EqualTo("Fixture Ethernet"));
            Assert.That(Column(strip.Gpu).Third.Value, Is.EqualTo("3D"));
        });
    }

    [Test]
    public void MismatchedDrivesAndUnavailableReadingsDoNotLeakIntoTheStrip()
    {
        using var fixture = new PreparedGaugeDetails("mismatched");
        fixture.Run();
        var strip = fixture.Strip;
        Assert.Multiple(() =>
        {
            Assert.That(Column(strip.Memory).First.Value, Is.EqualTo(Strings.MissingReading));
            Assert.That(Column(strip.Disk).First.Value, Is.EqualTo(Strings.MissingReading));
            Assert.That(Column(strip.SecondaryDisk).First.Value, Is.EqualTo(Strings.MissingReading));
            Assert.That(Column(strip.Network).Second.Value, Is.EqualTo(Strings.MissingReading));
            Assert.That(Column(strip.Network).Third.Value, Is.EqualTo(Strings.MissingReading));
        });
    }

    [Test]
    public void DividerKeysExpandCollapseAndToggleBothViews()
    {
        using var fixture = new PreparedGaugeDetails("collapsed");
        var source = OpenFixtureSource(fixture.Window);
        var collapsedMinimum = fixture.Window.MinHeight;
        foreach (var (key, expanded, handled) in new[]
                 {
                     (Key.F1, false, false), (Key.Down, true, true), (Key.Space, false, true),
                     (Key.End, true, true), (Key.Home, false, true), (Key.Enter, true, true), (Key.Up, false, true)
                 })
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            fixture.Strip.Divider.RaiseEvent(args);
            var expected = expanded ? GaugeDetailsStrip.ExpandedHeight : 0;
            Assert.Multiple(() =>
            {
                Assert.That(args.Handled, Is.EqualTo(handled), key.ToString());
                Assert.That(fixture.Strip.DetailsHeight, Is.EqualTo(expected), key.ToString());
                Assert.That(fixture.Window.CompactGaugeDetails.DetailsHeight, Is.EqualTo(expected), key.ToString());
                Assert.That(fixture.Window.MinHeight, Is.EqualTo(collapsedMinimum + expected), key.ToString());
            });
        }
    }

    [TestCase(false, GaugeDetailsStrip.ExpandedHeight)]
    [TestCase(true, 0d)]
    public void CompletingADragSnapsToTheEndpointUsingItsOriginalHeightOnCancellation(bool cancelled, double expected)
    {
        using var fixture = new PreparedGaugeDetails("collapsed");
        _ = OpenFixtureSource(fixture.Window);
        var strip = fixture.Strip;
        strip.DetailsHeight = 20;
        strip.Divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        strip.DetailsHeight = 50;
        strip.Divider.RaiseEvent(
            new DragCompletedEventArgs(0, 30, cancelled) { RoutedEvent = Thumb.DragCompletedEvent });
        Assert.That(strip.DetailsHeight, Is.EqualTo(expected));
        Assert.That(fixture.Window.CompactGaugeDetails.DetailsHeight, Is.EqualTo(expected));
    }

    [TestCase("auto-fans", 1240d, 900d, null)]
    [TestCase("board-fans", 870d, 0d, "Radiator")]
    [TestCase("gpu-channel", 870d, 510d, "GPU sensor")]
    public void TemperatureModeUsesTheSelectedFanSourceAndShowsZeroAsAReading(string mode, double cpuRpm,
        double gpuRpm, string? gpuChannel)
    {
        using var fixture = new PreparedGaugeDetails(mode);
        fixture.Run();
        var strip = fixture.Strip;
        if (!SensorSetupBroker.Supported)
        {
            Assert.That(Column(strip.Cpu).First.Label, Is.EqualTo(Strings.GaugeDetailsProcesses));
            Assert.That(Column(strip.Gpu).Third.Value, Is.EqualTo("3D"));
            return;
        }

        var gpuFan = Column(strip.Gpu).First;
        Assert.Multiple(() =>
        {
            Assert.That(Column(strip.Cpu).First.Value,
                Is.EqualTo(Strings.Format(Strings.TemperatureFanRpmValue, cpuRpm)));
            Assert.That(Column(strip.Cpu).Second.Value, Is.EqualTo("74 W"));
            Assert.That(gpuFan.Value, Is.EqualTo(Strings.Format(Strings.TemperatureFanRpmValue, gpuRpm)));
            Assert.That(gpuFan.ValueHelp,
                Is.EqualTo(gpuChannel is null ? gpuFan.Value : $"{gpuChannel} — {gpuFan.Value}"));
        });
    }

    private static GaugeDetailsStrip.Column Column(ContentControl control)
    {
        return (GaugeDetailsStrip.Column)control.Content;
    }

    private static HwndSource OpenFixtureSource(MainWindow window)
    {
        window.Resources["TitleBarSurface"] = Brushes.Black;
        window.Resources["TitleText"] = Brushes.White;
        window.Resources["Surface"] = Brushes.Black;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        return HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("Missing fixture window source.");
    }
}