using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Owns a bounded report's collector, ordered drains, optional traffic and cancellation.</summary>
public static class HeadlessReportRunner
{
    public static async Task<HeadlessTrafficSample?> RunAsync(Func<IFrameSource> createSource,
        ProcessIdentityPolicy identityPolicy, int historyLength, TimeSpan? duration,
        Func<MonitorSession, MonitorSample, bool> observe, CancellationToken token,
        Func<IHeadlessTraffic>? createTraffic = null, bool includeDiskTemperatures = false,
        TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(createSource);
        ArgumentNullException.ThrowIfNull(identityPolicy);
        ArgumentNullException.ThrowIfNull(observe);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        if (duration is { } deadline) timeout.CancelAfter(deadline);
        await using var traffic = createTraffic?.Invoke();
        var callbacks = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        var session = new MonitorSession(createSource, () =>
        {
            var sample = traffic?.Sample;
            return new SamplingOptions
            {
                ProcessNetwork = sample?.Snapshot,
                ProcessNetworkSessionId = sample?.SessionId ?? Guid.Empty,
                IncludeDiskTemperatures = includeDiskTemperatures
            };
        }, callback => callbacks.Writer.TryWrite(callback), interval, identityPolicy);
        session.History.Resize(historyLength);
        Exception? failure = null;
        var finished = false;
        session.LiveSampleRecorded += sample =>
        {
            if (finished) return;
            // MonitorSession isolates subscriber exceptions; return report failures to the caller.
            try
            {
                finished = observe(session, sample);
            }
            catch (Exception ex)
            {
                failure = ex;
                finished = true;
            }
        };
        var trafficTask = traffic is null ? Task.CompletedTask : ObserveWorkerAsync(traffic.Run(stop.Token),
            callbacks.Writer, stop.Token);
        var sampling = ObserveWorkerAsync(session.Run(stop.Token), callbacks.Writer, stop.Token);
        try
        {
            while (!finished && await callbacks.Reader.WaitToReadAsync(timeout.Token))
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (callbacks.Reader.TryRead(out var callback)) callback();
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
        }
        finally
        {
            session.Close();
            try
            {
                await stop.CancelAsync();
            }
            finally
            {
                await Task.WhenAll(sampling, trafficTask);
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
        token.ThrowIfCancellationRequested();
        return traffic?.Sample;
    }

    private static async Task ObserveWorkerAsync(Task worker, ChannelWriter<Action> callbacks, CancellationToken stop)
    {
        try
        {
            await worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (worker.IsCanceled && stop.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // End the drain even when the report has no deadline and no new samples arrive.
            callbacks.TryComplete(exception);
            throw;
        }
    }
}
