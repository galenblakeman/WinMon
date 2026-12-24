using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
public sealed class BackgroundPictureTests
{
    private string _directory = null!;
    private CultureInfo? _resourceCulture;
    private CultureInfo? _defaultUiCulture;
    private CultureInfo _uiCulture = null!;

    [SetUp]
    public void SetUp()
    {
        // Applying preferences sets the language for the whole process.
        _resourceCulture = Strings.Culture;
        _defaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        _uiCulture = CultureInfo.CurrentUICulture;
        _directory = Path.Combine(Path.GetTempPath(), "WinMon.BackgroundPicture." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        CultureInfo.CurrentUICulture = _uiCulture;
        CultureInfo.DefaultThreadCurrentUICulture = _defaultUiCulture;
        Strings.SetCulture(_resourceCulture);
        Directory.Delete(_directory, true);
    }

    private string[] Stored => Directory.GetFiles(_directory, "background-*.jpg").Select(path => Path.GetFileName(path)!)
        .ToArray();

    private static BitmapSource Picture(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, 255);
        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }

    [TestCase(3000, 1500, 2560, 1280)]
    [TestCase(1500, 3000, 1280, 2560)]
    [TestCase(300, 200, 300, 200)]
    public void ReadLimitsLargePicturesWithoutEnlargingSmallOnes(int width, int height, int expectedWidth,
        int expectedHeight)
    {
        var name = BackgroundPicture.Save(Picture(width, height, Colors.Red), _directory);

        var read = BackgroundPicture.Read(Path.Combine(_directory, name));

        Assert.Multiple(() =>
        {
            Assert.That(BackgroundPicture.NormalizeName(name), Is.EqualTo(name));
            Assert.That(read.IsFrozen, Is.True);
            Assert.That((read.PixelWidth, read.PixelHeight), Is.EqualTo((expectedWidth, expectedHeight)));
        });
    }

    [TestCase((ushort)1, 40, 20)]
    [TestCase((ushort)6, 20, 40)]
    [TestCase((ushort)8, 20, 40)]
    public void ReadTurnsPhotosTheWayTheCameraRecordedThem(ushort orientation, int width, int height)
    {
        var path = Path.Combine(_directory, "photo.jpg");
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", orientation);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Picture(40, 20, Colors.Red), null, metadata, null));
        using (var stream = File.Create(path)) encoder.Save(stream);

        var read = BackgroundPicture.Read(path);

        Assert.That((read.PixelWidth, read.PixelHeight), Is.EqualTo((width, height)));
    }

    [Test]
    public void ReadReportsAFileThatIsNotAPicture()
    {
        var path = Path.Combine(_directory, "note.jpg");
        File.WriteAllText(path, "not a picture");
        Assert.That(() => BackgroundPicture.Read(path),
            Throws.Exception.Matches<Exception>(BackgroundPicture.IsReadError));
    }

    [TestCase("..\\background-0123456789abcdef0123456789abcdef.jpg")]
    [TestCase("background-0123456789abcdef0123456789abcde\\.jpg")]
    [TestCase("settings.json")]
    [TestCase("")]
    public void PreferencesRejectNamesWinMonDidNotCreate(string name)
    {
        var result = PreferenceStore.Validate(new MonitorPreferences
            { BackgroundPicture = name, BackgroundPictureOpacity = 90 });
        Assert.Multiple(() =>
        {
            Assert.That(result.BackgroundPicture, Is.Null);
            Assert.That(result.BackgroundPictureOpacity, Is.EqualTo(BackgroundPicture.MaximumOpacity));
        });
    }

    [Test]
    public void EveryThemeKeepsMutedTextReadableOverTheWorstPicture()
    {
        foreach (var theme in new[] { "Dark", "Light" }.Concat(ThemeFinishes.Names))
        {
            var finish = ThemeFinishes.IsFinish(theme) ? ThemeFinishes.For(theme) : null;
            var light = finish?.Light ?? theme == "Light";
            var muted = (Color)ColorConverter.ConvertFromString(finish?.Muted ?? (light ? "#465D78" : "#B3BDC8"));
            var panel = ((SolidColorBrush)ApplicationTheme.PictureSurfaces(light, finish, 0.4).Panel).Color;
            var shown = BackgroundPicture.Blend(Color.FromRgb(panel.R, panel.G, panel.B),
                light ? Colors.Black : Colors.White, 1 - panel.A / 255d);
            var share = 1 - panel.A / 255d;
            TestContext.Out.WriteLine($"{theme}: {share:P0}, {ChartPalettes.ContrastRatio(muted, shown):F2}:1");
            Assert.Multiple(() =>
            {
                Assert.That(ChartPalettes.ContrastRatio(muted, shown), Is.GreaterThanOrEqualTo(4.45), theme);
                Assert.That(share, Is.InRange(0.01, 0.14), theme);
            });
        }
    }

    [Test]
    public void ApplyingPreferencesStoresReplacesAndRemovesThePicture()
    {
        TestDispatcher.Run(async () =>
        {
            using var ui = new TestMainWindow(store: new PreferenceStore(Path.Combine(_directory, "settings.json")));
            var window = ui.Window;
            await window.ApplyPreferencesAsync(window.Preferences, newBackgroundPicture: Picture(60, 40, Colors.Red));
            var first = Stored.Single();
            Assert.Multiple(() =>
            {
                Assert.That(window.Preferences.BackgroundPicture, Is.EqualTo(first));
                Assert.That(window.PictureLayer.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(window.OverallGraph.Picture, Is.Not.Null);
                Assert.That(((SolidColorBrush)window.FullView.FindResource("PanelSurface")).Color.A, Is.LessThan(255));
                Assert.That(((SolidColorBrush)Application.Current.Resources["PanelSurface"]).Color.A, Is.EqualTo(255));
                Assert.That(window.Processes.ProcessRows.FindResource("Surface"), Is.SameAs(Brushes.Transparent));
            });

            await window.ApplyPreferencesAsync(window.Preferences, newBackgroundPicture: Picture(60, 40, Colors.Blue));
            Assert.That(Stored.Single(), Is.Not.EqualTo(first).And.EqualTo(window.Preferences.BackgroundPicture));

            await window.ApplyPreferencesAsync(window.Preferences with { BackgroundPicture = null });
            Assert.Multiple(() =>
            {
                Assert.That(Stored, Is.Empty);
                Assert.That(window.PictureLayer.Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(window.OverallGraph.Picture, Is.Null);
                Assert.That(window.FullView.Resources.Contains("PanelSurface"), Is.False);
                Assert.That(window.Processes.ProcessRows.Resources.Contains("Surface"), Is.False);
            });
        });
    }

    [Test]
    public void AFailedSaveKeepsTheOldPictureAndLeavesNoNewFile()
    {
        TestDispatcher.Run(async () =>
        {
            using var ui = new TestMainWindow(store: new PreferenceStore(Path.Combine(_directory, "settings.json")));
            var window = ui.Window;
            await window.ApplyPreferencesAsync(window.Preferences, newBackgroundPicture: Picture(60, 40, Colors.Red));
            var saved = Stored.Single();
            window.Lifetime.Cancel();
            var failed = false;
            try
            {
                await window.ApplyPreferencesAsync(window.Preferences, newBackgroundPicture: Picture(9, 9, Colors.Blue));
            }
            catch (OperationCanceledException)
            {
                failed = true;
            }

            Assert.Multiple(() =>
            {
                Assert.That(failed, Is.True);
                Assert.That(Stored, Is.EqualTo(new[] { saved }));
                Assert.That(window.Preferences.BackgroundPicture, Is.EqualTo(saved));
            });
        });
    }

    [Test]
    public void MissingPictureAndHighContrastUseThePlainTheme()
    {
        using var ui = new TestMainWindow(store: new PreferenceStore(Path.Combine(_directory, "settings.json")));
        var window = ui.Window;
        window.Preferences = window.Preferences with { BackgroundPicture = $"background-{Guid.NewGuid():N}.jpg" };
        window.ApplyTheme();
        Assert.That(window.OverallGraph.Picture, Is.Null);

        window.ShowBackgroundPictureForFixture(Picture(60, 40, Colors.Red));
        Assert.That(window.OverallGraph.Picture, Is.Not.Null);
        window.ApplyTheme(true, null);
        Assert.Multiple(() =>
        {
            Assert.That(window.OverallGraph.Picture, Is.Null);
            Assert.That(window.PictureLayer.Visibility, Is.EqualTo(Visibility.Collapsed));
        });
    }

    [TestCase(ResourceChartType.Overlay, true)]
    [TestCase(ResourceChartType.Heatmap, false)]
    public void ChartBlendsThePictureIntoItsPlotExceptBehindAHeatmap(ResourceChartType type, bool shown)
    {
        var graph = new CpuGraph { ShowGrid = true, ChartType = type, VisibleMetrics = 1 };
        graph.Resources["PlotSurface"] = Brushes.Black;
        graph.Resources["Line"] = Brushes.Black;
        graph.Resources["CpuChartAccent"] = Brushes.Lime;
        var host = new System.Windows.Controls.Grid { Children = { graph } };
        graph.Picture = new PlotPicture(Picture(8, 8, Colors.White), 0.4, host);
        var now = DateTimeOffset.UtcNow;
        graph.SetData(Enumerable.Range(0, 60).Select(i => new MonitorSample(now.AddSeconds(i), 50, [], 0)).ToArray(),
            120, null);
        host.Measure(new Size(400, 200));
        host.Arrange(new Rect(0, 0, 400, 200));
        host.UpdateLayout();
        var bitmap = new RenderTargetBitmap(400, 200, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var plot = graph.PlotBounds;

        // The first half of the window has no samples, away from traces, grid lines and labels.
        var empty = Pixel(plot.Left + plot.Width * 0.12, plot.Top + plot.Height * 0.12);
        Assert.That(empty.R, shown ? Is.EqualTo(102).Within(3) : Is.EqualTo(0));
        if (!shown) return;
        // The outline darkens the picture just above the flat 50% trace.
        var x = plot.Left + plot.Width * 0.82;
        var edge = Pixel(x, plot.Top + plot.Height / 2 - 2);
        Assert.That(edge.R, Is.LessThan(60));

        Color Pixel(double left, double top)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)left, (int)top, 1, 1), pixel, 4, 0);
            return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
        }
    }

    [Test]
    public void SettingsPreviewsAChosenPictureAndRemovesTheSavedOne()
    {
        TestDispatcher.Run(async () =>
        {
            var path = Path.Combine(_directory, BackgroundPicture.Save(Picture(60, 40, Colors.Red), _directory));
            var dialog = new SettingsWindow(new MonitorPreferences { BackgroundPictureOpacity = 20 }, () => [],
                captureFolder: _directory);
            try
            {
                Assert.That(dialog.RemovePictureButton.IsEnabled, Is.False);
                dialog.ShowPicturePicker = picker =>
                {
                    picker.FileName = path;
                    return true;
                };
                dialog.ChoosePictureButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.That(dialog.ChoosePictureButton.IsEnabled || dialog.RemovePictureButton.IsEnabled, Is.False,
                    "The finished import would undo a Remove made now.");
                await dialog.PictureImportTask;
                Assert.Multiple(() =>
                {
                    Assert.That(dialog.NewBackgroundPicture, Is.Not.Null);
                    Assert.That(dialog.RemovePictureButton.IsEnabled, Is.True);
                    Assert.That(dialog.CombinedPreview.ChartPreview.Picture?.Opacity, Is.EqualTo(0.2).Within(0.001));
                });

                dialog.RemovePictureButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Multiple(() =>
                {
                    Assert.That(dialog.NewBackgroundPicture, Is.Null);
                    Assert.That(dialog.PictureOpacitySlider.IsEnabled, Is.False);
                    Assert.That(dialog.CombinedPreview.ChartPreview.Picture, Is.Null);
                });
            }
            finally
            {
                dialog.Close();
            }
        });
    }
}
