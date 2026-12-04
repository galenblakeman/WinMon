using NUnit.Framework;

namespace WinMon.Cli.Tests;

internal sealed class SamplingClock : TimeProvider
{
    private readonly TaskCompletionSource<SampleTimer> _scheduled =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new SampleTimer(callback, state, dueTime, period);
        if (!_scheduled.TrySetResult(timer))
            throw new InvalidOperationException("Expected a single sampling interval.");
        return timer;
    }

    internal async Task<int> CompleteSampleAsync(Task<int> command, Func<int> captureCount)
    {
        var first = await Task.WhenAny(_scheduled.Task, command).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(first, Is.SameAs(_scheduled.Task), "The command must schedule a measurement after the baseline.");
        var timer = await _scheduled.Task;
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(timer.DueTime, Is.EqualTo(TimeSpan.FromSeconds(1)));
                Assert.That(timer.Period, Is.EqualTo(Timeout.InfiniteTimeSpan));
                Assert.That(command.IsCompleted, Is.False);
                Assert.That(captureCount(), Is.EqualTo(1), "Only the baseline may be captured before the timer fires.");
            });
        }
        finally
        {
            timer.Fire();
        }

        return await command.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class SampleTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) : ITimer
    {
        private TimerCallback? _callback = callback;
        internal TimeSpan DueTime { get; } = dueTime;
        internal TimeSpan Period { get; } = period;

        internal void Fire()
        {
            Interlocked.Exchange(ref _callback, null)?.Invoke(state);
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