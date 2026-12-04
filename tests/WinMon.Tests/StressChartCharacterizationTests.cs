using System.Windows.Media;
using NUnit.Framework;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class StressChartCharacterizationTests
{
    [Test]
    public void AChartBelowItsMinimumDrawsNothingAndAnEmptyChartKeepsThePercentageLabels()
    {
        Assert.That(Render("small").Drawings, Is.Empty);
        var empty = Render("empty");
        Assert.That(empty.Drawings.OfType<GlyphRunDrawing>().Count(), Is.EqualTo(5));
        Assert.That(empty.Drawings.OfType<GeometryDrawing>().Any(drawing => drawing.Brush == Brushes.Black), Is.True);
    }

    [Test]
    public void MissingReadingsAndLongIntervalsLeaveIsolatedPointsWithoutJoiningThem()
    {
        var chart = Render("gaps");
        var drawings = chart.Drawings.OfType<GeometryDrawing>().ToArray();
        var cpu = drawings.Single(drawing => drawing.Pen is { Thickness: 2 } pen && pen.Brush == Brushes.Red);
        var gpu = drawings.Single(drawing => drawing.Pen is { Thickness: 2 } pen && pen.Brush == Brushes.DodgerBlue);
        Assert.Multiple(() =>
        {
            foreach (var trace in new[] { cpu, gpu })
                Assert.That(
                    PathGeometry.CreateFromGeometry(trace.Geometry).Figures.Count(figure => figure.Segments.Count > 0),
                    Is.EqualTo(1));
            Assert.That(drawings.Count(drawing => drawing.Geometry is EllipseGeometry && drawing.Brush == Brushes.Red),
                Is.EqualTo(2));
            Assert.That(
                drawings.Count(drawing => drawing.Geometry is EllipseGeometry && drawing.Brush == Brushes.DodgerBlue),
                Is.EqualTo(2));
            Assert.That(cpu.Pen.DashStyle.Dashes, Is.Empty);
            Assert.That(gpu.Pen.DashStyle.Dashes, Is.EqualTo(DashStyles.Dash.Dashes));
        });
    }

    [TestCase("cpu", true, false)]
    [TestCase("gpu", false, true)]
    [TestCase("both", true, true)]
    public void TemperatureGuidesAndTracesFollowTheAvailableSensors(string mode, bool cpu, bool gpu)
    {
        var chart = Render(mode);
        var shapes = chart.Drawings.OfType<GeometryDrawing>().ToArray();
        var traces = shapes.Where(shape => shape.Pen is { Thickness: 1.25 } && shape.Geometry is StreamGeometry)
            .ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(traces.Any(shape => shape.Pen.Brush == Brushes.Red &&
                                            shape.Pen.DashStyle.Dashes.SequenceEqual(DashStyles.Dash.Dashes)),
                Is.EqualTo(cpu));
            Assert.That(traces.Any(shape => shape.Pen.Brush == Brushes.DodgerBlue &&
                                            shape.Pen.DashStyle.Dashes.SequenceEqual(DashStyles.Dot.Dashes)),
                Is.EqualTo(gpu));
            Assert.That(shapes.Count(shape => shape.Pen is { Thickness: 1 } pen &&
                                              pen.DashStyle.Dashes.SequenceEqual(DashStyles.DashDot.Dashes)),
                Is.EqualTo((cpu ? 1 : 0) + (gpu ? 1 : 0)));
        });
    }

    private static PreparedStressChart Render(string mode)
    {
        var chart = new PreparedStressChart(mode);
        chart.Run();
        return chart;
    }
}