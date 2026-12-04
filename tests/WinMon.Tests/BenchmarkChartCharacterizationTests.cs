using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NUnit.Framework;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.SpeedTest;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class BenchmarkChartCharacterizationTests
{
    [TestCase(4, 1)]
    [TestCase(7, 2)]
    [TestCase(11, 2.5)]
    [TestCase(20, 5)]
    [TestCase(35, 10)]
    public void DiskRateAxisRoundsToTheNextSupportedGridStep(double peak, double expected)
    {
        var chart = new DiskSpeedChart();
        chart.SetPasses([new([new(0, 0), new(1, peak)], [])]);
        Assert.That(chart.GetRateAxis().Step, Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DiskTracesKeepTheirReadWritePatternsAndHighlightTheSelectedPass(bool overlay)
    {
        var chart = new DiskSpeedChart();
        DiskPassTraces pass = new([new(0, 20), new(1, 30)], [new(0, 10), new(1, 15)]);
        chart.SetPasses([pass, pass], overlay);
        chart.HighlightPass(1);
        var traces = Render(chart).OfType<GeometryDrawing>().Where(drawing => drawing.Pen is { Thickness: >= 2 })
            .ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(traces.Select(trace => trace.Pen.Thickness), Is.EqualTo(new[] { 2d, 2d, 3d, 3d }));
            Assert.That(traces.Select(trace => trace.Pen.DashStyle.Dashes.Count != 0),
                Is.EqualTo(new[] { false, true, false, true }));
            Assert.That(traces.Select(trace => trace.Pen.Brush), Is.EqualTo(overlay
                ? new[] { Brushes.Red, Brushes.Red, Brushes.Green, Brushes.Green }
                : new[] { Brushes.Red, Brushes.Green, Brushes.Red, Brushes.Green }));
        });
    }

    [TestCase(5, 1)]
    [TestCase(9, 2)]
    [TestCase(15, 5)]
    [TestCase(35, 10)]
    public void MemoryBandwidthPositionsAllThreeSeriesAgainstTheRoundedMaximum(double peak, double step)
    {
        var chart = new MemoryBandwidthChart { Points = [new(peak, 1, 2), new(2, 3, 4)] };
        var shapes = Render(chart).OfType<GeometryDrawing>().ToArray();
        var traces = shapes.Where(drawing => drawing.Pen is { Thickness: 2 }).ToArray();
        var readMarkers = shapes.Where(drawing => drawing.Geometry is EllipseGeometry && drawing.Brush == Brushes.Green)
            .ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(traces.Select(trace => trace.Pen.Brush),
                Is.EqualTo(new[] { Brushes.Green, Brushes.DodgerBlue, Brushes.Red }));
            Assert.That(traces.Select(trace => trace.Pen.DashStyle.Dashes.Count != 0),
                Is.EqualTo(new[] { false, true, true }));
            Assert.That(readMarkers, Has.Length.EqualTo(2));
            Assert.That(((EllipseGeometry)readMarkers[0].Geometry).Center.Y,
                Is.EqualTo(146 - 122 * peak / (5 * step)).Within(1e-8));
        });
    }

    [TestCase(false, 16, 5, 2)]
    [TestCase(true, 0, 5, 0.2)]
    [TestCase(true, 1.6, 4, 0.5)]
    [TestCase(true, 3.3, 4, 1)]
    [TestCase(true, 8.5, 5, 2)]
    public void InternetSpeedTimeAxisKeepsFixedAndAdaptiveProviderScales(bool adaptive, double elapsed,
        int divisions, double step)
    {
        var chart = new SpeedTestChart
        {
            UseAdaptiveTimeAxis = adaptive,
            Points = elapsed == 0 ? [] : [new(elapsed, 40, SpeedTestPhase.Download)]
        };
        Assert.That(chart.GetTimeAxis(), Is.EqualTo((divisions, step)));
    }

    [Test]
    public void InternetSpeedDrawsOneSampleAsADotAndMultipleSamplesAsADashedUploadTrace()
    {
        var chart = new SpeedTestChart
        {
            UseAdaptiveTimeAxis = true,
            Points =
            [
                new(1, 50, SpeedTestPhase.Download), new(1, 12, SpeedTestPhase.Upload),
                new(2, 30, SpeedTestPhase.Upload)
            ]
        };
        var shapes = Render(chart).OfType<GeometryDrawing>().ToArray();
        Assert.That(shapes.Count(drawing => drawing.Geometry is EllipseGeometry && drawing.Brush == Brushes.Orange),
            Is.EqualTo(1));
        var upload = shapes.Single(drawing => drawing.Pen is { Thickness: 2 } pen && pen.Brush == Brushes.DodgerBlue);
        Assert.That(upload.Pen.DashStyle.Dashes, Is.EqualTo(DashStyles.Dash.Dashes));
        Assert.That(PreparedTrendRender.Points(upload.Geometry), Has.Length.EqualTo(2));
    }

    private static Drawing[] Render(FrameworkElement chart)
    {
        chart.Resources["Line"] = Brushes.Gray;
        chart.Resources["Muted"] = Brushes.White;
        chart.Resources["DiskChartAccent"] = Brushes.Red;
        chart.Resources["MemoryChartAccent"] = Brushes.Green;
        chart.Resources["GpuChartAccent"] = Brushes.DodgerBlue;
        chart.Resources["NetworkChartAccent"] = Brushes.Orange;
        chart.Measure(new Size(320, 168));
        chart.Arrange(new Rect(0, 0, 320, 168));
        chart.UpdateLayout();
        var bitmap = new RenderTargetBitmap(320, 168, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        return Leaves(VisualTreeHelper.GetDrawing(chart)).ToArray();
    }

    private static IEnumerable<Drawing> Leaves(Drawing? drawing)
    {
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var leaf in Leaves(child))
                yield return leaf;
        else if (drawing is not null) yield return drawing;
    }
}