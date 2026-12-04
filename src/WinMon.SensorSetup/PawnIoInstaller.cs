using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal static class PawnIoInstaller
{
    internal const string FailurePhase = "pawnio";

    internal static Task EnsureInstalledAsync(string installDirectory, Func<Task>? reportPending,
        CancellationToken token)
    {
        return EnsureInstalledAsync(PawnIoPrerequisite.IsInstalled,
            ct => RunInstallerAsync(installDirectory, reportPending, ct), token);
    }

    internal static async Task EnsureInstalledAsync(Func<bool> isInstalled, Func<CancellationToken, Task<int>> install,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (isInstalled()) return;
            var exitCode = await install(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (exitCode != 0) throw new SetupFailure(FailurePhase, exitCode);
            if (!isInstalled()) throw new InvalidOperationException("PawnIO did not register after installation.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw SetupFailure.Wrap(FailurePhase, error);
        }
    }

    private static async Task<int> RunInstallerAsync(string installDirectory, Func<Task>? reportPending,
        CancellationToken token)
    {
        var assembly = typeof(PawnIoInstaller).Assembly;
        using var source = assembly.GetManifestResourceStream("WinMon.PawnIO.Setup.exe")
                           ?? throw new InvalidDataException("The signed PawnIO installer is unavailable.");
        using var metadata = assembly.GetManifestResourceStream("WinMon.PawnIO.json")
                             ?? throw new InvalidDataException("The PawnIO installer pin is unavailable.");
        using var pin = await JsonDocument.ParseAsync(metadata, cancellationToken: token).ConfigureAwait(false);
        var expectedHash = pin.RootElement.GetProperty("sha256").GetString();
        var stage = SetupService.StagingPath("pawnio", installDirectory);
        ProtectedInstallation.CreateDirectory(stage);
        try
        {
            var path = Path.Combine(stage, "PawnIO_setup.exe");
            await StageInstallerAsync(source, path, token).ConfigureAwait(false);
            using var installer = File.OpenRead(path);
            await VerifyInstallerHashAsync(installer, expectedHash, token).ConfigureAwait(false);
            using var process = StartInstaller(path, stage, token);
            await WaitForInstallerAsync(process.WaitForExitAsync(), reportPending, token).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            CleanStagingDirectory(stage);
        }
    }

    private static async Task StageInstallerAsync(Stream source, string path, CancellationToken token)
    {
        await using var destination = ProtectedInstallation.CreateFile(path, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
        await source.CopyToAsync(destination, token).ConfigureAwait(false);
    }

    internal static async Task VerifyInstallerHashAsync(Stream installer, string? expectedHash, CancellationToken token)
    {
        var hash = await SHA256.HashDataAsync(installer, token).ConfigureAwait(false);
        if (!string.Equals(expectedHash, Convert.ToHexString(hash), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PawnIO installer SHA-256 mismatch.");
    }

    private static Process StartInstaller(string path, string stage, CancellationToken token)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, WorkingDirectory = stage, CreateNoWindow = true,
            Arguments = "-install -silent"
        };
        start.Environment["TEMP"] = stage;
        start.Environment["TMP"] = stage;
        token.ThrowIfCancellationRequested();
        return Process.Start(start) ?? throw new InvalidOperationException("PawnIO setup did not start.");
    }

    private static void CleanStagingDirectory(string stage)
    {
        try
        {
            Directory.Delete(stage, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon could not clean up PawnIO setup files: {0}", error);
        }
    }

    internal static async Task WaitForInstallerAsync(Task installerExit, Func<Task>? reportPending,
        CancellationToken token)
    {
        try
        {
            await installerExit.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !installerExit.IsCompleted)
        {
            try
            {
                if (reportPending is not null) await reportPending().ConfigureAwait(false);
            }
            finally
            {
                // Retain the setup lock and staging until the machine-wide installer exits.
                await installerExit.ConfigureAwait(false);
            }

            throw;
        }
    }
}