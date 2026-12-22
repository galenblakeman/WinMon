using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(620)]
    [TestCase(900)]
    [TestCase(1400)]
    [Category("Integration")]
    public void ServiceToolbarDiagnosticAcceptsOriginalResponsiveLayoutsWithoutChangingThem(double width)
    {
        using var fixture = new ServiceToolbarDiagnostic(width);
        var before = fixture.Snapshot();
        Assert.DoesNotThrow(() => fixture.Check(fixture.View));
        Assert.That(fixture.Snapshot(), Is.EqualTo(before));
        Assert.That(fixture.Pin.IsVisible, Is.True);
    }

    private sealed class ServiceToolbarDiagnostic : IDisposable
    {
        private readonly Application _application;
        private readonly bool _addedCaptionStyle;
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;
        private readonly Window? _window;
        internal ServicesView View { get; }
        internal Button Pin { get; }
        internal Action<ServicesView> Check { get; }

        internal ServiceToolbarDiagnostic(double width)
        {
            _application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            _addedCaptionStyle = !_application.Resources.Contains("CaptionButton");
            try
            {
                if (_addedCaptionStyle) _application.Resources["CaptionButton"] = new Style(typeof(Button));
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(_application.Dispatcher));
                View = new ServicesView();
                View.ActionRequested += (_, _, _) =>
                    throw new AssertionException("Diagnostic geometry must never request a service action.");
                var group = new ServiceGroup("service:owned", [new("owned", "Owned fixture service", 1, 0, 1)], null,
                    []);
                var frame = new ServiceFrame(new MonitorSample(DateTimeOffset.UnixEpoch, 0, [], 0), [group]);
                View.Update(frame, [frame], false);
                _window = new Window
                {
                    Content = View, Width = width, Height = 500, ShowInTaskbar = false, ShowActivated = false,
                    Opacity = 0, Title = "Owned service diagnostic geometry fixture"
                };
                _window.Show();
                Flush();
                Pin = TestTree.Visual<Button>(View)
                    .Single(button => button.Name == "ServicePin" && button.IsVisible);
                Check = (typeof(WindowDiagnostics).GetMethod("VerifyServicesScenarioToolbar",
                             BindingFlags.Static | BindingFlags.NonPublic)
                         ?? throw new InvalidOperationException("Missing service scenario toolbar validation"))
                    .CreateDelegate<Action<ServicesView>>();
                Assert.That(View.IsVisible, Is.True);
                Assert.DoesNotThrow(() => Check(View),
                    "The original responsive layout must be valid.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Flush()
        {
            View.UpdateLayout();
            TestDispatcher.Run(() => View.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
        }

        internal Rect Bounds(FrameworkElement element)
        {
            return element.TransformToAncestor(View).TransformBounds(new Rect(element.RenderSize));
        }

        internal Rect[] Snapshot()
        {
            return new FrameworkElement[]
            {
                View.RankingControls, View.ServiceFilters,
                View.Workers, View.PinnedOnlyCheckBox, View.StatusFilter, Pin, View.SelectionIdentity, View.Summary,
                View.ActionControls
            }.Select(Bounds).ToArray();
        }

        public void Dispose()
        {
            try
            {
                _window?.Close();
                View?.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            }
            finally
            {
                if (_addedCaptionStyle) _application.Resources.Remove("CaptionButton");
                SynchronizationContext.SetSynchronizationContext(_context);
            }
        }
    }
}