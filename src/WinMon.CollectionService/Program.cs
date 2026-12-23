using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.CollectionService;

internal static class Program
{
    internal static int Main(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (args.Length != 0 || !IsCollectionAccount(identity.User))
            return 1;
        using var service = new CollectionService();
        ServiceBase.Run(service);
        return service.ExitCode;
    }

    private static bool IsCollectionAccount(SecurityIdentifier? user)
    {
        try
        {
            return user == (SecurityIdentifier)new NTAccount(BackgroundCollection.ServiceAccount)
                .Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException)
        {
            return false;
        }
    }
}

internal sealed class CollectionService : ServiceBase
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _worker;
    private readonly CollectionPowerState _power = new();

    internal CollectionService()
    {
        ServiceName = BackgroundCollection.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] args)
    {
        _ = ProtectedServicePolicy.LoadAllowedUsers(ProtectedServiceEndpoints.Collection);
        _worker = Task.Run(async () =>
        {
            try { await CollectAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception error) when (_stop.IsCancellationRequested)
            {
                ExitCode = 1;
                Trace.TraceError("Background collection final checkpoint failed: {0}", error);
            }
            catch (Exception error)
            {
                Trace.TraceError("Background collection failed: {0}", error);
                // Exit as a failed service so SCM can apply its recovery policy.
                Environment.Exit(1);
            }
        });
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        _power.Observe(status);
        return true;
    }

    protected override void OnShutdown() => OnStop();

    protected override void OnStop()
    {
        _stop.Cancel();
        try { _worker?.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); }
        catch (System.TimeoutException) { ExitCode = 1; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _stop.Dispose();
        base.Dispose(disposing);
    }

    private Task CollectAsync(CancellationToken token) =>
        CollectionArchiveSession.RunAsync(new(BackgroundCollection.WriterLockPath, BackgroundCollection.HealthPath,
            BackgroundCollection.ArchivePath), () => new WindowsCollectionSamples(_power, CollectionSensorReader.Create()),
            TimeProvider.System, token, loadTraffic: (directory, cancel) => CollectionTrafficRecorder.LoadAsync(directory,
                CollectionTrafficRecorder.ConnectAllProcessesAsync, TimeProvider.System, cancel));

    internal sealed class WindowsCollectionSamples(CollectionPowerState power, CollectionSensorReader? sensors = null)
        : ICollectionSampleSource
    {
        private WindowsResourceTrendSampler _sampler = new();
        private string? _secondaryDrive = FindSecondaryDrive();

        // Service accounts have no interactive user's preferences. Use a stable machine-wide target.
        private static string? FindSecondaryDrive()
        {
            try
            {
                return SelectSecondaryDrive(Path.GetPathRoot(Environment.SystemDirectory)!,
                    DriveInfo.GetDrives().Select(d => (d.Name, d.DriveType)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        internal static string? SelectSecondaryDrive(string systemRoot,
            IEnumerable<(string Root, DriveType Type)> drives) =>
            drives.Where(d => d.Type == DriveType.Fixed && d.Root is [_, ':', '\\'] &&
                              char.IsAsciiLetter(d.Root[0]) &&
                              !d.Root.Equals(systemRoot, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Root[..2].ToUpperInvariant()).Order(StringComparer.Ordinal).FirstOrDefault();

        public MonitorSample? Read()
        {
            if (power.IsSuspended) return null;
            if (power.TakeReset())
            {
                _sampler.Dispose();
                _sampler = new WindowsResourceTrendSampler();
                _secondaryDrive = FindSecondaryDrive();
            }
            if (sensors is null) return _sampler.Sample(secondaryDrive: _secondaryDrive);
            var (cpu, fans) = sensors.Read(Stopwatch.GetTimestamp());
            return _sampler.Sample(cpu, fans, _secondaryDrive);
        }

        public void Dispose()
        {
            sensors?.Dispose();
            _sampler.Dispose();
        }
    }
}
