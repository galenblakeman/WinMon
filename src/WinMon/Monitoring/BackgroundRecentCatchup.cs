using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.Monitoring;

/// <summary>One startup catch-up after the service has checkpointed across desktop sampler warm-up.</summary>
internal static class BackgroundRecentCatchup
{
    internal static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    internal static async Task RunAsync(DateTimeOffset restoredThrough, DateTimeOffset liveFrom,
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>> read,
        Func<CancellationToken, Task> wait, Func<bool> current,
        Action<IReadOnlyList<MonitorSample>> publish, CancellationToken token)
    {
        if (liveFrom <= restoredThrough) return;
        try
        {
            await wait(token);
            token.ThrowIfCancellationRequested();
            if (!current()) return;
            var samples = await read(token);
            token.ThrowIfCancellationRequested();
            if (!current()) return;
            var tail = samples.Where(s => s.Timestamp > restoredThrough && s.Timestamp <= liveFrom).ToArray();
            if (tail.Length > 0) publish(tail);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            Trace.TraceWarning("Background startup history catch-up failed: {0}", error);
        }
    }
}
