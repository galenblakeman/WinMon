using System.Diagnostics;
using System.Threading.Channels;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.SensorService.Tests;

[TestFixture]
public sealed class SensorCollectorManagerTests
{
    private const string User = "S-1-5-21-1-2-3-1001";

    [Test]
    public async Task PeripheralReadPublishesFansAndSensorsAfterCpu()
    {
        var fan = new HardwareFanReading("CPU Fan", 1200, true);
        var sensor = new HardwareSensorReading(HardwareSensorKind.BoardTemperature, "board", "Board", 42,
            Stopwatch.GetTimestamp());
        var provider = new FakeProvider { PeripheralResult = new([fan], [sensor]) };
        await using var worker = new SensorCollectorWorker(provider, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (worker.Snapshot.Revision == 0)
            await Task.Delay(10, timeout.Token);

        var snapshot = worker.Snapshot;
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.CpuTemperature, Is.Not.Null);
            Assert.That(snapshot.Fans, Is.EqualTo(new[] { fan }));
            Assert.That(snapshot.Sensors, Is.EqualTo(new[] { sensor }));
            Assert.That(snapshot.Revision, Is.EqualTo(1));
        });
    }

    [TestCase(2)]
    [TestCase(3)]
    [TestCase(null)]
    public async Task MissedCpuRefresh_PerformsAtMostTwoRetriesBeforePublishing(int? successfulAttempt)
    {
        var missed = new SensorReading("cpu/0", "CPU", "package", "CPU Package", null, "test", 0, "not-refreshed");
        var retried = successfulAttempt.HasValue
            ? missed with { Celsius = 54, LastReadAt = Stopwatch.GetTimestamp(), AvailabilityReason = null }
            : missed;
        var attemptCount = successfulAttempt ?? 3;
        var provider = new FakeProvider
        {
            ScriptedReadings = new Queue<SensorReading>(Enumerable.Repeat(missed, attemptCount - 1).Append(retried)),
            PackagePower = new(42.5, Stopwatch.GetTimestamp())
        };
        var clock = new SensorOperationClock();
        await using var worker = new SensorCollectorWorker(provider, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2),
            operationClock: clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await CompleteRefreshRetriesAsync(clock, provider, attemptCount - 1, timeout.Token);
        while (worker.Snapshot.Sequence == 0)
            await Task.Delay(10, timeout.Token);

        var snapshot = worker.Snapshot;
        Assert.Multiple(() =>
        {
            Assert.That(provider.Reads, Is.EqualTo(attemptCount));
            Assert.That(snapshot.Sequence, Is.EqualTo(1));
            Assert.That(snapshot.Quality,
                Is.EqualTo(
                    successfulAttempt.HasValue ? SensorCollectorQuality.Complete : SensorCollectorQuality.Partial));
            Assert.That(snapshot.CpuTemperature, Is.SameAs(retried));
            Assert.That(snapshot.CpuPackagePower, Is.EqualTo(provider.PackagePower));
            Assert.That(snapshot.FailureReason, Is.EqualTo(retried.AvailabilityReason));
        });
    }

    [Test]
    public async Task TemperatureRetryKeepsTheNewestSuccessfulPackagePower()
    {
        var now = Stopwatch.GetTimestamp();
        var missed = new SensorReading("cpu/0", "CPU", "package", "CPU Package", null, "test", 0, "not-refreshed");
        var newestPower = new CpuPackagePowerReading(42.5, now);
        var provider = new FakeProvider
        {
            ScriptedReadings = new([
                missed, missed, missed with { Celsius = 54, LastReadAt = now, AvailabilityReason = null }
            ]),
            ScriptedPower = new([new(40, now - 1), newestPower, null])
        };
        var clock = new SensorOperationClock();
        await using var worker = new SensorCollectorWorker(provider, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2),
            operationClock: clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await CompleteRefreshRetriesAsync(clock, provider, 2, timeout.Token);
        while (worker.Snapshot.Sequence == 0)
            await Task.Delay(10, timeout.Token);

        Assert.Multiple(() =>
        {
            Assert.That(worker.Snapshot.CpuTemperature?.Celsius, Is.EqualTo(54));
            Assert.That(worker.Snapshot.CpuPackagePower, Is.EqualTo(newestPower));
        });
    }

    private static async Task CompleteRefreshRetriesAsync(SensorOperationClock clock, FakeProvider provider,
        int retries, CancellationToken token)
    {
        var interval = TimeSpan.FromMilliseconds(200);
        for (var attempt = 1; attempt <= retries; attempt++)
        {
            var timer = await clock.NextDelayAsync(interval, token);
            Assert.That(provider.Reads, Is.EqualTo(attempt));
            clock.Advance(interval);
            timer.Fire();
        }
    }

    [Test]
    public async Task PeripheralTimeout_PublishesCpuBeforeTheStallAndSkipsOnlyThatCategoryAfterClose()
    {
        var blocked = new FakeProvider();
        var replacement = new FakeProvider();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyBoard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repeatedGpuCalls = 0;
        blocked.OnPeripheral = category =>
        {
            if (category != PeripheralCategory.Gpu) return;
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
        };
        replacement.OnPeripheral = category =>
        {
            if (category == PeripheralCategory.Motherboard) healthyBoard.TrySetResult();
            else Interlocked.Increment(ref repeatedGpuCalls);
        };
        var starts = 0;
        await using var manager = new SensorCollectorManager([User],
            () => Interlocked.Increment(ref starts) == 1 ? blocked : replacement,
            sampleInterval: TimeSpan.FromMilliseconds(25), operationBudget: TimeSpan.FromMilliseconds(250));
        await using var lease = await manager.SubscribeAsync(User, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Guid generation;
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            var snapshot = manager.Snapshot(User);
            generation = snapshot.Generation;
            Assert.That(snapshot.CpuTemperature?.Celsius, Is.EqualTo(51));
            await blocked.PeripheralCancelled.Task.WaitAsync(timeout.Token);
            Assert.That(manager.Snapshot(User).Quality, Is.EqualTo(SensorCollectorQuality.Complete));
            Assert.That(Volatile.Read(ref starts), Is.EqualTo(1));
            Assert.That(blocked.Closed.Task.IsCompleted, Is.False);
            await manager.SetSuspendedAsync(true, timeout.Token);
            await manager.SetSuspendedAsync(false, timeout.Token);
            Assert.That(manager.Snapshot(User).CpuTemperature, Is.Null);
        }
        finally
        {
            release.TrySetResult();
        }

        await healthyBoard.Task.WaitAsync(timeout.Token);
        while (manager.Snapshot(User).Sequence < 2) await Task.Delay(10, timeout.Token);
        Assert.That(Volatile.Read(ref repeatedGpuCalls), Is.Zero);
        Assert.That(blocked.Closed.Task.IsCompletedSuccessfully, Is.True);
        Assert.That(manager.Snapshot(User).Generation, Is.Not.EqualTo(generation));
        Assert.That(manager.Snapshot(User).CpuTemperature?.Celsius, Is.EqualTo(51));
    }

    [Test]
    public async Task CompletedFailure_RemainsFailedWhenCleanupResourcesAreDisposedAndStopIsRequested()
    {
        var provider = new FakeProvider { OpenFailure = new InvalidOperationException("open failed") };
        var worker = new SensorCollectorWorker(provider, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        var failed = worker.Snapshot;
        worker.DisposeCompleted();
        Assert.That(() => worker.RequestStop(), Throws.Nothing);
        Assert.That(worker.Snapshot, Is.SameAs(failed));
        Assert.That(worker.Snapshot.Quality, Is.EqualTo(SensorCollectorQuality.Failed));
    }

    [Test]
    public async Task Leases_ShareOneWorkerAndCloseAfterTheIdleGrace()
    {
        var provider = new FakeProvider();
        await using var manager = Manager(() => provider, TimeSpan.Zero);
        var first = await manager.SubscribeAsync(User, CancellationToken.None);
        var second = await manager.SubscribeAsync(User, CancellationToken.None);
        await provider.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await first.DisposeAsync();
        Assert.That(provider.Disposed, Is.False);
        await second.DisposeAsync();
        await provider.Closed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Multiple(() =>
        {
            Assert.That(provider.Opens, Is.EqualTo(1));
            Assert.That(provider.MaxConcurrentCalls, Is.EqualTo(1));
            Assert.That(provider.Disposed, Is.True);
        });
    }

    [Test]
    public async Task Watchdog_MarksFailureButNeverReplacesABlockedNativeCall()
    {
        var blocked = new FakeProvider { BlockRead = true };
        var replacement = new FakeProvider();
        var providers = new Queue<FakeProvider>([blocked, replacement]);
        await using var manager = Manager(providers.Dequeue, TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMilliseconds(30),
            TimeSpan.Zero);
        await using var first = await manager.SubscribeAsync(User, CancellationToken.None);
        await blocked.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => manager.Snapshot(User).Quality == SensorCollectorQuality.Failed);
        await using var second = await manager.SubscribeAsync(User, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(manager.Snapshot(User).Quality, Is.EqualTo(SensorCollectorQuality.Failed));
            Assert.That(manager.Snapshot(User).FailureReason, Does.Contain("update timed out"));
            Assert.That(providers, Has.Count.EqualTo(1), "The hung provider still owns native resources.");
        });
        blocked.ReleaseRead();
        await replacement.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(replacement.Opens, Is.EqualTo(1));
    }

    [Test]
    public async Task Suspend_InvalidatesSnapshotAndWaitsForTheOldWorkerBeforeResume()
    {
        var blocked = new FakeProvider { BlockRead = true };
        var replacement = new FakeProvider();
        var providers = new Queue<FakeProvider>([blocked, replacement]);
        await using var manager = Manager(providers.Dequeue, TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(2),
            TimeSpan.Zero);
        await using var lease = await manager.SubscribeAsync(User, CancellationToken.None);
        await blocked.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await manager.SetSuspendedAsync(true, CancellationToken.None);
        await manager.SetSuspendedAsync(false, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(manager.Snapshot(User).Quality, Is.Not.EqualTo(SensorCollectorQuality.Complete));
            Assert.That(providers, Has.Count.EqualTo(1));
        });
        blocked.ReleaseRead();
        await replacement.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(replacement.Opens, Is.EqualTo(1));
    }

    [Test]
    public async Task UnauthorizedSid_CannotLeaseOrRead()
    {
        await using var manager = Manager(() => new FakeProvider(), TimeSpan.Zero);
        Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            await manager.SubscribeAsync("S-1-5-21-1-2-3-1002", CancellationToken.None));
        Assert.That(() => manager.Snapshot("S-1-5-21-1-2-3-1002"), Throws.TypeOf<UnauthorizedAccessException>());
    }

    [Test]
    public async Task SynchronousNativeRead_DoesNotBlockSubscriptionOrReplaceTheLiveWorker()
    {
        using var release = new ManualResetEventSlim();
        var blocked = new SynchronousBlockingProvider(release);
        var replacement = new FakeProvider();
        var providers = new Queue<ISensorProvider>([blocked, replacement]);
        await using var manager =
            Manager(providers.Dequeue, TimeSpan.Zero, TimeSpan.FromMilliseconds(30), TimeSpan.Zero);
        await using var first = await manager.SubscribeAsync(User, CancellationToken.None);
        await blocked.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var second = await manager.SubscribeAsync(User, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1));
        await using (second)
        {
            await WaitUntilAsync(() => manager.Snapshot(User).Quality == SensorCollectorQuality.Failed);
            Assert.That(providers, Has.Count.EqualTo(1));
        }

        release.Set();
        await replacement.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task SynchronousNativeClose_IsTimedButTheWorkerRemainsOwnerUntilItReturns()
    {
        using var release = new ManualResetEventSlim();
        var provider = new CloseBlockingProvider(release);
        await using var worker = new SensorCollectorWorker(provider, TimeSpan.Zero, TimeSpan.FromMilliseconds(30));
        await provider.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        worker.RequestStop();
        await provider.CloseStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => worker.Snapshot.Quality == SensorCollectorQuality.Failed);
        Assert.Multiple(() =>
        {
            Assert.That(worker.Snapshot.Quality, Is.EqualTo(SensorCollectorQuality.Failed));
            Assert.That(worker.IsCompleted, Is.False);
        });
        release.Set();
        await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task TimedOutWorkerThatReturnsAfterRecoveryBudget_RemainsFailedUntilServiceRestart()
    {
        var blocked = new FakeProvider { BlockRead = true };
        var replacement = new FakeProvider();
        var providers = new Queue<FakeProvider>([blocked, replacement]);
        await using var manager = new SensorCollectorManager([User], providers.Dequeue, TimeSpan.Zero,
            TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(30), TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
        await using var first = await manager.SubscribeAsync(User, CancellationToken.None);
        await blocked.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        // Exceeds the watchdog and recovery windows while the provider is still live.
        await WaitUntilAsync(() => manager.Snapshot(User).RestartRequired);
        blocked.ReleaseRead();
        await blocked.Closed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(40);
        await using var next = await manager.SubscribeAsync(User, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(manager.Snapshot(User).Quality, Is.EqualTo(SensorCollectorQuality.Failed));
            Assert.That(manager.Snapshot(User).RestartRequired, Is.True);
            Assert.That(providers, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task OpenFailureWithUncertainClose_LatchesServiceUntilRestart()
    {
        var failed = new FakeProvider
        {
            OpenFailure = new InvalidOperationException("native open failed"),
            CloseFailure = new InvalidOperationException("native close failed")
        };
        var replacement = new FakeProvider();
        var providers = new Queue<FakeProvider>([failed, replacement]);
        await using var manager =
            Manager(providers.Dequeue, TimeSpan.Zero, TimeSpan.FromMilliseconds(30), TimeSpan.Zero);
        await using var first = await manager.SubscribeAsync(User, CancellationToken.None);
        await failed.Closed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(50);
        await using var next = await manager.SubscribeAsync(User, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(manager.Snapshot(User).Quality, Is.EqualTo(SensorCollectorQuality.Failed));
            Assert.That(providers, Has.Count.EqualTo(1));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RepeatedTimeouts_KeepRecoveryBudgetAnchoredToFirstTimeout(bool timeoutDuringOpen)
    {
        var provider = new RepeatedTimeoutProvider(timeoutDuringOpen);
        var clock = new SensorOperationClock();
        var operationBudget = TimeSpan.FromMilliseconds(100);
        await using var worker =
            new SensorCollectorWorker(provider, TimeSpan.Zero, operationBudget, operationClock: clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var recoveryBudget = TimeSpan.FromMilliseconds(500);
        try
        {
            // The successful open in the update case leaves its watchdog scheduled.
            if (!timeoutDuringOpen) await clock.NextDelayAsync(operationBudget, timeout.Token);
            await ExpireOperationBudgetAsync();
            await WaitForTimeoutAsync(timeoutDuringOpen ? "open timed out" : "update timed out");
            clock.Advance(recoveryBudget);
            Assert.That(worker.RequiresRestart(recoveryBudget), Is.False);
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.That(worker.RequiresRestart(recoveryBudget), Is.True);
            provider.ReleaseOperation.TrySetResult();
            await ExpireOperationBudgetAsync();
            await WaitForTimeoutAsync("close timed out");
            provider.ReleaseClose.TrySetResult();
            await worker.Completion.WaitAsync(timeout.Token);

            Assert.Multiple(() =>
            {
                Assert.That(worker.Snapshot.Quality, Is.EqualTo(SensorCollectorQuality.Failed));
                Assert.That(worker.CleanupFailed, Is.False,
                    "Cleanup returned successfully, but too late for recovery.");
                Assert.That(worker.CleanupReturnedWithin(recoveryBudget), Is.False,
                    "A cleanup timeout must not give an already-expired recovery budget a new start time.");
            });
        }
        finally
        {
            provider.ReleaseOperation.TrySetResult();
            provider.ReleaseClose.TrySetResult();
        }

        async Task ExpireOperationBudgetAsync()
        {
            var timer = await clock.NextDelayAsync(operationBudget, timeout.Token);
            clock.Advance(operationBudget);
            timer.Fire();
        }

        async Task WaitForTimeoutAsync(string reason)
        {
            while (worker.Snapshot.FailureReason != reason)
                await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private static SensorCollectorManager Manager(Func<ISensorProvider> create, TimeSpan idleGrace,
        TimeSpan? budget = null, TimeSpan? retry = null)
    {
        return new SensorCollectorManager([User], create, idleGrace, TimeSpan.FromMilliseconds(5),
            budget ?? TimeSpan.FromSeconds(1),
            retry ?? TimeSpan.Zero);
    }

    private sealed class SensorOperationClock : TimeProvider
    {
        private readonly Channel<PendingDelay> _delays = Channel.CreateUnbounded<PendingDelay>();
        private long _ticks = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Interlocked.Read(ref _ticks);
        }

        internal void Advance(TimeSpan duration)
        {
            Interlocked.Add(ref _ticks, duration.Ticks);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected a one-shot delay.");
            var delay = new PendingDelay(dueTime, () => callback(state));
            _delays.Writer.TryWrite(delay);
            return delay;
        }

        internal async Task<PendingDelay> NextDelayAsync(TimeSpan duration, CancellationToken token)
        {
            PendingDelay delay;
            do
            {
                delay = await _delays.Reader.ReadAsync(token);
            } while (delay.Duration != duration);

            return delay;
        }

        internal sealed class PendingDelay(TimeSpan duration, Action callback) : ITimer
        {
            private Action? _callback = callback;
            internal TimeSpan Duration { get; } = duration;

            internal void Fire()
            {
                Interlocked.Exchange(ref _callback, null)?.Invoke();
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                throw new NotSupportedException();
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _callback, null);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RepeatedTimeoutProvider(bool timeoutDuringOpen) : ISensorProvider
    {
        internal readonly TaskCompletionSource ReleaseOperation =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal readonly TaskCompletionSource ReleaseClose = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task OpenAsync(CancellationToken token)
        {
            return timeoutDuringOpen ? ReleaseOperation.Task : Task.CompletedTask;
        }

        public async Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(
            CancellationToken token)
        {
            await ReleaseOperation.Task;
            return default;
        }

        public ValueTask DisposeAsync()
        {
            return new ValueTask(ReleaseClose.Task);
        }
    }

    private sealed class FakeProvider : ISensorProvider
    {
        private int _active;

        private readonly TaskCompletionSource<SensorReading?> _blocked =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal readonly TaskCompletionSource ReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool BlockRead;
        internal bool Disposed;
        internal int Opens;
        internal int MaxConcurrentCalls;
        internal int Reads;
        internal Queue<SensorReading>? ScriptedReadings;
        internal Queue<CpuPackagePowerReading?>? ScriptedPower;
        internal CpuPackagePowerReading? PackagePower;
        internal Exception? OpenFailure;
        internal Exception? CloseFailure;
        internal Action<PeripheralCategory>? OnPeripheral;
        internal PeripheralSensorPass PeripheralResult;

        internal readonly TaskCompletionSource PeripheralCancelled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task OpenAsync(CancellationToken token)
        {
            Opens++;
            if (OpenFailure is { } failure) throw failure;
            return Task.CompletedTask;
        }

        public async Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(
            CancellationToken token)
        {
            var active = Interlocked.Increment(ref _active);
            MaxConcurrentCalls = Math.Max(MaxConcurrentCalls, active);
            try
            {
                ReadStarted.TrySetResult();
                Reads++;
                if (BlockRead) return (await _blocked.Task.ConfigureAwait(false), null);
                return (ScriptedReadings is { } readings ? readings.Dequeue() : CurrentReading(),
                    ScriptedPower is { } power ? power.Dequeue() : PackagePower);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        internal void ReleaseRead()
        {
            BlockRead = false;
            _blocked.TrySetResult(CurrentReading());
        }

        public PeripheralSensorPass ReadPeripherals(PeripheralCategory category, CancellationToken token)
        {
            using var registration = token.Register(() => PeripheralCancelled.TrySetResult());
            OnPeripheral?.Invoke(category);
            return category == PeripheralCategory.Motherboard ? PeripheralResult : default;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            Closed.TrySetResult();
            if (CloseFailure is { } failure) throw failure;
            return ValueTask.CompletedTask;
        }

        private static SensorReading CurrentReading()
        {
            return new SensorReading("cpu/0", "CPU", "package", "CPU Package", 51, "LibreHardwareMonitorLib 0.9.6",
                Stopwatch.GetTimestamp());
        }
    }

    private sealed class SynchronousBlockingProvider(ManualResetEventSlim release) : ISensorProvider
    {
        internal readonly TaskCompletionSource ReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task OpenAsync(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(
            CancellationToken token)
        {
            ReadStarted.TrySetResult();
            release.Wait(); // Models a blocking native LHM/PawnIO call before it can return a Task.
            return Task.FromResult<(SensorReading?, CpuPackagePowerReading?)>((new SensorReading("cpu/0", "CPU",
                "package", "CPU Package", 51, "test", Stopwatch.GetTimestamp()), null));
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CloseBlockingProvider(ManualResetEventSlim release) : ISensorProvider
    {
        internal readonly TaskCompletionSource ReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource CloseStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task OpenAsync(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(
            CancellationToken token)
        {
            ReadStarted.TrySetResult();
            return Task.FromResult<(SensorReading?, CpuPackagePowerReading?)>((new SensorReading("cpu/0", "CPU",
                "package", "CPU Package", 51, "test", Stopwatch.GetTimestamp()), null));
        }

        public ValueTask DisposeAsync()
        {
            CloseStarted.TrySetResult();
            release.Wait(); // Models a synchronous native Close call that ignores cancellation.
            return ValueTask.CompletedTask;
        }
    }
}
