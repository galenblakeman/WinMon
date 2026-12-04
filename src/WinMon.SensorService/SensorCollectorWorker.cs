using System.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.SensorService;

/// <summary>
/// Owns exactly one native provider. Native calls run only in this worker; timeout marks failure but never
/// aborts or replaces a potentially live call.
/// </summary>
internal sealed class SensorCollectorWorker : IAsyncDisposable
{
    private const int MaximumCpuRefreshRetries = 2;
    private static readonly TimeSpan CpuRefreshRetryDelay = TimeSpan.FromMilliseconds(200);

    private static readonly PeripheralCategory[] PeripheralCategories =
        [PeripheralCategory.Motherboard, PeripheralCategory.Gpu];

    private readonly ISensorProvider _provider;
    private readonly TimeSpan _sampleInterval;
    private readonly TimeSpan _operationBudget;
    private readonly NvmeHealthSampler? _nvmeHealth;
    private readonly TimeProvider _operationClock;
    private readonly PeripheralCategory _disabledPeripherals;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _lifetime;
    private readonly object _snapshotLock = new();
    private Guid _generation = Guid.NewGuid();
    private readonly Task _run;
    private SensorCollectorSnapshot _snapshot;
    private IReadOnlyList<HardwareSensorReading>? _peripheralSensors;
    private IReadOnlyList<HardwareSensorReading> _publishedStorage = [];
    private int _disposeRequested;
    private int _resourcesDisposed;
    private int _cleanupFailed;
    private int _timedOut;
    private long _timedOutAt;
    private long _cleanupCompletedAt;
    private int _timedOutPeripheral;

    internal SensorCollectorWorker(ISensorProvider provider, TimeSpan sampleInterval, TimeSpan operationBudget,
        NvmeHealthSampler? nvmeHealth = null, TimeProvider? operationClock = null,
        PeripheralCategory disabledPeripherals = PeripheralCategory.None)
    {
        _provider = provider;
        _sampleInterval = sampleInterval;
        _operationBudget = operationBudget;
        _nvmeHealth = nvmeHealth;
        _operationClock = operationClock ?? TimeProvider.System;
        _disabledPeripherals = disabledPeripherals;
        _lifetime = _stop.Token;
        if (_sampleInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(sampleInterval));
        if (_operationBudget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(operationBudget));
        _snapshot = NewSnapshot(SensorCollectorQuality.Starting);
        _run = RunAsync();
    }

    internal SensorCollectorSnapshot Snapshot
    {
        get
        {
            if (_nvmeHealth is null) return Volatile.Read(ref _snapshot);
            lock (_snapshotLock)
            {
                var current = _snapshot;
                if (current.Quality is not (SensorCollectorQuality.Complete or SensorCollectorQuality.Partial))
                    return current;
                var storage = _nvmeHealth.ReadCached(_lifetime);
                if (ReferenceEquals(storage, _publishedStorage)) return current;

                var peripherals = _peripheralSensors ?? [];
                HardwareSensorReading[] sensors =
                [
                    .. peripherals, .. storage
                        .Where(reading => reading.LastReadAt <= current.UpdatedAt)
                        .Take(SensorSnapshotValidation.MaximumHardwareSensors - peripherals.Count)
                ];
                _publishedStorage = storage;
                if ((current.Sensors ?? []).SequenceEqual(sensors)) return current;
                var updated = current with
                {
                    Revision = current.Revision + 1, Sensors = sensors.Length == 0 ? null : sensors
                };
                Volatile.Write(ref _snapshot, updated);
                return updated;
            }
        }
    }

    internal bool IsCompleted => _run.IsCompleted;
    internal Task Completion => _run;
    internal PeripheralCategory TimedOutPeripheral => (PeripheralCategory)Volatile.Read(ref _timedOutPeripheral);
    internal bool CleanupFailed => Volatile.Read(ref _cleanupFailed) != 0;

    internal bool RequiresRestart(TimeSpan budget)
    {
        if (CleanupFailed) return true;
        var timedOutAt = Volatile.Read(ref _timedOutAt);
        var completedAt = Volatile.Read(ref _cleanupCompletedAt);
        return timedOutAt != 0 &&
               _operationClock.GetElapsedTime(timedOutAt,
                   completedAt == 0 ? _operationClock.GetTimestamp() : completedAt) > budget;
    }

    internal bool CleanupReturnedWithin(TimeSpan budget)
    {
        var timedOutAt = Volatile.Read(ref _timedOutAt);
        var completedAt = Volatile.Read(ref _cleanupCompletedAt);
        return timedOutAt != 0 && completedAt != 0 && _operationClock.GetElapsedTime(timedOutAt, completedAt) <= budget;
    }

    internal void RequestStop(bool invalidate = true)
    {
        lock (_snapshotLock)
        {
            var stopping = Interlocked.Exchange(ref _disposeRequested, 1) != 0;
            if (invalidate && _snapshot.Quality != SensorCollectorQuality.Failed &&
                (!stopping || _snapshot.Quality is SensorCollectorQuality.Complete or SensorCollectorQuality.Partial))
            {
                // Invalidate before cancellation callbacks can run; preserve a latched failure diagnosis.
                _generation = Guid.NewGuid();
                PublishLocked(SensorCollectorQuality.Idle, null, "stopping");
            }

            if (!stopping && _resourcesDisposed == 0) _stop.Cancel();
        }
    }

    internal void MarkRestartRequired()
    {
        lock (_snapshotLock)
        {
            if (_snapshot.Quality != SensorCollectorQuality.Failed)
                PublishLocked(SensorCollectorQuality.Failed, null, "native cleanup did not complete safely");
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await RunOperationAsync(_provider.OpenAsync, "open").ConfigureAwait(false);
            while (!_stop.IsCancellationRequested)
            {
                var (reading, packagePower) = await RunOperationAsync(ReadCpuAsync, "update")
                    .ConfigureAwait(false);
                if (_stop.IsCancellationRequested || Volatile.Read(ref _timedOut) != 0) break;
                var quality = reading?.Celsius is null || reading.LastReadAt == 0
                    ? SensorCollectorQuality.Partial
                    : SensorCollectorQuality.Complete;
                _ = _nvmeHealth?.RequestRefresh(_lifetime);
                Publish(quality, reading, reading?.AvailabilityReason, packagePower);

                PeripheralSensorPass peripherals = default;
                foreach (var category in PeripheralCategories)
                {
                    if (_stop.IsCancellationRequested || (_disabledPeripherals & category) != 0) continue;
                    var result = await RunOperationAsync(token => ReadPeripheralAsync(category, token),
                        category.ToString(), category).ConfigureAwait(false);
                    if (result.Fans is not { Count: > 0 } && result.Sensors is not { Count: > 0 }) continue;
                    var sensors = peripherals.Sensors;
                    if (result.Sensors is { Count: > 0 } next)
                        sensors = sensors is null
                            ? next
                            :
                            [
                                .. sensors,
                                .. next.Take(SensorSnapshotValidation.MaximumHardwareSensors - sensors.Count)
                            ];
                    peripherals = new(result.Fans ?? peripherals.Fans, sensors);
                    PublishPeripherals(peripherals);
                }

                await Task.Delay(_sampleInterval, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            if (Volatile.Read(ref _timedOut) == 0) Publish(SensorCollectorQuality.Idle, null, "stopped");
        }
        catch (Exception exception)
        {
            Publish(SensorCollectorQuality.Failed, null, FailureReason(exception));
        }
        finally
        {
            try
            {
                // The same worker is the only caller that may close native resources.
                await RunCloseAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _cleanupFailed, 1);
                Publish(SensorCollectorQuality.Failed, null, "close: " + FailureReason(exception));
            }
            finally
            {
                Volatile.Write(ref _cleanupCompletedAt, _operationClock.GetTimestamp());
            }
        }
    }

    private async Task<(SensorReading?, CpuPackagePowerReading?)> ReadCpuAsync(
        CancellationToken token)
    {
        var (temperature, packagePower) = await _provider.ReadCpuAsync(token).ConfigureAwait(false);
        for (var retry = 0;
             retry < MaximumCpuRefreshRetries &&
             temperature?.AvailabilityReason == SensorReading.NotRefreshed;
             retry++)
        {
            // Give transient hardware contention time to clear within the same update budget.
            await Task.Delay(CpuRefreshRetryDelay, _operationClock, token).ConfigureAwait(false);
            var next = await _provider.ReadCpuAsync(token).ConfigureAwait(false);
            temperature = next.Temperature;
            if (next.PackagePower is not null) packagePower = next.PackagePower;
        }

        return (temperature, packagePower);
    }

    private Task<PeripheralSensorPass> ReadPeripheralAsync(PeripheralCategory category, CancellationToken token)
    {
        try
        {
            return Task.FromResult(_provider.ReadPeripherals(category, token));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Trace.TraceWarning("WinMon {0} sensor acquisition failed: {1}", category, exception.Message);
            return Task.FromResult(default(PeripheralSensorPass));
        }
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> operation, string name)
    {
        var task = Task.Run(async () => await operation(_stop.Token).ConfigureAwait(false), CancellationToken.None);
        await AwaitOperationAsync(task, name).ConfigureAwait(false);
    }

    private async Task<T> RunOperationAsync<T>(Func<CancellationToken, Task<T>> operation, string name,
        PeripheralCategory category = PeripheralCategory.None)
    {
        var task = Task.Run(async () => await operation(_stop.Token).ConfigureAwait(false), CancellationToken.None);
        await AwaitOperationAsync(task, name, category).ConfigureAwait(false);
        return await task.ConfigureAwait(false);
    }

    private async Task RunCloseAsync()
    {
        var task = Task.Run(async () => await _provider.DisposeAsync().ConfigureAwait(false), CancellationToken.None);
        await AwaitOperationAsync(task, "close").ConfigureAwait(false);
    }

    private async Task AwaitOperationAsync(Task task, string name,
        PeripheralCategory category = PeripheralCategory.None)
    {
        if (await Task.WhenAny(task, Task.Delay(_operationBudget, _operationClock, CancellationToken.None))
                .ConfigureAwait(false) != task)
        {
            Interlocked.Exchange(ref _timedOut, 1);
            // Cleanup can time out too; recovery must remain anchored to the first timeout.
            Interlocked.CompareExchange(ref _timedOutAt, _operationClock.GetTimestamp(), 0);
            if (category == PeripheralCategory.None)
            {
                Publish(SensorCollectorQuality.Failed, null, name + " timed out");
            }
            else
            {
                Volatile.Write(ref _timedOutPeripheral, (int)category);
                Trace.TraceWarning("WinMon {0} sensor acquisition timed out.", name);
            }

            RequestStop(false);
            // A native call may still own handles. Do not start another worker until it returns.
        }

        await task.ConfigureAwait(false);
    }

    private void PublishPeripherals(PeripheralSensorPass peripherals)
    {
        lock (_snapshotLock)
        {
            if (_disposeRequested != 0 || _timedOut != 0) return;
            _peripheralSensors = peripherals.Sensors;
            _publishedStorage = [];
            var updated = _snapshot with
            {
                Revision = _snapshot.Revision + 1,
                UpdatedAt = Stopwatch.GetTimestamp(),
                Fans = peripherals.Fans is { Count: > 0 } ? peripherals.Fans : null,
                Sensors = peripherals.Sensors
            };
            Volatile.Write(ref _snapshot, updated);
        }
    }

    private void Publish(SensorCollectorQuality quality, SensorReading? reading, string? failure = null,
        CpuPackagePowerReading? packagePower = null)
    {
        lock (_snapshotLock)
        {
            if (quality is SensorCollectorQuality.Complete or SensorCollectorQuality.Partial &&
                (_stop.IsCancellationRequested || Volatile.Read(ref _disposeRequested) != 0 ||
                 Volatile.Read(ref _timedOut) != 0)) return;
            PublishLocked(quality, reading, failure, packagePower);
        }
    }

    private void PublishLocked(SensorCollectorQuality quality, SensorReading? reading, string? failure,
        CpuPackagePowerReading? packagePower = null)
    {
        var current = _snapshot;
        _peripheralSensors = null;
        _publishedStorage = [];
        Volatile.Write(ref _snapshot, new SensorCollectorSnapshot(_generation, current.Sequence + 1,
            Stopwatch.GetTimestamp(), Stopwatch.Frequency, quality, reading, failure)
        {
            CpuPackagePower = packagePower
        });
    }

    private SensorCollectorSnapshot NewSnapshot(SensorCollectorQuality quality)
    {
        return new SensorCollectorSnapshot(_generation, 0, Stopwatch.GetTimestamp(), Stopwatch.Frequency, quality);
    }

    private static string FailureReason(Exception exception)
    {
        return exception.GetType().Name + ": " + exception.Message[..Math.Min(exception.Message.Length, 160)];
    }

    public async ValueTask DisposeAsync()
    {
        RequestStop();
        await _run.ConfigureAwait(false);
        DisposeCompleted();
    }

    internal void DisposeCompleted()
    {
        if (!_run.IsCompleted) throw new InvalidOperationException("Native worker has not completed cleanup.");
        lock (_snapshotLock)
        {
            if (Interlocked.Exchange(ref _resourcesDisposed, 1) == 0) _stop.Dispose();
        }
    }
}