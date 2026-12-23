using System.Text.Json;
using Microsoft.Extensions.Hosting;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

/// <summary>Windows composition for the portable, process-local sampling runtime.</summary>
internal sealed class SamplingOwner : IHostedService, IAsyncDisposable
{
    private readonly HeadlessRuntime _runtime;

    public SamplingOwner() : this(() => new WindowsFrameSource(), TimeProvider.System,
        settingsPath: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMon", "settings.json"))
    {
    }

    internal SamplingOwner(Func<IFrameSource> createSource, TimeProvider clock, TimeSpan? interval = null,
        Func<NetworkTrafficClient>? createTraffic = null, TimeSpan? idleTimeout = null, string? settingsPath = null)
    {
        var platform = new WindowsHeadlessCollectorProvider(createSource, createTraffic);
        var drives = ReadDrives(settingsPath);
        _runtime = new HeadlessRuntime(platform.CreateSource, platform.IdentityPolicy, clock, interval,
            platform.CreateTraffic, idleTimeout, drives.Primary, drives.Secondary);
    }

    internal static (string? Primary, string? Secondary) ReadDrives(string? path)
    {
        if (!Path.IsPathFullyQualified(path ?? string.Empty)) return default;
        try
        {
            using var stream = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1024 * 1024) return default;
            using var settings = JsonDocument.Parse(stream);
            var root = settings.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return default;
            var primary = Drive(root, "PrimaryDrive");
            var secondary = Drive(root, "SecondaryDrive");
            var system = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
            return (primary, string.Equals(primary ?? system, secondary, StringComparison.OrdinalIgnoreCase)
                ? null : secondary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return default;
        }

        static string? Drive(JsonElement root, string key) =>
            root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString() is [var letter, ':'] && char.IsAsciiLetter(letter)
                ? $"{char.ToUpperInvariant(letter)}:" : null;
    }

    public Task StartAsync(CancellationToken cancellationToken) => _runtime.StartAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => _runtime.StopAsync(cancellationToken);
    public ValueTask DisposeAsync() => _runtime.DisposeAsync();

    internal HeadlessRuntime Runtime => _runtime;

}
