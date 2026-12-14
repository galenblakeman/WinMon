using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

internal static class BackgroundCollectionController
{
    internal readonly record struct State(bool Exists, bool Enabled, bool Running, bool Starting, bool Inaccessible);

    internal static bool UpdateAvailable
    {
        get
        {
            try
            {
                return NetworkSetupBroker.CollectionAvailable &&
                       ProtectedServiceEndpoints.Collection.IsInstalledOlderThan(
                           typeof(BackgroundCollectionController).Assembly.GetName().Version!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                return false;
            }
        }
    }

    internal static bool RepairNeeded => UpdateAvailable ||
        NetworkSetupBroker.CollectionAvailable &&
        File.Exists(ProtectedServiceEndpoints.Collection.InstalledServiceExecutable) &&
        !File.Exists(Path.Combine(ProtectedServiceEndpoints.Collection.InstallDirectory, "installed-files.json"));

    internal static bool IsFresh(DateTimeOffset sample, TimeSpan maximumAge, DateTimeOffset now)
    {
        var age = now - sample;
        return age >= TimeSpan.Zero && age < maximumAge;
    }

    internal static State ReadState()
    {
        using var service = new ServiceController(BackgroundCollection.ServiceName);
        try
        {
            var status = service.Status;
            return new(true, service.StartType == ServiceStartMode.Automatic,
                status == ServiceControllerStatus.Running, status == ServiceControllerStatus.StartPending, false);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return default;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return new(false, false, false, false, true);
        }
    }

    internal static Task ApplyAsync(string operation, CancellationToken token)
    {
        return new NetworkSetupBroker(collection: true).RunAsync(operation,
            VerificationFor(operation, VerifyInstallationAsync), token);
    }

    internal static Func<CancellationToken, Task> VerificationFor(string operation,
        Func<CancellationToken, Task> verifyInstall) =>
        operation is "install" or "enable" ? verifyInstall : static _ => Task.CompletedTask;

    internal static Task<bool> UpdateNeededAsync(CancellationToken token) =>
        Task.Run(static () => UpdateAvailable && ReadState().Enabled, token);

    internal static async Task RefreshAfterUpdateAsync(bool diagnostic, Func<bool> expectedRestart,
        Func<CancellationToken, Task<bool>> updateNeeded, Func<bool> closing,
        Func<CancellationToken, Task> install, CancellationToken token)
    {
        if (diagnostic || !expectedRestart()) return;
        try
        {
            if (await updateNeeded(token) && !closing()) await install(token);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Background collection update did not complete: {0}", error);
        }
    }
    private static Task VerifyInstallationAsync(CancellationToken token) =>
        WaitForFreshCollectionAsync(ReadReadinessAsync, TimeProvider.System,
            static cancellation => Task.Delay(500, cancellation), token);

    private static async Task<bool> ReadReadinessAsync(CancellationToken token)
    {
        var health = await BackgroundCollection.ReadHealthAsync(token).ConfigureAwait(false);
        return HasFreshArchive(ReadState(), health, DateTimeOffset.UtcNow,
            static () => File.Exists(BackgroundCollection.ArchivePath));
    }

    internal static bool HasFreshArchive(State service, (DateTimeOffset LastSample, bool CheckpointFailed)? health,
        DateTimeOffset now, Func<bool> archiveExists) =>
        service.Running && health is { CheckpointFailed: false } reading &&
        IsFresh(reading.LastSample, TimeSpan.FromSeconds(10), now) && archiveExists();

    internal static async Task WaitForFreshCollectionAsync(Func<CancellationToken, Task<bool>> ready,
        TimeProvider clock, Func<CancellationToken, Task> wait, CancellationToken token)
    {
        // A running SCM entry can still be waiting on the archive or inaccessible counters.
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < TimeSpan.FromSeconds(20))
        {
            if (await ready(token).ConfigureAwait(false)) return;
            await wait(token).ConfigureAwait(false);
        }

        throw new System.TimeoutException("The collection service did not publish a fresh reading.");
    }
}
