using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class IdleMemoryTests
{
    private sealed class Clock : TimeProvider, ITimer
    {
        private TimerCallback callback = null!;
        private long seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => seconds;
        public override ITimer CreateTimer(TimerCallback handler, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback = handler;
            return this;
        }

        public void FireAfter(int elapsed)
        {
            seconds += elapsed;
            callback(null);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private const long Large = 128L << 20;

    [TestCase(1024, Large, 0)]
    [TestCase(Large, 1024, 0)]
    [TestCase(32L << 20, Large, 0)]
    [TestCase(Large, (16L << 20) - 1, 0)]
    [TestCase(Large, 16L << 20, 1)]
    [TestCase(Large, Large, 1)]
    public void RequiresBothMemorySignalsAndFreshAllocations(long allocated, long committed, int expected)
    {
        var clock = new Clock();
        long bytes = 0;
        var count = 0;
        using var memory = new IdleMemory(clock, () => bytes, () => committed, () => count++);
        memory.Begin();
        bytes += allocated;
        memory.End();
        clock.FireAfter(30);
        Assert.That(count, Is.EqualTo(expected));
        memory.Begin();
        memory.End();
        clock.FireAfter(30);
        Assert.That(count, Is.EqualTo(expected));
    }

    [Test]
    public void OverlappingToolsAndQueuedCallbacksRespectLastCompletion()
    {
        var clock = new Clock();
        long bytes = 0;
        var count = 0;
        using var memory = new IdleMemory(clock, () => bytes, () => Large, () => count++);
        memory.Begin();
        bytes += Large;
        memory.End();
        memory.Begin();
        memory.Begin();
        memory.End();
        clock.FireAfter(45);
        Assert.That(count, Is.Zero);
        memory.End();
        clock.FireAfter(29);
        Assert.That(count, Is.Zero);
        clock.FireAfter(1);
        Assert.That(count, Is.EqualTo(1));
        memory.Begin();
        bytes += Large;
        memory.End();
        clock.FireAfter(30);
        Assert.That(count, Is.EqualTo(2));
        memory.Begin();
        bytes += Large;
        memory.End();
        memory.Dispose();
        clock.FireAfter(30);
        Assert.That(count, Is.EqualTo(2));
    }
}
