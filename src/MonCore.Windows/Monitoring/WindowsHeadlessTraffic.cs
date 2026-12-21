using MonCore.Headless;

namespace MonCore.Windows.Monitoring;

/// <summary>Adapts the optional Windows service to the platform-neutral traffic contract.</summary>
public sealed class WindowsHeadlessTraffic(NetworkTrafficClient client) : IHeadlessTraffic
{
    public HeadlessTrafficSample Sample
    {
        get
        {
            var sample = client.Sample;
            return new HeadlessTrafficSample(sample.SessionId, sample.Snapshot, sample.State.ToString());
        }
    }

    public Task Run(CancellationToken cancellationToken) => client.Run(cancellationToken);
    public ValueTask DisposeAsync() => client.DisposeAsync();
}
