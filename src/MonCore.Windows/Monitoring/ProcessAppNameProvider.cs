using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Caches executable metadata and refreshes it when the sampler finds a new process lifetime.</summary>
internal sealed class ProcessAppNameProvider : IDisposable
{
    private const int Capacity = 1024;
    private const int BatchSize = 256;
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static int _workerActive;
    private static readonly Entry Empty = new(("", "", "", "", ""), Revision: 0, NeedsRead: true);

    private readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _requests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<Action, bool> _schedule;
    private List<Result>? _completed;
    private bool _pending;
    private volatile bool _disposed;
    private long _revision;

    private HashSet<string>? _activePaths;

    private readonly Func<string, (string Description, string Product, string Publisher, string FileVersion, string
        ProductVersion)> _read;

    private readonly TimeProvider _clock;

    private readonly record struct Entry(
        (string Description, string Product, string Publisher, string FileVersion, string ProductVersion) Names,
        long Revision,
        long? FailedAt = null,
        bool NeedsRead = false);

    private readonly record struct Result(string Path, Entry Entry);

    public ProcessAppNameProvider(
        Func<string, (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)>?
            read = null, TimeProvider? clock = null, Func<Action, bool>? schedule = null)
    {
        _read = read ?? Read;
        _clock = clock ?? TimeProvider.System;
        _schedule = schedule ?? TrySchedule;
    }

    internal void BeginSample()
    {
        if (!_pending || Interlocked.Exchange(ref _completed, null) is not { } results) return;
        _pending = false;
        foreach (var result in results)
            if (_cache.TryGetValue(result.Path, out var entry) && entry.Revision == result.Entry.Revision)
                _cache[result.Path] = result.Entry;
    }

    public (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)
        Get(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Empty.Names;
        if (!_cache.TryGetValue(path, out var entry)) entry = Empty;
        if ((entry.NeedsRead || entry.FailedAt is { } failedAt && _clock.GetElapsedTime(failedAt) >= RetryInterval) &&
            !_pending && _requests.Count < BatchSize)
        {
            // Keep a unique revision even if this path is evicted and requested again.
            if (entry.Revision == 0) _cache[path] = entry = entry with { Revision = ++_revision };
            _requests[path] = entry.Revision;
        }

        return entry.Names;
    }

    internal void EndSample()
    {
        if (_requests.Count > 0) _pending = ScheduleBatch();
    }

    private bool ScheduleBatch()
    {
        var requests = _requests.ToArray();
        _requests.Clear();
        return _schedule(() => Collect(requests));
    }

    private void Collect(KeyValuePair<string, long>[] requests)
    {
        var results = new List<Result>(requests.Length);
        foreach (var (path, revision) in requests)
        {
            if (_disposed) break;
            Entry entry;
            try
            {
                entry = new Entry(_read(path), revision);
            }
            catch (Exception ex)
            {
                if (ex is not (IOException or UnauthorizedAccessException or Win32Exception or ArgumentException
                    or SecurityException))
                    Trace.TraceWarning("Executable metadata read failed: {0}", ex);
                entry = new Entry(Empty.Names, revision, _clock.GetTimestamp());
            }

            results.Add(new Result(path, entry));
        }

        Volatile.Write(ref _completed, results);
    }

    private static bool TrySchedule(Action work)
    {
        // A blocked filesystem read may outlive its sampler. Across restarts, keep just one worker.
        if (Interlocked.CompareExchange(ref _workerActive, 1, 0) != 0) return false;
        try
        {
            _ = Task.Run(() =>
            {
                try { work(); }
                finally { Volatile.Write(ref _workerActive, 0); }
            });
        }
        catch
        {
            Volatile.Write(ref _workerActive, 0);
            throw;
        }

        return true;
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
        if (string.IsNullOrEmpty(path) || !_cache.ContainsKey(path)) return;
        _cache[path] = Empty with { Revision = ++_revision };
        _requests.Remove(path);
    }

    public void Dispose() => _disposed = true;

    private static (string Description, string Product, string Publisher, string FileVersion, string ProductVersion)
        Read(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return (info.FileDescription?.Trim() ?? "", info.ProductName?.Trim() ?? "", info.CompanyName?.Trim() ?? "",
            info.FileVersion?.Trim() ?? "", info.ProductVersion?.Trim() ?? "");
    }
}
