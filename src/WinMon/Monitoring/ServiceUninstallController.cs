using System.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

// Exit bits let the uninstaller identify remaining components without reading a user-writable result file.
internal static class ServiceUninstallController
{
    internal static async Task<int> RunAsync(bool deleteHistory, CancellationToken token = default,
        ServiceUninstallHost? host = null)
    {
        host ??= new ServiceUninstallHost();
        var failures = 0;
        await host.RunBatch(async () =>
        {
            foreach (var (service, bit) in new[] { ("network", 1), ("sensor", 2), ("collection", 4) })
            {
                try
                {
                    var clear = service == "collection" && deleteHistory;
                    if (!host.IsPresent(service) && !(clear && host.HistoryExists())) continue;
                    token.ThrowIfCancellationRequested();
                    var operation = service == "collection"
                        ? clear ? "uninstall-and-clear" : "uninstall"
                        : "remove";
                    await host.Remove(service, operation, token);
                }
                catch (Exception error)
                {
                    failures |= bit;
                    Trace.TraceWarning("Uninstall.ServiceCleanupFailed service={0}: {1}", service, error);
                }
            }
        });
        return failures;
    }
}

internal sealed class ServiceUninstallHost
{
    internal Func<string, bool> IsPresent { get; init; } = service =>
        ProtectedServiceEndpointsPresence.IsPresent(ServiceSetupBatchWire.Describe(service).Endpoint);
    internal Func<bool> HistoryExists { get; init; } = () => Directory.Exists(BackgroundCollection.DataDirectory);
    internal Func<Func<Task>, Task> RunBatch { get; init; } = action => ServiceSetupBatch.RunAsync(action);
    internal Func<string, string, CancellationToken, Task> Remove { get; init; } = (service, operation, token) =>
        service == "sensor"
            ? new SensorSetupBroker().RunAsync(operation, static _ => Task.CompletedTask, token)
            : new NetworkSetupBroker(collection: service == "collection")
                .RunAsync(operation, static _ => Task.CompletedTask, token);
}
