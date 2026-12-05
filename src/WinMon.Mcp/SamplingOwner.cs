using Microsoft.Extensions.Hosting;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

/// <summary>Windows composition for the portable, process-local sampling runtime.</summary>
internal sealed class SamplingOwner : IHostedService, IAsyncDisposable
{
    private readonly HeadlessRuntime _runtime;

    public SamplingOwner() : this(() => new WindowsFrameSource(), TimeProvider.System)
    {
    }

    internal SamplingOwner(Func<IFrameSource> createSource, TimeProvider clock, TimeSpan? interval = null,
        Func<NetworkTrafficClient>? createTraffic = null, TimeSpan? idleTimeout = null)
    {
        _runtime = new HeadlessRuntime(createSource, ProcessIdentityPolicy.Windows, clock, interval,
            () => new WindowsTraffic((createTraffic ?? (() => new NetworkTrafficClient()))()), idleTimeout);
    }

    public Task StartAsync(CancellationToken cancellationToken) => _runtime.StartAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => _runtime.StopAsync(cancellationToken);
    public ValueTask DisposeAsync() => _runtime.DisposeAsync();

    internal Task<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken) =>
        _runtime.AcquireAsync(cancellationToken);

    internal Task<PublishedFrame?> CurrentAsync(CancellationToken cancellationToken) =>
        _runtime.CurrentAsync(cancellationToken);

    internal Task WaitForChangeAsync(long sequence, CancellationToken cancellationToken) =>
        _runtime.WaitForChangeAsync(sequence, cancellationToken);

    internal PublishedFrame[] ReadAfter(long sequence) => _runtime.ReadAfter(sequence);
    internal PublishedUsage? ReadUsage() => _runtime.ReadUsage();
    internal bool IsFresh(PublishedFrame frame) => _runtime.IsFresh(frame);
    internal double Seconds(long from, long to) => _runtime.Seconds(from, to);
    internal long Now => _runtime.Now;
    internal TimeProvider Clock => _runtime.Clock;
    internal DateTimeOffset UtcNow => _runtime.UtcNow;
    internal string TrafficState => _runtime.TrafficState;
    internal void EnableTraffic() => _runtime.EnableTraffic();

    private sealed class WindowsTraffic(NetworkTrafficClient client) : IHeadlessTraffic
    {
        public HeadlessTrafficSample Sample
        {
            get
            {
                var sample = client.Sample;
                return new HeadlessTrafficSample(sample.SessionId, sample.Snapshot, sample.State switch
                {
                    NetworkTrafficState.NotStarted => "NotStarted",
                    NetworkTrafficState.Connecting => "Connecting",
                    NetworkTrafficState.WarmingUp => "WarmingUp",
                    NetworkTrafficState.Active => "Active",
                    NetworkTrafficState.Incomplete => "Incomplete",
                    NetworkTrafficState.Unavailable => "Unavailable",
                    NetworkTrafficState.UpdateRequired => "UpdateRequired",
                    _ => sample.State.ToString()
                });
            }
        }

        public Task Run(CancellationToken cancellationToken) => client.Run(cancellationToken);
        public ValueTask DisposeAsync() => client.DisposeAsync();
    }
}
