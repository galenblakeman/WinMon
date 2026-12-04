using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void TitleBarDiagnosticAcceptsAnOwnedWindowWithoutChangingBoundsOrStartingSampling()
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var window = fixture.Window;
        var before = (window.Left, window.Top, window.Width, window.Height, window.CompactMode, window.Topmost);
        var check = typeof(WindowDiagnostics).GetMethod("ValidateTitleBar",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(new WindowDiagnostics(window));
        Assert.DoesNotThrow(check);
        Assert.That((window.Left, window.Top, window.Width, window.Height, window.CompactMode, window.Topmost),
            Is.EqualTo(before));
        Assert.That(window.Session.HasLiveSample, Is.False);
    }

    [Test]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesNativeTitleHitRequirement()
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        WindowChrome.SetIsHitTestVisibleInChrome(fixture.Window.ViewTitle, true);
        fixture.Reject("The title must drag the window.");
    }

    [TestCase("file")]
    [TestCase("view")]
    [TestCase("tools")]
    [TestCase("help")]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesClientInputForEveryTitleAction(string name)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var action = fixture.Action(name);
        WindowChrome.SetIsHitTestVisibleInChrome(action, false);
        fixture.Reject($"{Label(action)} must receive client input in the title bar.");
    }

    [TestCase("file")]
    [TestCase("view")]
    [TestCase("tools")]
    [TestCase("help")]
    [Category("Integration")]
    public void TitleBarDiagnosticRejectsActionsOutsideTheTitleBar(string name)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var action = fixture.Action(name);
        fixture.MoveToProcessToolbar(action);
        Assert.That(fixture.Window.TitleBarArea.IsAncestorOf(action), Is.False);
        fixture.Reject($"{Label(action)} must receive client input in the title bar.");
    }

    [TestCase("top", -0.001, true)]
    [TestCase("top", 0, false)]
    [TestCase("top", 0.001, false)]
    [TestCase("bottom", -0.001, false)]
    [TestCase("bottom", 0, false)]
    [TestCase("bottom", 0.001, true)]
    [TestCase("right", -0.001, false)]
    [TestCase("right", 0, false)]
    [TestCase("right", 0.001, true)]
    [TestCase("height", 27.999, true)]
    [TestCase("height", 28, false)]
    [TestCase("height", 28.001, false)]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesActionContainmentAndMinimumHeight(string edge, double value, bool rejected)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var window = fixture.Window;
        Control action = edge == "right" ? window.HelpMenu : window.FileMenu;
        if (edge is "top" or "bottom")
        {
            action.Height = 28;
            fixture.Layout();
        }

        if (edge == "right")
        {
            window.TitleBarArea.Width = 600;
            window.TitleBarArea.HorizontalAlignment = HorizontalAlignment.Left;
            // The shifted Help header crosses the drag filler; keep the menu above it so only containment is tested.
            Panel.SetZIndex(window.MainMenu, 1);
            fixture.Layout();
        }

        var before = fixture.Bounds(action);
        if (edge == "height")
        {
            action.Height = value;
        }
        else
        {
            var dx = edge == "right" ? window.TitleBarArea.ActualWidth - before.Right + value : 0;
            var dy = edge == "top" ? value - before.Top
                : edge == "bottom" ? window.TitleBarArea.ActualHeight - before.Bottom + value : 0;
            action.RenderTransform = new TranslateTransform(dx, dy);
        }

        fixture.Layout();
        var bounds = fixture.Bounds(action);
        var actual = edge switch
        {
            "top" => bounds.Top, "bottom" => bounds.Bottom - window.TitleBarArea.ActualHeight,
            "right" => bounds.Right - window.TitleBarArea.ActualWidth, _ => action.ActualHeight
        };
        Assert.That(actual, Is.EqualTo(value).Within(1e-8));
        fixture.Verify(rejected, $"{Label(action)} does not fit fully inside the title bar.");
    }

    [TestCase(-0.001, true)]
    [TestCase(0, false)]
    [TestCase(0.001, false)]
    [TestCase(15.999, false)]
    [TestCase(16, false)]
    [TestCase(16.001, true)]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesTheVersionToFileGap(double gap, bool rejected)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var window = fixture.Window;
        var titleRight = fixture.Bounds(window.ViewTitle).Right;
        var shift = titleRight + gap - fixture.Bounds(window.FileMenu).Left;
        foreach (var action in new[] { window.FileMenu, window.ViewMenu, window.ToolsMenu, window.HelpMenu })
            action.RenderTransform = new TranslateTransform(shift, 0);
        fixture.Layout();
        Assert.That(fixture.Bounds(window.FileMenu).Left - titleRight, Is.EqualTo(gap).Within(1e-8));
        fixture.Verify(rejected, "File must follow the version in the title bar.");
    }

    [TestCase(-0.6, true)]
    [TestCase(-0.5, false)]
    [TestCase(0, false)]
    [Category("Integration")]
    public void TitleBarDiagnosticDetectsOverlappingMenuHeaders(double gap, bool rejected)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var window = fixture.Window;
        window.ToolsMenu.RenderTransform = new TranslateTransform(
            fixture.Bounds(window.ViewMenu).Right + gap - fixture.Bounds(window.ToolsMenu).Left, 0);
        fixture.Layout();
        Assert.That(fixture.Bounds(window.ToolsMenu).Left - fixture.Bounds(window.ViewMenu).Right,
            Is.EqualTo(gap).Within(1e-8));
        fixture.Verify(rejected, $"ToolsMenu overlaps another title-bar action in {Strings.Culture?.Name ?? "en"}.");
    }

    [TestCase("range")]
    [TestCase("mode")]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesChartControlAncestry(string name)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var element = name == "range" ? (FrameworkElement)fixture.Window.RangeSelector : fixture.Window.ChartViewButton;
        fixture.MoveToProcessToolbar(element);
        Assert.That(fixture.Window.ChartFooter.IsAncestorOf(element), Is.False);
        fixture.VerifyHeader(true);
    }

    [TestCase("range", 24.999, false)]
    [TestCase("range", 25, false)]
    [TestCase("range", 25.001, true)]
    [TestCase("resource", 43.999, false)]
    [TestCase("resource", 44, false)]
    [TestCase("resource", 44.001, true)]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesChartHeaderHeightBoundaries(string name, double height, bool rejected)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        FrameworkElement element = name == "range" ? fixture.Window.RangeSelector : fixture.Window.ResourceHeader;
        element.Height = height;
        fixture.Layout();
        Assert.That(element.ActualHeight, Is.EqualTo(height).Within(1e-8));
        fixture.VerifyHeader(rejected);
    }

    [TestCase(-0.001, false)]
    [TestCase(0, false)]
    [TestCase(0.001, true)]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesProcessToolbarPaddingLimit(double offset, bool rejected)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var view = fixture.Window.Processes;
        var height = view.ProcessToolbarGrid.ActualHeight + 11 + offset;
        view.ProcessHeader.Height = height;
        fixture.Layout();
        Assert.That(view.ProcessHeader.ActualHeight, Is.EqualTo(height).Within(1e-8));
        fixture.VerifyHeader(rejected);
    }

    [TestCase("resize")]
    [TestCase("caption")]
    [Category("Integration")]
    public void TitleBarDiagnosticPreservesNativeResizeAndCaptionRequirements(string name)
    {
        using var fixture = new TitleBarDiagnostic(_directory);
        var chrome = WindowChrome.GetWindowChrome(fixture.Window);
        if (name == "resize") chrome.ResizeBorderThickness = new Thickness(0);
        else chrome.UseAeroCaptionButtons = false;
        fixture.Reject(name == "resize"
            ? "The integrated title bar lost the left resize border."
            : "Native Minimize, Maximize and Close caption buttons must remain available.");
    }

    private static object Label(Control action)
    {
        return action is MenuItem item ? item.Header : ((Button)action).Content;
    }

    private sealed class TitleBarDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly Action _check;
        internal MainWindow Window => _fixture.Window;

        internal TitleBarDiagnostic(string directory)
        {
            _fixture = new MetricCaptureDiagnostic(directory);
            try
            {
                Window.Width = 1400;
                Layout();
                _check = typeof(WindowDiagnostics).GetMethod("ValidateTitleBar",
                        BindingFlags.Instance | BindingFlags.NonPublic)!
                    .CreateDelegate<Action>(new WindowDiagnostics(Window));
                Assert.DoesNotThrow(_check, "The unmodified owned window must satisfy the original validator.");
            }
            catch
            {
                _fixture.Dispose();
                throw;
            }
        }

        internal Control Action(string name)
        {
            return name switch
            {
                "file" => Window.FileMenu,
                "view" => Window.ViewMenu,
                "tools" => Window.ToolsMenu,
                "help" => Window.HelpMenu,
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
        }

        internal void Layout()
        {
            Window.UpdateLayout();
        }

        internal Rect Bounds(FrameworkElement element)
        {
            return element.TransformToAncestor(Window.TitleBarArea)
                .TransformBounds(new Rect(element.RenderSize));
        }

        internal void MoveToProcessToolbar(FrameworkElement element)
        {
            if (element.Parent is Menu menu) menu.Items.Remove(element);
            else ((Panel)element.Parent).Children.Remove(element);
            Grid.SetRow(element, 1);
            Grid.SetColumn(element, 0);
            element.VerticalAlignment = VerticalAlignment.Center;
            element.HorizontalAlignment = HorizontalAlignment.Left;
            Window.Processes.ProcessToolbarGrid.Children.Add(element);
            Layout();
        }

        internal void Reject(string message)
        {
            Layout();
            var error = Assert.Throws<InvalidOperationException>(_check);
            Assert.That(error!.Message, Is.EqualTo(message));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        internal void Verify(bool rejected, string message)
        {
            if (rejected) Reject(message);
            else Assert.DoesNotThrow(_check);
        }

        internal void VerifyHeader(bool rejected)
        {
            Verify(rejected,
                $"The live chart/process headers did not stay compact: range={Window.RangeSelector.ActualHeight}, resource={Window.ResourceHeader.ActualHeight}, process={Window.Processes.ProcessHeader.ActualHeight}.");
        }

        public void Dispose()
        {
            _fixture.Dispose();
        }
    }
}