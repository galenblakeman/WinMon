using MonCore.Headless;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Windows collector composition shared by CLI and MCP hosts.</summary>
public sealed class WindowsHeadlessCollectorProvider(
    Func<IFrameSource>? createSource = null,
    Func<NetworkTrafficClient>? createTraffic = null) : IHeadlessCollectorProvider
{
    private readonly Func<IFrameSource> _createSource = createSource ?? (() => new WindowsFrameSource());
    private readonly Func<NetworkTrafficClient> _createTraffic = createTraffic ?? (() => new NetworkTrafficClient());

    public ProcessIdentityPolicy IdentityPolicy => ProcessIdentityPolicy.Windows;
    public CollectorCapabilities Capabilities
    {
        get
        {
            using var source = _createSource();
            return source.Capabilities;
        }
    }

    public IFrameSource CreateSource() => _createSource();
    public IHeadlessTraffic CreateTraffic() => new WindowsHeadlessTraffic(_createTraffic());
}

public sealed class WindowsHardwareInventoryProvider(
    Func<bool, CancellationToken, HardwareInventorySnapshot>? read = null)
    : IHardwareInventoryProvider<HardwareInventorySnapshot>
{
    private readonly Func<bool, CancellationToken, HardwareInventorySnapshot> _read =
        read ?? WindowsHardwareInventory.Read;

    public Task<HardwareInventorySnapshot> ReadAsync(HardwareInventoryRequest request,
        CancellationToken cancellationToken) =>
        Task.Run(() => _read(request.IncludeIdentifiers, cancellationToken), cancellationToken);
}

public sealed class WindowsCrashEvidenceProvider(
    Func<DateTimeOffset, DateTimeOffset, CancellationToken, CrashEventResult>? read = null)
    : IHistoricalEvidenceProvider<CrashEventResult>
{
    private readonly Func<DateTimeOffset, DateTimeOffset, CancellationToken, CrashEventResult> _read =
        read ?? new WindowsHistoryEventReader().ReadCrashes;

    public Task<CrashEventResult> ReadAsync(HistoricalEvidenceRequest request,
        CancellationToken cancellationToken) =>
        Task.Run(() => _read(request.StartUtc, request.EndUtc, cancellationToken), cancellationToken);
}
