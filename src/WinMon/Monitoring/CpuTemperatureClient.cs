using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Preferences;

namespace WinMon.Monitoring;

/// <summary>Owns optional CPU-sensor service polling; capture reads only its cached validated observation.</summary>
internal sealed class CpuTemperatureClient : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<ISensorTemperatureConnection>> _connect;
    private readonly Func<string, Func<CancellationToken, Task>, CancellationToken, Task> _setup;
    private readonly Func<bool> _canSetup;
    private readonly Func<bool> _outdated;
    private readonly bool _supported;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<WindowsGpuDevice[]> _discoverGpuDevices;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pollCancellation;
    private Task? _poll;
    private ISensorTemperatureConnection? _connection;
    private PublishedTemperature? _published;
    private bool _enabled;
    private long _lastSequence;
    private Guid _generation;
    private WindowsGpuDevice[] _gpuDevices = [];
    private long _nextGpuDiscovery;
    private readonly Queue<Guid> _retiredGenerations = new();
    private readonly HashSet<Guid> _retiredGenerationSet = [];

    internal CpuTemperatureClient() : this(async token => await SensorServiceClient.ConnectAsync(token)
            .ConfigureAwait(false), NetworkSetupBroker.Sensor.RunAsync,
        () => SensorSetupBroker.IsAvailable, SensorSetupBroker.Supported,
        outdated: () => SensorSetupBroker.ServiceOutdated)
    {
    }

    internal CpuTemperatureClient(Func<CancellationToken, Task<ISensorTemperatureConnection>> connect,
        Func<string, Func<CancellationToken, Task>, CancellationToken, Task> setup, Func<bool> canSetup,
        bool supported = true, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<bool>? outdated = null,
        Func<WindowsGpuDevice[]>? discoverGpuDevices = null)
    {
        _connect = connect;
        _setup = setup;
        _canSetup = canSetup;
        _outdated = outdated ?? (() => false);
        _supported = supported;
        _delay = delay ?? Task.Delay;
        _discoverGpuDevices = discoverGpuDevices ?? WindowsGpuDevices.Discover;
        State = supported ? SensorMonitoringState.Disabled : SensorMonitoringState.StoreUnavailable;
    }

    internal SensorMonitoringState State { get; private set; }

    /// <summary>Enabling now would replace an older installed service with this app's version.</summary>
    internal bool ServiceUpdateAvailable => _supported && _canSetup() && _outdated();

    /// <summary>Fresh validated reading for the sampler, or null when disabled, stale, incomplete, or replaced.</summary>
    internal CpuTemperatureReading? Reading => _enabled
        ? SensorSnapshotValidation.TryGetReading(Volatile.Read(ref _published)?.Snapshot, Stopwatch.GetTimestamp())
        : null;

    internal IReadOnlyList<HardwareFanReading> Fans => _enabled
        ? SensorSnapshotValidation.GetFreshFans(Volatile.Read(ref _published)?.Snapshot, Stopwatch.GetTimestamp())
        : [];

    internal double? GetDisplayFanRpm(FanChannelPreference? choice, long now)
    {
        var published = _enabled ? Volatile.Read(ref _published) : null;
        return published is null ? null :
            SensorDisplayHold.FanRpm(published.Snapshot, published.PreviousFanSamples, choice, now);
    }

    internal double? PackageWatts => _enabled
        ? SensorSnapshotValidation.GetFreshCpuPackageWatts(Volatile.Read(ref _published)?.Snapshot,
            Stopwatch.GetTimestamp())
        : null;

    internal IReadOnlyList<HardwareSensorReading> HardwareSensors => _enabled
        ? SensorSnapshotValidation.GetFreshHardwareSensors(Volatile.Read(ref _published)?.Snapshot,
            Stopwatch.GetTimestamp())
        : [];

    internal string? GetGpuHardwareId(string adapterId)
    {
        return Volatile.Read(ref _gpuDevices)
            .FirstOrDefault(device => string.Equals(device.Adapter, adapterId, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    internal CpuTemperatureReading? GetDisplayReading(long now)
    {
        return GetReadings(now).Display;
    }

    internal (CpuTemperatureReading? Fresh, CpuTemperatureReading? Display) GetReadings(long now)
    {
        var published = _enabled ? Volatile.Read(ref _published) : null;
        if (SensorSnapshotValidation.TryGetReading(published?.Snapshot, now) is { } fresh)
            return (fresh, fresh);
        if (published?.LastGood is not { } last || last.ReadAt > now) return default;

        return (null, SensorDisplayHold.WithinHold(last.ReadAt, now) ? last.Reading : null);
    }

    internal event Action<SensorMonitoringState>? StateChanged;

    internal Task<SensorMonitoringChangeResult> RestoreAsync(bool enabled, CancellationToken token)
    {
        return ChangeAsync(enabled, false, token);
    }

    internal Task<SensorMonitoringChangeResult> ChangeAsync(bool enabled, CancellationToken token)
    {
        return ChangeAsync(enabled, true, token);
    }

    private async Task<SensorMonitoringChangeResult> ChangeAsync(bool enabled, bool allowSetup, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result(false, SensorMonitoringState.Cancelled);
        }

        var previouslyEnabled = _enabled;
        var applied = false;
        try
        {
            if (!_supported) return Result(false, SensorMonitoringState.StoreUnavailable);
            await DisconnectAsync().ConfigureAwait(false);
            if (!enabled)
            {
                _enabled = false;
                applied = true;
                return Result(true, SensorMonitoringState.Disabled);
            }

            _enabled = true;
            SetState(SensorMonitoringState.Enabling);
            try
            {
                // A compatible older service would otherwise be reused and miss readings added since it was installed.
                if (allowSetup && ServiceUpdateAvailable)
                    await _setup("install", OpenReadyAsync, linked.Token).ConfigureAwait(false);
                else
                    try
                    {
                        await OpenAsync(linked.Token, allowSetup).ConfigureAwait(false);
                    }
                    catch (SensorServiceProtocolMismatchException) when (!allowSetup || !_canSetup())
                    {
                        return Result(false, SensorMonitoringState.UpdateRequired);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException ||
                                                      !linked.IsCancellationRequested)
                    {
                        if (!allowSetup)
                        {
                            StartPolling();
                            return Result(false, SensorMonitoringState.Unavailable);
                        }

                        if (!_canSetup()) return Result(false, SensorMonitoringState.SetupUnavailable);
                        await _setup("install", OpenReadyAsync, linked.Token).ConfigureAwait(false);
                    }

                StartPolling();
                applied = true;
                return new SensorMonitoringChangeResult(true, State);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                await DisconnectAsync().ConfigureAwait(false);
                return Result(false, SensorMonitoringState.Cancelled);
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                await DisconnectAsync().ConfigureAwait(false);
                return Result(false, SensorMonitoringState.Cancelled);
            }
            catch (NetworkSetupFailedException exception) when (exception.Phase is "pawnio" or "pawnio-pending")
            {
                Trace.TraceWarning("WinMon PawnIO setup returned {0}.", exception.ErrorCode);
                await DisconnectAsync().ConfigureAwait(false);
                var state = (exception.Phase, exception.ErrorCode) switch
                {
                    ("pawnio-pending", _) => SensorMonitoringState.PawnIoSetupPending,
                    (_, 3010) => SensorMonitoringState.RestartRequired,
                    _ => SensorMonitoringState.PawnIoSetupFailed
                };
                return Result(false, state);
            }
            catch (Exception exception)
            {
                Trace.TraceError("WinMon CPU temperature monitoring could not be enabled: {0}", exception);
                await DisconnectAsync().ConfigureAwait(false);
                return Result(false, SensorMonitoringState.Failed);
            }
        }
        finally
        {
            if (!applied && allowSetup) RestorePollingAfterFailedChange(previouslyEnabled);
            _gate.Release();
        }
    }

    private void RestorePollingAfterFailedChange(bool previouslyEnabled)
    {
        _enabled = previouslyEnabled;
        if (_enabled && !_lifetime.IsCancellationRequested && _poll is null && _connection is null &&
            State != SensorMonitoringState.UpdateRequired)
            StartPolling();
    }

    internal async Task<SensorMonitoringChangeResult> RemoveAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result(false, SensorMonitoringState.Cancelled);
        }

        try
        {
            if (!_supported) return Result(false, SensorMonitoringState.StoreUnavailable);
            if (!_canSetup()) return Result(false, SensorMonitoringState.SetupUnavailable);
            await DisconnectAsync().ConfigureAwait(false);
            try
            {
                SetState(SensorMonitoringState.Enabling);
                await _setup("remove", _ => Task.CompletedTask, linked.Token).ConfigureAwait(false);
                _enabled = false;
                return Result(true, SensorMonitoringState.Disabled);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return Result(false, SensorMonitoringState.Cancelled);
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                return Result(false, SensorMonitoringState.Cancelled);
            }
            catch (Exception exception)
            {
                Trace.TraceError("WinMon CPU sensor service removal failed: {0}", exception);
                return Result(false, SensorMonitoringState.Failed);
            }
        }
        finally
        {
            // A declined/failed removal does not disable the saved monitoring choice.
            // Resume ordinary reconnects without another setup prompt once rollback can finish.
            if (_enabled && !_lifetime.IsCancellationRequested && _poll is null && _connection is null)
                StartPolling();
            _gate.Release();
        }
    }

    private Task OpenReadyAsync(CancellationToken token)
    {
        return OpenAsync(token, true);
    }

    private async Task OpenAsync(CancellationToken token, bool requireReady = false)
    {
        var connection = await _connect(token).ConfigureAwait(false);
        try
        {
            await connection.SubscribeAsync(token).ConfigureAwait(false);
            var snapshot = requireReady
                ? await WaitForFirstPassAsync(connection, token).ConfigureAwait(false)
                : await connection.SnapshotAsync(token).ConfigureAwait(false);
            var published = Publish(snapshot);
            if (published) await RefreshGpuDevicesAsync(snapshot, token).ConfigureAwait(false);
            _connection = connection;
            if (published) SetState(StateFor(snapshot));
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<SensorSnapshot> WaitForFirstPassAsync(ISensorTemperatureConnection connection,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Native open and the first update each have a ten-second watchdog.
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            while (true)
            {
                var snapshot = await connection.SnapshotAsync(timeout.Token).ConfigureAwait(false);
                SensorSnapshotValidation.Validate(snapshot);
                if (snapshot.Quality is SensorServiceQuality.Complete or SensorServiceQuality.Partial) return snapshot;
                if (snapshot.Quality == SensorServiceQuality.Failed)
                    throw new InvalidOperationException(
                        "The sensor collector failed before completing its first pass.");

                await _delay(TimeSpan.FromSeconds(1), timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("The sensor collector did not complete its first pass in time.");
        }
    }

    private void StartPolling()
    {
        _pollCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _poll = PollAsync(_pollCancellation.Token);
    }

    private async Task PollAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                await _delay(TimeSpan.FromSeconds(_connection is null ? 5 : 1), token).ConfigureAwait(false);
                try
                {
                    if (_connection is null)
                    {
                        await OpenAsync(token).ConfigureAwait(false);
                    }
                    else
                    {
                        var snapshot = await _connection.SnapshotAsync(token).ConfigureAwait(false);
                        if (Publish(snapshot))
                        {
                            SetState(StateFor(snapshot));
                            await RefreshGpuDevicesAsync(snapshot, token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (SensorServiceProtocolMismatchException)
                {
                    var connection = Interlocked.Exchange(ref _connection, null);
                    Clear();
                    if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
                    SetState(SensorMonitoringState.UpdateRequired);
                    return; // An incompatible service needs explicit repair, not automatic reconnect loops.
                }
                catch (Exception exception)
                {
                    Trace.TraceWarning("CPU sensor request failed: {0}", exception.Message);
                    var connection = Interlocked.Exchange(ref _connection, null);
                    Clear();
                    if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
                    SetState(SensorMonitoringState.Unavailable);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private bool Publish(SensorSnapshot snapshot)
    {
        SensorSnapshotValidation.Validate(snapshot);
        if (_retiredGenerationSet.Contains(snapshot.Generation)) return false;
        if (_generation != Guid.Empty && snapshot.Generation != _generation)
        {
            RetireGeneration(_generation);
            _lastSequence = 0;
        }

        if (_generation == snapshot.Generation && snapshot.Sequence < _lastSequence) return false;
        var previous = Volatile.Read(ref _published);
        if (previous is not null && previous.Snapshot.Generation == snapshot.Generation &&
            snapshot.Sequence == _lastSequence && snapshot.Revision <= previous.Snapshot.Revision)
            return snapshot.Revision == previous.Snapshot.Revision;
        _generation = snapshot.Generation;
        _lastSequence = snapshot.Sequence;
        var now = Stopwatch.GetTimestamp();
        var last = previous?.LastGood;
        if (SensorSnapshotValidation.TryGetReading(snapshot, now) is { } fresh)
            last = new(fresh, snapshot.CpuTemperature!.LastReadAt, snapshot.Sequence);
        else if (!CanHoldReading(snapshot, last, now))
            last = null;
        var previousFans = SensorDisplayHold.PreviousFanSamples(snapshot, previous?.Snapshot,
            previous?.PreviousFanSamples);
        Volatile.Write(ref _published, new(snapshot, last, previousFans));
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanHoldReading(SensorSnapshot snapshot, LastGoodTemperature? last, long now)
    {
        return last is not null && snapshot.Quality == SensorServiceQuality.Partial && snapshot.UpdatedAt <= now &&
               last.Reading.Generation == snapshot.Generation &&
               snapshot.Sequence - last.Sequence <= SensorDisplayHold.MaximumMisses &&
               (snapshot.CpuTemperature is not { } sensor ||
                (sensor.HardwareId == last.Reading.HardwareId && sensor.SensorId == last.Reading.SensorId));
    }

    private async Task RefreshGpuDevicesAsync(SensorSnapshot snapshot, CancellationToken token)
    {
        var now = Stopwatch.GetTimestamp();
        if (now < _nextGpuDiscovery || snapshot.Sensors?.Any(reading => reading.Kind is
                HardwareSensorKind.GpuTemperature or HardwareSensorKind.GpuPower or HardwareSensorKind.GpuFan) != true)
            return;

        _nextGpuDiscovery = now + 30 * Stopwatch.Frequency;
        try
        {
            var devices = await Task.Run(_discoverGpuDevices, token).ConfigureAwait(false);
            Volatile.Write(ref _gpuDevices, devices.GroupBy(device => device.Adapter, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() == 1).Select(group => group.Single()).ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Volatile.Write(ref _gpuDevices, []);
            Trace.TraceWarning("WinMon GPU sensor matching failed: {0}", ex.Message);
        }
    }

    private SensorMonitoringState StateFor(SensorSnapshot snapshot)
    {
        return snapshot.Quality switch
        {
            SensorServiceQuality.Starting => SensorMonitoringState.Starting,
            SensorServiceQuality.Complete when Reading is not null => SensorMonitoringState.Active,
            SensorServiceQuality.Failed when snapshot.RestartRequired => SensorMonitoringState.ServiceRestartRequired,
            _ => SensorMonitoringState.Unavailable
        };
    }

    private async Task DisconnectAsync()
    {
        var cancellation = _pollCancellation;
        cancellation?.Cancel();
        var poll = _poll;
        _poll = null;
        if (poll is not null)
            try
            {
                await poll.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

        cancellation?.Dispose();
        _pollCancellation = null;
        var connection = Interlocked.Exchange(ref _connection, null);
        Clear();
        if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
    }

    private void Clear()
    {
        _generation = Guid.Empty;
        _lastSequence = 0;
        Volatile.Write(ref _published, null);
        Volatile.Write(ref _gpuDevices, []);
        _nextGpuDiscovery = 0;
    }

    private void RetireGeneration(Guid generation)
    {
        if (!_retiredGenerationSet.Add(generation)) return;
        _retiredGenerations.Enqueue(generation);
        if (_retiredGenerations.Count > 8)
            _retiredGenerationSet.Remove(_retiredGenerations.Dequeue());
    }

    private SensorMonitoringChangeResult Result(bool success, SensorMonitoringState state)
    {
        SetState(state);
        return new SensorMonitoringChangeResult(success, state);
    }

    private void SetState(SensorMonitoringState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _enabled = false;
            await DisconnectAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _lifetime.Dispose();
            _gate.Dispose();
        }
    }

    private sealed record PublishedTemperature(SensorSnapshot Snapshot, LastGoodTemperature? LastGood,
        SensorSnapshot[] PreviousFanSamples);

    private sealed record LastGoodTemperature(CpuTemperatureReading Reading, long ReadAt, long Sequence);
}
