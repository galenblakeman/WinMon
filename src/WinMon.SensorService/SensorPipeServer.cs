// Secure, bounded local pipe server. Authentication is from the connected token, never the request.

using System.Diagnostics;
using System.IO.Pipes;
using MonCore.Windows.Monitoring;

namespace WinMon.SensorService;

internal sealed class SensorPipeServer(
    IReadOnlyCollection<string> allowedSids,
    Func<string, CancellationToken, Task<IAsyncDisposable>> subscribe,
    Func<string, SensorCollectorSnapshot> snapshot,
    string pipeName = SensorServiceProtocol.PipeName,
    Func<bool, NamedPipeServerStream>? createServer = null)
{
    private const int InputBufferBytes = SensorServiceProtocol.MaximumRequestBytes + sizeof(int);
    private const int OutputBufferBytes = 64 * 1024;
    private readonly string _serverSid = ProtectedServicePipe.GetCurrentSid();

    internal Task RunAsync(CancellationToken token)
    {
        return new ProtectedPipeListener(allowedSids, CreatePipe, ServeAsync, "Sensor").RunAsync(token);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, string sid, CancellationToken stopping)
    {
        IAsyncDisposable? lease = null;
        var requests = 0;
        var requestWindow = Stopwatch.GetTimestamp();
        var lastSnapshot = 0L;
        try
        {
            while (!stopping.IsCancellationRequested && pipe.IsConnected)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var request = await SensorServiceProtocol.ReadAsync<SensorServiceRequest>(pipe, timeout.Token,
                    SensorServiceProtocol.MaximumRequestBytes).ConfigureAwait(false);
                ProtectedPipeListener.CountRequest(ref requestWindow, ref requests);
                if (request.Version != SensorServiceProtocol.Version)
                {
                    await SensorServiceProtocol.WriteAsync(pipe,
                        new SensorServiceResponse(SensorServiceProtocol.Version, "version-mismatch"),
                        timeout.Token).ConfigureAwait(false);
                    return;
                }

                switch (request.Operation)
                {
                    case "status":
                        await SensorServiceProtocol.WriteAsync(pipe,
                            new SensorServiceResponse(SensorServiceProtocol.Version, "ok"), timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "subscribe" when lease is null:
                        lease = await subscribe(sid, timeout.Token).ConfigureAwait(false);
                        await SensorServiceProtocol.WriteAsync(pipe,
                            new SensorServiceResponse(SensorServiceProtocol.Version, "ok"), timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "snapshot" when lease is not null:
                        ProtectedPipeListener.CheckSnapshotInterval(TimeProvider.System, ref lastSnapshot);
                        await SensorServiceProtocol.WriteAsync(pipe,
                                new SensorServiceResponse(SensorServiceProtocol.Version, "ok", ToWire(snapshot(sid))),
                                timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "unsubscribe" when lease is not null:
                        await lease.DisposeAsync().ConfigureAwait(false);
                        lease = null;
                        await SensorServiceProtocol.WriteAsync(pipe,
                            new SensorServiceResponse(SensorServiceProtocol.Version, "ok"), timeout.Token)
                            .ConfigureAwait(false);
                        return;
                    default:
                        throw new InvalidDataException("Unsupported sensor service operation.");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (EndOfStreamException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Sensor pipe request rejected: {0}", ex);
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static SensorSnapshot ToWire(SensorCollectorSnapshot value)
    {
        return new SensorSnapshot(value.Generation, value.Sequence,
            value.UpdatedAt, value.Frequency, value.Quality switch
            {
                SensorCollectorQuality.Idle => SensorServiceQuality.Idle,
                SensorCollectorQuality.Starting => SensorServiceQuality.Starting,
                SensorCollectorQuality.Complete => SensorServiceQuality.Complete,
                SensorCollectorQuality.Partial => SensorServiceQuality.Partial,
                SensorCollectorQuality.Failed => SensorServiceQuality.Failed,
                SensorCollectorQuality.Suspended => SensorServiceQuality.Suspended,
                _ => throw new InvalidDataException("Unknown collector quality.")
            }, value.CpuTemperature is { } reading
                ? new CpuSensorReading(reading.HardwareId, reading.HardwareName,
                    reading.SensorId, reading.SensorName, reading.Celsius, reading.Source, reading.LastReadAt,
                    reading.AvailabilityReason)
                : null, value.FailureReason)
        {
            Revision = value.Revision, Fans = value.Fans, CpuPackagePower = value.CpuPackagePower,
            Sensors = value.Sensors,
            RestartRequired = value.RestartRequired
        };
    }

    private NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        return createServer?.Invoke(firstInstance) ?? ProtectedServicePipe.CreateServer(pipeName, allowedSids,
            _serverSid, ProtectedPipeListener.MaximumClients, InputBufferBytes, OutputBufferBytes, firstInstance);
    }
}