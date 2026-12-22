using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>Weakly retains encoding only for privately created, immutable minute snapshots.</summary>
internal static class ResourceTrendSnapshotEncoding
{
    private sealed class Entry(long minute)
    {
        internal readonly long Minute = minute;
        internal bool Validated;
        internal byte[]? Json;
    }

    private static readonly ConditionalWeakTable<ResourceTrendBucket, Entry> Entries = new();

    // A minute with network probes is published as a copy that shares these values, so validation carries over.
    private static readonly ConditionalWeakTable<IReadOnlyDictionary<ResourceTrendMetric, ResourceTrendValue>, Entry>
        ValueEntries = new();

    internal static void RegisterImmutable(ResourceTrendBucket bucket)
    {
        var entry = new Entry(bucket.StartUtc.UtcTicks);
        Entries.Add(bucket, entry);
        ValueEntries.Add(bucket.Values, entry);
    }

    internal static bool AreValuesValidated(ResourceTrendBucket bucket) =>
        ValueEntries.TryGetValue(bucket.Values, out var entry) && entry.Minute == bucket.StartUtc.UtcTicks &&
        Volatile.Read(ref entry.Validated);

    internal static bool IsValidated(ResourceTrendBucket bucket) =>
        Entries.TryGetValue(bucket, out var entry) && Volatile.Read(ref entry.Validated);

    internal static void MarkValidated(ResourceTrendBucket bucket)
    {
        if ((Entries.TryGetValue(bucket, out var entry) || ValueEntries.TryGetValue(bucket.Values, out entry)) &&
            entry.Minute == bucket.StartUtc.UtcTicks)
            Volatile.Write(ref entry.Validated, true);
    }

    internal static byte[]? Encode(ResourceTrendBucket bucket)
    {
        if (!Entries.TryGetValue(bucket, out var entry) || !Volatile.Read(ref entry.Validated)) return null;
        var json = Volatile.Read(ref entry.Json);
        if (json is not null) return json;
        json = JsonSerializer.SerializeToUtf8Bytes(bucket, ResourceTrendJson.Default.ResourceTrendBucket);
        return Interlocked.CompareExchange(ref entry.Json, json, null) ?? json;
    }
}
