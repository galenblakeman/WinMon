using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    [SetCulture("en-US")]
    public void CompactDiagnosticPreservesOwnedPreferenceRoundTripReadoutsAndFixtureReport()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var position = new PositionDiagnostic(_directory);
        var originalWindows = Application.Current.Windows.Cast<Window>().ToArray();
        var fullSize = new Size(position.Window.Width, position.Window.Height);
        try
        {
            scope.Run((output, token) =>
                position.RunWithControlledRecoveryAsync(diagnostic =>
                    diagnostic.CaptureCompactDiagnosticsAsync(output, token)));
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "compact.json")));
            foreach (var name in new[]
                     {
                         "ButtonRoundTrip", "PreferenceRoundTrip", "FullSizeRestored", "ChartTogglePreserved",
                         "OptionalDisk", "MissingReadings", "GapInFixture", "AlwaysNativePeakLabelsAndTooltips",
                         "MemoryPressureDetails"
                     })
                Assert.That(report.RootElement.GetProperty(name).GetBoolean(), Is.True, name);
            Assert.Multiple(() =>
            {
                Assert.That(position.Window.CompactMode, Is.False);
                Assert.That(new Size(position.Window.Width, position.Window.Height), Is.EqualTo(fullSize));
                Assert.That(position.Window.SamplingTask, Is.Null);
                Assert.That(scope.DispatcherError, Is.Null);
                Assert.That(scope.TimedOut, Is.False);
            });
            var fixture = Application.Current.Windows.OfType<MainWindow>()
                .Single(window => !originalWindows.Contains(window));
            Assert.Multiple(() =>
            {
                Assert.That(fixture.IsVisible, Is.False);
                Assert.That(fixture.CompactMode, Is.False);
                Assert.That(fixture.Session.History.Samples, Has.Count.EqualTo(120));
                Assert.That(fixture.Preferences.SecondaryDrive, Is.Null);
                Assert.That(fixture.GpuMetric.Toggle.IsChecked, Is.False);
                Assert.That(fixture.SamplingTask, Is.Null);
            });
            var files = Directory.GetFiles(_directory, "*.png");
            Assert.That(files.Length, Is.GreaterThan(10));
            foreach (var path in files)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                Assert.That(image.PixelWidth, Is.GreaterThan(0));
                Assert.That(image.PixelHeight, Is.GreaterThan(0));
            }
        }
        finally
        {
            CloseCompactOwnedFixtures(originalWindows);
        }
    }

    private static void CloseCompactOwnedFixtures(IEnumerable<Window> originalWindows)
    {
        foreach (var window in Application.Current.Windows.OfType<MainWindow>()
                     .Where(window => !originalWindows.Contains(window)).ToArray())
        {
            window.SnapshotCopiedTimer.Stop();
            foreach (var view in new FrameworkElement[]
                         { window.UsageView, window.Processes, window.ServiceView, window.ConnectionView })
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            window.CloseForFixture();
            window.Lifetime.Dispose();
        }
    }
}