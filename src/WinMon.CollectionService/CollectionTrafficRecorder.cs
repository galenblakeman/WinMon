using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.CollectionService;

/// <summary>
/// Records hourly per-app network totals from the optional network service, one archive per Windows account, so
/// each account can read only its own apps. Collection continues without the service.
/// </summary>
internal sealed class CollectionTrafficRecorder
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan CheckpointInterval = TimeSpan.FromMinutes(5);
    private const ProcessNetworkQuality Lossy = ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded |
                                                ProcessNetworkQuality.Discontinuity;
    private readonly string _directory;
    private readonly Func<CancellationToken, Task<INetworkTrafficConnection>> _connect;
    private readonly TimeProvider _clock;
    private readonly Func<string, string?, FileStream> _create;
    private readonly Dictionary<string, (AppTrafficArchive Archive, string? Reader, bool Dirty)> _archives =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int, long), (long Received, long Sent)> _previous = [];
    private readonly object _gate = new();
    private Guid _generation;
    private long _lastQpc;
    private volatile bool _checkpointFailed;

    internal bool CheckpointFailed => _checkpointFailed;

    private CollectionTrafficRecorder(string directory, Func<CancellationToken, Task<INetworkTrafficConnection>> connect,
        TimeProvider clock, Func<string, string?, FileStream> create)
    {
        _directory = directory;
        _connect = connect;
        _clock = clock;
        _create = create;
    }

    /// <summary>Loads saved archives. Call while holding the collection writer lock.</summary>
    internal static async Task<CollectionTrafficRecorder> LoadAsync(string directory,
        Func<CancellationToken, Task<INetworkTrafficConnection>> connect, TimeProvider clock, CancellationToken token,
        Func<string, string?, FileStream>? create = null)
    {
        var recorder = new CollectionTrafficRecorder(directory, connect, clock, create ?? CreateProtected);
        foreach (var path in Directory.EnumerateFiles(directory, "app-traffic-*.json.gz"))
        {
            var name = Path.GetFileName(path);
            if (!BackgroundCollection.IsAppTrafficFile(name)) continue;
            AppTrafficArchive archive;
            try
            {
                archive = await AppTrafficArchive.LoadAsync(path, ProcessIdentityPolicy.Windows.Comparer, token)
                    .ConfigureAwait(false);
            }
            catch (InvalidDataException error)
            {
                // Like the trend archive, a damaged file is kept aside so recording can restart.
                Trace.TraceWarning("Background app traffic is damaged and was set aside: {0}", error);
                File.Move(path, path + ".invalid-" + Guid.NewGuid().ToString("N"));
                continue;
            }

            recorder._archives[name] = (archive, Reader(name), false);
        }

        return recorder;
    }

    internal static Task<INetworkTrafficConnection> ConnectAllProcessesAsync(CancellationToken token) =>
        Task.FromResult<INetworkTrafficConnection>(new AllProcesses());

    internal async Task RunAsync(CancellationToken token)
    {
        var warned = false;
        var lastCheckpoint = _clock.GetTimestamp();
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var connection = await _connect(token).ConfigureAwait(false);
                await connection.SubscribeAsync(token).ConfigureAwait(false);
                warned = false;
                for (;;)
                {
                    Observe(await connection.SnapshotAsync(token).ConfigureAwait(false), _clock.GetUtcNow());
                    if (_clock.GetElapsedTime(lastCheckpoint) >= CheckpointInterval)
                    {
                        await SaveAsync(token).ConfigureAwait(false);
                        lastCheckpoint = _clock.GetTimestamp();
                    }

                    await Task.Delay(PollInterval, _clock, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or Win32Exception or InvalidOperationException or JsonException
                                              or TimeoutException or OperationCanceledException)
            {
                lock (_gate) _generation = Guid.Empty;
                // The network service is optional, so a missing service is logged once rather than every retry.
                if (!warned) Trace.TraceWarning("Background app traffic is unavailable: {0}", error.Message);
                warned = true;
            }

            try { await Task.Delay(RetryDelay, _clock, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Adds the traffic since the previous snapshot of the same service generation.</summary>
    internal void Observe(ProcessNetworkSnapshot snapshot, DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            var seconds = snapshot.Generation == _generation && snapshot.Frequency > 0
                ? (snapshot.TimestampQpc - _lastQpc) / (double)snapshot.Frequency
                : 0;
            var usable = !snapshot.Quality.HasFlag(ProcessNetworkQuality.Unavailable) &&
                         snapshot.Generation != Guid.Empty;
            var incomplete = (snapshot.Quality & Lossy) != 0;
            var apps = new Dictionary<string, List<AppTrafficApp>>(StringComparer.OrdinalIgnoreCase);
            var current = new Dictionary<(int, long), (long Received, long Sent)>();
            foreach (var reading in usable ? snapshot.Processes : Array.Empty<ProcessNetworkReading>())
            {
                var identity = (reading.ProcessId, reading.CreationTicks);
                current[identity] = (reading.ReceivedBytes, reading.SentBytes);
                if (reading.OwnerSid is null) continue;
                var (received, sent) = _previous.TryGetValue(identity, out var prior)
                    ? (reading.ReceivedBytes - prior.Received, reading.SentBytes - prior.Sent)
                    : (reading.ReceivedBytes, reading.SentBytes);
                var file = BackgroundCollection.AppTrafficFileName(reading.OwnerSid);
                if (!apps.TryGetValue(file, out var list)) apps[file] = list = [];
                if (received < 0 || sent < 0)
                {
                    incomplete = true;
                    continue;
                }

                var key = reading.ImagePath ?? "";
                list.Add(new AppTrafficApp(key, key.Length == 0 ? "" : Path.GetFileName(key), received, sent));
            }

            _previous.Clear();
            foreach (var pair in current) _previous[pair.Key] = pair.Value;
            _generation = usable ? snapshot.Generation : Guid.Empty;
            _lastQpc = snapshot.TimestampQpc;
            // The first snapshot of a generation is only a baseline; later gaps stay unobserved.
            if (!usable || seconds is <= 0 or > 60) return;

            foreach (var file in apps.Keys.Where(file => !_archives.ContainsKey(file)).ToArray())
                _archives[file] = (new AppTrafficArchive(ProcessIdentityPolicy.Windows.Comparer), Reader(file), false);
            foreach (var file in _archives.Keys.ToArray())
            {
                var entry = _archives[file];
                entry.Archive.Add(utcNow, seconds, incomplete, apps.GetValueOrDefault(file) ?? []);
                _archives[file] = entry with { Dirty = true };
            }
        }
    }

    internal Task FlushAsync() => SaveAsync(CancellationToken.None);

    private async Task SaveAsync(CancellationToken token)
    {
        List<(string Name, AppTrafficArchiveState State, string? Reader)> pending;
        lock (_gate)
        {
            pending = _archives.Where(pair => pair.Value.Dirty)
                .Select(pair => (pair.Key, pair.Value.Archive.Snapshot(), pair.Value.Reader)).ToList();
            foreach (var (name, _, _) in pending) _archives[name] = _archives[name] with { Dirty = false };
        }

        var failed = false;
        foreach (var (name, state, reader) in pending)
        {
            try
            {
                await AppTrafficArchive.SaveAsync(Path.Combine(_directory, name), state,
                    temporary => _create(temporary, reader), token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                failed = true;
                lock (_gate) _archives[name] = _archives[name] with { Dirty = true };
                Trace.TraceWarning("Background app traffic checkpoint failed: {0}", error);
            }
        }

        _checkpointFailed = failed;
    }

    // The account whose file this is; the system file is readable by Administrators only.
    private static string? Reader(string fileName)
    {
        var owner = fileName["app-traffic-".Length..^".json.gz".Length];
        return BackgroundCollection.IsUserAccount(owner) ? owner : null;
    }

    /// <summary>
    /// Creates a file readable only by its account and Administrators. The service cannot change permissions
    /// afterwards, so they are set here, and the atomic rename keeps them.
    /// </summary>
    internal static FileStream CreateProtected(string path, string? reader)
    {
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadData,
            FileShare.None, 4096, FileOptions.Asynchronous, Security(reader));
    }

    internal static FileSecurity Security(string? reader)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(BackgroundCollection.ServiceSid), FileSystemRights.Modify,
            AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier("S-1-3-4"), FileSystemRights.ReadPermissions,
            AccessControlType.Allow));
        if (reader is not null)
            security.AddAccessRule(new(new SecurityIdentifier(reader), FileSystemRights.Read, AccessControlType.Allow));
        return security;
    }

    /// <summary>Subscribes to every account's traffic, which the network service allows the collector SID.</summary>
    private sealed class AllProcesses : INetworkTrafficConnection
    {
        private NetworkServiceClient? _client;

        public async Task SubscribeAsync(CancellationToken token)
        {
            _client = await NetworkServiceClient.ConnectAsync(token).ConfigureAwait(false);
            await _client.SubscribeAsync(true, token).ConfigureAwait(false);
        }

        public Task<ProcessNetworkSnapshot> SnapshotAsync(CancellationToken token) =>
            (_client ?? throw new InvalidOperationException("Subscribe before reading traffic.")).SnapshotAsync(token);

        public ValueTask DisposeAsync() => _client?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
