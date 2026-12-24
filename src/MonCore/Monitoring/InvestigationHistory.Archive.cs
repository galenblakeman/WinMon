namespace MonCore.Monitoring;

public sealed partial class InvestigationHistory
{
    public const long MaximumArchiveBytes = 64L * 1024 * 1024;
    public const long MaximumArchiveDecodedBytes = 256L * 1024 * 1024;
    private sealed record Archive(int Version, string CorrelationId, Frame[]? Frames = null,
        UsageHistory.Owner[]? UsageOwners = null, ProcessUsage[]? ProcessOwners = null, ArchiveFrame[]? EncodedFrames = null);
    private sealed record ArchiveFrame(Frame Frame, int[]? Owners, int[]? NetworkOwners, ArchiveUsage? Usage);
    private sealed record ArchiveUsage(SampleKey Key, double IntervalSeconds, bool Valid, double MachineBusyTicks,
        double AttributedTicks, bool CpuComplete, ArchiveObservation[] Observations);
    private readonly record struct ArchiveObservation([property: System.Text.Json.Serialization.JsonRequired] int Owner, double CpuTicks, double IoBytes, double? GpuSeconds);

    // Share immutable metadata on disk as well as in memory. A default window must fit the decoded budget.
    private static Archive Encode(Frame[] frames, string correlationId)
    {
        var usageOwners = new Dictionary<UsageHistory.Owner, int>();
        var processOwners = new Dictionary<ProcessUsage, int>();
        var usageValues = new List<UsageHistory.Owner>(); var processValues = new List<ProcessUsage>();
        static int Index<T>(Dictionary<T, int> table, List<T> values, T value) where T : notnull
        {
            if (table.TryGetValue(value, out var index)) return index;
            index = values.Count; table.Add(value, index); values.Add(value); return index;
        }
        int[]? Owners(IReadOnlyList<ProcessUsage>? owners) => owners?.Select(owner => Index(processOwners, processValues, owner)).ToArray();
        var encoded = frames.Select(frame =>
        {
            var usage = frame.Usage is not { } source ? null : new ArchiveUsage(source.Key, source.IntervalSeconds,
                source.Valid, source.MachineBusyTicks, source.AttributedTicks, source.CpuComplete,
                source.Observations.Select(row => new ArchiveObservation(Index(usageOwners, usageValues, row.Owner), row.CpuTicks, row.IoBytes, row.GpuSeconds)).ToArray());
            return new ArchiveFrame(frame with { Owners = null, Usage = null,
                Network = frame.Network is { } network ? network with { Owners = [] } : null },
                Owners(frame.Owners), Owners(frame.Network?.Owners), usage);
        }).ToArray();
        return new Archive(2, correlationId, UsageOwners: usageValues.ToArray(),
            ProcessOwners: processValues.ToArray(), EncodedFrames: encoded);
    }

    private static Frame[] Decode(Archive archive)
    {
        if (archive.Version == 1) return archive.Frames ?? throw new InvalidDataException("Missing investigation frames.");
        if (archive.Frames is not null || archive.UsageOwners is not { Length: <= 2_000_000 } usageOwners ||
            archive.ProcessOwners is not { Length: <= 2_000_000 } processOwners ||
            archive.EncodedFrames is not { Length: <= 3600 } encoded || !usageOwners.All(ValidUsageOwner) ||
            processOwners.Any(owner => !ValidProcess(owner) || !ValidIdentity(owner.Identity)))
            throw new InvalidDataException("Invalid investigation metadata table.");
        var frames = new Frame[encoded.Length];
        long entries = 0;
        ProcessUsage[]? Owners(int[]? indexes)
        {
            if (indexes is null) return null;
            if (indexes.Length > 100_000 || indexes.Any(index => (uint)index >= (uint)processOwners.Length))
                throw new InvalidDataException("Invalid investigation owner index.");
            return indexes.Select(index => processOwners[index]).ToArray();
        }
        for (var at = 0; at < encoded.Length; at++)
        {
            var item = encoded[at];
            if (!ValidEncodedFrame(item)) throw new InvalidDataException("Invalid encoded investigation frame.");
            var frame = item.Frame;
            entries += (item.Owners?.Length ?? 0) + (item.NetworkOwners?.Length ?? 0) + (item.Usage?.Observations.Length ?? 0);
            if (entries > 2_000_000) throw new InvalidDataException("Investigation observation budget exceeded.");
            UsageHistory.Frame? usage = null;
            if (item.Usage is { } source)
            {
                if (source.Observations.Any(row => (uint)row.Owner >= (uint)usageOwners.Length))
                    throw new InvalidDataException("Invalid investigation Usage owner index.");
                usage = new(source.Key, source.IntervalSeconds, source.Valid, source.MachineBusyTicks, source.AttributedTicks,
                    source.Observations.Select(row => new UsageHistory.Observation(usageOwners[row.Owner], row.CpuTicks, row.IoBytes, row.GpuSeconds)).ToArray())
                    { CpuComplete = source.CpuComplete };
            }
            frames[at] = frame with { Usage = usage, Owners = Owners(item.Owners),
                Network = frame.Network is { } network ? network with { Owners = Owners(item.NetworkOwners)! } : null };
        }
        return frames;
    }

    private static bool ValidUsageOwner(UsageHistory.Owner? owner) => owner is not null && ValidIdentity(owner.Identity) &&
        owner is { Key: not null, Name: not null, ImagePath: not null, AppName: not null, Publisher: not null };

    /// <summary>Encoded frames keep owners and Usage beside the frame, as references into the metadata tables.</summary>
    private static bool ValidEncodedFrame(ArchiveFrame? item) =>
        item?.Frame is { Owners: null, Usage: null } frame && frame.Network is not { Owners.Count: not 0 } &&
        frame.Network is null == item.NetworkOwners is null &&
        item.Usage is null or { Observations.Length: <= 500_000 };

    /// <summary>Atomically save bounded portable observations, correlated with their resource archive.</summary>
    public void SaveArchive(string path, string correlationId)
    {
        var frames = _frames.Values.Select(frame => frame.Network?.AllProcesses == true
            ? frame with { Network = null, Owners = [] } : frame).ToArray();
        ValidateArchive(frames, correlationId);
        var archive = Encode(frames, correlationId);
        GzipJson.Save(path, archive, "investigation archive", MaximumArchiveBytes, MaximumArchiveDecodedBytes, Json);
    }

    /// <summary>Load only observations belonging to the exact resource file. A stale correlation returns null.</summary>
    public static InvestigationHistory? LoadArchive(string path, string correlationId)
    {
        var archive = GzipJson.Load<Archive>(path, "investigation archive", MaximumArchiveBytes, MaximumArchiveDecodedBytes, Json);
        if (archive.Version is not (1 or 2) || !ValidCorrelation(archive.CorrelationId)) throw new InvalidDataException("Unsupported investigation archive.");
        if (archive.CorrelationId != correlationId) return null;
        var frames = Decode(archive);
        ValidateArchive(frames, archive.CorrelationId);
        // Legacy format 1 repeats Usage owners; restore the same sharing as the current table format.
        var owners = new Dictionary<UsageHistory.Owner, UsageHistory.Owner>();
        foreach (var frame in frames)
            if (frame.Usage is { } usage)
                for (var index = 0; index < usage.Observations.Length; index++)
                {
                    var observation = usage.Observations[index];
                    if (!owners.TryGetValue(observation.Owner, out var canonical)) owners.Add(observation.Owner, canonical = observation.Owner);
                    usage.Observations[index] = observation with { Owner = canonical };
                }
        return new InvestigationHistory(frames);
    }

    private static bool ValidCorrelation(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);
    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;
    private static bool Rate(double? value) => value is null || Nonnegative(value.Value);
    private static bool ValidIdentity(ProcessLifetimeIdentity value) => value.ProcessId >= 0 && value.StartToken >= 0 && Enum.IsDefined(value.Domain);

    private static void ValidateArchive(Frame[] frames, string correlationId)
    {
        if (!ValidCorrelation(correlationId) || frames.Length > 3600 ||
            frames.Any(frame => frame is null || frame.Key.MonotonicTimestamp < 0 || !Valid(frame) || !ValidArchiveNumbers(frame)) ||
            frames.Select(frame => frame.Key).Distinct().Count() != frames.Length)
            throw new InvalidDataException("Invalid investigation archive.");
        long entries = 0;
        foreach (var frame in frames)
        {
            entries += (frame.Owners?.Count ?? 0) + (frame.Connections?.Connections.Count ?? 0) +
                       (frame.Network?.Processes.Count ?? 0) + (frame.Network?.Owners.Count ?? 0) +
                       (frame.Usage?.Observations.Length ?? 0) + (frame.Services?.Sum(group => group.Processes.Count) ?? 0);
            if (entries > 2_000_000) throw new InvalidDataException("Investigation observation budget exceeded.");
        }
    }

    private static bool ValidArchiveNumbers(Frame frame)
    {
        if (frame.Usage is { } usage && (!usage.Key.Equals(frame.Key) || !Nonnegative(usage.IntervalSeconds) || usage.IntervalSeconds > 60 ||
            !Nonnegative(usage.MachineBusyTicks) || !Nonnegative(usage.AttributedTicks) ||
            usage.Observations.Any(item => !ValidIdentity(item.Owner.Identity) || !Nonnegative(item.CpuTicks) ||
                !Nonnegative(item.IoBytes) || !Rate(item.GpuSeconds)))) return false;
        if (frame.Network is { } network && (network.TimestampQpc < 0 || network.Frequency is <= 0 or > 1_000_000_000_000 ||
            network.Processes.Any(item => !ValidIdentity(item.Identity) || item.ReceivedBytes < 0 || item.SentBytes < 0 ||
                !Rate(item.ReceiveBytesPerSecond) || !Rate(item.SendBytesPerSecond)))) return false;
        return frame.Owners?.All(owner => ValidIdentity(owner.Identity)) != false &&
               frame.Connections?.Connections.All(item => Enum.IsDefined(item.LifetimeDomain)) != false;
    }
}
