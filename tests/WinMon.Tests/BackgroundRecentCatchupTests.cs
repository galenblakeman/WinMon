using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class BackgroundRecentCatchupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static MonitorSample Sample(int seconds) => new(Now.AddSeconds(seconds), 25, [], 0)
        { ResourceOnly = true, IntervalSeconds = 2 };

    [Test]
    public async Task WaitsForTheCheckpointAndPublishesOnlyTheStartupTailOnce()
    {
        var checkpoint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        IReadOnlyList<MonitorSample>? published = null;
        var task = BackgroundRecentCatchup.RunAsync(Now.AddSeconds(-8), Now,
            _ => { reads++; return Task.FromResult<IReadOnlyList<MonitorSample>>([Sample(-10), Sample(-8), Sample(-6), Sample(-4), Sample(-2), Sample(0), Sample(2)]); },
            _ => checkpoint.Task, () => true, samples => published = samples, CancellationToken.None);
        Assert.That(reads, Is.Zero);
        checkpoint.SetResult();
        await task;
        Assert.Multiple(() =>
        {
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(published!.Select(s => (s.Timestamp - Now).TotalSeconds), Is.EqualTo(new[] { -6d, -4, -2, 0 }));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClosingDuringTheWaitOrReadDoesNotPublish(bool duringRead)
    {
        var current = true;
        await BackgroundRecentCatchup.RunAsync(Now.AddSeconds(-8), Now, _ =>
        {
            if (duringRead) current = false;
            else Assert.Fail("A closed window must not read the checkpoint.");
            return Task.FromResult<IReadOnlyList<MonitorSample>>([Sample(-2)]);
        }, _ => { if (!duringRead) current = false; return Task.CompletedTask; }, () => current,
            _ => Assert.Fail("A closed window must not receive catch-up history."), CancellationToken.None);
    }

    [Test]
    public async Task CancellationReadFailureAndAnUnchangedCheckpointLeaveHistoryAlone()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await BackgroundRecentCatchup.RunAsync(Now.AddSeconds(-8), Now,
            _ => throw new AssertionException("Canceled startup must not read."), token => Task.FromCanceled(token),
            () => true, _ => Assert.Fail("Canceled startup must not publish."), stop.Token);
        await BackgroundRecentCatchup.RunAsync(Now.AddSeconds(-8), Now,
            _ => Task.FromException<IReadOnlyList<MonitorSample>>(new IOException("checkpoint unavailable")),
            _ => Task.CompletedTask, () => true, _ => Assert.Fail("Read failure must not publish."), CancellationToken.None);
        await BackgroundRecentCatchup.RunAsync(Now.AddSeconds(-8), Now,
            _ => Task.FromResult<IReadOnlyList<MonitorSample>>([Sample(-10)]), _ => Task.CompletedTask, () => true,
            _ => Assert.Fail("An old checkpoint has no new tail to publish."), CancellationToken.None);
    }
}
