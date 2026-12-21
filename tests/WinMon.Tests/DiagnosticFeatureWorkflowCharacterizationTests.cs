using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Resources;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [NUnit.Framework.Category("Integration")]
    [SetCulture("en-US")]
    public void FocusedBackgroundCollectionDiagnosticKeepsTheUncheckedDraftAndRendersErrorDetails()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new ActionDrawerDiagnostic(_directory);
        InstallDesignActionStyles();
        var output = TestContext.Parameters.Get("BackgroundCollectionArtifactDirectory", _directory);
        Directory.CreateDirectory(output);
        var settings = new SettingsWindow(new MonitorPreferences(), () => []) { Owner = fixture.Window };
        try
        {
            settings.Show();
            scope.Run((_, token) => new WindowDiagnostics(fixture.Window)
                .CaptureBackgroundCollectionSettingsAsync(settings, output, token));
            Assert.That(settings.BackgroundCollectionCheckBox.IsChecked, Is.False);
            Assert.That(scope.DispatcherError, Is.Null);
            foreach (var name in new[] { "feature-background-collection-starting.png", "feature-background-collection-pending-disable.png",
                         "feature-background-collection-error.png" })
            {
                using var stream = File.OpenRead(Path.Combine(output, name));
                var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.That(bitmap.PixelWidth, Is.GreaterThan(0));
                Assert.That(bitmap.PixelHeight, Is.GreaterThan(0));
            }
        }
        finally { settings.Close(); }
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    [SetCulture("en-US")]
    public void FocusedAskAiDiagnosticPreservesApprovalEvidenceAndRestoresItsWindow()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new ActionDrawerDiagnostic(_directory);
        InstallDesignActionStyles();
        var window = fixture.Window;
        var counts = window.Session.History.Latest!.Resources;
        typeof(MainWindow).GetField("_preferencesLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, true);
        var historyStyles = InstallHistoryDiagnosticStyles();
        var names = new[]
        {
            "ask-ai-dashboard-minimum.png",
            "ask-ai-data-review.png", "ask-ai-network-review.png", "ask-ai-combined-review.png",
            "ask-ai-explain-spike-review.png", "ask-ai-history-cloud-review.png", "ask-ai-capture-rule-draft.png",
            "ask-ai-usage-hidden.png"
        };
        var diagnostic = new WindowDiagnostics(window)
        {
            GalleryImageSelection = name => names.Contains(name, StringComparer.Ordinal)
        };
        var capture = typeof(WindowDiagnostics).GetMethod("CaptureAskAiAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, CancellationToken, Task>>(diagnostic);
        var preferences = window.Preferences;
        var width = window.Width;
        try
        {
            scope.Run(capture);
        }
        finally
        {
            foreach (var key in historyStyles) Application.Current.Resources.Remove(key);
        }

        window.RefreshPresentation();
        Assert.Multiple(() =>
        {
            Assert.That(Directory.GetFiles(_directory, "*.png").Select(Path.GetFileName), Is.EquivalentTo(names));
            Assert.That(window.Preferences, Is.EqualTo(preferences));
            Assert.That(window.Width, Is.EqualTo(width));
            Assert.That(window.AskAiDock.IsVisible, Is.False);
            Assert.That(window.Processes.ProcessCountValue.Text, Is.EqualTo(MainWindow.CompactCount(counts.ProcessCount)));
            Assert.That(window.Processes.ThreadCountValue.Text, Is.EqualTo(MainWindow.CompactCount(counts.ThreadCount)));
            Assert.That(window.Processes.HandleCountValue.Text, Is.EqualTo(MainWindow.CompactCount(counts.HandleCount)));
            Assert.That(scope.DispatcherError, Is.Null);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    [NUnit.Framework.Category("Integration")]
    public void FocusedAskAiResizePersistsOnlyACompletedDrag(bool canceled)
    {
        using var fixture = new ActionDrawerDiagnostic(_directory);
        var window = fixture.Window;
        window.Width = 1500;
        window.Preferences = window.Preferences with
        {
            Ai = new AiPreferences { Enabled = true },
            AskAiPanelWidth = MonitorPreferences.AskAiMinimumWidth
        };
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        var initial = window.AskAiDock.Width;
        var divider = window.AskAiDivider;
        divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        // Exercise relative pointer movement without moving the user's mouse.
        typeof(MainWindow).GetField("_askAiDragStart", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, (initial, Mouse.GetPosition(window.FullView).X + 60));
        divider.RaiseEvent(new DragDeltaEventArgs(-60, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        var widened = window.AskAiDock.Width;
        Assert.That(widened, Is.GreaterThan(initial));
        Assert.That(window.Preferences.AskAiPanelWidth, Is.EqualTo(initial));

        divider.RaiseEvent(new DragCompletedEventArgs(-60, 0, canceled) { RoutedEvent = Thumb.DragCompletedEvent });

        Assert.That(window.AskAiDock.Width, Is.EqualTo(canceled ? initial : widened));
        Assert.That(window.Preferences.AskAiPanelWidth, Is.EqualTo(window.AskAiDock.Width));

        var preferredWidth = window.Preferences.AskAiPanelWidth;
        window.Width = MainWindow.DashboardMinimumWidth;
        window.UpdateLayout();
        Assert.Multiple(() =>
        {
            Assert.That(window.ActualWidth, Is.EqualTo(880).Within(1));
            Assert.That(window.ActivityHeader.ActualWidth, Is.EqualTo(600).Within(1));
            Assert.That(window.AskAiDock.ActualWidth, Is.EqualTo(280).Within(1));
            Assert.That(window.ActivitySearchButton.IsVisible, Is.True);
            Assert.That(window.Preferences.AskAiPanelWidth, Is.EqualTo(preferredWidth));
        });

        window.Width = 1500;
        window.UpdateLayout();
        Assert.That(window.AskAiDock.Width, Is.EqualTo(preferredWidth));
    }

    private static List<string> InstallHistoryDiagnosticStyles()
    {
        var app = Application.Current;
        var added = BenchmarkWindowWorkflowTests.AddNavigationStyles(app);
        if (added.Contains("SettingsNavigation"))
        {
            // The production navigation template disables horizontal scrolling so history titles can wrap.
            var navigation = new Style(typeof(ListBox));
            navigation.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty,
                ScrollBarVisibility.Disabled));
            app.Resources["SettingsNavigation"] = navigation;
        }

        return added;
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void FocusedAskAiPromptSubmitsTrimmedTextAndClearsAnEmptyEnter()
    {
        using var fixture = new ActionDrawerDiagnostic(_directory);
        var panel = new AskAiPanel();
        var owner = new Window { Owner = fixture.Window, Content = panel, ShowActivated = false };
        var prompts = new List<string>();
        panel.AskRequested += prompts.Add;
        owner.Show();
        try
        {
            panel.Update(new(new AiPreferences { Enabled = true, LocalModel = "fixture" },
                [], "", "", false, AiDataMode.Off, null));
            panel.Prompt.Text = "   CPU usage?  ";
            PressEnter();
            panel.Prompt.Text = "   ";
            PressEnter();

            Assert.That(prompts, Is.EqualTo(new[] { "CPU usage?" }));
            Assert.That(panel.Prompt.Text, Is.Empty);
        }
        finally { owner.Close(); }

        void PressEnter() => panel.Prompt.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(owner)!, Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    [TestCase(true)]
    [TestCase(false)]
    [NUnit.Framework.Category("Integration")]
    [SetCulture("en-US")]
    public void FocusedFeatureWorkflowRestoresPreferencesAndClosesOwnedDialogs(bool tour)
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new ActionDrawerDiagnostic(_directory);
        InstallDesignActionStyles();
        var window = fixture.Window;
        typeof(MainWindow).GetField("_preferencesLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, true);
        window.Width = 1400;
        window.Preferences = window.Preferences with { Language = "en" };
        window.ApplyLanguage();
        window.UpdateLayout();
        var original = window.Preferences;
        var openWindows = Application.Current.Windows.Cast<Window>().ToArray();
        var images = tour
            ? new[] { "tour-basics.png", "tour-chart-playback.png", "tour-capture-review.png" }
            : new[] { "guide-minimum.png", "keyboard-shortcuts-minimum.png" };
        var diagnostics = new WindowDiagnostics(window)
        {
            GalleryImageSelection = images.Contains,
            CaptureNativeGalleryImages = false
        };
        var historyStyles = BenchmarkWindowWorkflowTests.AddNavigationStyles(Application.Current);
        try
        {
            scope.Run((output, token) => tour
                ? diagnostics.CaptureGuidedTourWorkflowsAsync(
                    window.GuidedTourMenu.Items.OfType<MenuItem>().First(), output, token)
                : diagnostics.CaptureFeatureDialogGalleryAsync(output, token));
        }
        finally
        {
            foreach (var key in historyStyles) Application.Current.Resources.Remove(key);
        }

        Assert.Multiple(() =>
        {
            foreach (var name in images)
                Assert.That(File.Exists(Path.Combine(_directory, name)), Is.True, name);
            if (!tour) Assert.That(File.Exists(Path.Combine(_directory, "hardware.json")), Is.True);
            Assert.That(window.Preferences, Is.EqualTo(original));
            Assert.That(window.ActiveTourCallout, Is.Null);
            Assert.That(Application.Current.Windows.Cast<Window>(), Is.EquivalentTo(openWindows));
        });
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    [SetCulture("en-US")]
    public void FeatureDiagnosticPreservesOwnedReportsPreferencesAndDialogLifetime()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new ActionDrawerDiagnostic(_directory);
        InstallDesignActionStyles();
        var window = fixture.Window;
        // The fixture supplies preferences without running the native OnLoaded sampler.
        typeof(MainWindow).GetField("_preferencesLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, true);
        window.Width = 1400;
        window.Preferences = window.Preferences with { Language = "en" };
        window.ApplyLanguage();
        window.UpdateLayout();
        var preferences = window.Preferences;
        var originalWindows = Application.Current.Windows.Cast<Window>().ToArray();
        var reportPath = Path.Combine(_directory, "features.json");
        var observedGerman = false;
        var observedRestoration = false;
        var reportWrittenDuringLanguageStage = false;

        void ObserveLanguage(object? sender, PropertyChangedEventArgs args)
        {
            if (window.Preferences.Language == "de") observedGerman = true;
            if (!observedGerman) return;
            observedRestoration |= window.Preferences.Language != "de";
            reportWrittenDuringLanguageStage |= File.Exists(reportPath);
        }

        var historyStyles = InstallHistoryDiagnosticStyles();
        Strings.Text.PropertyChanged += ObserveLanguage;
        try
        {
            scope.Run((output, token) => new WindowDiagnostics(window)
                {
                    FeatureDiagnosticLanguages = ["de"],
                    // The test host cannot take the foreground, so each native capture retries for a second and then falls back.
                    CaptureNativeGalleryImages = false
                }.CaptureFeatureDiagnosticsAsync(output, token));
        }
        finally
        {
            Strings.Text.PropertyChanged -= ObserveLanguage;
            foreach (var key in historyStyles) Application.Current.Resources.Remove(key);
        }

        Assert.That(observedGerman, Is.True);
        Assert.That(observedRestoration, Is.True);
        Assert.That(reportWrittenDuringLanguageStage, Is.False);
        Assert.That(Directory.GetFiles(_directory, "live-language-*.png").Select(Path.GetFileName),
            Is.EqualTo(new[] { "live-language-de.png" }));
        using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
        foreach (var name in new[]
                 {
                     "HardwareInfo", "PaletteRenders", "ProcessContextMenu", "CsvExportDialog",
                     "HistoricalActionsDisabled", "GroupTerminationOffered", "ThemedProcessDialogs", "ActionDrawer",
                     "SystemCounts", "LanguageSelection", "LiveLanguageSwitching", "RecordingStatePreserved",
                     "PerformanceSettings", "PerformanceAutoStop"
                 })
            Assert.That(report.RootElement.GetProperty(name).GetBoolean(), Is.True, name);
        Assert.Multiple(() =>
        {
            Assert.That(window.Preferences, Is.EqualTo(preferences));
            Assert.That(window.Width, Is.EqualTo(1400));
            Assert.That(window.SelectedSample, Is.Null);
            Assert.That(window.SamplingTask, Is.Null);
            Assert.That(window.IsVisible, Is.True);
            Assert.That(Application.Current.Windows.Cast<Window>(), Is.EquivalentTo(originalWindows));
            Assert.That(scope.DispatcherError, Is.Null);
            Assert.That(scope.TimedOut, Is.False);
            Assert.That(File.ReadAllText(Path.Combine(_directory, "copied-info.txt")),
                Does.Contain(Strings.InstalledMemory));
        });
        using var hardware = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "hardware.json")));
        Assert.That(hardware.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array));
        Assert.That(hardware.RootElement.GetArrayLength(), Is.GreaterThan(0));
        var images = Directory.GetFiles(_directory, "*.png");
        Assert.That(images.Length, Is.GreaterThan(20));
        Assert.That(images.Select(Path.GetFileName), Does.Contain("feature-settings.png"));
        Assert.That(images.Select(Path.GetFileName), Does.Contain("feature-settings-short.png"));
        foreach (var path in images)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.That(image.PixelWidth, Is.GreaterThan(0));
            Assert.That(image.PixelHeight, Is.GreaterThan(0));
        }
    }

    [TestCase(0, "null")]
    [TestCase(0, "number")]
    [TestCase(0, "wrong")]
    [TestCase(1, "wrong")]
    [TestCase(2, "wrong")]
    [TestCase(3, "wrong")]
    [NUnit.Framework.Category("Integration")]
    public void FeatureDiagnosticRejectsInvalidTabHelpAtItsOriginalPosition(int index, string kind)
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var window = fixture.Window;
        var tabs = new[] { window.ProcessesTab, window.ServicesTab, window.UsageTab, window.ConnectionsTab };
        var names = new[] { "processes", "services", "usage", "connections" };
        tabs[index].ToolTip = kind == "null" ? null : kind == "number" ? 42 : "owned wrong help";
        var error = Assert.Throws<InvalidOperationException>(() => FinishWindowCheck(
            new WindowDiagnostics(window).CaptureFeatureDiagnosticsAsync(_directory, default)));
        Assert.That(error!.Message, Is.EqualTo($"The {names[index]} tab did not explain its view."));
        Assert.That(Directory.GetFiles(_directory, "*.png"), Has.Length.EqualTo(index));
        Assert.That(fixture.Opened, Has.Count.EqualTo(index));
        Assert.That(fixture.Opened.All(tooltip => !tooltip.IsOpen), Is.True);
        Assert.That(window.SamplingTask, Is.Null);
        Assert.That(window.Width, Is.EqualTo(1000));
        Assert.That(File.Exists(Path.Combine(_directory, "hardware.json")), Is.False);
    }

    [TestCase(0)]
    [TestCase(3)]
    [NUnit.Framework.Category("Integration")]
    public void FeatureDiagnosticTabHelpWriteFailureClosesTheCurrentPopupAndPreservesData(int index)
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var names = new[] { "processes", "services", "usage", "connections" };
        var path = Path.Combine(_directory, $"tab-help-{names[index]}.png");
        File.WriteAllText(path, "owned feature capture sentinel");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Throws<IOException>(() => FinishWindowCheck(
            new WindowDiagnostics(fixture.Window).CaptureFeatureDiagnosticsAsync(_directory, default)));
        Assert.That(File.ReadAllText(path), Is.EqualTo("owned feature capture sentinel"));
        Assert.That(Directory.GetFiles(_directory, "*.png"), Has.Length.EqualTo(index + 1));
        Assert.That(fixture.Opened, Has.Count.EqualTo(index + 1));
        Assert.That(fixture.Opened.All(tooltip => !tooltip.IsOpen), Is.True);
        Assert.That(fixture.Window.SamplingTask, Is.Null);
        Assert.That(File.Exists(Path.Combine(_directory, "hardware.json")), Is.False);
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void FeatureDiagnosticPreCancellationClosesItsPopupWithTheOriginalTokenlessFailure()
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var error = Assert.Catch<OperationCanceledException>(() => FinishWindowCheck(
            new WindowDiagnostics(fixture.Window).CaptureFeatureDiagnosticsAsync(_directory, stop.Token)));
        Assert.That(error, Is.TypeOf<TaskCanceledException>());
        Assert.That(error!.CancellationToken, Is.EqualTo(CancellationToken.None));
        Assert.That(fixture.Opened.All(tooltip => !tooltip.IsOpen), Is.True);
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
        Assert.That(fixture.Window.SamplingTask, Is.Null);
    }

    [TestCase("null")]
    [TestCase("empty")]
    [TestCase("file")]
    [NUnit.Framework.Category("Integration")]
    public void FeatureDiagnosticInvalidOutputFailsBeforeOpeningPopups(string kind)
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var output = kind == "null" ? null : kind == "empty" ? "" : Path.Combine(_directory, "owned-file");
        if (kind == "file") File.WriteAllText(output!, "owned output sentinel");
        var operation = () => FinishWindowCheck(new WindowDiagnostics(fixture.Window)
            .CaptureFeatureDiagnosticsAsync(output!, default));
        if (kind == "null")
        {
            Assert.Throws<ArgumentNullException>(operation);
        }
        else if (kind == "empty")
        {
            Assert.Throws<ArgumentException>(operation);
        }
        else
        {
            Assert.Throws<IOException>(operation);
            Assert.That(File.ReadAllText(output!), Is.EqualTo("owned output sentinel"));
        }

        Assert.That(fixture.Opened, Is.Empty);
        Assert.That(fixture.Window.SamplingTask, Is.Null);
        Assert.That(File.Exists(Path.Combine(_directory, "features.json")), Is.False);
    }
}
