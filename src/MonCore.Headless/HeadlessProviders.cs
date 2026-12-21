using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Platform collection registration; capabilities describe support, not one reading's availability.</summary>
public interface IHeadlessCollectorProvider
{
    ProcessIdentityPolicy IdentityPolicy { get; }
    CollectorCapabilities Capabilities { get; }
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

/// <summary>Reads a committed Usage archive with the existing missing-file policy.</summary>
public sealed class CommittedUsageArchiveProvider : IUsageArchiveProvider
{
    public Task<UsageArchive> ReadAsync(string path, bool requireExisting,
        CancellationToken cancellationToken) => UsageArchive.LoadAsync(path, requireExisting, cancellationToken);
}

/// <summary>Reads one saved investigation; the host chooses and validates the storage location.</summary>
public interface ISavedIncidentProvider<TIncident>
{
    Task<TIncident> ReadAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Reads an exported incident without opening any recording writer.</summary>
public sealed class SavedIncidentFileProvider : ISavedIncidentProvider<IncidentRecording>
{
    public async Task<IncidentRecording> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var incident = await Task.Run(() => IncidentRecording.Load(path, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return incident;
    }
}

/// <summary>Reads platform activity such as Windows services or scoped Mac jobs.</summary>
public interface IPlatformActivityProvider<TActivity>
{
    Task<TActivity> ReadAsync(CancellationToken cancellationToken);
}
