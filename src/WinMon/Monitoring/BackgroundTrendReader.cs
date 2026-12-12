using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.Monitoring;

internal static class BackgroundTrendReader
{
    internal static bool Supported
    {
        get
        {
#if WINMON_STORE
            return false;
#else
            return true;
#endif
        }
    }

    internal static async Task ConfigureSourceAsync(Func<bool> available,
        Func<Task<BackgroundCollectionController.State>> readState, Func<bool> stillCurrent,
        Func<bool> archiveExists, Action<bool> configure)
    {
        if (!available()) return;
        var state = await readState();
        if (stillCurrent() && (state.Exists || archiveExists()))
            configure(state.Enabled);
    }

    internal static async Task RefreshAsync(Func<CancellationToken, Task<ResourceTrendArchive>> load,
        TimeProvider clock, Func<bool> stillCurrent, Action<ResourceTrendArchiveState?, string?> publish,
        CancellationToken token)
    {
        var result = await ReadAsync(load, clock, token);
        if (result is { } value && stillCurrent())
            publish(value.Snapshot, value.Notice);
    }

    private static async Task<(ResourceTrendArchiveState? Snapshot, string? Notice)?> ReadAsync(
        Func<CancellationToken, Task<ResourceTrendArchive>> load, TimeProvider clock, CancellationToken token)
    {
        try
        {
            var archive = await load(token).ConfigureAwait(false);
            var snapshot = archive.Snapshot(clock.GetUtcNow());
            var notice = snapshot.Buckets.Length == 0 ? null : Strings.Format(Strings.BackgroundCollectionSnapshot,
                archive.Snapshot().EndUtc.ToLocalTime().ToString("g"));
            return (snapshot, notice);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException)
        {
            Trace.TraceWarning("Background trend archive could not be read: {0}", error);
            return (null, Strings.ResourceTrendsLoadError);
        }
    }

    internal static bool IsCurrent(long request, long latest, bool recorderCurrent, Func<bool> machineSelected) =>
        request == latest && recorderCurrent && machineSelected();
}
