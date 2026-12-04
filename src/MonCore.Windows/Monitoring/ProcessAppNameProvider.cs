using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Caches executable metadata and refreshes it when the sampler finds a new process lifetime.</summary>
internal sealed class ProcessAppNameProvider
{
    private const int Capacity = 1024;
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string>? _activePaths;

    private readonly Func<string, (string Description, string Product, string Publisher, string FileVersion, string
        ProductVersion)> _read;

    private readonly TimeProvider _clock;

    private readonly record struct Entry(
        (string Description, string Product, string Publisher, string FileVersion, string ProductVersion) Names,
        long? FailedAt = null,
        bool Invalid = false);

    public ProcessAppNameProvider(
        Func<string, (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)>?
            read = null, TimeProvider? clock = null)
    {
        _read = read ?? Read;
        _clock = clock ?? TimeProvider.System;
    }

    public (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)
        Get(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ("", "", "", "", "");
        var exists = _cache.TryGetValue(path, out var entry);
        if (exists && !entry.Invalid &&
            (entry.FailedAt is not { } failedAt || _clock.GetElapsedTime(failedAt) < RetryInterval))
            return entry.Names;
        try
        {
            entry = new Entry(_read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                                       or ArgumentException or SecurityException)
        {
            // An inaccessible or removed executable must not interrupt process sampling.
            entry = new Entry(("", "", "", "", ""), _clock.GetTimestamp());
        }

        _cache[path] = entry;
        return entry.Names;
    }

    internal void PruneInactivePaths(IReadOnlyList<ProcessCpuTimes> processes)
    {
        if (_cache.Count <= Capacity) return;

        var activePaths = _activePaths ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var process in processes)
            if (!string.IsNullOrEmpty(process.ImagePath))
                activePaths.Add(process.ImagePath);

        // Active paths can exceed the cache's usual limit. Evicting them in scan order causes a miss
        // on every path in the next sample. The native snapshot already caps the active process count.
        foreach (var path in _cache.Keys)
            if (!activePaths.Contains(path))
                _cache.Remove(path);
        activePaths.Clear();
    }

    internal void Invalidate(string? path)
    {
        if (!string.IsNullOrEmpty(path) && _cache.TryGetValue(path, out var entry))
            _cache[path] = entry with { Invalid = true };
    }

    private static (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)
        Read(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return (info.FileDescription?.Trim() ?? "", info.ProductName?.Trim() ?? "", info.CompanyName?.Trim() ?? "",
            info.FileVersion?.Trim() ?? "", info.ProductVersion?.Trim() ?? "");
    }
}