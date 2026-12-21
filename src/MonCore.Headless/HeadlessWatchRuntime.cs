using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Owns one interactive monitoring session while its caller handles ordered UI drains.</summary>
public sealed class HeadlessWatchRuntime : IAsyncDisposable
{
    private readonly Func<IHeadlessTraffic>? _createTraffic;
    private readonly CancellationTokenSource _stop;
    private readonly object _gate = new();
    private IHeadlessTraffic? _traffic;
    private CancellationTokenSource? _trafficStop;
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
            if (trafficEnabled) SwitchTraffic(true);
            _sampling = Session.Run(_stop.Token);
        }
    }

    public void SwitchTraffic(bool enabled)
    {
        lock (_gate)
        {
            if (_stopTask is not null) return;
            StopTrafficAsync().GetAwaiter().GetResult();
            if (!enabled || _createTraffic is null) return;

            var next = _createTraffic();
            var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            try
            {
                _trafficRun = next.Run(stop.Token);
                _trafficStop = stop;
                Volatile.Write(ref _traffic, next);
            }
            catch
            {
                stop.Dispose();
                next.DisposeAsync().AsTask().GetAwaiter().GetResult();
                throw;
            }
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
        try
        {
            await _stop.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            await Task.WhenAll(_sampling, StopTrafficAsync()).ConfigureAwait(false);
        }
    }

    private async Task StopTrafficAsync()
    {
        var traffic = Interlocked.Exchange(ref _traffic, null);
        if (traffic is null) return;
        using var stop = _trafficStop!;
        _trafficStop = null;
        var run = _trafficRun;
        _trafficRun = Task.CompletedTask;
        try
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await traffic.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await run.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (run.IsCanceled)
                {
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            _stop.Dispose();
        }
    }
}
