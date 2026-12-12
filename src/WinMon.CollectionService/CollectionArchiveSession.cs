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
        TimeProvider clock, CancellationToken token, Func<CancellationToken, ValueTask<bool>>? waitForTick = null)
    {
        using var writer = new FileStream(paths.WriterLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.Delete(paths.Health);
        var archive = await ResourceTrendArchive.LoadAsync(paths.Archive, token).ConfigureAwait(false);
        var recent = new CollectionRecentRecorder(paths.RecentHistory, clock);
        var sampler = createSamples();
        using var timer = waitForTick is null ? new PeriodicTimer(TimeSpan.FromSeconds(2)) : null;
        var recorder = new CollectionRecorder(archive, clock,
            snapshot => Task.Run(() => ResourceTrendArchive.SaveAsync(paths.Archive, snapshot, CompressionLevel.Fastest)),
            (sample, failed) => WriteHealth(paths.Health, sample, failed || recent.CheckpointFailed));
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
            finally { await recent.FlushAsync().ConfigureAwait(false); }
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
