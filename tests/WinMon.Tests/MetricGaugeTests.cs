using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
public sealed class MetricGaugeTests
{
    [Test]
    public void Peaks_UseConfiguredWindowAndMatchingDrives()
    {
        var now = DateTimeOffset.UnixEpoch.AddMinutes(5);

        MonitorSample Sample(int secondsAgo, double cpu, string disk, bool gap = false)
        {
            return new MonitorSample(now.AddSeconds(-secondsAgo), cpu, [], 0, gap)
            {
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 100, UsedMemoryBytes = (ulong)cpu,
                    DiskName = disk, DiskActivePercent = cpu,
                    SecondaryDiskName = "D:", SecondaryDiskActivePercent = cpu + 1,
                    ReceiveBytesPerSecond = cpu * 1000,
                    SendBytesPerSecond = 100_000,
                    GpuPercent = cpu
                }
            };
        }

        var samples = new[]
        {
            Sample(121, 95, "C:"), Sample(90, 80, "E:"), Sample(60, 99, "C:", true),
            Sample(20, 40, "C:"), Sample(0, 20, "C:")
        };

        var peaks = MainWindow.GaugePeaks(samples, samples[^1], "C:", "D:");

        Assert.Multiple(() =>
        {
            Assert.That(peaks.Cpu.Value, Is.EqualTo(80));
            Assert.That(peaks.Memory.Value, Is.EqualTo(80));
            Assert.That(peaks.Disk.Value, Is.EqualTo(40));
            Assert.That(peaks.SecondaryDisk.Value, Is.EqualTo(81));
            Assert.That(peaks.Network.Value, Is.EqualTo(640_000));
            Assert.That(peaks.Gpu.Value, Is.EqualTo(80));
            Assert.That(peaks.Cpu.Sample, Is.SameAs(samples[1]));
        });
    }

    [Test]
    public void Peaks_UseMonotonicTimeAcrossWallClockChange()
    {
        var earlier = new MonitorSample(DateTimeOffset.UnixEpoch, 70, [], 0,
            MonotonicTimestamp: Stopwatch.Frequency * 100);
        var latest = new MonitorSample(DateTimeOffset.UnixEpoch.AddHours(1), 20, [], 0,
            MonotonicTimestamp: Stopwatch.Frequency * 101);

        var peaks = MainWindow.GaugePeaks([earlier, latest], latest, "C:", null);

        Assert.That(peaks.Cpu.Value, Is.EqualTo(70));
    }

    [Test]
    public void Peaks_UseRequestedWindowAndKeepTheNewestEqualPeak()
    {
        var now = DateTimeOffset.UnixEpoch.AddMinutes(20);

        MonitorSample Sample(int secondsAgo, double cpu)
        {
            return new MonitorSample(now.AddSeconds(-secondsAgo), cpu, [], 0)
            {
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 100, UsedMemoryBytes = (ulong)cpu,
                    DiskName = "C:", DiskActivePercent = cpu, NetworkId = "current",
                    ReceiveBytesPerSecond = cpu, GpuPercent = cpu
                }
            };
        }

        var old = Sample(121, 95);
        var peak = Sample(60, 80);
        var newestTie = Sample(20, 80);
        var latest = Sample(0, 20);

        var shortWindow = MainWindow.GaugePeaks([old, peak, newestTie, latest], latest, "C:", null, 60);
        var longWindow = MainWindow.GaugePeaks([old, peak, newestTie, latest], latest, "C:", null, 300);

        Assert.Multiple(() =>
        {
            Assert.That(shortWindow.Cpu.Value, Is.EqualTo(80));
            Assert.That(shortWindow.Cpu.Sample, Is.SameAs(newestTie));
            Assert.That(longWindow.Cpu.Value, Is.EqualTo(95));
            Assert.That(longWindow.Cpu.Sample, Is.SameAs(old));
        });
    }

    [Test]
    public void Peaks_IgnoreOtherNetworkAdapters()
    {
        var now = DateTimeOffset.UnixEpoch;

        MonitorSample Sample(int secondsAgo, string id, double receive)
        {
            return new MonitorSample(now.AddSeconds(-secondsAgo), 10, [], 0)
            {
                Resources = new ResourceSample { NetworkId = id, ReceiveBytesPerSecond = receive }
            };
        }

        var other = Sample(10, "other", 99);
        var current = Sample(0, "current", 10);

        var peaks = MainWindow.GaugePeaks([other, current], current, "C:", null);

        Assert.That(peaks.Network.Value, Is.EqualTo(80));
        Assert.That(peaks.Network.Sample, Is.SameAs(current));
    }

    [Test]
    public void Peaks_IgnoreOtherGpus()
    {
        MonitorSample Sample(int second, string id, double percent) => new(DateTimeOffset.UnixEpoch.AddSeconds(second), 10, [], 0)
        {
            Resources = new ResourceSample { GpuId = id, GpuPercent = percent }
        };
        var current = Sample(10, "current", 10);

        Assert.That(MainWindow.GaugePeaks([Sample(0, "other", 99), current], current, "C:", null).Gpu.Value, Is.EqualTo(10));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void SwitchingFromTheNeedleRestoresTheGaugeRow()
    {
        var readout = new MetricReadout { GaugeStyle = GaugeStyle.Needle };
        readout.GaugeStyle = GaugeStyle.BottomBar;
        Assert.That(System.Windows.Controls.Grid.GetRowSpan(readout.Gauge),
            Is.EqualTo(System.Windows.Controls.Grid.GetRowSpan(new MetricReadout { GaugeStyle = GaugeStyle.BottomBar }.Gauge)));
    }

    [Test]
    public void CpuPerformanceLimit_RequiresTwoConsecutiveValidSamplesAndResetsAtGaps()
    {
        var now = DateTimeOffset.UnixEpoch;

        MonitorSample Sample(int seconds, double? limit, bool gap = false)
        {
            return new MonitorSample(now.AddSeconds(seconds), 10, [], 0, gap)
            {
                Resources = new ResourceSample { CpuPerformanceLimitPercent = limit }
            };
        }

        var one = Sample(0, 80);
        var two = Sample(1, 80);
        var gap = Sample(2, 80, true);
        var afterGap = Sample(3, 80);

        Assert.Multiple(() =>
        {
            Assert.That(MainWindow.CpuPerformanceLimited([one], one, out _), Is.False);
            Assert.That(MainWindow.CpuPerformanceLimited([one, two], two, out var duration), Is.True);
            Assert.That(duration, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Assert.That(MainWindow.CpuPerformanceLimited([one, two, gap, afterGap], afterGap, out _), Is.False);
            Assert.That(MainWindow.CpuPerformanceLimited([one, two, Sample(2, null)], Sample(2, null), out _),
                Is.False);
            Assert.That(MainWindow.CpuPerformanceLimited([Sample(0, -1), Sample(1, -1)], Sample(1, -1), out _),
                Is.False);
            Assert.That(MainWindow.CpuPerformanceLimited([Sample(0, double.NaN), Sample(1, double.NaN)],
                Sample(1, double.NaN), out _), Is.False);
            Assert.That(MainWindow.CpuPerformanceLimited([Sample(0, 80), Sample(10, 80)], Sample(10, 80), out _),
                Is.False);
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void LimitMarker_ClearsWhenTheCurrentReadingIsUnavailable()
    {
        var readout = new MetricReadout();
        readout.SetLimitMarker(MetricLimitMarker.Performance);
        Assert.That(readout.LimitMarker, Is.EqualTo(MetricLimitMarker.Performance));
        readout.SetLimitMarker(MetricLimitMarker.None);
        Assert.That(readout.LimitMarker, Is.EqualTo(MetricLimitMarker.None));
    }

    [TestCaseSource(nameof(GaugeStyles))]
    [Apartment(ApartmentState.STA)]
    public void LimitMarker_IsInsertedInEveryGaugeStyleHeader(GaugeStyle style)
    {
        var readout = new MetricReadout { GaugeStyle = style };
        readout.SetLimitMarker(MetricLimitMarker.Performance);
        Assert.That(readout.LimitIconInHeader, Is.True);
        readout.SetLimitMarker(MetricLimitMarker.None);
        Assert.That(readout.LimitIconInHeader, Is.False);
    }

    private static IEnumerable<GaugeStyle> GaugeStyles => Enum.GetValues<GaugeStyle>();

    [Test]
    public void LimitBrush_UsesContrastingCachedAmberForLightAndDarkThemes()
    {
        var darkTheme = MetricReadout.LimitBrushFor(Brushes.White, false);
        var lightTheme = MetricReadout.LimitBrushFor(Brushes.Black, false);
        Assert.Multiple(() =>
        {
            Assert.That(darkTheme, Is.SameAs(MetricReadout.LimitBrushFor(Brushes.White, false)));
            Assert.That(lightTheme, Is.SameAs(MetricReadout.LimitBrushFor(Brushes.Black, false)));
            Assert.That(Contrast((SolidColorBrush)darkTheme, Colors.Black), Is.GreaterThanOrEqualTo(4.5));
            Assert.That(Contrast((SolidColorBrush)lightTheme, Colors.White), Is.GreaterThanOrEqualTo(4.5));
            Assert.That(MetricReadout.LimitBrushFor(Brushes.Black, true), Is.SameAs(SystemColors.WindowTextBrush));
        });
    }

    private static double Contrast(SolidColorBrush foreground, Color background)
    {
        static double Channel(byte value)
        {
            var channel = value / 255d;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color color)
        {
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }

        var first = Luminance(foreground.Color);
        var second = Luminance(background);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    [Test]
    public void GpuThermalMarker_RequiresAPairedReadingAndDriverThreshold()
    {
        var paired = new GpuThermalReading("luid/0", "GPU", 80, null, null, 80, null);
        var resource = new ResourceSample { GpuId = "luid/0", GpuThermals = [paired] };
        Assert.Multiple(() =>
        {
            Assert.That(MainWindow.PairedGpuThermal(resource), Is.SameAs(paired));
            Assert.That(MainWindow.GpuThermalLimited(paired), Is.True);
            Assert.That(MainWindow.PairedGpuThermal(resource with { GpuId = "luid/1" }), Is.Null);
            Assert.That(MainWindow.GpuThermalLimited(null), Is.False);
            Assert.That(MainWindow.GpuThermalLimited(paired with { WarningCelsius = null }), Is.False);
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Gauge_NormalizesPhysicalScaleAndHidesUnavailableReading()
    {
        var readout = new MetricReadout();
        readout.ShowGauge(5_000_000, 8_000_000, 10_000_000);
        Assert.Multiple(() =>
        {
            Assert.That(readout.Gauge.Level, Is.EqualTo(0.5));
            Assert.That(readout.Gauge.Peak, Is.EqualTo(0.8));
            Assert.That(readout.Gauge.Visibility, Is.EqualTo(Visibility.Visible));
        });

        readout.ShowGauge(null, 8_000_000, 10_000_000);
        Assert.Multiple(() =>
        {
            Assert.That(readout.Gauge.Level, Is.Null);
            Assert.That(readout.Gauge.Visibility, Is.EqualTo(Visibility.Hidden));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void NoneStyle_HidesTheGaugeAndGivesTheLabelsTheTile()
    {
        var readout = new MetricReadout { GaugeStyle = GaugeStyle.None };
        readout.ShowGauge(50, 80, 100, "10 Mbps");
        Assert.Multiple(() =>
        {
            Assert.That(readout.Gauge.Visibility, Is.EqualTo(Visibility.Hidden));
            Assert.That(readout.Gauge.Parent, Is.Null);
            Assert.That(readout.ScaleLabel.Visibility, Is.EqualTo(Visibility.Collapsed));
        });
    }

    [TestCase(640e3, "80KB/s")]
    [TestCase(100e6, "12.5MB/s")]
    [TestCase(20e9, "2.5GB/s")]
    public void ScaleLabel_IsShortEnoughToSitUnderASmallArc(double bitsPerSecond, string expected)
    {
        Assert.That(RateText.Short(bitsPerSecond), Is.EqualTo(expected));
    }

    [TestCase(GaugeStyle.Needle, true)]
    [TestCase(GaugeStyle.Bowl, true)]
    [TestCase(GaugeStyle.SegmentedArc, true)]
    [TestCase(GaugeStyle.LeftBar, false)]
    [TestCase(GaugeStyle.BottomBar, false)]
    [TestCase(GaugeStyle.SegmentedBar, false)]
    [Apartment(ApartmentState.STA)]
    public void ScaleLabel_AccompaniesArcsOnly(GaugeStyle style, bool arc)
    {
        var readout = new MetricReadout { GaugeStyle = style };
        readout.ShowGauge(5_000_000, 8_000_000, 10_000_000, "10M");
        var withScale = readout.ScaleLabel.Visibility;
        readout.ShowGauge(50, 80, 100);
        Assert.Multiple(() =>
        {
            Assert.That(readout.ScaleLabel.Text, Is.Empty);
            Assert.That(withScale, Is.EqualTo(arc ? Visibility.Visible : Visibility.Collapsed));
            // Arcs keep the label's space on percentage readouts, so every arc shares one size.
            Assert.That(readout.ScaleLabel.Visibility, Is.EqualTo(arc ? Visibility.Hidden : Visibility.Collapsed));
        });
    }

    [TestCase(GaugeStyle.Bowl, 120, true)]
    [TestCase(GaugeStyle.Bowl, 200, true)]
    [TestCase(GaugeStyle.BottomBar, 120, false)]
    [TestCase(GaugeStyle.BottomBar, 200, false)]
    [Apartment(ApartmentState.STA)]
    public void PeakHeader_UsesShortValueAndAnIconOnlyOnValidArcs(GaugeStyle style, int width, bool arc)
    {
        var readout = new MetricReadout { Width = width, GaugeStyle = style };
        readout.ShowGauge(50, 80, 100, "Peak 80%", "80%", true);
        Assert.Multiple(() =>
        {
            Assert.That(readout.ScaleLabel.Text, Is.EqualTo("80%"));
            Assert.That(AutomationProperties.GetName(readout.ScaleLabel), Is.EqualTo("Peak 80%"));
            Assert.That(readout.PeakIconVisible, Is.EqualTo(arc));
        });

        readout.ShowGauge(null, 80, 100, "Peak 80%", "80%", true);
        Assert.That(readout.PeakIconVisible, Is.False);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void NetworkPeakHeader_ShowsThePeakInsteadOfTheGaugeScale()
    {
        var readout = new MetricReadout { GaugeStyle = GaugeStyle.Bowl };
        readout.ShowGauge(40_000_000, 64_009_520, 100_000_000,
            Strings.Format(Strings.GaugePeakValue, RateText.Format(64_009_520)), RateText.Short(64_009_520),
            true);

        Assert.Multiple(() =>
        {
            Assert.That(readout.ScaleLabel.Text, Is.EqualTo("8MB/s"));
            Assert.That(readout.ScaleLabel.Text, Is.Not.EqualTo("100M"));
            Assert.That(readout.PeakIconVisible, Is.True);
        });
    }

    [TestCase(180, 0)]
    [TestCase(180, 5)]
    [TestCase(140, 8)]
    [Apartment(ApartmentState.STA)]
    public void ArcCornerLabel_EndsTwelveDipsFromTileEdge(int width, int outerRightMargin)
    {
        var host = new Grid { Width = width };
        var readout = new MetricReadout
        {
            GaugeStyle = GaugeStyle.Bowl,
            Margin = new Thickness(outerRightMargin == 8 ? 10 : 0, 0, outerRightMargin, 0)
        };
        host.Children.Add(readout);
        var window = new Window
        {
            Width = width, Content = host, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            readout.ShowGauge(50, 80, 100, "Peak 80%", "80%");
            window.Show();
            window.UpdateLayout();
            var right = readout.ScaleLabel.TranslatePoint(new Point(readout.ScaleLabel.ActualWidth, 0), host).X;
            Assert.That(host.ActualWidth - right, Is.EqualTo(12).Within(1));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Needle_IsTheLargestHalfCircleThatFits([Values(120, 140)] int width)
    {
        var readout = new MetricReadout { Width = width, GaugeStyle = GaugeStyle.Needle };
        var window = new Window
        {
            Width = width, Content = readout, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            readout.ShowGauge(50, 80, 100);
            window.Show();
            window.UpdateLayout();
            var (_, radiusX, radiusY) = readout.Gauge.ArcBounds();
            Assert.Multiple(() =>
            {
                Assert.That(radiusX, Is.EqualTo(radiusY));
                // The arc beside the text was 48 DIPs wide; a dial is at least 76 across.
                Assert.That(radiusX, Is.GreaterThanOrEqualTo(38));
                // The needle moves the detail line to the tile's tooltip.
                Assert.That(readout.DetailLabel.Parent, Is.Null);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void RadialGauge_ClearsTheResourceName([Values(GaugeStyle.Needle, GaugeStyle.Bowl,
            GaugeStyle.SegmentedArc)]
        GaugeStyle style)
    {
        var readout = new MetricReadout { Width = 140, GaugeStyle = style, Label = "CPU" };
        var window = new Window
        {
            Width = 140, Content = readout, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            readout.ShowGauge(50, 80, 100);
            window.Show();
            window.UpdateLayout();
            var nameBottom = readout.Toggle.TranslatePoint(new Point(0, readout.Toggle.ActualHeight), readout).Y;
            var gaugeTop = readout.Gauge.TranslatePoint(new Point(), readout).Y;

            Assert.That(gaugeTop - nameBottom, Is.GreaterThanOrEqualTo(5.5));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ArcsHoldingTheValue_AreNearlyRoundAndHoldTheWidestRate(
        [Values(GaugeStyle.Bowl, GaugeStyle.SegmentedArc)]
        GaugeStyle style, [Values(120, 150, 210)] int width)
    {
        var readout = new MetricReadout { Width = width, GaugeStyle = style };
        var window = new Window
        {
            Width = width, Content = readout, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            readout.ShowValue("↓9.52", "Mbps");
            readout.ShowGauge(50, 80, 100);
            window.Show();
            window.UpdateLayout();
            var (center, radiusX, radiusY) = readout.Gauge.ArcBounds();
            // The digits are the tallest ink; find how far their top rises above the arc's ends.
            var label = readout.ValueLabel;
            var digits = new FormattedText("↓9.52", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize,
                Brushes.Black, 1);
            var inkTop = digits.Height + digits.OverhangAfter - digits.Extent;
            var rise = center.Y - label.TranslatePoint(new Point(0, inkTop), readout.Gauge).Y;
            // Half the stroke is inside the radius.
            var (insideX, insideY) = (radiusX - 4, radiusY - 4);
            var room = insideX * Math.Sqrt(1 - Math.Pow(rise / insideY, 2));
            Assert.Multiple(() =>
            {
                Assert.That(radiusX / radiusY, Is.InRange(1, MetricGauge.BowlWidening + 1e-9));
                Assert.That(label.DesiredSize.Width / 2, Is.LessThanOrEqualTo(room));
                Assert.That(readout.DetailLabel.Parent, Is.Not.Null, "The detail line stays under the arc.");
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Gauge_SkipsChangesSmallerThanHalfAPixel()
    {
        var readout = new MetricReadout { Width = 200, GaugeStyle = GaugeStyle.BottomBar };
        var window = new Window
        {
            Width = 200, Height = 120, Content = readout,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            window.Show();
            readout.ShowGauge(50, 60, 100);
            window.UpdateLayout();
            readout.ShowGauge(50, 60, 100);
            readout.ShowGauge(50.1, 60, 100);
            var steady = readout.Gauge.Level;
            readout.ShowGauge(51, 60, 100);
            Assert.Multiple(() =>
            {
                Assert.That(steady, Is.EqualTo(0.5));
                Assert.That(readout.Gauge.Level, Is.EqualTo(0.51));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void SegmentedGauge_RedrawsASmallChangeThatLightsAnotherSegment(
        [Values(GaugeStyle.SegmentedBar, GaugeStyle.SegmentedArc)]
        GaugeStyle style)
    {
        var readout = new MetricReadout { Width = 200, GaugeStyle = style };
        var window = new Window
        {
            Width = 200, Height = 120, Content = readout,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            window.Show();
            readout.ShowGauge(44.9, 60, 100);
            window.UpdateLayout();
            readout.ShowGauge(44.91, 60, 100);
            var sameSegments = readout.Gauge.Level;
            readout.ShowGauge(45.02, 60, 100);
            Assert.Multiple(() =>
            {
                Assert.That(sameSegments, Is.EqualTo(0.449).Within(1e-12));
                Assert.That(readout.Gauge.Level, Is.EqualTo(0.4502).Within(1e-12), "Four segments become five.");
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void HistoryBars_KeepSamplesInTheirBarsAndCoverTheWholeWindow()
    {
        GaugePoint[] At(int now)
        {
            return [.. Enumerable.Range(now - 120, 121).Select(second => new GaugePoint(second,
                second == 1003 ? 0.9 : second is >= 1020 and < 1025 ? null : 0.2))];
        }

        var (before, peakBefore) = MetricGauge.Bars(At(1100), 120, 24);
        var (sameInterval, peakSame) = MetricGauge.Bars(At(1104), 120, 24);
        var (_, peakNext) = MetricGauge.Bars(At(1105), 120, 24);
        var (_, peakOldest) = MetricGauge.Bars(At(1123), 120, 24);
        Assert.Multiple(() =>
        {
            Assert.That(before, Has.Length.EqualTo(25));
            Assert.That(before[peakBefore], Is.EqualTo(0.9));
            Assert.That(before.Count(level => level is null), Is.EqualTo(1), "Only the gap's interval is empty.");
            Assert.That(sameInterval, Is.EqualTo(before));
            Assert.That(peakSame, Is.EqualTo(peakBefore));
            Assert.That(peakNext, Is.EqualTo(peakBefore - 1));
            Assert.That(peakOldest, Is.Zero, "A peak at the far end of the window still has a bar.");
        });
    }

    [TestCase("4.30 GHz", true)]
    [TestCase("1,860 MHz and a long temperature", false)]
    [Apartment(ApartmentState.STA)]
    public void HistoryLine_ShowsTheDetailOnlyWhenAllOfItFits(string text, bool shown)
    {
        var readout = new MetricReadout { Width = 149, GaugeStyle = GaugeStyle.HistoryLine, Label = "CPU" };
        readout.ShowValue("25.5", "%");
        readout.DetailLabel.Text = text;
        readout.ShowGauge(25, 60, 100, history: [new GaugePoint(0, 0.6), new GaugePoint(1, 0.25)], windowSeconds: 120);
        readout.Measure(new Size(149, 98));
        readout.Arrange(new Rect(0, 0, 149, 98));
        Assert.That(LayoutInformation.GetLayoutClip(readout.DetailLabel) is null, Is.EqualTo(shown));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void EveryStyle_KeepsOneHeightAndTheRateUnitAtTheNarrowWidth([Values] GaugeStyle style)
    {
        var readout = new MetricReadout { Width = 120, GaugeStyle = style, Label = "Network" };
        var window = new Window
        {
            Width = 120, Content = readout, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        try
        {
            // The widest rate a readout shows, in a tile as narrow as the minimum window gives six resources.
            readout.ShowValue("↓9.52", "Mbps");
            readout.DetailLabel.Text = "↑16.83 Kbps";
            readout.ShowGauge(7_640_000, 9_000_000, 10_000_000, "100M");
            window.Show();
            window.UpdateLayout();
            var availableWidth = readout.ValueLabel.ActualWidth;
            readout.ValueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Multiple(() =>
            {
                Assert.That(readout.ActualHeight, Is.EqualTo(MetricReadout.LayoutHeight));
                Assert.That(readout.ValueLabel.FontSize, Is.EqualTo(22));
                Assert.That(readout.ValueLabel.Inlines.LastInline.FontSize, Is.EqualTo(13));
                Assert.That(readout.DetailLabel.FontSize,
                    Is.EqualTo(style is GaugeStyle.HistoryLine or GaugeStyle.HistoryBars ? 11 : 13));
                Assert.That(readout.ValueLabel.DesiredSize.Width, Is.LessThanOrEqualTo(availableWidth));
                Assert.That(readout.Toggle.DesiredSize.Width, Is.LessThanOrEqualTo(readout.Toggle.ActualWidth + 0.5),
                    "The resource name keeps its room beside a scale label.");
                // The fixed height must not cut off anything the style places.
                FrameworkElement[] parts = [readout.Toggle, readout.ValueLabel, readout.DetailLabel, readout.Gauge];
                foreach (var part in parts.Where(part => part.Parent is not null))
                    Assert.That(part.TranslatePoint(new Point(0, part.ActualHeight), readout).Y,
                        Is.LessThanOrEqualTo(MetricReadout.LayoutHeight + 0.5), part.GetType().Name);
            });
        }
        finally
        {
            window.Close();
        }
    }
}