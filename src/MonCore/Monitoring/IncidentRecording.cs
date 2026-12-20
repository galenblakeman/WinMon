using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>One frozen History observation, without socket endpoints or live session state.</summary>
public sealed record IncidentObservation(
    MonitorSample Sample,
    ProcessNetworkFrame? Network,
    IReadOnlyList<ProcessUsage> Owners,
    IReadOnlyList<ProcessUsage>? Started,
    IReadOnlyList<ProcessUsage>? Stopped);

/// <summary>The rule and measured reading that fired at the recording's saved selection.</summary>
public sealed record IncidentTrigger(
    CaptureMetric Metric,
    double Threshold,
    int HoldSeconds,
    double Value,
    string Target,
    ProcessLifetimeIdentity? Process,
    string? ProcessName)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ConsecutiveProbes { get; init; }
}

/// <summary>A bounded, versioned investigation. Loading never restores a live session.</summary>
public sealed record IncidentRecording(
    int Version,
    long Frequency,
    IncidentObservation[] Observations,
    CaptureMetric Metric,
    int SelectedIndex)
{
    public const long MaximumBytes = 64L * 1024 * 1024;
    public const long MaximumDecodedBytes = 256L * 1024 * 1024;
    public const int CurrentVersion = 3;
    public IncidentEventResult WindowsEvents { get; init; } = IncidentEventResult.Unknown;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IncidentTrigger? Trigger { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IncidentDiskTrace? DiskTrace { get; init; }

    public void Save(string path)
    {
        Save(path, true);
    }

    /// <summary>Write a validated recording atomically, optionally preserving an existing destination.</summary>
    public void Save(string path, bool overwrite)
    {
        Validate();
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var compressed = new GZipStream(file, CompressionLevel.Fastest, true))
                using (var bounded = new BoundedStream(compressed))
                {
                    JsonSerializer.Serialize(bounded, this with { Version = CurrentVersion },
                        InvestigationHistory.Json);
                }

                if (file.Length > MaximumBytes) throw new InvalidDataException("Incident exceeds 64 MiB.");
                file.Flush(true);
            }

            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static IncidentRecording Load(string path) => Load(path, CancellationToken.None);

    public static IncidentRecording Load(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > MaximumBytes) throw new InvalidDataException("Invalid incident size.");
        using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var bounded = new BoundedStream(compressed, cancellationToken);
        var recording = JsonSerializer.Deserialize<IncidentRecording>(bounded, InvestigationHistory.Json)
                        ?? throw new InvalidDataException("Missing incident recording.");
        // Version 1 has no event coverage, even if an unrelated extra JSON property uses that name.
        if (recording.Version == 1) recording = recording with { WindowsEvents = IncidentEventResult.Unknown };
        recording.Validate(cancellationToken);
        // Files may be opened on another machine with a different Stopwatch frequency.
        var first = recording.Observations.FirstOrDefault()?.Sample.MonotonicTimestamp ?? 0;
        var normalized = recording with
        {
            Frequency = Stopwatch.Frequency,
            Observations = recording.Observations.Select(frame => frame with
            {
                Sample = frame.Sample with
                {
                    MonotonicTimestamp = first == 0
                        ? 0
                        : checked(Stopwatch.Frequency +
                                  (long)((frame.Sample.MonotonicTimestamp - first) * (decimal)Stopwatch.Frequency /
                                         recording.Frequency))
                }
            }).ToArray()
        };
        normalized.Validate(cancellationToken);
        return normalized;
    }

    private void Validate(CancellationToken cancellationToken = default)
    {
        ValidateHeader();
        ValidateTrigger();
        if (DiskTrace is { } trace && !trace.Valid())
            throw new InvalidDataException("Invalid incident disk trace.");
        ValidateEvents();
        long entries = 0;
        MonitorSample? previous = null;
        foreach (var frame in Observations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sample = ValidateObservation(frame);
            ValidateDisplayNames(frame);
            entries += ObservationEntries(frame);
            if (entries > 2_000_000 || HasDuplicateTrafficLifetimes(frame.Network))
                throw new InvalidDataException("Invalid incident traffic or observation limit.");
            if (previous is not null && !IsAfter(sample, previous))
                throw new InvalidDataException("Incident observations must be ordered.");
            previous = sample;
        }

        ValidateSpan();
    }

    private static bool HasDuplicateTrafficLifetimes(ProcessNetworkFrame? network)
    {
        return network?.Processes.Select(p => (p.Identity, p.ImagePath, p.ExecutableUuid)).Distinct().Count() !=
               network?.Processes.Count;
    }

    private static bool IsAfter(MonitorSample sample, MonitorSample previous)
    {
        return (sample.MonotonicTimestamp == 0) == (previous.MonotonicTimestamp == 0) &&
               (sample.MonotonicTimestamp > 0
                   ? sample.MonotonicTimestamp > previous.MonotonicTimestamp
                   : sample.Timestamp > previous.Timestamp);
    }

    private void ValidateHeader()
    {
        if (!HasSupportedFormat() || !IsTimelineMetric(Metric) || !HasValidSelection())
            throw new InvalidDataException("Invalid incident header or unsupported version.");
    }

    private bool HasSupportedFormat()
    {
        return Version is >= 1 and <= CurrentVersion &&
               Frequency is > 0 and <= 1_000_000_000_000;
    }

    private static bool IsTimelineMetric(CaptureMetric metric)
    {
        return Enum.IsDefined(metric) &&
               (metric <= CaptureMetric.Gpu || ThermalMetrics.IsThermal(metric) || CaptureRules.IsDiskLatency(metric));
    }

    private bool HasValidSelection()
    {
        return Observations is { Length: <= 7200 } &&
               SelectedIndex >= -1 && SelectedIndex < Observations.Length &&
               (Observations.Length == 0 || SelectedIndex >= 0);
    }

    private void ValidateTrigger()
    {
        if (Trigger is not { } trigger) return;
        if (SelectedIndex < 0 || !HasValidTriggerReading(trigger) || !HasValidTriggerNames(trigger) ||
            (trigger.Process is { } process && !HasValidTriggerIdentity(process)))
            throw new InvalidDataException("Invalid incident trigger.");
    }

    private static bool HasValidTriggerReading(IncidentTrigger trigger)
    {
        return Enum.IsDefined(trigger.Metric) &&
               double.IsFinite(trigger.Threshold) && double.IsFinite(trigger.Value) &&
               (CaptureRules.IsProbeMetric(trigger.Metric)
                   ? trigger.HoldSeconds == 0 && trigger.ConsecutiveProbes is >= 1 and <= 300 &&
                     NetworkProbeReading.IsValidTarget(trigger.Target)
                   : trigger.HoldSeconds is >= 1 and <= 300 && trigger.ConsecutiveProbes is null);
    }

    private static bool HasValidTriggerNames(IncidentTrigger trigger)
    {
        return trigger.Target is { Length: <= 512 } && trigger.ProcessName is not { Length: > 1024 };
    }

    private static bool HasValidTriggerIdentity(ProcessLifetimeIdentity process)
    {
        return process.ProcessId >= 0 && process.StartToken >= 0 && Enum.IsDefined(process.Domain);
    }

    private static MonitorSample ValidateObservation(IncidentObservation frame)
    {
        if (frame?.Sample is not { Processes: not null, Resources: not null } sample ||
            !ValidObservation(frame, sample))
            throw new InvalidDataException("Invalid incident observation.");
        return sample;
    }

    private static bool ValidObservation(IncidentObservation frame, MonitorSample sample)
    {
        return frame.Owners is not null &&
               (frame.Started is null) == (frame.Stopped is null) && ValidSampleMetadata(sample) &&
               ThermalHistory.From(sample.Resources).Valid() && ValidObservationCollections(frame);
    }

    private static bool ValidSampleMetadata(MonitorSample sample)
    {
        return sample.MonotonicTimestamp >= 0 && sample.UnavailableProcesses >= 0 && sample.CompactedProcesses >= 0 &&
               double.IsFinite(sample.IntervalSeconds) && sample.IntervalSeconds >= 0 &&
               ValidPagingReadRate(sample.Resources.PagingReadsPerSecond) &&
               (sample.Resources.NetworkProbe?.IsValid() ?? true) &&
               sample.LogicalProcessorPercents is not { Count: > 4096 };
    }

    private static bool ValidPagingReadRate(double? reading)
    {
        return reading is not { } value ||
               (double.IsFinite(value) && value >= 0);
    }

    private static bool ValidObservationCollections(IncidentObservation frame)
    {
        var sample = frame.Sample;
        return InvestigationHistory.Valid(new InvestigationHistory.Frame(SampleKey.Of(sample), null, false,
                   null, sample.Processes, frame.Network, null)) &&
               InvestigationHistory.Valid(new InvestigationHistory.Frame(SampleKey.Of(sample), null, false,
                   null, frame.Owners, null, null)) &&
               InvestigationHistory.Valid(new InvestigationHistory.Frame(SampleKey.Of(sample), null, false,
                   null, frame.Started, null, null)) &&
               InvestigationHistory.Valid(new InvestigationHistory.Frame(SampleKey.Of(sample), null, false,
                   null, frame.Stopped, null, null));
    }

    private static void ValidateDisplayNames(IncidentObservation frame)
    {
        if (!ValidResourceDisplayNames(frame.Sample.Resources) || HasOversizedProcessName(frame))
            throw new InvalidDataException("Invalid incident display name.");
    }

    private static bool HasOversizedProcessName(IncidentObservation frame)
    {
        return HasOversizedProcessName(frame.Sample.Processes) || HasOversizedProcessName(frame.Owners) ||
               HasOversizedProcessName(frame.Network?.Owners) || HasOversizedProcessName(frame.Started) ||
               HasOversizedProcessName(frame.Stopped);
    }

    private static bool HasOversizedProcessName(IReadOnlyList<ProcessUsage>? processes)
    {
        return processes?.Any(process => process.Name.Length > 1024) == true;
    }

    private static bool ValidResourceDisplayNames(ResourceSample resources)
    {
        return resources.DiskName is { Length: <= 1024 } && resources.SecondaryDiskName is { Length: <= 1024 } &&
               resources.NetworkName is { Length: <= 1024 } && resources.GpuName is { Length: <= 1024 };
    }

    private static long ObservationEntries(IncidentObservation frame)
    {
        return frame.Sample.Processes.Count + frame.Owners.Count + (frame.Network?.Processes.Count ?? 0) +
               (frame.Network?.Owners.Count ?? 0) + (frame.Started?.Count ?? 0) + (frame.Stopped?.Count ?? 0);
    }

    private void ValidateSpan()
    {
        if (Observations.Length > 1)
        {
            var first = Observations[0].Sample;
            var last = Observations[^1].Sample;
            var seconds = first.MonotonicTimestamp > 0
                ? (last.MonotonicTimestamp - first.MonotonicTimestamp) / (double)Frequency
                : (last.Timestamp - first.Timestamp).TotalSeconds;
            if (seconds > 86400) throw new InvalidDataException("Incident span exceeds one day.");
        }
    }

    private void ValidateEvents()
    {
        ValidateEventCoverage();
        foreach (var item in WindowsEvents.Events)
            ValidateEvent(item);
    }

    private void ValidateEventCoverage()
    {
        if (WindowsEvents is not { Events: not null, Coverage: not null } result ||
            result.Events.Count > 500 || result.Coverage.Count != 2 ||
            !ValidEventLogCoverage(result.Coverage))
            throw new InvalidDataException("Invalid incident event coverage.");
    }

    private static bool ValidEventLogCoverage(IReadOnlyList<IncidentEventLogCoverage> coverage)
    {
        return coverage.Select(item => item?.Log).Distinct(StringComparer.Ordinal).Count() == 2 &&
               !coverage.Any(item => item?.Log is not ("Application" or "System") || !Enum.IsDefined(item.Status));
    }

    private static void ValidateEvent(IncidentEvent item)
    {
        if (!ValidEventText(item) || item.EventId is < 0 or > 65535 || !Enum.IsDefined(item.Level))
            throw new InvalidDataException("Invalid incident event.");
        ValidateEventIdentity(item);
        ValidateCrashSignature(item.CrashSignature);
    }

    private static bool ValidEventText(IncidentEvent? item)
    {
        return item?.Provider is { Length: > 0 and <= 256 } &&
               ValidEventMessage(item.Message);
    }

    private static bool ValidEventMessage(string? message)
    {
        return message is { Length: <= 300 } &&
               message.IndexOfAny(['\r', '\n']) < 0;
    }

    private static void ValidateEventIdentity(IncidentEvent item)
    {
        if (item.ProcessId.HasValue != item.CreationTicks.HasValue ||
            item.ProcessId is <= 0 || item.CreationTicks is <= 0)
            throw new InvalidDataException("Invalid incident event.");
    }

    private static void ValidateCrashSignature(CrashSignature? signature)
    {
        if (signature is null) return;
        if (!CrashSignatures.IsValid(signature))
            throw new InvalidDataException("Invalid incident event crash signature.");
    }

    // Bound decoded bytes as well as file size so a compressed input cannot exhaust memory.
    private sealed class BoundedStream(Stream inner, CancellationToken cancellationToken = default) : Stream
    {
        private long _count;
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _count;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, MaximumDecodedBytes - _count + 1)]);
            Count(read);
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Count(buffer.Length);
            inner.Write(buffer);
        }

        private void Count(int count)
        {
            _count += count;
            if (_count > MaximumDecodedBytes) throw new InvalidDataException("Incident exceeds 256 MiB decoded.");
        }
    }
}
