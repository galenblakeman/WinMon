using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [Category("Integration")]
    public void ActivityPanelDiagnosticPreservesTabsSplitCollapseFocusPersistenceAndOriginalWindowState(int originalTab)
    {
        using var fixture = new ActivityPanelDiagnostic(_directory);
        fixture.Tabs[originalTab].IsChecked = true;
        var preferences = fixture.Window.Preferences;
        var width = fixture.Window.Width;
        var height = fixture.Window.Height;
        var windows = Application.Current.Windows.Cast<Window>().ToArray();
        TestDispatcher.Run(() => fixture.Run());
        Assert.That(fixture.Window.Preferences, Is.EqualTo(preferences));
        Assert.That(fixture.Window.Width, Is.EqualTo(width));
        Assert.That(fixture.Window.Height, Is.EqualTo(height));
        Assert.That(fixture.Tabs[originalTab].IsChecked, Is.True);
        Assert.That(fixture.Window.CompactMode, Is.False);
        Assert.That(fixture.Window.Session.HasLiveSample, Is.False);
        Assert.That(Application.Current.Windows.Cast<Window>(), Is.EquivalentTo(windows));
        Assert.That(File.ReadAllText(Path.Combine(_directory, "activity-panel-passed.txt")),
            Is.EqualTo(
                "Collapse, restore, resized split, all tabs, focus, Compact view and persisted restart checks passed."));
        var images = Directory.GetFiles(_directory, "*.png");
        Assert.That(images, Has.Length.EqualTo(24));
        Assert.That(Directory.GetFiles(_directory, "*.json"), Has.Length.EqualTo(3));
        foreach (var path in images)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            if (originalTab == 0 && TestContext.Parameters.Get("ActivityPanelDiagnosticArtifactDirectory") is
                    { Length: > 0 } artifacts)
            {
                Directory.CreateDirectory(artifacts);
                stream.Position = 0;
                using var copy = File.Create(Path.Combine(artifacts, Path.GetFileName(path)));
                stream.CopyTo(copy);
            }
        }
    }

    private sealed class ActivityPanelDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly string _directory;
        internal MainWindow Window => _fixture.Window;

        internal RadioButton[] Tabs =>
            [Window.ProcessesTab, Window.ServicesTab, Window.UsageTab, Window.ConnectionsTab,
                Window.StartupAppsTab];

        private readonly Window[] _windows;

        internal ActivityPanelDiagnostic(string directory, bool ready = true)
        {
            _directory = directory;
            _fixture = new MetricCaptureDiagnostic(directory, activate: true);
            // Preferences are supplied by this fixture; avoid OnLoaded's native sampler
            // while allowing chart-selector handlers past their startup readiness guard.
            Window.PreferencesLoaded = ready;
            _windows = Application.Current.Windows.Cast<Window>().ToArray();
        }

        internal Task Run(CancellationToken token = default, string? output = null)
        {
            return typeof(WindowDiagnostics)
                .GetMethod("CaptureActivityPanelAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<string, CancellationToken, Task>>(new WindowDiagnostics(Window))(
                    output ?? _directory, token);
        }

        internal void AssertRestored(MonitorPreferences original, int tab)
        {
            Assert.That(Window.Preferences, Is.EqualTo(original));
            Assert.That(Window.Width, Is.EqualTo(1000));
            Assert.That(Window.Height, Is.EqualTo(840));
            Assert.That(Tabs[tab].IsChecked, Is.True);
            Assert.That(Window.CompactMode, Is.False);
            Assert.That(Window.Session.HasLiveSample, Is.False);
            Assert.That(Window.SamplingTask, Is.Null);
            Assert.That(Application.Current.Windows.Cast<Window>(), Is.EquivalentTo(_windows));
        }

        public void Dispose()
        {
            _fixture.Dispose();
        }
    }
}
