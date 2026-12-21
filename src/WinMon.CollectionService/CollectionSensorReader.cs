using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.CollectionService;

/// <summary>Keeps the latest snapshot from the optional sensor service; collection continues without it.</summary>
internal sealed class CollectionSensorReader : IDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private SensorSnapshot? _latest;

    internal CollectionSensorReader(Func<CancellationToken, Task<ISensorTemperatureConnection>> connect,
        TimeProvider clock)
    {
        _loop = Task.Run(() => RunAsync(connect, clock, _stop.Token));
    }

    internal static CollectionSensorReader Create() =>
        new(async token => await SensorServiceClient.ConnectAsync(token).ConfigureAwait(false), TimeProvider.System);

    /// <summary>Fresh CPU temperature and fans at <paramref name="now"/>, a Stopwatch timestamp.</summary>
    internal (CpuTemperatureReading? Cpu, IReadOnlyList<HardwareFanReading> Fans) Read(long now)
    {
        var snapshot = Volatile.Read(ref _latest);
        return (SensorSnapshotValidation.TryGetReading(snapshot, now),
            SensorSnapshotValidation.GetFreshFans(snapshot, now));
    }

    private async Task RunAsync(Func<CancellationToken, Task<ISensorTemperatureConnection>> connect,
        TimeProvider clock, CancellationToken token)
    {
        var warned = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var connection = await connect(token).ConfigureAwait(false);
                await connection.SubscribeAsync(token).ConfigureAwait(false);
                warned = false;
                for (;;)
                {
                    Volatile.Write(ref _latest, await connection.SnapshotAsync(token).ConfigureAwait(false));
                    await Task.Delay(PollInterval, clock, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or Win32Exception or InvalidOperationException or JsonException
                                              or TimeoutException or OperationCanceledException)
            {
                Volatile.Write(ref _latest, null);
                // The sensor service is optional, so a missing service is logged once rather than every retry.
                if (!warned) Trace.TraceWarning("Background collection sensors are unavailable: {0}", error.Message);
                warned = true;
            }

            try { await Task.Delay(RetryDelay, clock, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException error) { Trace.TraceWarning("Sensor reader stopped with an error: {0}", error); }
        _stop.Dispose();
    }
}
