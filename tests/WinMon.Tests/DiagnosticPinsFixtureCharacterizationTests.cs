using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void PinsFixtureDiagnosticPreservesPinFilteringGroupingSnapshotDividerAndRowUnpinContracts()
    {
        using var fixture = new PinsDiagnosticScope(_directory);
        TestDispatcher.Run(() => WindowDiagnostics.CapturePinsFixtureAsync(_directory, default));
        var window = fixture.CreatedWindow();
        Assert.That(window.IsVisible, Is.False);
        Assert.That(window.Session.History.Samples, Has.Count.EqualTo(120));
        Assert.That(window.Session.History.Samples.All(sample => sample.Processes.Count == 6), Is.True);
        Assert.That(window.Session.HasLiveSample, Is.False);
        Assert.That(window.SamplingTask, Is.Null);
        Assert.That(window.SnapshotCopiedTimer.IsEnabled, Is.False);
        Assert.That(window.Processes.Pins.Count(false), Is.EqualTo(2));
        Assert.That(window.Processes.Pins.Count(true), Is.EqualTo(1));
        Assert.That(window.Processes.PinnedRows.Count(row => row.Visibility == Visibility.Visible), Is.EqualTo(2));
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "pins.json")));
        foreach (var name in new[]
                 {
                     "StableOrder", "Deduplicated", "Exited", "PinnedOnly", "Search", "AppsOnly",
                     "GroupedPins", "SnapshotCopy", "RowButtonUnpin"
                 })
            Assert.That(report.RootElement.GetProperty(name).GetBoolean(), Is.True, name);
        Assert.That(report.RootElement.GetProperty("Themes").EnumerateArray().Select(value => value.GetString()),
            Is.EqualTo(new[] { "Dark", "Light" }));
        var images = Directory.GetFiles(_directory, "*.png");
        Assert.That(images, Has.Length.EqualTo(7));
        foreach (var path in images)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            if (TestContext.Parameters.Get("PinsDiagnosticArtifactDirectory") is { Length: > 0 } artifacts)
            {
                Directory.CreateDirectory(artifacts);
                stream.Position = 0;
                using var copy = File.Create(Path.Combine(artifacts, Path.GetFileName(path)));
                stream.CopyTo(copy);
            }
        }
    }

    private sealed class PinsDiagnosticScope : IDisposable
    {
        private readonly UpdateUi _ui;
        private readonly Window[] _existing;

        internal PinsDiagnosticScope(string directory, string captionMode = "normal")
        {
            _ui = new UpdateUi(directory, true);
            Directory.CreateDirectory(directory);
            var document = XDocument.Load(Path.Combine(TestContext.CurrentContext.TestDirectory,
                "Fixtures", "DiagnosticPins", "App.xaml.xml"));
            XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            var caption = document.Root!.Element(presentation + "Application.Resources")!
                .Elements(presentation + "Style")
                .Single(style => (string?)style.Attribute(xaml + "Key") == "CaptionButton");
            var dictionary = new XElement(presentation + "ResourceDictionary",
                new XAttribute(XNamespace.Xmlns + "x", xaml.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "controls", "clr-namespace:WinMon.Controls;assembly=WinMon"),
                new XElement(caption));
            if (captionMode == "no-fill")
                foreach (var setter in dictionary.Descendants(presentation + "Setter")
                             .Where(setter => (string?)setter.Attribute("Property") == "Fill").ToArray())
                    setter.Remove();
            var resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
            Application.Current.Resources["CaptionButton"] = captionMode == "empty"
                ? new Style(typeof(Button))
                : resources["CaptionButton"];
            _existing = Application.Current.Windows.Cast<Window>().ToArray();
        }

        internal MainWindow CreatedWindow()
        {
            return Application.Current.Windows.OfType<MainWindow>().Single(window => !_existing.Contains(window));
        }

        public void Dispose()
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>()
                         .Where(window => !_existing.Contains(window)).ToArray())
            {
                window.SnapshotCopiedTimer.Stop();
                foreach (var view in new FrameworkElement[]
                             { window.UsageView, window.Processes, window.ServiceView, window.ConnectionView })
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                window.CloseForFixture();
                window.Lifetime.Dispose();
            }

            _ui.Dispose();
        }
    }
}
