using System.Diagnostics;

namespace WinMon.Monitoring;

internal static class SetupHelperLaunch
{
    internal static async Task<Process> StartAsync(ProcessStartInfo startInfo, string failureMessage,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var launch = Task.Run(() => Process.Start(startInfo) ?? throw new InvalidOperationException(failureMessage));
        return await AwaitAsync(launch, token).ConfigureAwait(false);
    }

    internal static async Task<Process> AwaitAsync(Task<Process> launch, CancellationToken token)
    {
        try
        {
            return await launch.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The Windows approval prompt can outlive our wait. The late helper finds no pipe.
            _ = DisposeLateResultAsync(launch);
            throw;
        }
    }

    private static async Task DisposeLateResultAsync(Task<Process> launch)
    {
        try
        {
            (await launch.ConfigureAwait(false)).Dispose();
        }
        catch (Exception error)
        {
            Trace.TraceInformation("Late WinMon setup launch ended: {0}", error.Message);
        }
    }
}