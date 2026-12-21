using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(600)]
    [TestCase(836)]
    [TestCase(1400)]
    [TestCase(1600)]
    public void ProcessToolbarDiagnosticAcceptsRealInlineLayoutsWithoutChangingThem(double width)
    {
        using var fixture = new ProcessToolbarDiagnostic(_directory, width);
        var before = fixture.Snapshot();

        Assert.DoesNotThrow(fixture.Check);

        Assert.That(fixture.Snapshot(), Is.EqualTo(before));
        Assert.That(fixture.Controls.Select(control => fixture.Bounds(control).Top + control.ActualHeight / 2),
            Is.All.EqualTo(fixture.Grid.ActualHeight / 2).Within(0.5));
    }

    [Test]
    public void ProcessToolbarTrimsCountsBeforeMovingFiltersOffTheRow()
    {
        using var fixture = new ProcessToolbarDiagnostic(_directory, 600);
        var counts = fixture.Window.Processes.SystemCounts;
        counts.Text = "Processes 659 · Threads 9,398 · Handles 337K";
        fixture.Window.Processes.UpdateLayout();
        var fullTextWidth = new FormattedText(counts.Text, CultureInfo.CurrentUICulture,
            counts.FlowDirection,
            new Typeface(counts.FontFamily, counts.FontStyle, counts.FontWeight, counts.FontStretch),
            counts.FontSize, counts.Foreground, VisualTreeHelper.GetDpi(counts).PixelsPerDip).Width;

        Assert.Multiple(() =>
        {
            Assert.That(counts.TextTrimming, Is.EqualTo(TextTrimming.CharacterEllipsis));
            Assert.That(counts.ActualWidth, Is.Positive.And.LessThan(fullTextWidth));
            Assert.That(fixture.Controls.Select(control => fixture.Bounds(control).Top + control.ActualHeight / 2),
                Is.All.EqualTo(fixture.Grid.ActualHeight / 2).Within(0.5));
        });
    }

    private sealed class ProcessToolbarDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        internal MainWindow Window => _ui.Window;
        internal StackPanel Grid => Window.Processes.ProcessToolbarGrid;
        internal FrameworkElement[] Controls { get; }
        internal Action Check { get; }

        internal ProcessToolbarDiagnostic(string directory, double width = 1600)
        {
            _ui = new UpdateUi(directory, true);
            Window.ApplyTheme(false, false);
            Controls =
            [
                Window.Processes.ProcessRankingControls,
                Window.Processes.AppsOnlyCheckBox, Window.Processes.PinnedOnlyCheckBox,
                Window.Processes.ProcessGroupingControls
            ];
            Window.Processes.Measure(new Size(width, 300));
            Window.Processes.Arrange(new Rect(0, 0, width, 300));
            Window.Processes.UpdateLayout();
            Check = typeof(WindowDiagnostics).GetMethod("ValidateProcessToolbar",
                    BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Action>(new WindowDiagnostics(Window));
            Assert.That(Grid.ActualWidth, Is.GreaterThan(0));
            Assert.That(Grid.ActualHeight, Is.GreaterThan(0));
            Assert.That(Controls.All(control => control.ActualWidth > 0), Is.True);
        }

        internal Rect Bounds(FrameworkElement control)
        {
            return control.TransformToAncestor(Grid).TransformBounds(new Rect(control.RenderSize));
        }

        internal (string Name, Rect Bounds, double MinimumWidth)[] Snapshot()
        {
            return Controls.Select(control =>
                (control.Name, Bounds(control), control.MinWidth)).ToArray();
        }

        public void Dispose()
        {
            Assert.That(Window.Session.HasLiveSample, Is.False);
            _ui.Dispose();
        }
    }
}