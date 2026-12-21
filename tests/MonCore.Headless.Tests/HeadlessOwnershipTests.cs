using MonCore.Headless;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Headless.Tests;

[TestFixture]
public sealed class HeadlessOwnershipTests
{
    [Test]
    public async Task BoundedReportDrainsInOrderAndStopsItsSourceAndTraffic()
    {
        var source = new Source();
        var traffic = new Traffic();
        var observed = new List<DateTimeOffset>();
        var result = await HeadlessReportRunner.RunAsync(() => source, ProcessIdentityPolicy.ExactPaths, 8,
            TimeSpan.FromSeconds(2), (_, sample) =>
            {
                observed.Add(sample.Timestamp);
                return observed.Count == 2;
            }, CancellationToken.None, () => traffic, interval: TimeSpan.FromMilliseconds(5))
            .WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Multiple(() =>
        {
            Assert.That(observed, Has.Count.EqualTo(2));
            Assert.That(observed[1], Is.GreaterThan(observed[0]));
            Assert.That(result?.State, Is.EqualTo("Active"));
            Assert.That(source.Disposed, Is.True);
            Assert.That(traffic.Disposed, Is.True);
        });
    }

    [Test]
    public async Task BoundedReportPropagatesCallerCancellationAfterClosingSource()
    {
        var source = new Source();
        using var stop = new CancellationTokenSource();
        var task = HeadlessReportRunner.RunAsync(() => source, ProcessIdentityPolicy.ExactPaths, 8, null,
            (_, _) =>
            {
                stop.Cancel();
                return false;
            }, stop.Token, interval: TimeSpan.FromMilliseconds(5));

        Assert.That(async () => await task.WaitAsync(TimeSpan.FromSeconds(3)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(source.Disposed, Is.True);
    }

    [Test]
    public async Task UnboundedReportPropagatesTrafficFaultAndDisposesBothWorkers()
    {
        var source = new Source();
        var failure = new IOException("Traffic stopped unexpectedly.");
        var trafficExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var traffic = new Traffic(run: _ => trafficExit.Task);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var report = HeadlessReportRunner.RunAsync(() => source, ProcessIdentityPolicy.ExactPaths, 8, null,
            (_, _) =>
            {
                trafficExit.TrySetException(failure);
                return false;
            }, stop.Token, () => traffic, interval: TimeSpan.FromMilliseconds(5));

        var observed = Assert.ThrowsAsync<IOException>(async () => await report.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(observed, Is.SameAs(failure));
        Assert.That(source.Disposed && traffic.Disposed, Is.True);
    }

    [Test]
    public void UnboundedReportPropagatesSamplingFaultWithoutAFirstFrame()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var report = HeadlessReportRunner.RunAsync(() => new Source(), ProcessIdentityPolicy.ExactPaths, 8, null,
            (_, _) => false, stop.Token, interval: TimeSpan.Zero);

        Assert.That(async () => await report.WaitAsync(TimeSpan.FromSeconds(3)),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public async Task WatchOwnsTrafficSwitchAndIdempotentStopWhileDeliveringSamples()
    {
        var source = new Source();
        var traffic = new Traffic();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observations = 0;
        var watch = new HeadlessWatchRuntime(() => source, ProcessIdentityPolicy.ExactPaths,
            () => new SamplingOptions(), action => action(), CancellationToken.None,
            () => traffic, interval: TimeSpan.FromMilliseconds(5));
        watch.Session.Recorded += () =>
        {
            if (Interlocked.Increment(ref observations) == 2) delivered.TrySetResult();
        };

        watch.Start(true);
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(watch.TrafficSample?.State, Is.EqualTo("Active"));
        watch.SwitchTraffic(false);
        Assert.That(watch.TrafficSample, Is.Null);
        var firstStop = watch.StopAsync();
        Assert.That(watch.StopAsync(), Is.SameAs(firstStop));
        await firstStop.WaitAsync(TimeSpan.FromSeconds(3));
        await watch.DisposeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(observations, Is.GreaterThanOrEqualTo(2));
            Assert.That(source.Disposed, Is.True);
            Assert.That(traffic.Disposed, Is.True);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task WatchStopsTheTrafficSubscriptionWithoutStoppingSampling(bool stopsOnRunToken)
    {
        Traffic CreateTraffic() => stopsOnRunToken
            ? new Traffic(token => Task.Delay(Timeout.Infinite, token))
            : new Traffic(useRunToken: false);
        var first = CreateTraffic();
        var second = CreateTraffic();
        var subscriptions = new Queue<Traffic>([first, second]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watch = new HeadlessWatchRuntime(() => new Source(), ProcessIdentityPolicy.ExactPaths,
            () => new SamplingOptions(), action => action(), deadline.Token,
            () => subscriptions.Dequeue(), interval: TimeSpan.FromMilliseconds(5));
        watch.Start(true);

        await Task.Run(() => watch.SwitchTraffic(false)).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(first.Disposed, Is.True);
        Assert.That(watch.StopToken.IsCancellationRequested, Is.False);
        watch.SwitchTraffic(true);
        Assert.That(watch.TrafficSample?.State, Is.EqualTo("Active"));

        await watch.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(second.Disposed, Is.True);
    }

    private sealed class Source : IFrameSource
    {
        public int Captures { get; private set; }
        public bool Disposed { get; private set; }

        public CapturedFrame Capture(SamplingOptions options)
        {
            Captures++;
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 20, [], 0)
                { IntervalSeconds = 0.005 });
        }

        public void Reset() { }
        public void Dispose() => Disposed = true;
    }

    private sealed class Traffic(Func<CancellationToken, Task>? run = null, bool useRunToken = true) : IHeadlessTraffic
    {
        private readonly CancellationTokenSource _stop = new();
        public bool Disposed { get; private set; }
        public HeadlessTrafficSample Sample => new(Guid.Empty, null, "Active");

        public async Task Run(CancellationToken cancellationToken)
        {
            if (run is not null)
            {
                await run(cancellationToken);
                return;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                useRunToken ? cancellationToken : CancellationToken.None, _stop.Token);
            try
            {
                await Task.Delay(Timeout.Infinite, linked.Token);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _stop.Cancel();
            return ValueTask.CompletedTask;
        }
    }
}
