using System.Text.Json.Serialization;

namespace MonCore.Windows.Monitoring;

// A batch can launch only the three fixed, signed service packages, once each.
public sealed record ServiceSetupLaunchRequest(int Version, string Token, string Service, string Directory,
    string PipeName, string ChildToken);

public sealed record ServiceSetupLaunchReply(int Version, int ProcessId, long CreationTime);

public static class ServiceSetupBatchWire
{
    public const string PipePrefix = "WinMon.ServiceSetup.";

    public static (ProtectedServiceEndpoint Endpoint, ProtectedSetupPackageDescriptor Package) Describe(string service) =>
        service switch
        {
            "network" => (ProtectedServiceEndpoints.Network, ProtectedServiceEndpoints.NetworkPackage),
            "sensor" => (ProtectedServiceEndpoints.Sensor, ProtectedServiceEndpoints.SensorPackage),
            "collection" => (ProtectedServiceEndpoints.Collection, ProtectedServiceEndpoints.CollectionPackage),
            _ => throw new InvalidDataException("Unknown service setup package.")
        };

    public static bool IsHex(string value, int length) =>
        value is not null && value.Length == length && value.All(Uri.IsHexDigit);

    public static bool IsPipe(string value, string prefix) =>
        value is not null && value.StartsWith(prefix, StringComparison.Ordinal) &&
        IsHex(value[prefix.Length..], 32);

    public static void Validate(ServiceSetupLaunchRequest request)
    {
        var (endpoint, _) = Describe(request.Service);
        if (request.Version != NetworkSetupWire.Version || !IsHex(request.Token, 64) ||
            !IsHex(request.ChildToken, 64) || !IsPipe(request.PipeName, endpoint.SetupPipePrefix) ||
            string.IsNullOrWhiteSpace(request.Directory) || !Path.IsPathFullyQualified(request.Directory))
            throw new InvalidDataException("Invalid service setup launch request.");
    }
}

[JsonSerializable(typeof(ServiceSetupLaunchRequest))]
[JsonSerializable(typeof(ServiceSetupLaunchReply))]
public sealed partial class ServiceSetupBatchJsonContext : JsonSerializerContext;
