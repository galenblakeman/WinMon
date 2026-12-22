using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Immutable aligned observations saved with resource history; never resumes live traffic counters.</summary>
public sealed partial class InvestigationHistory
{
    internal sealed record Frame(
        SampleKey Key,
        IReadOnlyList<ServiceGroup>? Services,
        bool ServicesAvailable,
        NetworkConnectionsFrame? Connections,
        IReadOnlyList<ProcessUsage>? Owners,
        ProcessNetworkFrame? Network,
        UsageHistory.Frame? Usage);

    private readonly Dictionary<SampleKey, Frame> _frames;

    internal InvestigationHistory(IEnumerable<Frame> frames)
    {
        _frames = frames.DistinctBy(frame => frame.Key)
            .ToDictionary(frame => frame.Key);
    }

    internal Frame? Find(MonitorSample sample)
    {
        return _frames.GetValueOrDefault(SampleKey.Of(sample));
    }

    internal static bool Valid(Frame frame)
    {
        return ValidServices(frame.Services) && ValidOwners(frame.Owners) &&
               ValidConnections(frame.Connections) && ValidNetwork(frame.Network) && ValidUsage(frame.Usage);
    }

    private static bool ValidProcess(ProcessUsage? process)
    {
        return process?.Name is not null &&
               process.ImagePath is not null && process.AppName is not null && process.Publisher is not null &&
               ValidProcessDetails(process);
    }

    private static bool ValidProcessDetails(ProcessUsage process)
    {
        return process.ProductName is not null &&
               process.FileVersion is not null && process.ProductVersion is not null && process.GpuEngine is not null &&
               process.GpuId is not null && process.MemberIds is not null;
    }

    private static bool ValidServices(IReadOnlyList<ServiceGroup>? groups)
    {
        return groups is null || (groups.Count <= ServiceHistory.MaximumObservations && groups.All(ValidServiceGroup));
    }

    private static bool ValidServiceGroup(ServiceGroup? group)
    {
        return group?.Services is { Count: > 0 } &&
               group.Services.All(service => service?.Name is not null && service.DisplayName is not null) &&
               ValidServiceProcesses(group);
    }

    private static bool ValidServiceProcesses(ServiceGroup group)
    {
        return group.Processes is not null && group.Processes.All(ValidProcess) &&
               (group.Host is null || ValidProcess(group.Host));
    }

    internal static bool ValidOwners(IReadOnlyList<ProcessUsage>? owners)
    {
        return owners is null || (owners.Count <= 100_000 && owners.All(ValidProcess));
    }

    private static bool ValidConnections(NetworkConnectionsFrame? connections)
    {
        return connections is null || (connections.Connections is not null &&
                                       connections.Connections.Count <= 100_000 && connections.Ipv4 is not null &&
                                       connections.Ipv6 is not null && connections.Connections.All(connection =>
                                           connection?.LocalEndpoint != null));
    }

    internal static bool ValidNetwork(ProcessNetworkFrame? network)
    {
        return network is null || (network.Processes is not null && network.Flows is not null &&
                                   network.Owners is not null && network.Owners.All(ValidProcess) &&
                                   ValidTrafficRows(network));
    }

    private static bool ValidTrafficRows(ProcessNetworkFrame network)
    {
        return network.Processes.Count <= 100_000 && network.Flows.Count <= 100_000 &&
               network.Processes.All(reading => reading is not null) &&
               network.Flows.All(flow => flow?.LocalEndpoint is not null && flow.RemoteEndpoint is not null);
    }

    private static bool ValidUsage(UsageHistory.Frame? usage)
    {
        return usage is null || (usage.Observations is { Length: <= 500_000 } &&
                                 usage.Observations.All(observation => observation.Owner is { } owner &&
                                                                       owner.Key is not null &&
                                                                       owner.Name is not null &&
                                                                       owner.ImagePath is not null &&
                                                                       owner.AppName is not null &&
                                                                       owner.Publisher is not null));
    }

    internal static InvestigationHistory Capture(MonitorSession session)
    {
        var services = session.Services.Frames.ToDictionary(frame => SampleKey.Of(frame.Sample));
        var connections = session.Connections.Captures.ToDictionary(frame => SampleKey.Of(frame.Sample));
        var usage = session.UsageHistory.Export().ToDictionary(frame => frame.Key);
        return new InvestigationHistory(session.History.Samples.Select(sample =>
        {
            var key = SampleKey.Of(sample);
            services.TryGetValue(key, out var service);
            connections.TryGetValue(key, out var connection);
            var (endpoints, owners, network) = CapturedConnection(connection);
            return new Frame(key, service?.Groups, service?.Available == true, endpoints, owners, network,
                usage.GetValueOrDefault(key));
        }));
    }

    private static (NetworkConnectionsFrame? Endpoints, IReadOnlyList<ProcessUsage>? Owners, ProcessNetworkFrame?
        Network)
        CapturedConnection(ConnectionCapture? capture)
    {
        return capture is null ? (null, null, null) :
            capture.Network?.AllProcesses == true ? (capture.Connections, [], null) :
            (capture.Connections, capture.Owners, capture.Network);
    }

    internal InvestigationHistory Align(IReadOnlyList<MonitorSample> samples) => Rebase(samples);

    /// <summary>Align a frozen archive to restored resource keys. Ambiguous wall-time matches stay unavailable.</summary>
    public InvestigationHistory Rebase(IReadOnlyList<MonitorSample> samples,
        IReadOnlyDictionary<SampleKey, SampleKey>? originalToNew = null)
    {
        var byTime = _frames.Values.ToLookup(frame => frame.Key.Timestamp);
        var byNew = originalToNew?.GroupBy(pair => pair.Value)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).Take(2).ToArray());
        return new InvestigationHistory(samples.Select(sample =>
        {
            var key = SampleKey.Of(sample);
            Frame? original;
            if (byNew is not null)
                original = byNew.TryGetValue(key, out var old) && old.Length == 1 ? _frames.GetValueOrDefault(old[0]) : null;
            else
            {
                var candidates = byTime[sample.Timestamp].Take(2).ToArray();
                original = Find(sample) ?? (candidates.Length == 1 ? candidates[0] : null);
            }
            return original is null ? new Frame(key, null, false, null, null, null, null)
                : original with { Key = key, Usage = original.Usage is { } usage ? usage with { Key = key } : null };
        }));
    }

    internal void Restore(MonitorSession session)
    {
        session.Services.Resize(session.History.Capacity);
        session.Connections.Resize(session.History.Capacity);
        session.UsageHistory.Resize(session.History.Capacity);
        foreach (var sample in session.History.Samples)
        {
            if (Find(sample) is not { } frame) continue;
            if (frame.Services is { } groups)
                session.Services.Add(new ServiceFrame(sample, groups, frame.ServicesAvailable));
            if (frame.Owners is { } owners)
                session.Connections.Add(sample, frame.Connections, owners, frame.Network);
            if (frame.Usage is { } usage) session.UsageHistory.Restore(usage);
        }
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        IgnoreReadOnlyProperties = true,
        Converters =
        {
            new EndpointConverter(), new SetConverter<ProcessLifetimeIdentity>(),
            new SetConverter<ProcessNetworkFlowIdentity>(), new LifetimeConverter(), new SharedStringConverter(),
            new ObservationConverter()
        }
    };

    // Restored history repeats a few thousand names hundreds of thousands of times; keep one instance of each.
    // Json is static, so the pool lives for the process; it stops growing at a fixed size and later names go unshared.
    internal sealed class SharedStringConverter(int maximumShared = 16_384) : JsonConverter<string>
    {
        private readonly ConcurrentDictionary<string, string> _shared = new(StringComparer.Ordinal);
        private int _count;

        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
            if (length > 256) return reader.GetString()!;
            // A known value costs a lookup and no allocation.
            Span<char> buffer = stackalloc char[256];
            var value = buffer[..reader.CopyString(buffer)];
            if (_shared.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(value, out var shared)) return shared;
            var created = value.ToString();
            if (Volatile.Read(ref _count) >= maximumShared) return created;
            if (!_shared.TryAdd(created, created)) return _shared.GetValueOrDefault(created, created);
            Interlocked.Increment(ref _count);
            return created;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value);
        }
    }

    private sealed class LifetimeConverter : JsonConverter<ProcessLifetimeIdentity>
    {
        public override ProcessLifetimeIdentity Read(ref Utf8JsonReader reader, Type type,
            JsonSerializerOptions options)
        {
            using var json = JsonDocument.ParseValue(ref reader);
            var value = json.RootElement;
            return new ProcessLifetimeIdentity(value.GetProperty("pid").GetInt32(),
                value.GetProperty("token").GetInt64(), (ProcessLifetimeDomain)value.GetProperty("domain").GetInt32());
        }

        public override void Write(Utf8JsonWriter writer, ProcessLifetimeIdentity value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("pid", value.ProcessId);
            writer.WriteNumber("token", value.StartToken);
            writer.WriteNumber("domain", (int)value.Domain);
            writer.WriteEndObject();
        }
    }

    // The default converter boxes each struct to read its properties: about 6 MiB of every desktop history save.
    private sealed class ObservationConverter : JsonConverter<UsageHistory.Observation>
    {
        public override UsageHistory.Observation Read(ref Utf8JsonReader reader, Type type,
            JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected a usage observation.");
            UsageHistory.Owner? owner = null;
            double cpuTicks = 0, ioBytes = 0;
            double? gpuSeconds = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var property = reader.GetString();
                reader.Read();
                switch (property)
                {
                    case nameof(UsageHistory.Observation.Owner):
                        owner = JsonSerializer.Deserialize<UsageHistory.Owner>(ref reader, options);
                        break;
                    case nameof(UsageHistory.Observation.CpuTicks): cpuTicks = reader.GetDouble(); break;
                    case nameof(UsageHistory.Observation.IoBytes): ioBytes = reader.GetDouble(); break;
                    case nameof(UsageHistory.Observation.GpuSeconds):
                        gpuSeconds = reader.TokenType == JsonTokenType.Null ? null : reader.GetDouble();
                        break;
                    default: reader.Skip(); break;
                }
            }

            return new(owner ?? throw new JsonException("Usage observation has no owner."), cpuTicks, ioBytes,
                gpuSeconds);
        }

        public override void Write(Utf8JsonWriter writer, UsageHistory.Observation value,
            JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(nameof(value.Owner));
            JsonSerializer.Serialize(writer, value.Owner, options);
            writer.WriteNumber(nameof(value.CpuTicks), value.CpuTicks);
            writer.WriteNumber(nameof(value.IoBytes), value.IoBytes);
            if (value.GpuSeconds is { } gpuSeconds) writer.WriteNumber(nameof(value.GpuSeconds), gpuSeconds);
            else writer.WriteNull(nameof(value.GpuSeconds));
            writer.WriteEndObject();
        }
    }

    private sealed class EndpointConverter : JsonConverter<IPEndPoint>
    {
        public override IPEndPoint Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            return IPEndPoint.Parse(reader.GetString()!);
        }

        public override void Write(Utf8JsonWriter writer, IPEndPoint value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToString());
        }
    }

    private sealed class SetConverter<T> : JsonConverter<IReadOnlySet<T>>
    {
        public override IReadOnlySet<T>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            return JsonSerializer.Deserialize<HashSet<T>>(ref reader, options);
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlySet<T> value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value.ToArray(), options);
        }
    }
}