using System.Diagnostics;
using System.IO.Compression;
using MonCore.Monitoring;

namespace WinMon.CollectionService;

internal interface ICollectionSampleSource : IDisposable
{
    MonitorSample? Read();
}

internal static class CollectionArchiveSession
{
    internal readonly record struct Paths(string WriterLock, string Health, string Archive)
    {
        internal string RecentHistory => Path.Combine(Path.GetDirectoryName(Archive)!, "recent-history.bin");
    }

    internal static async Task RunAsync(Paths paths, Func<ICollectionSampleSource> createSamples,
        TimeProvider clock, CancellationToken token, Func<CancellationToken, ValueTask<bool>>? waitForTick = null,
        Func<string, CancellationToken, Task<CollectionTrafficRecorder>>? loadTraffic = null)
    {
        using var writer = new FileStream(paths.WriterLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.Delete(paths.Health);
        var archive = await LoadArchiveAsync(paths.Archive, token).ConfigureAwait(false);
        var recent = new CollectionRecentRecorder(paths.RecentHistory, clock);
        var traffic = loadTraffic is null
            ? null
            : await loadTraffic(Path.GetDirectoryName(paths.Archive)!, token).ConfigureAwait(false);
        var trafficRun = traffic?.RunAsync(token) ?? Task.CompletedTask;
        var sampler = createSamples();
        using var timer = waitForTick is null ? new PeriodicTimer(TimeSpan.FromSeconds(2)) : null;
        var recorder = new CollectionRecorder(archive, clock,
            snapshot => Task.Run(() => ResourceTrendArchive.SaveAsync(paths.Archive, snapshot, CompressionLevel.Fastest)),
            (sample, failed) => WriteHealth(paths.Health, sample,
                failed || recent.CheckpointFailed || traffic?.CheckpointFailed == true));
        try
        {
            await recorder.RunAsync(waitForTick ?? timer!.WaitForNextTickAsync, () =>
            {
                var sample = sampler.Read();
                if (sample is not null) recent.Record(sample);
                return sample;
            }, token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                sampler.Dispose();
                await recorder.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                try { await recent.FlushAsync().ConfigureAwait(false); }
                finally
                {
                    // The run ends with the session token; its own failures are retried, never thrown.
                    await trafficRun.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if (traffic is not null) await traffic.FlushAsync().ConfigureAwait(false);
                }
            }
        }
    }

    // A damaged archive is kept aside so collection restarts empty instead of failing on every service start.
    internal static async Task<ResourceTrendArchive> LoadArchiveAsync(string path, CancellationToken token)
    {
        try
        {
            return await ResourceTrendArchive.LoadAsync(path, token).ConfigureAwait(false);
        }
        catch (InvalidDataException error)
        {
            Trace.TraceWarning("Background collection archive is damaged and was set aside: {0}", error);
            File.Move(path, path + ".invalid-" + Guid.NewGuid().ToString("N"));
            return new ResourceTrendArchive();
        }
    }

    private static void WriteHealth(string path, DateTimeOffset sample, bool failed)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, FormattableString.Invariant($"{sample:O}|{failed}"));
            File.Move(temporary, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Background collection health is unavailable: {0}", error);
        }
    }
}
