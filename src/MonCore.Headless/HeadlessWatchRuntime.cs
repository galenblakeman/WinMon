using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Owns one interactive monitoring session while its caller handles ordered UI drains.</summary>
public sealed class HeadlessWatchRuntime : IAsyncDisposable
{
    private readonly Func<IHeadlessTraffic>? _createTraffic;
    private readonly CancellationTokenSource _stop;
    private readonly object _gate = new();
    private IHeadlessTraffic? _traffic;
    private Task _trafficRun = Task.CompletedTask;
    private Task _sampling = Task.CompletedTask;
    private Task? _stopTask;
    private bool _started;

    public HeadlessWatchRuntime(Func<IFrameSource> createSource, ProcessIdentityPolicy identityPolicy,
        Func<SamplingOptions> readOptions, Action<Action> post, CancellationToken cancellationToken,
        Func<IHeadlessTraffic>? createTraffic = null, bool retainUsageHistory = true, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(createSource);
        ArgumentNullException.ThrowIfNull(identityPolicy);
        ArgumentNullException.ThrowIfNull(readOptions);
        ArgumentNullException.ThrowIfNull(post);
        _createTraffic = createTraffic;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Session = new MonitorSession(createSource, () =>
        {
            var options = readOptions();
            var traffic = Volatile.Read(ref _traffic)?.Sample;
            return options with
            {
                ProcessNetwork = traffic?.Snapshot,
                ProcessNetworkSessionId = traffic?.SessionId ?? Guid.Empty
            };
        }, post, interval, identityPolicy, retainUsageHistory);
    }

    public MonitorSession Session { get; }
    public CancellationToken StopToken => _stop.Token;
    public HeadlessTrafficSample? TrafficSample => Volatile.Read(ref _traffic)?.Sample;

    public void Start(bool trafficEnabled)
    {
        lock (_gate)
        {
            if (_started || _stopTask is not null) throw new InvalidOperationException("Watch is already started or stopped.");
            _started = true;
        }

        if (trafficEnabled) SwitchTraffic(true);
        _sampling = Session.Run(_stop.Token);
    }

    public void SwitchTraffic(bool enabled)
    {
        if (_stopTask is not null) return;
        var previous = Interlocked.Exchange(ref _traffic, null);
        if (previous is not null)
        {
            previous.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _trafficRun.GetAwaiter().GetResult();
        }

        if (enabled && _createTraffic is not null)
        {
            var next = _createTraffic();
            _trafficRun = next.Run(_stop.Token);
            Volatile.Write(ref _traffic, next);
        }
        else
        {
            _trafficRun = Task.CompletedTask;
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            return _stopTask ??= StopCoreAsync();
        }
    }

    private async Task StopCoreAsync()
    {
        Session.Close();
        await _stop.CancelAsync();
        try
        {
            await Task.WhenAll(_sampling, _trafficRun);
        }
        finally
        {
            if (_traffic is not null) await _traffic.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }
}
