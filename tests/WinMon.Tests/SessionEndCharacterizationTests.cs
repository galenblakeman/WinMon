using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Updates;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[Category("Integration")]
public sealed partial class SessionEndCharacterizationTests
{
    private readonly Dictionary<object, object?> _resources = [];
    private MainWindow _window = null!;
    private string? _temporaryFolder;
    private SynchronizationContext? _previousContext;
    private PreferenceStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (DictionaryEntry entry in app.Resources) _resources.Add(entry.Key, entry.Value);
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            if (!app.Resources.Contains(key))
                app.Resources[key] = new Style();
        if (!app.Resources.Contains("TitleBarButtonText"))
            app.Resources["TitleBarButtonText"] = new DataTemplate();
        if (!app.Resources.Contains(typeof(Button)))
            app.Resources[typeof(Button)] = new Style(typeof(Button));
        _temporaryFolder = Path.Combine(Path.GetTempPath(), "WinMon.SessionEnd." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temporaryFolder);
        _store = new PreferenceStore(Path.Combine(_temporaryFolder, "settings.json"));
        _window = CreateWindow(false);
        _window.Loaded -= _window.OnLoaded;
        _window.ApplyTheme(false, false);
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
    }

    [TearDown]
    public void TearDown()
    {
        if (_window is not null)
        {
            foreach (var view in new FrameworkElement[]
                         { _window.UsageView, _window.Processes, _window.ServiceView, _window.ConnectionView })
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            _window.CloseForFixture();
        }

        var resources = Application.Current.Resources;
        foreach (var key in resources.Keys.Cast<object>().Where(key => !_resources.ContainsKey(key)).ToArray())
            resources.Remove(key);
        foreach (var (key, value) in _resources) resources[key] = value;
        _resources.Clear();
        SynchronizationContext.SetSynchronizationContext(_previousContext);
        if (_temporaryFolder is not null)
        {
            Directory.Delete(_temporaryFolder, true);
            _temporaryFolder = null;
        }
    }

    private MainWindow CreateWindow(bool diagnostic)
    {
        return new MainWindow(diagnostic,
            new MonitorPreferences { KeepHistoryAcrossRestarts = false, Width = 1000, Height = 840 },
            _store);
    }

    private static void CloseOwnedWindow(MainWindow window)
    {
        foreach (var view in new FrameworkElement[]
                     { window.UsageView, window.Processes, window.ServiceView, window.ConnectionView })
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        window.CloseForFixture();
    }

    private static void LoadWithoutSampling(MainWindow window)
    {
        Assert.That(UpdateRuntime.RestartHistory, Is.Null, "Tests must not read a process-wide restart handoff");
        Assert.That(window.SamplingTask, Is.Null);
        window.StopForFixtureAsync().GetAwaiter().GetResult();
        var before = Application.Current.Windows.Cast<Window>().ToHashSet();
        var unexpected = new List<Window>();
        DispatcherHookEventHandler guard = (_, _) =>
        {
            foreach (var added in Application.Current.Windows.Cast<Window>()
                         .Where(added => !before.Contains(added) && added.IsVisible).ToArray())
            {
                unexpected.Add(added);
                added.Close();
            }
        };
        window.Dispatcher.Hooks.OperationCompleted += guard;
        try
        {
            window.OnLoaded(window, new RoutedEventArgs(FrameworkElement.LoadedEvent));
        }
        finally
        {
            window.Dispatcher.Hooks.OperationCompleted -= guard;
        }

        Assert.Multiple(() =>
        {
            Assert.That(unexpected, Is.Empty, "Cancelled startup must not display an initialization error");
            Assert.That(window.Lifetime.IsCancellationRequested, Is.True);
            Assert.That(window.SamplingTask, Is.Null);
            Assert.That(window.IsVisible, Is.False);
            Assert.That(new WindowInteropHelper(window).Handle, Is.EqualTo(IntPtr.Zero));
        });
    }

    private static T Complete<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            var deadline = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(10) };
            var timedOut = false;
            deadline.Tick += (_, _) =>
            {
                timedOut = true;
                frame.Continue = false;
            };
            deadline.Start();
            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                deadline.Stop();
            }

            Assert.That(timedOut, Is.False, "Owned persistence operation did not complete");
        }

        return task.GetAwaiter().GetResult();
    }

    private static void Complete(Task task)
    {
        Complete(Finish(task));
    }

    private static async Task<bool> Finish(Task task)
    {
        await task;
        return true;
    }

    private static MonitorSample CurrentSample()
    {
        return new MonitorSample(DateTimeOffset.UtcNow, 42, [], 0, false,
            Stopwatch.GetTimestamp()) { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 };
    }

    [TestCase("Diagnostic")]
    [TestCase("NotLoaded")]
    [TestCase("Closing")]
    public void GuardedSessionEndPreservesEveryOwnedStoreFile(string guard)
    {
        var window = _window;
        if (guard == "Diagnostic")
        {
            window = CreateWindow(true);
            window.Loaded -= window.OnLoaded;
            window.ApplyTheme(false, false);
        }

        try
        {
            if (guard != "NotLoaded") LoadWithoutSampling(window);
            if (guard == "Closing") window.IsClosing = true;
            var paths = new[]
            {
                Path.Combine(_temporaryFolder!, "settings.json"), _store.UsageArchivePath,
                _store.ResourceTrendArchivePath, _store.NormalHistoryPath
            };
            foreach (var path in paths) File.WriteAllText(path, "owned sentinel " + Path.GetFileName(path));
            var before = paths.ToDictionary(path => path, File.ReadAllBytes);
            // A loaded window can already own the trend writer lock before session end.
            var filesBeforeSessionEnd = Directory.GetFiles(_temporaryFolder!);

            window.SaveForSessionEnd();

            Assert.Multiple(() =>
            {
                foreach (var entry in before) Assert.That(File.ReadAllBytes(entry.Key), Is.EqualTo(entry.Value));
                Assert.That(Directory.GetFiles(_temporaryFolder!), Is.EquivalentTo(filesBeforeSessionEnd));
            });
        }
        finally
        {
            if (!ReferenceEquals(window, _window)) CloseOwnedWindow(window);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void LoadedSessionEndPersistsActualBoundsAndFullSizeWhileLifetimeIsCancelled(bool compact)
    {
        LoadWithoutSampling(_window);
        _window.Width = 1000;
        _window.Height = 840;
        _window.Left = 55;
        _window.Top = 65;
        _window.Topmost = true;
        _window.Preferences = _window.Preferences with { AlwaysOnTop = false };
        if (compact) _window.SetCompactView(true);
        var left = _window.Left;
        var top = _window.Top;

        _window.SaveForSessionEnd();

        var saved = Complete(_store.LoadAsync(CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(saved.Width, Is.EqualTo(1000));
            Assert.That(saved.Height, Is.EqualTo(840));
            Assert.That(saved.Left, Is.EqualTo(left));
            Assert.That(saved.Top, Is.EqualTo(top));
            Assert.That(saved.AlwaysOnTop, Is.True);
            Assert.That(saved.CompactMode, Is.EqualTo(compact));
            Assert.That(_window.Lifetime.IsCancellationRequested, Is.True);
            Assert.That(_window.SamplingTask, Is.Null);
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void OptionalOwnedUsageAndTrendArchivesSaveWithoutDispatchingTheirContinuations(bool usage, bool trends)
    {
        if (usage) Complete(_window.LoadUsageArchiveForFixtureAsync());
        if (trends) Complete(_window.LoadResourceTrendsForFixtureAsync());
        var sample = CurrentSample();
        if (usage) _window.DailyUsageArchive!.Add(sample);
        if (trends)
        {
            _window.Preferences = _window.Preferences with { KeepResourceTrends = true };
            _window.RecordResourceTrendForFixture(sample);
        }

        LoadWithoutSampling(_window);

        _window.SaveForSessionEnd();

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
            Assert.That(File.Exists(_store.UsageArchivePath), Is.EqualTo(usage));
            Assert.That(File.Exists(_store.ResourceTrendArchivePath), Is.EqualTo(trends));
        });
        if (usage)
        {
            var restored = Complete(UsageArchive.LoadAsync(_store.UsageArchivePath));
            Assert.Multiple(() =>
            {
                Assert.That(restored.Export().Days.Sum(day => day.ObservedSeconds), Is.EqualTo(1));
                Assert.That(restored.Export().Days.Sum(day => day.Totals.MachineBusyTicks), Is.EqualTo(4_200_000));
            });
        }

        if (trends)
        {
            var restored = Complete(ResourceTrendArchive.LoadAsync(_store.ResourceTrendArchivePath));
            Assert.That(restored.Snapshot().Buckets.Sum(bucket => bucket.Values[ResourceTrendMetric.Cpu].WeightedSum),
                Is.EqualTo(42));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FinalUsageSaveRetriesAfterAnEarlierCheckpointFailed(bool sessionEnd)
    {
        Complete(_window.LoadUsageArchiveForFixtureAsync());
        _window.DailyUsageArchive!.Add(CurrentSample());
        _window.SetUsageArchiveWriteForFixture(
            Task.FromException(new UnauthorizedAccessException("Earlier write failed.")));
        LoadWithoutSampling(_window);

        if (sessionEnd) _window.SaveForSessionEnd();
        else Complete(_window.SaveUsageArchiveForFixtureAsync());

        var restored = Complete(UsageArchive.LoadAsync(_store.UsageArchivePath));
        Assert.That(restored.Export().Days.Sum(day => day.ObservedSeconds), Is.EqualTo(1));
    }

    [Test]
    public void UsageArchiveWithoutItsOwnershipLockIsNotWritten()
    {
        _window.DailyUsageArchive = new UsageArchive(TimeZoneInfo.Utc);
        _window.DailyUsageArchive.Add(CurrentSample());
        LoadWithoutSampling(_window);

        _window.SaveForSessionEnd();

        Assert.That(File.Exists(_store.UsageArchivePath), Is.False);
        Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void HistoryOptInControlsTheSaveWithoutDeletingAnExistingOptOutFile(bool keep)
    {
        LoadWithoutSampling(_window);
        _window.Preferences = _window.Preferences with { KeepHistoryAcrossRestarts = keep };
        var sample = CurrentSample();
        _window.Session.Record(sample);
        if (!keep) File.WriteAllText(_store.NormalHistoryPath, "owned existing history");

        _window.SaveForSessionEnd();

        if (keep)
        {
            var restored = RestartHistory.ReadNormal(_store.NormalHistoryPath, RestartClock.System,
                DateTimeOffset.UtcNow, 600);
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored!.Value.Samples.Single().TotalCpuPercent, Is.EqualTo(42));
            Assert.That(restored.Value.Samples.Single().Timestamp, Is.EqualTo(sample.Timestamp));
        }
        else
        {
            Assert.That(File.ReadAllText(_store.NormalHistoryPath), Is.EqualTo("owned existing history"));
        }
    }

    [Test]
    public void SessionEndKeepsSettingsCommittedByAnApplyAwaitingTheDispatcher()
    {
        LoadWithoutSampling(_window);
        _window.Preferences = _window.Preferences with { Theme = "Light", KeepHistoryAcrossRestarts = true };
        _window.Session.Record(CurrentSample());
        Complete(_store.SaveAsync(_window.Preferences with { Theme = "Dark" }));
        var pending = new TaskCompletionSource();
        typeof(MainWindow).GetField("_settingsWriteTask",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_window, pending.Task);

        try
        {
            _window.SaveForSessionEnd();

            Assert.Multiple(() =>
            {
                Assert.That(Complete(_store.LoadAsync()).Theme, Is.EqualTo("Dark"));
                Assert.That(File.Exists(_store.NormalHistoryPath), Is.True);
            });
        }
        finally
        {
            pending.SetResult();
        }
    }

    [Test]
    public void SessionEndSavesPartialIncidentWithFullInventoryChanges()
    {
        LoadWithoutSampling(_window);
        var folder = Path.Combine(_temporaryFolder!, "captures");
        _window.Preferences = _window.Preferences with
        {
            AutoCapture = new AutoCapturePreferences
            {
                Enabled = true, Notify = false, Folder = folder, Rules = [new(CaptureMetric.Cpu, true, 90, 1)]
            }
        };
        var background = new ProcessUsage(8122, 122, "background", 0);
        var lead = CurrentSample() with { Processes = [background] };
        var process = new ProcessUsage(8123, 123, "worker", 0);
        var firing = lead with
        {
            Timestamp = lead.Timestamp.AddSeconds(1),
            MonotonicTimestamp = lead.MonotonicTimestamp + Stopwatch.Frequency,
            TotalCpuPercent = 95, Processes = [background, process]
        };
        var tail = lead with
        {
            Timestamp = firing.Timestamp.AddSeconds(1),
            MonotonicTimestamp = firing.MonotonicTimestamp + Stopwatch.Frequency
        };
        _window.Session.Record(lead with { Processes = [], CompactedProcesses = 1 }, lead);
        _window.Session.Record(firing with { Processes = [], CompactedProcesses = 2 }, firing);
        _window.ObserveForCaptures(firing);
        _window.Session.Record(tail with { Processes = [], CompactedProcesses = 1 }, tail);
        _window.ObserveForCaptures(tail);

        _window.SaveForSessionEnd();

        var incident = IncidentRecording.Load(Directory.GetFiles(folder, "*.wmincident").Single());
        Assert.Multiple(() =>
        {
            Assert.That(incident.Observations.Select(observation => observation.Sample.Timestamp),
                Is.EqualTo(new[] { lead.Timestamp, firing.Timestamp, tail.Timestamp }));
            Assert.That(incident.Observations[1].Started!.Single().Identity, Is.EqualTo(process.Identity));
            Assert.That(incident.Observations[2].Stopped!.Single().Identity, Is.EqualTo(process.Identity));
        });
        Complete(_window.FinishCaptureWritesForFixtureAsync());
    }

    [Test]
    public void PreferenceWriteFailureDoesNotPreventOptInHistorySaving()
    {
        LoadWithoutSampling(_window);
        _window.Preferences = _window.Preferences with { KeepHistoryAcrossRestarts = true };
        _window.Session.Record(CurrentSample());
        var blocked = Directory.CreateDirectory(Path.Combine(_temporaryFolder!, "settings.json"));

        Assert.DoesNotThrow(_window.SaveForSessionEnd);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(blocked.FullName), Is.True);
            Assert.That(File.Exists(_store.NormalHistoryPath), Is.True);
        });
    }

    [Test]
    public void UsageWriteFailureDoesNotPreventPreferencesOrHistorySaving()
    {
        Complete(_window.LoadUsageArchiveForFixtureAsync());
        _window.DailyUsageArchive!.Add(CurrentSample());
        LoadWithoutSampling(_window);
        _window.Preferences = _window.Preferences with { KeepHistoryAcrossRestarts = true };
        _window.Session.Record(CurrentSample());
        Directory.CreateDirectory(_store.UsageArchivePath);

        Assert.DoesNotThrow(_window.SaveForSessionEnd);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(_store.UsageArchivePath), Is.True);
            Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
            Assert.That(File.Exists(_store.NormalHistoryPath), Is.True);
        });
    }

    [Test]
    public void HistoryWriteFailurePreservesItsTargetAndDoesNotUndoPreferences()
    {
        LoadWithoutSampling(_window);
        _window.Preferences = _window.Preferences with { KeepHistoryAcrossRestarts = true };
        _window.Session.Record(CurrentSample());
        Directory.CreateDirectory(_store.NormalHistoryPath);

        Assert.DoesNotThrow(_window.SaveForSessionEnd);

        Assert.That(Directory.Exists(_store.NormalHistoryPath), Is.True);
        Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DirtyTrendsSaveAfterSuccessfulOrFailedPreviousCheckpoint(bool previousFailure)
    {
        Complete(_window.LoadResourceTrendsForFixtureAsync());
        _window.Preferences = _window.Preferences with { KeepResourceTrends = true };
        _window.RecordResourceTrendForFixture(CurrentSample());
        if (previousFailure)
            _window.SetResourceTrendWriteForFixture(Task.FromException(new IOException("owned checkpoint failure")));
        LoadWithoutSampling(_window);

        _window.SaveForSessionEnd();

        var restored = Complete(ResourceTrendArchive.LoadAsync(_store.ResourceTrendArchivePath));
        Assert.That(restored.Snapshot().Buckets.Sum(bucket => bucket.Values[ResourceTrendMetric.Cpu].WeightedSum),
            Is.EqualTo(42));
        Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
    }

    [Test]
    public void FailedTrendSaveDoesNotPreventPreferencesSaving()
    {
        Complete(_window.LoadResourceTrendsForFixtureAsync());
        _window.Preferences = _window.Preferences with { KeepResourceTrends = true };
        _window.RecordResourceTrendForFixture(CurrentSample());
        LoadWithoutSampling(_window);
        Directory.CreateDirectory(_store.ResourceTrendArchivePath);

        Assert.DoesNotThrow(_window.SaveForSessionEnd);

        Assert.That(Directory.Exists(_store.ResourceTrendArchivePath), Is.True);
        Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
    }

    private sealed class CapturedTrace : TraceListener
    {
        internal readonly ConcurrentQueue<string> Messages = new();

        public override void Write(string? message)
        {
            if (message is not null) Messages.Enqueue(message);
        }

        public override void WriteLine(string? message)
        {
            if (message is not null) Messages.Enqueue(message);
        }
    }

    [Test]
    public void TrendDeadlineReturnsToPreferencesWhileItsPredecessorIsStillPending()
    {
        Complete(_window.LoadResourceTrendsForFixtureAsync());
        _window.Preferences = _window.Preferences with { KeepResourceTrends = true };
        _window.RecordResourceTrendForFixture(CurrentSample());
        LoadWithoutSampling(_window);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.SetResourceTrendWriteForFixture(pending.Task);
        var deadlineObserved = false;
        _window.WaitForResourceTrendSessionEnd = (write, deadline) =>
        {
            Assert.That(write.IsCompleted, Is.False);
            Assert.That(write, Is.Not.SameAs(pending.Task));
            Assert.That(deadline, Is.EqualTo(TimeSpan.FromSeconds(3)));
            deadlineObserved = true;
            return false;
        };
        using var trace = new CapturedTrace();
        Trace.Listeners.Add(trace);
        try
        {
            _window.SaveForSessionEnd();

            Assert.Multiple(() =>
            {
                Assert.That(deadlineObserved, Is.True);
                Assert.That(pending.Task.IsCompleted, Is.False);
                Assert.That(File.Exists(Path.Combine(_temporaryFolder!, "settings.json")), Is.True);
                Assert.That(
                    trace.Messages.Any(message =>
                        message.Contains("Resource trend save reached the session-end deadline.",
                            StringComparison.Ordinal)), Is.True);
            });
        }
        finally
        {
            pending.TrySetResult();
            try
            {
                Complete(_window.SaveResourceTrendsForFixtureAsync());
            }
            finally
            {
                Trace.Listeners.Remove(trace);
            }
        }

        Assert.That(File.Exists(_store.ResourceTrendArchivePath), Is.True);
    }
}