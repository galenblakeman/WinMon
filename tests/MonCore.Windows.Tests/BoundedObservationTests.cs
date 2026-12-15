using System.Diagnostics;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class BoundedObservationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task SamplingRestarts_KeepOneBlockedQueryAndRecoverAfterItReturns(bool failAfterRelease)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        using var recovered = new ManualResetEventSlim();
        var calls = 0;
        var created = 0;
        var disposed = 0;
        var session = new MonitorSession(() =>
        {
            Interlocked.Increment(ref created);
            return new RestartSource(() =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.Set();
                    release.Wait();
                    exited.Set();
                    if (failAfterRelease) throw new InvalidOperationException("late query failure");
                }
                else recovered.Set();
                return new RestartReading();
            }, () => Interlocked.Increment(ref disposed));
        }, () => new SamplingOptions(), action => action(), TimeSpan.FromMilliseconds(20));

        async Task RunOnce(bool expectRecovery = false)
        {
            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnRecorded() => published.TrySetResult();
            session.Recorded += OnRecorded;
            using var stop = new CancellationTokenSource();
            var run = session.Run(stop.Token);
            try
            {
                await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (expectRecovery) Assert.That(recovered.Wait(TimeSpan.FromSeconds(5)), Is.True);
                else
                {
                    Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
                    Assert.That(Volatile.Read(ref calls), Is.EqualTo(1));
                }
            }
            finally
            {
                stop.Cancel();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
                session.Recorded -= OnRecorded;
            }
        }

        try
        {
            for (var restart = 0; restart < 5; restart++) await RunOnce();
            Assert.Multiple(() =>
            {
                Assert.That(created, Is.EqualTo(5));
                Assert.That(disposed, Is.EqualTo(5));
                Assert.That(calls, Is.EqualTo(1), "A disposed source's blocked query still owns the worker slot.");
            });
            using var otherCollector = new BoundedObservation<OtherRestartReading>(() => new OtherRestartReading());
            Assert.That(SpinWait.SpinUntil(() => otherCollector.Read() is not null, TimeSpan.FromSeconds(5)),
                Is.True, "A blocked collector must not reserve another collector type's worker slot.");
        }
        finally
        {
            release.Set();
            Assert.That(exited.Wait(TimeSpan.FromSeconds(5)), Is.True);
        }

        await RunOnce(expectRecovery: true);
        Assert.That(disposed, Is.EqualTo(6));
    }

    [Test]
    public void BlockedNativeRead_DoesNotBlockFurtherSamplesOrOverlapReaders()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var calls = 0;
        using var reader = new BoundedObservation<string>(() =>
        {
            Interlocked.Increment(ref calls);
            entered.Set();
            release.Wait();
            exited.Set();
            return "late";
        });
        try
        {
            Assert.That(reader.Read(), Is.Null);
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < 100; i++) Assert.That(reader.Read(), Is.Null);
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)));
            });
            reader.Dispose();
            Assert.Throws<ObjectDisposedException>(() => reader.Read());
        }
        finally
        {
            release.Set();
            Assert.That(exited.Wait(TimeSpan.FromSeconds(5)), Is.True);
        }
    }

    [Test]
    public void TimedOutResult_IsDiscardedAndCollectionRecovers()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var calls = 0;
        using var reader = new BoundedObservation<string>(() =>
        {
            if (Interlocked.Increment(ref calls) != 1) return "fresh";
            entered.Set();
            release.Wait();
            exited.Set();
            return "late";
        });
        try
        {
            Assert.That(reader.Read(), Is.Null);
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
        }
        finally
        {
            release.Set();
            Assert.That(exited.Wait(TimeSpan.FromSeconds(5)), Is.True);
        }
        Assert.That(SpinWait.SpinUntil(() =>
        {
            var value = reader.Read();
            Assert.That(value, Is.Not.EqualTo("late"));
            return value == "fresh";
        }, TimeSpan.FromSeconds(5)), Is.True);
    }

    [Test]
    public void NativeFailure_PreservesExceptionTypeAndAllowsRetry()
    {
        var fail = true;
        using var reader = new BoundedObservation<string>(() =>
        {
            if (Volatile.Read(ref fail)) throw new InvalidOperationException("native failure");
            return "recovered";
        });
        Assert.That(SpinWait.SpinUntil(() =>
        {
            try { reader.Read(); }
            catch (InvalidOperationException ex) { return ex.Message == "native failure"; }
            return false;
        }, TimeSpan.FromSeconds(5)), Is.True);
        Volatile.Write(ref fail, false);
        Assert.That(SpinWait.SpinUntil(() => reader.Read() == "recovered", TimeSpan.FromSeconds(5)), Is.True);
    }

    private sealed record RestartReading;
    private sealed record OtherRestartReading;

    private sealed class RestartSource(Func<RestartReading> read, Action disposed) : IFrameSource
    {
        private readonly BoundedObservation<RestartReading> _reader = new(read);

        public CapturedFrame Capture(SamplingOptions options)
        {
            _reader.Read();
            return new CapturedFrame(new MonitorSample(DateTimeOffset.Now, 1, [], 0,
                MonotonicTimestamp: Stopwatch.GetTimestamp()) { IntervalSeconds = 0.02 });
        }

        public void Reset() { }

        public void Dispose()
        {
            _reader.Dispose();
            disposed();
        }
    }
}
