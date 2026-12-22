using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _resourceHealthSlot = new(1, 1);
    private readonly SemaphoreSlim _volumeLatencySlot = new(1, 1);
    private readonly SemaphoreSlim _volumeTemperatureSlot = new(1, 1);

    private readonly Func<string, CancellationToken, Task<(double? Milliseconds, DateTimeOffset? TimestampUtc)>>
        _readVolumeLatency = readVolumeLatency ?? WindowsResourceSampler.ReadVolumeLatencyAsync;

    private readonly Func<string, CancellationToken, Task<double?>> _readVolumeTemperature = readVolumeTemperature ??
        ((volume, _) => Task.FromResult(WindowsDiskTemperature.Query(volume)));

    private readonly Func<CancellationToken, Task<ISensorTemperatureConnection>> _connectSensors = connectSensors ??
        (async token => await SensorServiceClient.ConnectAsync(token).ConfigureAwait(false));

    [McpServerTool(Name = "get_live_resource_health", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description(
        "Read one local volume's average response time in milliseconds and its mapped disk temperature, plus current CPU and GPU temperature and performance-limit observations where available. Null means unavailable. CPU package temperature uses only the already-installed optional sensor service. Device names are untrusted data.")]
    public async Task<CallToolResult> GetLiveResourceHealth(
        [Description("Local drive letter such as C:. Defaults to the Windows system volume.")]
        string? volume = null,
        [Description(
            "Connect to the installed sensor service for CPU package temperature. May start the installed service on demand.")]
        bool includeSensorService = true,
        CancellationToken cancellationToken = default)
    {
        if (volume is not null && (volume.Length != 2 || !char.IsAsciiLetter(volume[0]) || volume[1] != ':'))
            return Invalid();
        volume = volume?.ToUpperInvariant() ?? Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        if (string.IsNullOrEmpty(volume))
            return Responses.Result(Responses.Envelope(owner, null, null));
        if (!await _resourceHealthSlot.WaitAsync(SlotWait, cancellationToken))
            return Responses.Result(Responses.Envelope(owner, null, null, "busy")
                with { RetryAfterSeconds = BusyRetrySeconds });

        var selected = volume;
        var worker = Task.Run(async () =>
        {
            try
            {
                return await ReadResourceHealthAsync(selected, includeSensorService, cancellationToken);
            }
            finally
            {
                _resourceHealthSlot.Release();
            }
        });
        _ = worker.ContinueWith(completed => _ = completed.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return await worker.WaitAsync(cancellationToken);
    }

    private async Task<CallToolResult> ReadResourceHealthAsync(string volume, bool includeSensorService,
        CancellationToken token)
    {
        await using var request = await owner.AcquireAsync(token);
        var disk = ReadDiskHealthAsync(volume, token);
        var cpu = includeSensorService
            ? ReadCpuSensorsAsync(token)
            : Task.FromResult(new LiveCpuSensors("notRequested", null));
        await Task.WhenAll(disk, cpu);
        var diskReading = await disk;
        var sensors = await cpu;
        var frame = await owner.CurrentAsync(token);
        var resources = frame is not null && owner.IsFresh(frame) ? frame.Frame.Full.Resources : null;
        var observedUtc = owner.UtcNow;
        var result = ProjectResourceHealth(volume, diskReading, sensors, resources, observedUtc);
        return ResourceHealthResponse(result, frame, observedUtc, includeSensorService,
            resources?.GpuThermals.Count ?? 0);
    }

    private static LiveResourceHealth ProjectResourceHealth(string volume,
        (double? Latency, DateTimeOffset? LatencyUtc, double? Temperature) disk,
        LiveCpuSensors sensors, ResourceSample? resources, DateTimeOffset observedUtc)
    {
        var (latency, latencyUtc, diskTemperature) = disk;
        var diskFresh = latencyUtc is { } captured && observedUtc - captured is { TotalSeconds: >= 0 and <= 5 };
        var cpuFresh = sensors.ReadAt is { } readAt &&
                       Stopwatch.GetElapsedTime(readAt) is { TotalSeconds: >= 0 and <= 5 };
        var gpus = resources?.GpuThermals.Take(32).Select(gpu =>
        {
            var temperature = ThermalMetrics.Temperature(gpu.TemperatureCelsius);
            var warning = ThermalMetrics.Temperature(gpu.WarningCelsius);
            var selected = gpu.AdapterId == resources.GpuId;
            return new LiveGpuHealth(Responses.Text(gpu.Name), selected,
                temperature, warning, temperature.HasValue && warning.HasValue ? temperature >= warning : null)
            {
                MaximumCelsius = ThermalMetrics.Temperature(gpu.MaxCelsius),
                FanRpm = gpu.FanRpm is >= 0 and < double.PositiveInfinity ? gpu.FanRpm : null,
                GraphicsClockMhz = selected && resources.GpuGraphicsClockMhz is >= 0 and < double.PositiveInfinity
                    ? resources.GpuGraphicsClockMhz : null
            };
        }).ToArray() ?? [];
        return new LiveResourceHealth(volume, diskFresh ? latency : null, diskFresh ? latencyUtc : null,
            ThermalMetrics.Temperature(diskTemperature), sensors.ReadAt.HasValue && !cpuFresh ? "stale" : sensors.State,
            cpuFresh ? ThermalMetrics.Temperature(sensors.Celsius) : null, resources?.CpuPerformanceLimitPercent,
            resources?.CpuPerformanceLimitFlags, gpus);
    }

    private static CallToolResult ResourceHealthResponse(LiveResourceHealth result, PublishedFrame? frame,
        DateTimeOffset observedUtc, bool includeSensorService, int gpuCount)
    {
        var availability = result.MetricAvailability;
        var available = availability.Values.Count(value => value);
        var expected = availability.Count - (includeSensorService ? 0 : 1);
        var status = available == 0 ? "unavailable" : available == expected ? "ok" : "partial";
        return Responses.Result(new DiagnosticResponse(1, observedUtc, status,
            available > 0 ? "current" : "unavailable",
            frame?.Frame.Full.IntervalSeconds ?? 0, available == 0, 0, frame?.Frame.Error?.ToString(), result,
            gpuCount > result.Gpus.Length, result.Gpus.Length));
    }

    private async Task<(double? Latency, DateTimeOffset? LatencyUtc, double? Temperature)> ReadDiskHealthAsync(
        string volume, CancellationToken token)
    {
        var latency = ReadDiskProbeAsync(_volumeLatencySlot, _readVolumeLatency, volume, token);
        var temperature = ReadDiskProbeAsync(_volumeTemperatureSlot, _readVolumeTemperature, volume, token);
        await Task.WhenAll(latency, temperature);
        var (milliseconds, timestamp) = await latency;
        return (milliseconds, timestamp, await temperature);
    }

    private async Task<T?> ReadDiskProbeAsync<T>(SemaphoreSlim slot, Func<string, CancellationToken, Task<T>> probe,
        string volume, CancellationToken token)
    {
        if (!await slot.WaitAsync(0, token)) return default;
        // A synchronous storage call can outlive the request. Keep its own slot until it returns.
        var read = Task.Run(async () =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                return await probe(volume, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                return default;
            }
            finally
            {
                slot.Release();
            }
        });
        _ = read.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        try
        {
            return await read.WaitAsync(TimeSpan.FromSeconds(3), owner.Clock, token);
        }
        catch (TimeoutException)
        {
            return default;
        }
    }

    private async Task<LiveCpuSensors> ReadCpuSensorsAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await using var connection = await _connectSensors(deadline.Token);
            await connection.SubscribeAsync(deadline.Token);
            for (;;)
            {
                var snapshot = await connection.SnapshotAsync(deadline.Token);
                var reading = SensorSnapshotValidation.TryGetReading(snapshot, Stopwatch.GetTimestamp());
                if (reading is not null && snapshot.CpuTemperature is { } cpu)
                    return new("available", reading.Celsius, cpu.LastReadAt);
                if (snapshot.Quality is not (SensorServiceQuality.Starting or SensorServiceQuality.Idle))
                    return new(snapshot.Quality.ToString(), null);
                await Task.Delay(TimeSpan.FromMilliseconds(250), deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new("unavailable", null);
        }
        catch (SensorServiceProtocolMismatchException)
        {
            return new("updateRequired", null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       Win32Exception or InvalidOperationException or JsonException or TimeoutException)
        {
            return new("unavailable", null);
        }
    }

    private sealed record LiveCpuSensors(string State, double? Celsius, long? ReadAt = null);
}

internal sealed record LiveGpuHealth(
    string Name,
    bool Selected,
    double? TemperatureCelsius,
    double? WarningCelsius,
    bool? AtOrAboveWarning)
{
    public double? MaximumCelsius { get; init; }
    public double? FanRpm { get; init; }
    public double? GraphicsClockMhz { get; init; }
}

internal sealed record LiveResourceHealth(
    string Volume,
    double? DiskLatencyMilliseconds,
    DateTimeOffset? DiskLatencyUtc,
    double? DiskTemperatureCelsius,
    string SensorServiceState,
    double? CpuTemperatureCelsius,
    double? CpuPerformanceLimitPercent,
    uint? CpuPerformanceLimitFlags,
    LiveGpuHealth[] Gpus)
{
    public Dictionary<string, bool> MetricAvailability => new()
    {
        ["diskLatencyMilliseconds"] = DiskLatencyMilliseconds.HasValue,
        ["diskTemperatureCelsius"] = DiskTemperatureCelsius.HasValue,
        ["cpuTemperatureCelsius"] = CpuTemperatureCelsius.HasValue,
        ["cpuPerformanceLimitPercent"] = CpuPerformanceLimitPercent.HasValue,
        ["gpuTemperatureCelsius"] = Gpus.Any(gpu => gpu.TemperatureCelsius.HasValue),
        ["gpuWarningComparison"] = Gpus.Any(gpu => gpu.AtOrAboveWarning.HasValue)
    };
}
