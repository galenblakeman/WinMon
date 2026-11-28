using MonCore.Monitoring;

namespace WinMon.NetworkService;

internal interface INetworkCollector : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken);
    ProcessNetworkSnapshot Snapshot(string ownerSid);
    ProcessNetworkSnapshot SnapshotAllProcesses();
    void SetCollectAllProcesses(bool enabled);
    bool Failed { get; }
    ProcessNetworkFailure Failure { get; }
}
