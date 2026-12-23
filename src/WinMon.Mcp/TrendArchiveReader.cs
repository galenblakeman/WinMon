using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    // Without a local app data folder this is relative, which IsLocalDiagnosticPath refuses.
    private string DesktopDataFolder => diagnosisDataDirectory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon");

    private string DesktopTrendsPath() => Path.Combine(DesktopDataFolder, "resource-trends.json.gz");

    private string BackgroundTrendsPath() => Path.Combine(backgroundDataDirectory ?? BackgroundCollection.DataDirectory,
        "resource-trends.json.gz");

    private async Task<TrendArchiveRead> ReadTrendArchivesAsync(string? filePath, CancellationToken token)
    {
        if (filePath is not null)
        {
            var explicitArchive = await Read(filePath, "explicitArchive", token);
            return new(explicitArchive.Buckets, [explicitArchive.Source]);
        }
        var desktop = await Read(DesktopTrendsPath(), "desktopArchive", token);
        var background = await Read(BackgroundTrendsPath(), "backgroundCollection", token);
        var merged = MergeTrendBuckets(desktop.Buckets, background.Buckets);
        return new(merged, [desktop.Source, background.Source]);
    }

    // The sources may observe the same second. Use one observation per metric and minute rather than adding their coverage.
    internal static ResourceTrendBucket[] MergeTrendBuckets(ResourceTrendBucket[] desktop, ResourceTrendBucket[] background)
    {
        var merged = desktop.ToDictionary(bucket => bucket.StartUtc);
        foreach (var machine in background)
        {
            merged[machine.StartUtc] = merged.TryGetValue(machine.StartUtc, out var local)
                ? FillMissingReadings(local, machine)
                : machine;
        }
        return merged.Values.OrderBy(bucket => bucket.StartUtc).ToArray();
    }

    private static ResourceTrendBucket FillMissingReadings(ResourceTrendBucket local, ResourceTrendBucket machine)
    {
        if (machine.NetworkProbes is not { Length: > 0 } &&
            !machine.Values.Any(pair => pair.Value.Average.HasValue &&
                local.Values.GetValueOrDefault(pair.Key)?.Average is null)) return local;
        var readings = local.Values.ToDictionary();
        foreach (var (metric, value) in machine.Values)
            if (readings.GetValueOrDefault(metric)?.Average is null && value.Average.HasValue)
                readings[metric] = value;
        var probes = (local.NetworkProbes ?? []).ToDictionary(probe => probe.Target, StringComparer.OrdinalIgnoreCase);
        foreach (var probe in machine.NetworkProbes ?? []) probes.TryAdd(probe.Target, probe);
        return new(machine.StartUtc, readings)
        {
            NetworkProbes = probes.Count > 0 ? probes.Values.ToArray() : null
        };
    }

    // Paging a week reads the same unchanged archive dozens of times; reuse it until the file changes.
    // The trend slot serializes access. Keep only weak hints so idle servers don't pin weekly data.
    private readonly Dictionary<string, (DateTime WriteUtc, long Length, WeakReference<ResourceTrendBucket[]> Buckets)>
        _loadedArchives = new(StringComparer.OrdinalIgnoreCase);

    private async Task<(ResourceTrendBucket[] Buckets, TrendArchiveSource Source)> Read(
        string path, string label, CancellationToken token)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return ([], new(label, "unavailable", null));
            var file = new FileInfo(path);
            var (written, length) = (file.LastWriteTimeUtc, file.Length);
            var source = new TrendArchiveSource(label, "read", new DateTimeOffset(written));
            if (_loadedArchives.TryGetValue(file.FullName, out var loaded) && loaded.WriteUtc == written &&
                loaded.Length == length && loaded.Buckets.TryGetTarget(out var cached)) return (cached, source);
            var buckets = await ResourceTrendArchive.ReadBucketsAsync(path, token);
            if (_loadedArchives.Count >= 8) _loadedArchives.Clear();
            _loadedArchives[file.FullName] = (written, length, new(buckets));
            return (buckets, source);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ([], new(label, "missing", null));
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return ([], new(label, "unavailable", null));
        }
    }
}

internal sealed record TrendArchiveSource(string Source, string Status, DateTimeOffset? LastWriteUtc);

internal sealed record TrendArchiveRead(ResourceTrendBucket[] Buckets, TrendArchiveSource[] Sources)
{
    public string Status(bool observed) => observed
        ? Sources.Any(source => source.Status == "unavailable") ? "partial" : "ok"
        : Sources.Any(source => source.Status == "unavailable") ? "unavailable" : "notObserved";
}
