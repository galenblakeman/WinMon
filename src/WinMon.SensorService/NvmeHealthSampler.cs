using System.Diagnostics;
using MonCore.Windows.Monitoring;
using Volume = MonCore.Windows.Monitoring.WindowsNvmeHealth.Volume;

namespace WinMon.SensorService;

/// <summary>Shares one outstanding storage refresh across collector lifetimes.</summary>
internal sealed class NvmeHealthSampler(
    Func<CancellationToken, IReadOnlyList<Volume>> discover,
    Func<IReadOnlyList<Volume>, CancellationToken, IReadOnlyList<HardwareSensorReading>> read)
{
    private static readonly long HealthInterval = 30 * Stopwatch.Frequency;
    private static readonly long MappingLifetime = 5 * Stopwatch.Frequency;
    private Task? _refresh;
    private Cache? _cache;

    // Called by the serialized collector. Its lifetime token doubles as the cache identity.
    internal Task RequestRefresh(CancellationToken lifetime)
    {
        if (_refresh is not { IsCompleted: false })
            _refresh = Task.Run(() => Refresh(lifetime));
        return _refresh;
    }

    internal IReadOnlyList<HardwareSensorReading> ReadCached(CancellationToken lifetime)
    {
        var current = Volatile.Read(ref _cache);
        return current is not null && current.Lifetime == lifetime &&
               Stopwatch.GetTimestamp() - current.MappedAt <= MappingLifetime
            ? current.Readings
            : [];
    }

    private void Refresh(CancellationToken lifetime)
    {
        try
        {
            lifetime.ThrowIfCancellationRequested();
            var previous = Volatile.Read(ref _cache);
            if (previous?.Lifetime != lifetime) previous = null;
            var mappedAt = Stopwatch.GetTimestamp();
            var volumes = discover(lifetime);
            lifetime.ThrowIfCancellationRequested();
            var unchanged = previous is not null && SameVolumes(previous.Volumes, volumes);
            var nextReadAt = unchanged ? previous!.NextReadAt : 0;
            var retained = previous is null ? [] :
                unchanged ? previous.Readings :
                KeepMatched(previous.Readings, previous.Volumes, volumes);
            // Drop changed letters before starting any potentially slow health-log query.
            Volatile.Write(ref _cache, new Cache(lifetime, volumes, retained, mappedAt, nextReadAt));

            if (volumes.Count == 0 || mappedAt < nextReadAt) return;
            var readings = read(volumes, lifetime);
            lifetime.ThrowIfCancellationRequested();
            var confirmedAt = Stopwatch.GetTimestamp();
            var confirmed = discover(lifetime);
            lifetime.ThrowIfCancellationRequested();
            var matched = KeepMatched(readings, volumes, confirmed);
            // If a letter changed during the native query, retry it on the next pass.
            Volatile.Write(ref _cache, new Cache(lifetime, confirmed, matched, confirmedAt,
                SameVolumes(volumes, confirmed) ? mappedAt + HealthInterval : 0));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _cache, null);
            Trace.TraceWarning("WinMon NVMe health refresh failed: {0}", exception);
        }
    }

    private static bool SameVolumes(IReadOnlyList<Volume> previous, IReadOnlyList<Volume> current)
    {
        return previous.Count == current.Count && previous.SequenceEqual(current);
    }

    private static IReadOnlyList<HardwareSensorReading> KeepMatched(IReadOnlyList<HardwareSensorReading> readings,
        IReadOnlyList<Volume> previous, IReadOnlyList<Volume> current)
    {
        var letters = previous.Intersect(current).Select(volume => volume.Letter).ToHashSet(StringComparer.Ordinal);
        return readings.Where(reading => reading.Target is { } letter && letters.Contains(letter)).ToArray();
    }

    private sealed record Cache(
        CancellationToken Lifetime,
        IReadOnlyList<Volume> Volumes,
        IReadOnlyList<HardwareSensorReading> Readings,
        long MappedAt,
        long NextReadAt);
}