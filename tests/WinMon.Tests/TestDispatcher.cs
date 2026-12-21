using System.Diagnostics;
using System.Windows.Threading;
using NUnit.Framework;

namespace WinMon.Tests;

/// <summary>Waits on the test thread's dispatcher, pumping it meanwhile, and turns a hang into a failure.</summary>
internal static class TestDispatcher
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Start the action with the dispatcher as its context and pump until its task ends.</summary>
    /// <exception cref="TimeoutException">The task did not end within the timeout.</exception>
    internal static void Run(Func<Task> action, TimeSpan? timeout = null)
    {
        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var bounded = action().WaitAsync(timeout ?? DefaultTimeout);
            if (!bounded.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = bounded.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }

            bounded.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    internal static T Run<T>(Func<Task<T>> action, TimeSpan? timeout = null)
    {
        Task<T>? task = null;
        Func<Task> start = () => task = action();
        Run(start, timeout);
        return task!.Result;
    }

    /// <summary>Pump the dispatcher until the condition holds, failing the test if it does not in time.</summary>
    internal static void PumpUntil(Func<bool> ready, TimeSpan? timeout = null)
    {
        if (ready()) return;
        var limit = timeout ?? DefaultTimeout;
        var elapsed = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => frame.Continue = !ready() && elapsed.Elapsed < limit;
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        if (!ready()) Assert.Fail($"The condition did not hold within {limit.TotalSeconds:0.#} s.");
    }
}
