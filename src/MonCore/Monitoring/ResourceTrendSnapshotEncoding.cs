using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>Weakly retains encoding only for privately created, immutable minute snapshots.</summary>
internal static class ResourceTrendSnapshotEncoding
{
    private sealed class Entry
    {
        internal bool Validated;
        internal byte[]? Json;
    }

    private static readonly ConditionalWeakTable<ResourceTrendBucket, Entry> Entries = new();

    internal static void RegisterImmutable(ResourceTrendBucket bucket) => Entries.Add(bucket, new Entry());

    internal static bool IsValidated(ResourceTrendBucket bucket) =>
        Entries.TryGetValue(bucket, out var entry) && Volatile.Read(ref entry.Validated);

    internal static void MarkValidated(ResourceTrendBucket bucket)
    {
        if (Entries.TryGetValue(bucket, out var entry)) Volatile.Write(ref entry.Validated, true);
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
