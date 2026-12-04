using System.Net.NetworkInformation;
using System.Net.Sockets;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Schedules one background echo at a time and hands each completed result to one sample.</summary>
internal sealed class NetworkProbeSampler(
    TimeProvider clock,
    Func<string, CancellationToken, Task<NetworkProbeReading>> probe) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<string> _targets = [];
    private Task<NetworkProbeReading>? _pending;
    private long? _lastStart;
    private int _nextTarget;
    private bool _discardPending;

    internal NetworkProbeReading? Capture(IReadOnlyList<string> targets)
    {
        if (!ReferenceEquals(_targets, targets))
        {
            if (!_targets.SequenceEqual(targets, StringComparer.OrdinalIgnoreCase))
            {
                _nextTarget = 0;
                _discardPending = _pending is not null;
            }

            _targets = targets;
        }

        NetworkProbeReading? reading = null;
        if (_pending is { IsCompleted: true } finished)
        {
            if (finished.IsCompletedSuccessfully && !_discardPending) reading = finished.Result;
            _ = finished.Exception;
            _pending = null;
            _discardPending = false;
        }

        if (_targets.Count == 0 || _pending is not null) return reading;
        var now = clock.GetTimestamp();
        if (_lastStart is { } last && clock.GetElapsedTime(last, now) < Interval) return reading;
        var target = _targets[_nextTarget];
        _nextTarget = (_nextTarget + 1) % _targets.Count;
        _lastStart = now;
        _pending = probe(target, _lifetime.Token);
        return reading;
    }

    internal static Task<NetworkProbeReading> ProbeAsync(string target, CancellationToken token)
    {
        return Task.Run(async () =>
        {
            using var ping = new Ping();
            try
            {
                var reply = await ping.SendPingAsync(target, TimeSpan.FromSeconds(1), cancellationToken: token)
                    .ConfigureAwait(false);
                return reply.Status switch
                {
                    IPStatus.Success => new(target, NetworkProbeOutcome.Reply, reply.RoundtripTime),
                    IPStatus.TimedOut => new(target, NetworkProbeOutcome.Timeout, null),
                    _ => new(target, NetworkProbeOutcome.Unavailable, null)
                };
            }
            catch (Exception error) when (error is PingException or SocketException or ArgumentException)
            {
                return new NetworkProbeReading(target, NetworkProbeOutcome.Unavailable, null);
            }
        }, token);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        if (_pending is null) _lifetime.Dispose();
        else _ = DisposeAfterProbeAsync(_pending, _lifetime);
    }

    private static async Task DisposeAfterProbeAsync(Task probe, CancellationTokenSource lifetime)
    {
        await probe.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}