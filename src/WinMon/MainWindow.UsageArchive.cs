using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    internal UsageArchive? _usageArchive;
    internal RollingUsageArchive _rollingUsage = new();
    private bool _rollingUsageWritable = true;
    private MemoryGrowth _memoryGrowth = new();
    private bool _memoryGrowthWritable;
    private bool _memoryGrowthDue;
    private FileStream? _usageArchiveLock;
    private Task _usageArchiveWrite = Task.CompletedTask;
    private long? _lastUsageArchiveWrite;
    private long? _lastRollingUsageWrite;
    private bool _usageArchiveError;

    private async Task LoadUsageArchiveAsync()
    {
        if (_diagnosticMode) return;
        Lifetime.Token.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_preferenceStore.UsageArchivePath)!);
            _usageArchiveLock = new FileStream(_preferenceStore.UsageArchivePath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _usageArchiveError = true;
            _usageArchiveLock?.Dispose();
            _usageArchiveLock = null;
            Trace.TraceError("Usage archive could not be loaded; existing file preserved: {0}", ex);
            return;
        }

        try
        {
            _usageArchive = await UsageArchive.LoadAsync(_preferenceStore.UsageArchivePath, Lifetime.Token);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or JsonException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            _usageArchiveError = true;
            Trace.TraceError("Daily usage archive could not be loaded; existing file preserved: {0}", ex);
        }
        await LoadRollingUsageAsync();
        await LoadMemoryGrowthAsync();
    }

    private async Task LoadMemoryGrowthAsync()
    {
        try
        {
            _memoryGrowth = await MemoryGrowth.LoadAsync(_preferenceStore.MemoryGrowthPath, Lifetime.Token);
            _memoryGrowthWritable = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceError("Memory growth history could not be loaded; existing file preserved: {0}", ex);
        }
    }

    private async Task LoadRollingUsageAsync()
    {
        try
        {
            _rollingUsage = await RollingUsageArchive.LoadAsync(_preferenceStore.RollingUsageArchivePath, Lifetime.Token);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _rollingUsageWritable = false;
            Trace.TraceError("Rolling usage archive could not be loaded; existing file preserved: {0}", ex);
        }
    }

    private void RecordDailyUsage(MonitorSample? sample)
    {
        if (_diagnosticMode || sample is null) return;
        _memoryGrowthDue |= _memoryGrowth.Observe(sample);
        if (_usageArchiveLock is null) return;
        _usageArchive?.Add(sample);
        var now = UsageArchiveClock.GetTimestamp();
        if ((_lastUsageArchiveWrite is { } last &&
             UsageArchiveClock.GetElapsedTime(last, now) < TimeSpan.FromMinutes(1)) ||
            !_usageArchiveWrite.IsCompleted) return;
        CheckpointUsageArchive();
        _lastUsageArchiveWrite = now;
    }

    private void CheckpointUsageArchive()
    {
        if (_usageArchiveLock is null) return;
        if (_usageArchiveWrite.IsFaulted)
        {
            _usageArchiveError = true;
            Trace.TraceError("Usage archive checkpoint failed: {0}", _usageArchiveWrite.Exception);
        }

        var state = _usageArchive?.Export();
        var rolling = CaptureRollingUsage();
        var growth = CaptureMemoryGrowth();
        _usageArchiveWrite = Task.Run(() => SaveUsageCheckpointsAsync(state, rolling, growth));
    }

    private async Task SaveUsageArchiveAsync()
    {
        try
        {
            await QueueFinalUsageArchiveCheckpoint();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _usageArchiveError = true;
            Trace.TraceError("Usage archive save failed: {0}", ex);
        }
    }

    private Task QueueFinalUsageArchiveCheckpoint()
    {
        if (_usageArchiveLock is null) return Task.CompletedTask;
        var previous = _usageArchiveWrite;
        var state = _usageArchive?.Export();
        var rolling = CaptureRollingUsage(final: true);
        var growth = CaptureMemoryGrowth(final: true);
        _usageArchiveWrite = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Trace.TraceError("Usage archive checkpoint failed: {0}", ex);
            }

            await SaveUsageCheckpointsAsync(state, rolling, growth).ConfigureAwait(false);
        });
        return _usageArchiveWrite;
    }

    private RollingUsageArchive.State? CaptureRollingUsage(bool final = false)
    {
        _rollingUsage.Capture(Session.UsageHistory, DateTimeOffset.UtcNow);
        if (!_rollingUsageWritable) return null;
        var now = UsageArchiveClock.GetTimestamp();
        if (!final && _lastRollingUsageWrite is { } last &&
            UsageArchiveClock.GetElapsedTime(last, now) < TimeSpan.FromMinutes(5))
            return null;
        var state = _rollingUsage.Export();
        if (state.Minutes.Length == 0) return null;
        _lastRollingUsageWrite = now;
        return state;
    }

    private MemoryGrowth.State? CaptureMemoryGrowth(bool final = false)
    {
        if (!_memoryGrowthWritable || !final && !_memoryGrowthDue) return null;
        _memoryGrowthDue = false;
        return _memoryGrowth.Export();
    }

    private async Task SaveUsageCheckpointsAsync(UsageArchiveState? daily, RollingUsageArchive.State? rolling,
        MemoryGrowth.State? growth)
    {
        try
        {
            if (daily is not null)
                await UsageArchive.SaveAsync(_preferenceStore.UsageArchivePath, daily).ConfigureAwait(false);
        }
        finally
        {
            await SaveRollingUsageAsync(rolling).ConfigureAwait(false);
            await SaveMemoryGrowthAsync(growth).ConfigureAwait(false);
        }
    }

    private async Task SaveMemoryGrowthAsync(MemoryGrowth.State? growth)
    {
        if (growth is not { Processes.Length: > 0 }) return;
        try
        {
            await MemoryGrowth.SaveAsync(_preferenceStore.MemoryGrowthPath, growth).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Trace.TraceError("Memory growth history checkpoint failed: {0}", ex);
        }
    }

    private async Task SaveRollingUsageAsync(RollingUsageArchive.State? rolling)
    {
        if (rolling is not { Minutes.Length: > 0 }) return;
        try
        {
            await RollingUsageArchive.SaveAsync(_preferenceStore.RollingUsageArchivePath, rolling).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Trace.TraceError("Rolling usage archive checkpoint failed: {0}", ex);
        }
    }
}
