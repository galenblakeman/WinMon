using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Platform collection registration; each source reports its own capabilities.</summary>
public interface IHeadlessCollectorProvider
{
    ProcessIdentityPolicy IdentityPolicy { get; }
    IFrameSource CreateSource();
    IHeadlessTraffic? CreateTraffic();
}

public readonly record struct HardwareInventoryRequest(bool IncludeIdentifiers);

/// <summary>Reads platform hardware on demand without prescribing a platform-specific inventory shape.</summary>
public interface IHardwareInventoryProvider<TInventory>
{
    Task<TInventory> ReadAsync(HardwareInventoryRequest request, CancellationToken cancellationToken);
}

public readonly record struct HistoricalEvidenceRequest(DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>Reads a bounded range of platform events with the provider's coverage result.</summary>
public interface IHistoricalEvidenceProvider<TEvidence>
{
    Task<TEvidence> ReadAsync(HistoricalEvidenceRequest request, CancellationToken cancellationToken);
}

/// <summary>Reads an already-committed archive without acquiring writer ownership.</summary>
public interface IUsageArchiveProvider
{
    Task<UsageArchive> ReadAsync(string path, bool requireExisting, CancellationToken cancellationToken);
}

/// <summary>Reads platform activity such as Windows services or scoped Mac jobs.</summary>
public interface IPlatformActivityProvider<TActivity>
{
    Task<TActivity> ReadAsync(CancellationToken cancellationToken);
}
