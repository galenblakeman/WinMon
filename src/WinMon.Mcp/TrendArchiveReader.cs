using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private string DesktopTrendsPath() => Path.Combine(diagnosisDataDirectory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon"),
        "resource-trends.json.gz");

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
            if (!merged.TryGetValue(machine.StartUtc, out var local))
            {
                merged.Add(machine.StartUtc, machine);
                continue;
            }
            var readings = local.Values.ToDictionary();
            foreach (var (metric, value) in machine.Values)
                if (readings.GetValueOrDefault(metric)?.Average is null && value.Average.HasValue)
                    readings[metric] = value;
            var probes = (local.NetworkProbes ?? []).ToDictionary(probe => probe.Target, StringComparer.OrdinalIgnoreCase);
            foreach (var probe in machine.NetworkProbes ?? []) probes.TryAdd(probe.Target, probe);
            merged[machine.StartUtc] = new(machine.StartUtc, readings)
            {
                NetworkProbes = probes.Count > 0 ? probes.Values.ToArray() : null
            };
        }
        return merged.Values.OrderBy(bucket => bucket.StartUtc).ToArray();
    }

    private static async Task<(ResourceTrendBucket[] Buckets, TrendArchiveSource Source)> Read(
        string path, string label, CancellationToken token)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return ([], new(label, "unavailable", null));
            var archive = await ResourceTrendArchive.LoadAsync(path, token);
            return (archive.Snapshot().Buckets, new(label, "read", new DateTimeOffset(File.GetLastWriteTimeUtc(path))));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ([], new(label, "missing", null));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       JsonException or ArgumentException or OverflowException)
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
