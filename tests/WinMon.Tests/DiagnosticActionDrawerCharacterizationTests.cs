using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;
using WinMon.Resources;
using DependencyPropertyDescriptor = System.ComponentModel.DependencyPropertyDescriptor;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void ActionDrawerDiagnosticPreservesCollapseShowCountsAndOriginalPreferences()
    {
        using var fixture = new ActionDrawerDiagnostic(_directory);
        var original = fixture.Window.Preferences;
        TestDispatcher.Run(() => fixture.Run());
        fixture.AssertRestored(original);
        foreach (var name in new[] { "open", "collapsed-dark", "collapsed-light" })
        {
            var path = Path.Combine(_directory, $"action-drawer-{name}.png");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            if (TestContext.Parameters.Get("ActionDrawerArtifactDirectory") is { Length: > 0 } artifacts)
            {
                Directory.CreateDirectory(artifacts);
                stream.Position = 0;
                using var copy = File.Create(Path.Combine(artifacts, Path.GetFileName(path)));
                stream.CopyTo(copy);
            }
        }

        Assert.That(Directory.GetFiles(_directory, "*.png"), Has.Length.EqualTo(3));
    }

    private sealed class ActionDrawerDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly string _directory;
        private readonly List<Action> _cleanup = [];
        internal MainWindow Window => _fixture.Window;

        internal ActionDrawerDiagnostic(string directory, bool seed = true)
        {
            _directory = directory;
            _fixture = new MetricCaptureDiagnostic(directory);
            try
            {
                // The minimal fixture resources omit the App.xaml command setter.
                var style = new Style(typeof(Button));
                style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 28d));
                style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 28d));
                style.Setters.Add(new Setter(Button.CommandProperty, ActionDrawer.CollapseCommand));
                Application.Current.Resources["ActionBarCollapseButton"] = style;
                if (seed)
                {
                    var process = new ProcessUsage(int.MaxValue - 500, 100, "owned drawer process", 3, 1_048_576)
                        { HasAppWindow = true, ThreadCount = 7, HandleCount = 11 };
                    TestDispatcher.Run(() => ProcessIconProvider.GetAsync(process));
                    Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 7, [process], 0)
                        { Resources = new ResourceSample { ProcessCount = 7, ThreadCount = 70, HandleCount = 700 } });
                    Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(2), 9, [process], 0)
                        { Resources = new ResourceSample { ProcessCount = 7, ThreadCount = 70, HandleCount = 700 } });
                }

                Window.RefreshVisiblePresentation();
                Window.UpdateLayout();
            }
            catch
            {
                _fixture.Dispose();
                throw;
            }
        }

        internal Task Run(CancellationToken token = default, string? output = null)
        {
            return typeof(WindowDiagnostics)
                .GetMethod("CaptureActionDrawerAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<string, CancellationToken, Task>>(new WindowDiagnostics(Window))(
                    output ?? _directory, token);
        }

        internal void ForceProperty(DependencyObject element, DependencyProperty property, object badValue,
            Func<bool> when)
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
            EventHandler apply = (_, _) =>
            {
                if (when() && !Equals(element.GetValue(property), badValue)) element.SetValue(property, badValue);
            };
            descriptor.AddValueChanged(element, apply);
            _cleanup.Add(() => descriptor.RemoveValueChanged(element, apply));
        }

        internal void AssertRestored(MonitorPreferences original)
        {
            Assert.That(Window.Preferences, Is.SameAs(original));
            Assert.That(Window.Processes.ActionsHidden, Is.EqualTo(original.ProcessActionsHidden));
            Assert.That(Window.ServiceView.ActionsHidden, Is.EqualTo(original.ProcessActionsHidden));
            Assert.That(Window.UsageView.ActionsHidden, Is.EqualTo(original.ProcessActionsHidden));
            Assert.That(Window.SelectedSample, Is.Null);
            Assert.That(Window.ShownSamplingError, Is.Null);
            Assert.That(Window.Processes.ProcessCountValue.Text, Is.EqualTo("7"));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        public void Dispose()
        {
            foreach (var cleanup in _cleanup) cleanup();
            _fixture.Dispose();
        }
    }
}