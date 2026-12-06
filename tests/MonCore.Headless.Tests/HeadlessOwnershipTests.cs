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

    private sealed class Traffic : IHeadlessTraffic
    {
        private readonly CancellationTokenSource _stop = new();
        public bool Disposed { get; private set; }
        public HeadlessTrafficSample Sample => new(Guid.Empty, null, "Active");

        public async Task Run(CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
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
