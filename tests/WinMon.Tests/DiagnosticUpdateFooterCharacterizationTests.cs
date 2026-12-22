using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        foreach (var file in expected) fixture.AssertPng(file);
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
        internal MainWindow Window => _fixture.Window;

        internal UpdateFooterDiagnostic(string directory, string theme, double height, bool previousFooter)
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
            }
            catch
            {
                _fixture.Dispose();
                throw;
            }
        }

        internal Task Start()
        {
            return typeof(WindowDiagnostics)
                .GetMethod("CaptureUpdateDiagnosticsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<string, CancellationToken, Task>>(new WindowDiagnostics(Window))(
                    _directory, CancellationToken.None);
        }

        internal void AssertRestored()
        {
            Assert.That(Window.Preferences, Is.SameAs(_preferences));
            Assert.That(Window.Height, Is.EqualTo(_height));
            Assert.That(Window.UpdateFooter.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((SolidColorBrush)Window.FindResource("Surface")).Color, Is.EqualTo(_surface));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        internal void AssertPng(string file)
        {
            using var stream = File.Open(Path.Combine(_directory, file), FileMode.Open, FileAccess.ReadWrite,
                FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            Assert.That(frame.DpiX, Is.EqualTo(96).Within(.1));
        }

        public void Dispose()
        {
            _fixture.Dispose();
        }
    }
}