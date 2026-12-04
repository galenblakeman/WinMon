using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class ReportSampling
{
    internal static async Task<NetworkTrafficState> Run(Func<IFrameSource> source, bool network, int historyLength,
        TimeSpan? duration, Func<MonitorSession, MonitorSample, bool> observe, CancellationToken token,
        bool diskTemperatures = false)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        if (duration is { } deadline) timeout.CancelAfter(deadline);
        await using var traffic = network ? new NetworkTrafficClient() : null;
        var trafficTask = traffic?.Run(stop.Token) ?? Task.CompletedTask;
        var callbacks = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        var session = new MonitorSession(source, () =>
        {
            var sample = traffic?.Sample;
            return new SamplingOptions
            {
                ProcessNetwork = sample?.Snapshot,
                ProcessNetworkSessionId = sample?.SessionId ?? Guid.Empty,
                IncludeDiskTemperatures = diskTemperatures
            };
        }, callback => callbacks.Writer.TryWrite(callback));
        session.History.Resize(historyLength);
        Exception? failure = null;
        var finished = false;
        session.LiveSampleRecorded += sample =>
        {
            if (finished) return;
            // The session isolates subscriber exceptions from sampling. Propagate report failures on our own loop.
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
        var sampling = session.Run(stop.Token);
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
            await stop.CancelAsync();
            await Task.WhenAll(sampling, trafficTask);
        }

        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
        token.ThrowIfCancellationRequested();
        return traffic?.Sample.State ?? NetworkTrafficState.NotStarted;
    }
}