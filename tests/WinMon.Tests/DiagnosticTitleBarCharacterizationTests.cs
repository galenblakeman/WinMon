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

        public void Dispose()
        {
            _fixture.Dispose();
        }
    }
}