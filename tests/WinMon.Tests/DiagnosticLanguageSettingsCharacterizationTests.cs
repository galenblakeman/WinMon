using System.Globalization;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Preferences;
using WinMon.Resources;
using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void LanguageDiagnosticSavesEveryChoiceAndRestoresOriginalWindowState()
    {
        using var fixture = new LanguageSettingsDiagnostic(_directory);
        var original = fixture.Window.Preferences;
        var samples = fixture.Window.Session.History.Samples.ToArray();
        TestDispatcher.Run(() => fixture.Run());
        fixture.AssertHealthy();
        Assert.That(fixture.Window.Preferences, Is.SameAs(original));
        Assert.That(fixture.Window.SelectedSample, Is.Null);
        Assert.That(fixture.Window.ActivitySearchBox.Text, Is.EqualTo("owned original query"));
        Assert.That(fixture.Window.Processes.ProcessSortSelector.SelectedIndex, Is.EqualTo((int)ProcessSort.Cpu));
        Assert.That(fixture.Window.Tray, Is.Null);
        Assert.That(fixture.Window.ShownSamplingError, Is.Null);
        Assert.That(fixture.Window.Session.History.Samples, Is.EqualTo(samples));
        Assert.That(fixture.Window.Session.HasLiveSample, Is.False);
        Assert.That(fixture.Window.SamplingTask, Is.Null);
        Assert.That(fixture.Window.OwnedWindows.OfType<SettingsWindow>(), Is.Empty);
        var load = fixture.Window.Store.LoadAsync();
        TestDispatcher.Run(() => load);
        Assert.That(load.Result.Language, Is.EqualTo(AppLanguages.SystemDefault));
        Assert.That(fixture.ObservedLanguages, Is.EqualTo(AppLanguages.Choices.Select(choice => choice.Name)
            .Concat(new[] { AppLanguages.SystemDefault, "en" })));
        foreach (var language in new[] { "en", "de", "ja", "zh-Hans" })
        {
            var path = Path.Combine(_directory, $"live-language-{language}.png");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            if (TestContext.Parameters.Get("LanguageDiagnosticArtifactDirectory") is { Length: > 0 } artifacts)
            {
                Directory.CreateDirectory(artifacts);
                stream.Position = 0;
                using var copy = File.Create(Path.Combine(artifacts, Path.GetFileName(path)));
                stream.CopyTo(copy);
            }
        }

        Assert.That(Directory.GetFiles(_directory, "*.png"), Has.Length.EqualTo(4));
    }

    private sealed class LanguageSettingsDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly CultureInfo? _resources = Strings.Culture;
        private readonly CultureInfo? _defaultUi = CultureInfo.DefaultThreadCurrentUICulture;
        private readonly CultureInfo _ui = CultureInfo.CurrentUICulture;
        private readonly CultureInfo _system = AppLanguages.SystemDisplayCulture;
        private readonly string _directory;
        private readonly DispatcherTimer _watchdog;
        private readonly List<Exception> _unexpected = [];
        private bool _timedOut;
        internal MainWindow Window => _fixture.Window;
        internal List<string> ObservedLanguages { get; } = [];
        internal Action<string>? AfterLanguageChanged { get; set; }

        internal LanguageSettingsDiagnostic(string directory)
        {
            _directory = directory;
            _fixture = new MetricCaptureDiagnostic(directory);
            AppLanguages.InitializeSystemDisplayCulture(CultureInfo.GetCultureInfo("de-DE"));
            Window.Preferences = Window.Preferences with { Language = "en" };
            Window.ApplyLanguage();
            Window.ActivitySearchBox.Text = "owned original query";
            Window.RefreshVisiblePresentation();
            Strings.Text.PropertyChanged += LanguageChanged;
            Window.Dispatcher.UnhandledException += Unexpected;
            // The full language walkthrough saves each choice and renders four PNGs on the UI thread.
            _watchdog = new DispatcherTimer(DispatcherPriority.Send, Window.Dispatcher)
                { Interval = TimeSpan.FromSeconds(20) };
            _watchdog.Tick += Abort;
            _watchdog.Start();
        }

        private void LanguageChanged(object? sender, PropertyChangedEventArgs args)
        {
            var language = Window.Preferences.Language;
            ObservedLanguages.Add(language);
            AfterLanguageChanged?.Invoke(language);
        }

        private void Unexpected(object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            _unexpected.Add(args.Exception);
            args.Handled = true;
            CloseDialogs();
        }

        private void Abort(object? sender, EventArgs args)
        {
            _timedOut = true;
            CloseDialogs();
        }

        private void CloseDialogs()
        {
            foreach (var dialog in Window.OwnedWindows.OfType<SettingsWindow>().ToArray()) dialog.Close();
        }

        internal Task Run(CancellationToken token = default, string? output = null,
            IEnumerable<string>? languages = null,
            Func<string, MonitorPreferences>? selectLanguage = null)
        {
            return new WindowDiagnostics(Window)
                .CaptureLanguageSettingsDiagnosticsAsync(output ?? _directory, token, languages, selectLanguage);
        }

        internal void AssertHealthy()
        {
            Assert.That(_timedOut, Is.False, "Owned modal dialog exceeded the fixture deadline");
            Assert.That(_unexpected, Is.Empty,
                "Dispatcher callback exceptions are failures, never successful characterization");
        }

        internal void AssertRestored(MonitorPreferences original)
        {
            Assert.That(Window.Preferences, Is.SameAs(original));
            Assert.That(Window.SelectedSample, Is.Null);
            Assert.That(Window.ActivitySearchBox.Text, Is.EqualTo("owned original query"));
            Assert.That(Window.Tray, Is.Null);
            Assert.That(Window.ShownSamplingError, Is.Null);
            Assert.That(Window.OwnedWindows.OfType<SettingsWindow>(), Is.Empty);
            Assert.That(Window.SamplingTask, Is.Null);
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        public void Dispose()
        {
            _watchdog.Stop();
            _watchdog.Tick -= Abort;
            CloseDialogs();
            Window.Dispatcher.UnhandledException -= Unexpected;
            Strings.Text.PropertyChanged -= LanguageChanged;
            _fixture.Dispose();
            AppLanguages.InitializeSystemDisplayCulture(_system);
            CultureInfo.CurrentUICulture = _ui;
            CultureInfo.DefaultThreadCurrentUICulture = _defaultUi;
            Strings.SetCulture(_resources);
        }
    }
}
