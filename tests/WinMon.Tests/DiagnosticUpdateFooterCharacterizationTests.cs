using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase("Dark", 840, false)]
    [TestCase("Light", 700, true)]
    [Category("Integration")]
    public void UpdateFooterDiagnosticPreservesFourCapturesAndRestoresOwnedPreferences(string theme, double height,
        bool previousFooter)
    {
        using var fixture = new UpdateFooterDiagnostic(_directory, theme, height, previousFooter);
        TestDispatcher.Run(() => fixture.Start());
        var expected = new[]
            { "update-footer-dark.png", "update-footer-light.png", "update-footer-short.png", "update-progress.png" };
        Assert.That(Directory.GetFiles(_directory, "*.png").Select(Path.GetFileName), Is.EquivalentTo(expected));
        foreach (var file in expected) fixture.AssertPng(file, $"{theme}-{height:0}-{file}");
        fixture.AssertRestored();
        Assert.That(fixture.Window.UpdateStatusText.Text, Is.EqualTo(Strings.Format(Strings.DownloadingUpdate, 42)));
        Assert.That(fixture.Window.CancelUpdateButton.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(fixture.Window.DismissUpdateButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(fixture.Window.UpdateNowButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(fixture.Window.ReleaseNotesButton.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    private sealed class UpdateFooterDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly string _directory;
        private readonly MonitorPreferences _preferences;
        private readonly double _height;
        private readonly Color _surface;
        private readonly List<Action> _cleanup = [];
        internal MainWindow Window => _fixture.Window;
        internal List<(double Status, double Button, double Footer)> ObservedSizes { get; } = [];

        internal UpdateFooterDiagnostic(string directory, string theme = "Dark", double height = 840,
            bool previousFooter = false)
        {
            _fixture = new MetricCaptureDiagnostic(directory);
            try
            {
                _directory = directory;
                Window.Preferences = Window.Preferences with { Theme = theme };
                Window.ApplyTheme(false, false);
                Window.Height = height;
                if (previousFooter) Window.ShowUpdateStatus("owned previous footer", true);
                Window.UpdateLayout();
                _preferences = Window.Preferences;
                _height = Window.Height;
                _surface = ((SolidColorBrush)Window.FindResource("Surface")).Color;
                SizeChangedEventHandler observe = (_, _) =>
                {
                    if (Window.UpdateFooter.Visibility == Visibility.Visible)
                        ObservedSizes.Add((Window.UpdateStatusText.ActualWidth, Window.UpdateNowButton.ActualWidth,
                            Window.UpdateFooter.ActualHeight));
                };
                foreach (var element in new FrameworkElement[]
                             { Window.UpdateStatusText, Window.UpdateNowButton, Window.UpdateFooter })
                {
                    element.SizeChanged += observe;
                    _cleanup.Add(() => element.SizeChanged -= observe);
                }
            }
            catch
            {
                _fixture.Dispose();
                throw;
            }
        }

        internal Task Start(string? output = null, CancellationToken token = default)
        {
            return typeof(WindowDiagnostics)
                .GetMethod("CaptureUpdateDiagnosticsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<string, CancellationToken, Task>>(new WindowDiagnostics(Window))(
                    output ?? _directory, token);
        }

        internal void Cleanup(Action action)
        {
            _cleanup.Add(action);
        }

        internal void Reject(string message)
        {
            var error = Assert.Throws<InvalidOperationException>(() => TestDispatcher.Run(() => Start()));
            Assert.That(error!.Message, Is.EqualTo(message));
        }

        internal Rect Bounds(FrameworkElement element)
        {
            return element.TransformToAncestor(Window).TransformBounds(new Rect(element.RenderSize));
        }

        internal void AssertRestored()
        {
            Assert.That(Window.Preferences, Is.SameAs(_preferences));
            Assert.That(Window.Height, Is.EqualTo(_height));
            Assert.That(Window.UpdateFooter.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((SolidColorBrush)Window.FindResource("Surface")).Color, Is.EqualTo(_surface));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        internal void AssertPng(string file, string artifact)
        {
            using var stream = File.Open(Path.Combine(_directory, file), FileMode.Open, FileAccess.ReadWrite,
                FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            Assert.That(frame.DpiX, Is.EqualTo(96).Within(.1));
            var directory = TestContext.Parameters.Get("UpdateFooterArtifactDirectory", "");
            if (directory.Length == 0) return;
            Directory.CreateDirectory(directory);
            using var copy = File.Create(Path.Combine(directory, artifact));
            stream.Position = 0;
            stream.CopyTo(copy);
        }

        public void Dispose()
        {
            foreach (var cleanup in _cleanup.AsEnumerable().Reverse()) cleanup();
            _fixture.Dispose();
        }
    }
}