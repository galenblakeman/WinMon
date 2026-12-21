using NUnit.Framework;
using WinMon.NetworkSetup;
using WinMon.NetworkSetup.Tests;

namespace WinMon.SensorSetup.Tests;

[TestFixture]
public sealed class SensorSetupPathsTests
{
    [Test]
    public void SensorSetup_UsesItsOwnServiceAndInstallationNames()
    {
        var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinMon",
            "SensorMonitor");
        Assert.Multiple(() =>
        {
            Assert.That(SetupPaths.ServiceName, Is.EqualTo("WinMonSensorMonitor"));
            Assert.That(SetupPaths.ServiceExecutableName, Is.EqualTo("WinMon.SensorService.exe"));
            Assert.That(SetupPaths.SetupExecutableName, Is.EqualTo("WinMon.SensorSetup.exe"));
            Assert.That(SetupPaths.InstallDirectory, Is.EqualTo(install));
            Assert.That(SetupPaths.ServiceExecutable, Is.EqualTo(Path.Combine(install, "WinMon.SensorService.exe")));
            Assert.That(SetupPaths.InstalledSetupExecutable, Is.EqualTo(Path.Combine(install, "WinMon.SensorSetup.exe")));
            Assert.That(SetupPaths.Endpoint.SetupPipePrefix, Is.EqualTo("WinMon.SensorSetup."));
            Assert.That(SetupPaths.UninstallKey,
                Is.EqualTo(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinMonSensorMonitor"));
            Assert.That(SetupPaths.SiblingPrefix, Is.EqualTo(".SensorMonitor-"));
            Assert.That(SetupService.StagingPath("test"), Does.Contain(".SensorMonitor-test-"));
            Assert.That(InstalledFiles.Owner, Is.EqualTo("WinMonSensorMonitor.v1"));
            Assert.That(SetupPaths.Package.ArchiveFileName, Is.EqualTo("sensor-service.zip"));
        });
    }

    [Test]
    public void SensorSetup_OnlyAcceptsItsOwnHandshakePipePrefix()
    {
        var token = new string('a', 64);
        var pipeSuffix = new string('b', 32);
        Assert.DoesNotThrow(() =>
            SetupArguments.Parse(["--pipe", "WinMon.SensorSetup." + pipeSuffix, "--token", token]));
        Assert.Throws<ArgumentException>(() =>
            SetupArguments.Parse(["--pipe", "WinMon.NetworkSetup." + pipeSuffix, "--token", token]));
    }

    [TestCase(5)]
    [TestCase(3010)]
    public void PawnIoInstallerPreservesFailureAndRestartExitCodes(int exitCode)
    {
        var failure = Assert.ThrowsAsync<SetupFailure>(() => PawnIoInstaller.EnsureInstalledAsync(
            () => false, _ => Task.FromResult(exitCode), CancellationToken.None));
        Assert.That(failure!.Phase, Is.EqualTo("pawnio"));
        Assert.That(failure.ErrorCode, Is.EqualTo(exitCode));
    }

    [Test]
    public async Task RegisteredPawnIoSkipsInstaller()
    {
        await PawnIoInstaller.EnsureInstalledAsync(() => true,
            _ => throw new AssertionException("Installer called for a registered PawnIO package."),
            CancellationToken.None);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SuccessfulPawnIoExitRequiresRegistration(bool registers)
    {
        var installed = false;

        Task ProvisionAsync()
        {
            return PawnIoInstaller.EnsureInstalledAsync(() => installed, _ =>
            {
                installed = registers;
                return Task.FromResult(0);
            }, CancellationToken.None);
        }

        if (registers) await ProvisionAsync();
        else Assert.That(Assert.ThrowsAsync<SetupFailure>(ProvisionAsync)!.Phase, Is.EqualTo("pawnio"));
    }

    [TestCase("install", true)]
    [TestCase("remove", false)]
    public void SensorSetupChecksPawnIoBeforeReadingServiceStateOnlyForInstallation(string operation, bool expected)
    {
        var events = new List<string>();
        var lease = new RecordingLease(events);
        var host = SetupTestHost.Guarded with
        {
            InstallDirectory =
                Path.Combine(Path.GetTempPath(), $"WinMon-SensorSetup-{Guid.NewGuid():N}", "SensorMonitor"),
            PrepareParent = () => { },
            AcquireLock = (_, _) => Task.FromResult<IDisposable>(lease),
            EnsureOwnedOrAbsent = () => events.Add("verify"),
            EnsureSensorPrerequisite = (_, _, _) =>
            {
                events.Add("pawnio");
                return Task.CompletedTask;
            },
            CaptureState = () =>
            {
                events.Add("state");
                throw new IOException("Owned test stops before service changes.");
            }
        };

        var failure = Assert.ThrowsAsync<SetupFailure>(async () =>
            await SetupService.BeginAsync(operation, "S-1-5-21-1-2-3-1001", null!, CancellationToken.None, host));

        Assert.That(failure!.Phase, Is.EqualTo("prepare"));
        var expectedEvents = expected
            ? new[] { "verify", "pawnio", "state", "release" }
            : new[] { "verify", "state", "release" };
        Assert.That(events, Is.EqualTo(expectedEvents));
    }

    [Test]
    public async Task CancelledPawnIoWaitReportsPendingAndWaitsForTheInstallerExit()
    {
        var installer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var waiting = PawnIoInstaller.WaitForInstallerAsync(installer.Task, () =>
        {
            reported.TrySetResult();
            return Task.CompletedTask;
        }, cancel.Token);

        try
        {
            cancel.Cancel();
            await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(waiting.IsCompleted, Is.False);
        }
        finally
        {
            installer.TrySetResult();
        }

        var failure = Assert.CatchAsync<OperationCanceledException>(async () => await waiting);
        Assert.That(failure!.CancellationToken, Is.EqualTo(cancel.Token));
    }

    [Test]
    public async Task PawnIoPinRequiresExactInstallerBytesAndAcceptsEitherHexCase()
    {
        const string pin = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        using var original = new MemoryStream("abc"u8.ToArray());
        await PawnIoInstaller.VerifyInstallerHashAsync(original, pin.ToLowerInvariant(), CancellationToken.None);

        using var tampered = new MemoryStream("abd"u8.ToArray());
        Assert.That(async () => await PawnIoInstaller.VerifyInstallerHashAsync(tampered, pin, CancellationToken.None),
            Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("PawnIO installer SHA-256 mismatch."));
    }

    private sealed class RecordingLease(List<string> events) : IDisposable
    {
        public void Dispose()
        {
            events.Add("release");
        }
    }
}
