using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class TopProcessesChartTests
{
    private static ProcessUsage Process(int id, string name, double cpu, ulong privateBytes = 0)
    {
        return new ProcessUsage(id, 1000 + id, name, cpu) { PrivateBytes = privateBytes };
    }

    private static MonitorSample Sample(int second, params ProcessUsage[] processes)
    {
        return new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), 100, processes, 0, false,
            second * Stopwatch.Frequency);
    }

    private static MonitorSample[] Steady(int from, int to, params ProcessUsage[] processes)
    {
        return [.. Enumerable.Range(from, to - from + 1).Select(second => Sample(second, processes))];
    }

    private static CpuGraph Graph(ProcessSort sort = ProcessSort.Cpu)
    {
        var graph = new CpuGraph { ShowGrid = true, ChartType = ResourceChartType.TopProcesses, TopProcessSort = sort };
        graph.Resources["CpuChartAccent"] = Brushes.Red;
        graph.Resources["Text"] = Brushes.White;
        graph.Resources["Muted"] = Brushes.Gray;
        graph.Resources["Line"] = Brushes.Gray;
        graph.Measure(new Size(600, 240));
        graph.Arrange(new Rect(0, 0, 600, 240));
        return graph;
    }

    private static byte[] Render(CpuGraph graph, MonitorSample[] samples, int seconds = 60)
    {
        graph.SetData(samples, seconds, null);
        graph.UpdateLayout();
        var bitmap = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(graph);
        var pixels = new byte[600 * 240 * 4];
        bitmap.CopyPixels(pixels, 600 * 4, 0);
        return pixels;
    }

    [Test]
    public void GroupsByExecutableRanksTheWindowAndStacksTheRestAsOther()
    {
        var graph = Graph();
        var samples = Steady(1, 30,
            Process(4, "chrome.exe", 10), Process(8, "chrome.exe", 15), Process(12, "code.exe", 20),
            Process(16, "teams.exe", 8), Process(20, "dwm.exe", 6), Process(24, "msmpeng.exe", 4),
            Process(28, "idle-ish.exe", 2), Process(32, "tiny.exe", 1), Process(36, "zero.exe", 0));

        Render(graph, samples);

        var last = samples[^1];
        Assert.Multiple(() =>
        {
            Assert.That(graph.TopProcessNames,
                Is.EqualTo(new[] { "chrome.exe", "code.exe", "teams.exe", "dwm.exe", "msmpeng.exe" }));
            Assert.That(graph.TopProcessValue(last, 0), Is.EqualTo(25), "Chrome's two processes add up.");
            Assert.That(graph.TopProcessValue(last, CpuGraph.TopProcessCount), Is.EqualTo(3),
                "Other stacks the remaining active groups.");
            Assert.That(graph.TopProcessesSummary(last), Does.Contain("chrome.exe").And.Contain("(2)"),
                "Other counts the two active groups outside the top five.");
        });
    }

    [Test]
    public void AGroupKeepsItsColorWhileItStaysInTheTopFive()
    {
        var graph = Graph();
        ProcessUsage[] first =
        [
            Process(4, "a.exe", 50), Process(8, "b.exe", 40), Process(12, "c.exe", 30), Process(16, "d.exe", 20),
            Process(20, "e.exe", 10), Process(24, "f.exe", 1)
        ];
        Render(graph, Steady(1, 30, first));
        var before = graph.TopProcessNames;

        // e.exe leaves the top five and a.exe falls to last place; the others keep their slots.
        ProcessUsage[] second =
        [
            Process(4, "a.exe", 2), Process(8, "b.exe", 40), Process(12, "c.exe", 30), Process(16, "d.exe", 20),
            Process(20, "e.exe", 0), Process(24, "f.exe", 90)
        ];
        Render(graph, Steady(100, 130, second));

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(new[] { "a.exe", "b.exe", "c.exe", "d.exe", "e.exe" }));
            Assert.That(graph.TopProcessNames, Is.EqualTo(new[] { "a.exe", "b.exe", "c.exe", "d.exe", "f.exe" }),
                "f.exe takes the slot e.exe left, and a.exe keeps its color after falling in rank.");
        });
    }

    [Test]
    public void MemoryStacksPrivateBytesAndCountSortsFallBackToCpu()
    {
        var memory = Graph(ProcessSort.Memory);
        var samples = Steady(1, 10, Process(4, "small.exe", 50, 100_000_000), Process(8, "large.exe", 1, 900_000_000));
        Render(memory, samples);
        var threads = Graph(ProcessSort.Threads);
        Render(threads, samples);

        Assert.Multiple(() =>
        {
            Assert.That(memory.TopProcessNames[0], Is.EqualTo("large.exe"));
            Assert.That(memory.TopProcessValue(samples[^1], 0), Is.EqualTo(900_000_000));
            Assert.That(threads.TopProcessNames[0], Is.EqualTo("small.exe"));
        });
    }

    [TestCase(0.3, ProcessSort.Cpu, 0.32)]
    [TestCase(37, ProcessSort.Cpu, 40)]
    [TestCase(100, ProcessSort.Cpu, 100)]
    [TestCase(180, ProcessSort.Cpu, 100)]
    [TestCase(180, ProcessSort.Gpu, 200)]
    [TestCase(22, ProcessSort.Gpu, 24)]
    [TestCase(3_300_000_000d, ProcessSort.Memory, 4_000_000_000d)]
    [TestCase(0, ProcessSort.Io, 1_000_000)]
    [TestCase(0, ProcessSort.Cpu, 1)]
    public void ScaleRoundsTheStackedPeakUp(double peak, ProcessSort sort, double expected)
    {
        Assert.That(CpuGraph.TopScale(peak, sort), Is.EqualTo(expected).Within(1e-9));
    }

    [Test]
    public void ScaleFollowsTheDrawnHeightsInTheVisibleWindow()
    {
        var graph = Graph();
        var samples = Steady(1, 3600, Process(4, "steady.exe", 2));
        samples[1800] = Sample(1801, Process(4, "steady.exe", 90));

        Render(graph, samples, 3600);
        var hour = graph.TopProcessScale;
        var plot = graph.PlotBounds;
        Render(graph, samples);

        Assert.Multiple(() =>
        {
            Assert.That(hour, Is.GreaterThan(2).And.LessThanOrEqualTo(20), "The spike is averaged into its column.");
            Assert.That(graph.TopProcessScale, Is.EqualTo(2), "The spike is outside the last minute.");
            Assert.That(graph.PlotBounds, Is.EqualTo(plot), "The plot does not move when the scale changes.");
        });
    }

    [Test]
    public void DrawsTheBusiestGroupInTheFirstPaletteColorAndNothingWhenIdle()
    {
        var busy = Render(Graph(), Steady(1, 60, Process(4, "busy.exe", 80)));
        var idle = Render(Graph(), Steady(1, 60, Process(4, "idle.exe", 0)));

        Assert.Multiple(() =>
        {
            Assert.That(CountRed(busy), Is.GreaterThan(1000));
            Assert.That(CountRed(idle), Is.Zero);
        });

        static int CountRed(byte[] pixels)
        {
            var count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 2] > 120 && pixels[i + 1] < 60 && pixels[i] < 60)
                    count++;
            return count;
        }
    }

    [Test]
    public void LongNamesWrapTheLegendAboveThePlot()
    {
        var shortNames = Graph();
        Render(shortNames, Steady(1, 10, Process(4, "a.exe", 9), Process(8, "b.exe", 8)));
        var longNames = Graph();
        Render(longNames, Steady(1, 10,
            [.. Enumerable.Range(0, 6).Select(i => Process(4 * (i + 1), $"Microsoft Defender Antimalware Service {i}", 9 - i))]));

        Assert.Multiple(() =>
        {
            Assert.That(shortNames.PlotBounds.Top, Is.EqualTo(28));
            Assert.That(longNames.PlotBounds.Top, Is.EqualTo(46));
        });
    }

    [Test]
    public void AGapLeavesTheBandsOpen()
    {
        var graph = Graph();
        MonitorSample[] samples =
        [
            .. Steady(1, 20, Process(4, "busy.exe", 80)),
            Sample(21) with { IsGap = true },
            .. Steady(40, 60, Process(4, "busy.exe", 80))
        ];
        var pixels = Render(graph, samples);
        var plot = graph.PlotBounds;
        // Halfway through the missing interval, near the bottom of the plot.
        var x = (int)(plot.Left + plot.Width * 30 / 60);
        var y = (int)(plot.Bottom - 10);
        var index = (y * 600 + x) * 4;

        Assert.That(pixels[index + 2] > 120 && pixels[index + 1] < 60, Is.False, "No band crosses the gap.");
    }
}
