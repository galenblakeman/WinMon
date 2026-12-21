using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ConnectionToolbarDiagnosticAcceptsOwnedAlignedControlsAndBothPinSummaryStates(bool pins)
    {
        using var fixture = new ConnectionToolbarDiagnostic(_directory, pins);
        fixture.Verify(null);
    }

    private sealed class ConnectionToolbarDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        internal MainWindow Window => _ui.Window;
        internal ConnectionsView View => Window.ConnectionView;
        internal FrameworkElement[] Controls { get; }
        internal Canvas Canvas { get; } = new() { Width = 1200, Height = 160 };
        internal Canvas Pins { get; } = new() { Width = 300, Height = 30 };
        internal Action Check { get; }

        internal ConnectionToolbarDiagnostic(string directory, bool pins = false)
        {
            _ui = new UpdateUi(directory, true);
            try
            {
                Controls = [View.Rank, View.AppsOnly, View.PinnedOnly, View.TrafficPeriod];
                foreach (var control in Controls)
                {
                    Detach(control);
                    control.MinWidth = control.MinHeight = 0;
                    control.Width = 160;
                    control.Height = 40;
                    control.Margin = new Thickness();
                    Canvas.Children.Add(control);
                }

                Detach(View.PinSummary);
                Detach(View.ConnectionHeaders);
                View.ConnectionHeaders.Children.Clear();
                View.ConnectionHeaders.ColumnDefinitions.Clear();
                View.ConnectionHeaders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                View.ConnectionHeaders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                View.ConnectionHeaders.RowDefinitions.Clear();
                View.ConnectionHeaders.MinWidth = 0;
                View.ConnectionHeaders.Width = 300;
                View.ConnectionHeaders.Height = 30;
                View.ConnectionHeaders.Margin = new Thickness();
                Grid.SetColumnSpan(Pins, 2);
                View.ConnectionHeaders.Children.Add(Pins);
                View.PinSummary.MinWidth = View.PinSummary.MinHeight = 0;
                View.PinSummary.Margin = new Thickness();
                View.PinSummary.Width = 60;
                View.PinSummary.Height = 20;
                View.PinSummary.Visibility = pins ? Visibility.Visible : Visibility.Collapsed;
                Pins.Children.Add(View.PinSummary);
                Canvas.Children.Add(View.ConnectionHeaders);
                SetPosition(View.ConnectionHeaders, 0, 60);
                for (var i = 0; i < Controls.Length; i++) SetPosition(Controls[i], i * 180, 0);
                SetPosition(View.PinSummary, 10, 0);
                View.AppsOnly.FontSize = 12;
                Window.ConnectionView.ConnectionVolumeValue.Text = "owned total";
                View.Content = Canvas;
                View.Visibility = Visibility.Visible;
                View.UseLayoutRounding = false;
                View.Width = 1200;
                View.Height = 160;
                var verify = (typeof(WindowDiagnostics).GetMethod("VerifyConnectionsScenarioToolbar",
                                  BindingFlags.Static | BindingFlags.NonPublic)
                              ?? throw new InvalidOperationException("Missing Connections scenario toolbar validator"))
                    .CreateDelegate<Action<MainWindow>>();
                Check = () => verify(Window);
                Flush();
                Assert.That(View.ActualWidth, Is.EqualTo(1200));
                for (var i = 0; i < Controls.Length; i++)
                    Assert.That(Bounds(Controls[i]), Is.EqualTo(new Rect(i * 180, 0, 160, 40)));
                Assert.That(View.ConnectionHeaders.ColumnDefinitions[0].ActualWidth, Is.EqualTo(120));
            }
            catch
            {
                _ui.Dispose();
                throw;
            }
        }

        private static void Detach(FrameworkElement element)
        {
            if (element.Parent is Panel panel) panel.Children.Remove(element);
            else if (element.Parent is Decorator decorator) decorator.Child = null;
            else if (element.Parent is ContentControl content) content.Content = null;
            else throw new AssertionException("Unexpected owned connection control parent.");
        }

        private static void SetPosition(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
        }

        internal void Flush()
        {
            View.Measure(new Size(1200, 160));
            View.Arrange(new Rect(0, 0, 1200, 160));
            View.UpdateLayout();
        }

        internal Rect Bounds(FrameworkElement control)
        {
            return control.TransformToAncestor(View).TransformBounds(new Rect(control.RenderSize));
        }

        internal void Place(FrameworkElement control, double x, double y)
        {
            SetPosition(control, x, y);
            Flush();
            Assert.That(Bounds(control).Left, Is.EqualTo(x).Within(1e-8));
            Assert.That(Bounds(control).Top, Is.EqualTo(y).Within(1e-8));
        }

        internal void Verify(string? error)
        {
            var before = Snapshot();
            if (error is null) Assert.DoesNotThrow(Check);
            else Assert.That(Assert.Throws<InvalidOperationException>(Check)!.Message, Is.EqualTo(error));
            Assert.That(Snapshot(), Is.EqualTo(before));
        }

        private object[] Snapshot()
        {
            return Controls.Select(control => (object)Bounds(control)).Concat(new object[]
            {
                View.PinSummary.Visibility == Visibility.Visible
                    ? View.PinSummary.TransformToAncestor(View.ConnectionHeaders)
                        .TransformBounds(new Rect(View.PinSummary.RenderSize))
                    : Rect.Empty,
                Window.ConnectionView.ConnectionVolumeValue.Text, View.AppsOnly.FontSize, View.PinSummary.Visibility
            }).ToArray();
        }

        public void Dispose()
        {
            Assert.That(Window.Session.HasLiveSample, Is.False);
            _ui.Dispose();
        }
    }
}