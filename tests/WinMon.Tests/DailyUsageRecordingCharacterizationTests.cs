using System.Diagnostics;
using System.Reflection;
using MonCore.Monitoring;
using NUnit.Framework;

namespace WinMon.Tests;

public sealed partial class SessionEndCharacterizationTests
{
    private static readonly DateTimeOffset DailyStart = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private sealed class UsageClock : TimeProvider
    {
        internal TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Elapsed.Ticks;
        }
    }

    // Invoke the existing sampling callback without adding a production-only fixture API.
    private static readonly MethodInfo DailyRecordMethod = typeof(MainWindow).GetMethod("RecordDailyUsage",
                                                               BindingFlags.Instance | BindingFlags.NonPublic) ??
                                                           throw new InvalidOperationException(
                                                               "Missing daily recording callback");

    private Action<MonitorSample?> DailyRecorder(MainWindow? window = null)
    {
        var root = Path.GetFullPath(_temporaryFolder!) + Path.DirectorySeparatorChar;
        Assert.That(Path.GetFullPath(_store.UsageArchivePath), Does.StartWith(root).IgnoreCase);
        Assert.That(Path.GetFileName(_temporaryFolder), Does.StartWith("WinMon.SessionEnd."));
        return DailyRecordMethod.CreateDelegate<Action<MonitorSample?>>(window ?? _window);
    }

    private Task DailyCheckpoint => _window.UsageArchiveWriteForFixture;

    private void InjectDailyCheckpoint(Task task)
    {
        Assert.That(DailyCheckpoint.IsCompleted, Is.True, "Never replace an outstanding real write");
        _window.UsageArchiveWriteForFixture = task;
    }

    private void LoadOwnedDailyArchive()
    {
        _ = DailyRecorder();
        TestDispatcher.Run(() => _window.LoadUsageArchiveForFixtureAsync());
        Assert.That(_window.DailyUsageArchive, Is.Not.Null);
        _window.DailyUsageArchive = new UsageArchive(TimeZoneInfo.Utc);
    }

    private static MonitorSample DailySample(DateTimeOffset timestamp)
    {
        return new MonitorSample(timestamp, 42, [], 0)
            { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 };
    }

    private double RecordedDailySeconds()
    {
        return _window.DailyUsageArchive!.Export().Days.Sum(day => day.ObservedSeconds);
    }

    private double PersistedDailySeconds()
    {
        return TestDispatcher.Run(() => UsageArchive.LoadAsync(_store.UsageArchivePath))
            .Export().Days.Sum(day => day.ObservedSeconds);
    }

    [TestCase("diagnostic")]
    [TestCase("missing")]
    public void DailyUsageGuardsIgnoreNullSamplesAndPreserveOwnedFiles(string guard)
    {
        File.WriteAllText(_store.UsageArchivePath, "owned archive sentinel");
        if (guard == "diagnostic")
        {
            var diagnostic = CreateWindow(true);
            diagnostic.Loaded -= diagnostic.OnLoaded;
            try
            {
                diagnostic.DailyUsageArchive = new UsageArchive(TimeZoneInfo.Utc);
                Assert.DoesNotThrow(() => DailyRecorder(diagnostic)(null));
                Assert.That(diagnostic.DailyUsageArchive.Export().Days, Is.Empty);
            }
            finally
            {
                CloseOwnedWindow(diagnostic);
            }
        }
        else
        {
            Assert.DoesNotThrow(() => DailyRecorder()(null));
        }

        Assert.That(File.ReadAllText(_store.UsageArchivePath), Is.EqualTo("owned archive sentinel"));
        Assert.That(File.Exists(_store.UsageArchivePath + ".lock"), Is.False);
    }

    [Test]
    public void DailyUsageIgnoresNullWithoutStartingOrDelayingACheckpoint()
    {
        LoadOwnedDailyArchive();
        _window.UsageArchiveClock = new UsageClock();
        var record = DailyRecorder();
        var previous = DailyCheckpoint;

        record(null);
        var afterNull = DailyCheckpoint;
        TestDispatcher.Run(() => afterNull);

        Assert.That(afterNull, Is.SameAs(previous));
        Assert.That(RecordedDailySeconds(), Is.Zero);
        Assert.That(File.Exists(_store.UsageArchivePath), Is.False);

        record(DailySample(DailyStart));
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(PersistedDailySeconds(), Is.EqualTo(1));
    }

    [Test]
    public void RollingUsageSharesTheCheckpointLockAndSavesPendingMinutesOnExit()
    {
        LoadOwnedDailyArchive();
        var clock = new UsageClock();
        _window.UsageArchiveClock = clock;
        var end = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-5);
        var record = DailyRecorder();

        RecordMinute(end);
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(SavedMinutes(), Is.EqualTo(1));

        clock.Elapsed = TimeSpan.FromMinutes(1);
        RecordMinute(end.AddMinutes(1));
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(SavedMinutes(), Is.EqualTo(1));

        TestDispatcher.Run(() => _window.SaveUsageArchiveForFixtureAsync());
        Assert.That(SavedMinutes(), Is.EqualTo(2));

        int SavedMinutes() => TestDispatcher.Run(() =>
            RollingUsageArchive.LoadAsync(_store.RollingUsageArchivePath, CancellationToken.None))
            .Export().Minutes.Length;

        void RecordMinute(DateTimeOffset timestamp)
        {
            var sample = new MonitorSample(timestamp, 42, [new ProcessUsage(1, 1, "CheckpointApp", 42)], 0)
                { IntervalSeconds = 60, IntervalCpuTicks = TimeSpan.TicksPerSecond * 60 };
            _window.Session.UsageHistory.Add(sample);
            record(sample);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RollingUsageSurvivesDailyArchiveLoadOrWriteFailure(bool rejectDailyLoad)
    {
        var end = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-5);
        var first = new RollingUsageArchive.Minute(end.AddMinutes(-1), 60, false,
            [new("Earlier", "Earlier", "Earlier", 1, 0, null)]);
        TestDispatcher.Run(() => RollingUsageArchive.SaveAsync(_store.RollingUsageArchivePath, new(1, end, [first])));
        if (rejectDailyLoad)
        {
            File.WriteAllText(_store.UsageArchivePath, "damaged daily archive");
            TestDispatcher.Run(() => _window.LoadUsageArchiveForFixtureAsync());
            Assert.That(_window.DailyUsageArchive, Is.Null);
        }
        else
        {
            LoadOwnedDailyArchive();
            TestDispatcher.Run(() =>
                UsageArchive.SaveAsync(_store.UsageArchivePath, _window.DailyUsageArchive!.Export()));
        }
        Assert.That(_window.RollingUsageForFixture.Export().Minutes.Select(minute => minute.Start),
            Is.EqualTo(new[] { first.Start }));

        var original = File.ReadAllBytes(_store.UsageArchivePath);
        using var denyReplace = File.Open(_store.UsageArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sample = DailySample(end.AddMinutes(1)) with { IntervalSeconds = 60 };
        _window.Session.UsageHistory.Add(sample);
        if (rejectDailyLoad)
        {
            DailyRecorder()(sample);
            TestDispatcher.Run(() => DailyCheckpoint);
        }
        else
        {
            _window.DailyUsageArchive!.Add(sample);
            TestDispatcher.Run(() => _window.SaveUsageArchiveForFixtureAsync());
        }

        var saved = TestDispatcher.Run(() =>
            RollingUsageArchive.LoadAsync(_store.RollingUsageArchivePath, CancellationToken.None));
        Assert.That(saved.Export().Minutes.Select(minute => minute.Start), Is.EqualTo(new[] { first.Start, end }));
        Assert.That(File.ReadAllBytes(_store.UsageArchivePath), Is.EqualTo(original));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MemoryGrowthIsSavedOnExitUnlessItsFileWasUnreadable(bool damaged)
    {
        if (damaged) File.WriteAllText(_store.MemoryGrowthPath, "damaged");
        LoadOwnedDailyArchive();
        DailyRecorder()(DailySample(DailyStart) with
        {
            Processes = [new ProcessUsage(7, 7, "app", 1) { PrivateBytes = 5 }]
        });
        TestDispatcher.Run(() => _window.SaveUsageArchiveForFixtureAsync());

        if (damaged)
        {
            Assert.That(File.ReadAllText(_store.MemoryGrowthPath), Is.EqualTo("damaged"));
            return;
        }

        var saved = TestDispatcher.Run(() => MemoryGrowth.LoadAsync(_store.MemoryGrowthPath, CancellationToken.None));
        Assert.That(saved.Export().Processes.Single().Hours.Single().Bytes, Is.EqualTo(5));
    }

    [TestCase(-1L)]
    [TestCase(0L)]
    [TestCase(1L)]
    [TestCase(-1_200_000_000L)]
    public void DailyUsageCheckpointUsesTheInclusiveMinuteBoundaryAndKeepsEarlierSamples(long offsetTicks)
    {
        LoadOwnedDailyArchive();
        var clock = new UsageClock();
        _window.UsageArchiveClock = clock;
        var record = DailyRecorder();
        record(DailySample(DailyStart));
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(PersistedDailySeconds(), Is.EqualTo(1));
        var before = File.ReadAllBytes(_store.UsageArchivePath);
        clock.Elapsed = TimeSpan.FromMinutes(1).Add(TimeSpan.FromTicks(offsetTicks));
        record(DailySample(DailyStart.AddHours(-1)));
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(RecordedDailySeconds(), Is.EqualTo(2));
        if (offsetTicks < 0)
        {
            Assert.That(File.ReadAllBytes(_store.UsageArchivePath), Is.EqualTo(before));
            Assert.That(PersistedDailySeconds(), Is.EqualTo(1));
        }
        else
        {
            Assert.That(PersistedDailySeconds(), Is.EqualTo(2));
        }
    }

    [Test]
    public void DailyUsagePendingWriteStillRecordsAndDoesNotAdvanceTheCheckpointClock()
    {
        LoadOwnedDailyArchive();
        var clock = new UsageClock();
        _window.UsageArchiveClock = clock;
        var record = DailyRecorder();
        record(DailySample(DailyStart));
        TestDispatcher.Run(() => DailyCheckpoint);
        var before = File.ReadAllBytes(_store.UsageArchivePath);
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        InjectDailyCheckpoint(pending.Task);
        try
        {
            clock.Elapsed = TimeSpan.FromMinutes(2);
            record(DailySample(DailyStart.AddMinutes(2)));
            Assert.That(RecordedDailySeconds(), Is.EqualTo(2));
            Assert.That(File.ReadAllBytes(_store.UsageArchivePath), Is.EqualTo(before));
            Assert.That(pending.Task.IsCompleted, Is.False);
            pending.SetResult(true);
            record(DailySample(DailyStart.AddMinutes(2).AddSeconds(1)));
            TestDispatcher.Run(() => DailyCheckpoint);
            Assert.That(RecordedDailySeconds(), Is.EqualTo(3));
            Assert.That(PersistedDailySeconds(), Is.EqualTo(3));
        }
        finally
        {
            pending.TrySetResult(true);
            TestDispatcher.Run(() => DailyCheckpoint);
        }
    }

    [Test]
    public void DailyUsageFaultedCheckpointLogsItsFailureAndTheNextSampleIsPersisted()
    {
        LoadOwnedDailyArchive();
        var failure = new IOException("owned checkpoint failure");
        InjectDailyCheckpoint(Task.FromException(failure));
        using var output = new StringWriter();
        using var listener = new TextWriterTraceListener(output);
        Trace.Listeners.Add(listener);
        try
        {
            DailyRecorder()(DailySample(DailyStart));
            TestDispatcher.Run(() => DailyCheckpoint);
            listener.Flush();
            Assert.That(output.ToString(), Does.Contain("Usage archive checkpoint failed:")
                .And.Contain(nameof(IOException)).And.Contain("owned checkpoint failure"));
            Assert.That(RecordedDailySeconds(), Is.EqualTo(1));
            Assert.That(PersistedDailySeconds(), Is.EqualTo(1));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DailyUsageInvalidObservationsKeepCheckpointSchedulingWithoutAddingUsage(bool gap)
    {
        LoadOwnedDailyArchive();
        var sample = DailySample(DailyStart) with { IsGap = gap, IntervalSeconds = gap ? 1 : 0 };
        DailyRecorder()(sample);
        TestDispatcher.Run(() => DailyCheckpoint);
        Assert.That(File.Exists(_store.UsageArchivePath), Is.True);
        Assert.That(RecordedDailySeconds(), Is.Zero);
        Assert.That(PersistedDailySeconds(), Is.Zero);
    }
}
