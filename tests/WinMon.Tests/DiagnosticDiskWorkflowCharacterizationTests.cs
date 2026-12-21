using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    [SetCulture("en-US")]
    public void DiskDiagnosticPreservesTargetReportsIndependentSeriesAndOwnedSettingsDialogs()
    {
        using var fixture = new DiskWorkflowFixture(_directory);
        var preferences = fixture.Window.Preferences;
        var minimumWidth = fixture.Window.MinWidth;
        var windows = Application.Current.Windows.Cast<Window>().ToArray();
        fixture.Run();
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "disks.json")));
        var unavailable = report.RootElement.GetProperty("UnavailableDrive");
        Assert.Multiple(() =>
        {
            Assert.That(report.RootElement.GetProperty("IndependentToggle").GetBoolean(), Is.True);
            Assert.That(unavailable.GetProperty("SecondaryDiskName").GetString(), Is.Not.Null.And.Not.Empty);
            Assert.That(unavailable.GetProperty("SecondaryDiskActivePercent").ValueKind,
                Is.EqualTo(JsonValueKind.Null));
            Assert.That(unavailable.GetProperty("DiskActivePercent").ValueKind, Is.EqualTo(JsonValueKind.Number));
            Assert.That(unavailable.GetProperty("MemoryPercent").GetDouble(), Is.EqualTo(50));
            Assert.That(fixture.Window.Preferences, Is.EqualTo(preferences));
            Assert.That(fixture.Window.Width, Is.EqualTo(minimumWidth));
            Assert.That(fixture.Window.MinWidth, Is.EqualTo(minimumWidth));
            Assert.That(fixture.Window.SecondaryDiskMetric.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(fixture.Window.SelectedSample, Is.Null);
            Assert.That(fixture.Window.SamplingTask, Is.Null);
            Assert.That(fixture.Window.Session.HasLiveSample, Is.False);
            Assert.That(fixture.Recording.Session.HasLiveSample, Is.True);
            Assert.That(fixture.Recording.BridgeError, Is.Null);
            Assert.That(Application.Current.Windows.Cast<Window>(), Is.EquivalentTo(windows));
        });
        var dual = report.RootElement.GetProperty("DualNative");
        if (dual.ValueKind != JsonValueKind.Null)
        {
            Assert.That(dual.GetProperty("SecondaryDiskActivePercent").ValueKind, Is.EqualTo(JsonValueKind.Number));
            Assert.That(File.Exists(Path.Combine(_directory, "disk-native.png")), Is.True);
        }

        foreach (var path in Directory.GetFiles(_directory, "*.png")) AssertDiskWorkflowPng(path);
        Assert.That(File.Exists(Path.Combine(_directory, "disk-unavailable.png")), Is.True);
        fixture.Recording.Dispose();
        Assert.That(fixture.Recording.SourceDisposed, Is.True);
    }

    private static void AssertDiskWorkflowPng(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.That(image.PixelWidth, Is.GreaterThan(0));
        Assert.That(image.PixelHeight, Is.GreaterThan(0));
    }

    private static Func<string, CancellationToken, Task> DiskWorkflowCapture(MainWindow window, DiagnosticClock clock)
    {
        return typeof(WindowDiagnostics).GetMethod("CaptureDiskDiagnosticsAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, CancellationToken, Task>>(new WindowDiagnostics(window, clock));
    }

    private static async Task DriveDiskDiagnosticWaitsAsync(Task diagnostic, MainWindow window, DiagnosticClock clock,
        MainDiagnosticRecording recording, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var duration = TimeSpan.FromSeconds(3);
        try
        {
            while (!diagnostic.IsCompleted)
            {
                var delay = clock.WaitForDelayAsync(duration, stop.Token, 1);
                if (await Task.WhenAny(delay, diagnostic) == diagnostic) break;
                await delay;
                var drive = window.Preferences.SecondaryDrive;
                // The source reports the sampled target before a fault-injection case mutates the window's frame.
                recording.RequestSample();
                await recording.WaitForSampleAsync(
                    () => recording.Session.History.Latest?.Resources.SecondaryDiskName == drive, stop.Token);
                clock.Advance(duration);
            }
        }
        finally
        {
            stop.Cancel();
        }
    }

    private sealed class DiskWorkflowFixture : IDisposable
    {
        private readonly AutoCaptureDiagnosticScope _scope;
        private readonly ActionDrawerDiagnostic _fixture;
        private readonly string _directory;
        internal MainWindow Window => _fixture.Window;
        internal MainDiagnosticRecording Recording { get; }
        internal CancellationToken Token => _scope.Token;

        internal DiskWorkflowFixture(string directory)
        {
            _directory = directory;
            _scope = new AutoCaptureDiagnosticScope(directory,
                window => window.Title == "Owned metric capture diagnostic fixture");
            try
            {
                _fixture = new ActionDrawerDiagnostic(directory);
                InstallDesignActionStyles();
                Window.PreferencesLoaded = true;
                Window.UpdateLayout();
                Recording = new MainDiagnosticRecording(Window, true);
            }
            catch
            {
                _fixture?.Dispose();
                _scope.Dispose();
                throw;
            }
        }

        internal void Cancel()
        {
            _scope.Cancel();
        }

        internal void Run()
        {
            RunAt(_directory);
        }

        internal void RunAt(string? output)
        {
            _scope.Run(async (_, token) =>
            {
                var clock = new DiagnosticClock();
                var diagnostic = DiskWorkflowCapture(Window, clock)(output!, token);
                await DriveDiskDiagnosticWaitsAsync(diagnostic, Window, clock, Recording, token);
                await diagnostic;
            });
        }

        public void Dispose()
        {
            Recording.Dispose();
            _fixture.Dispose();
            _scope.Dispose();
        }
    }
}
