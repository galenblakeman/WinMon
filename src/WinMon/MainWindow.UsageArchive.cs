using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    private UsageArchive? _usageArchive;
    private RollingUsageArchive _rollingUsage = new();
    private bool _rollingUsageWritable = true;
    private FileStream? _usageArchiveLock;
    private Task _usageArchiveWrite = Task.CompletedTask;
    private long? _lastUsageArchiveWrite;
    private long? _lastRollingUsageWrite;
    private bool _usageArchiveError;

    private async Task LoadUsageArchiveAsync()
    {
        if (_diagnosticMode) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_preferenceStore.UsageArchivePath)!);
            _usageArchiveLock = new FileStream(_preferenceStore.UsageArchivePath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            _usageArchive = await UsageArchive.LoadAsync(_preferenceStore.UsageArchivePath, Lifetime.Token);
            await LoadRollingUsageAsync();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or JsonException or
                                       ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            _usageArchiveError = true;
            _usageArchiveLock?.Dispose();
            _usageArchiveLock = null;
            Trace.TraceError("Usage archive could not be loaded; existing file preserved: {0}", ex);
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
        if (_diagnosticMode || _usageArchive is null || sample is null) return;
        _usageArchive.Add(sample);
        var now = UsageArchiveClock.GetTimestamp();
        if ((_lastUsageArchiveWrite is { } last &&
             UsageArchiveClock.GetElapsedTime(last, now) < TimeSpan.FromMinutes(1)) ||
            !_usageArchiveWrite.IsCompleted) return;
        CheckpointUsageArchive();
        _lastUsageArchiveWrite = now;
    }

    private void CheckpointUsageArchive()
    {
        if (_usageArchive is null || _usageArchiveLock is null) return;
        if (_usageArchiveWrite.IsFaulted)
        {
            _usageArchiveError = true;
            Trace.TraceError("Usage archive checkpoint failed: {0}", _usageArchiveWrite.Exception);
        }

        var state = _usageArchive.Export();
        var rolling = CaptureRollingUsage();
        _usageArchiveWrite = Task.Run(() => SaveUsageCheckpointsAsync(state, rolling));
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
        if (_usageArchive is null || _usageArchiveLock is null) return Task.CompletedTask;
        var previous = _usageArchiveWrite;
        var state = _usageArchive.Export();
        var rolling = CaptureRollingUsage(final: true);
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

            await SaveUsageCheckpointsAsync(state, rolling).ConfigureAwait(false);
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

    private async Task SaveUsageCheckpointsAsync(UsageArchiveState daily, RollingUsageArchive.State? rolling)
    {
        await UsageArchive.SaveAsync(_preferenceStore.UsageArchivePath, daily).ConfigureAwait(false);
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
