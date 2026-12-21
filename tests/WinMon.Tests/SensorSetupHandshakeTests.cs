extern alias SensorSetup;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;
using Helper = SensorSetup::WinMon.NetworkSetup;
using HelperPackage = SensorSetup::MonCore.Windows.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class SensorSetupHandshakeTests
{
    [TestCase(false, SensorMonitoringState.RestartRequired)]
    [TestCase(true, SensorMonitoringState.PawnIoSetupPending)]
    [Category("Integration")]
    public async Task PawnIoReplyReachesClientBeforeServiceDeployment(bool installerPending,
        SensorMonitoringState expected)
    {
        var name = ProtectedServiceEndpoints.Sensor.SetupPipePrefix + Guid.NewGuid().ToString("N");
        var nonce = new string('a', 64);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var lease = new MemoryStream();
        var installerExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var installerDeadline = new CancellationTokenSource();
        installerDeadline.Cancel();
        using var files = new TempPackageFiles();
        using var package = CreatePackage(files);
        var host = new Helper.SetupHost
        {
            PrepareParent = () => { },
            AcquireLock = (_, _) => Task.FromResult<IDisposable>(lease),
            EnsureOwnedOrAbsent = () => { },
            EnsureSensorPrerequisite = (_, reportPending, _) => installerPending
                ? Helper.PawnIoInstaller.WaitForInstallerAsync(installerExit.Task, reportPending,
                    installerDeadline.Token)
                : Helper.PawnIoInstaller.EnsureInstalledAsync(() => false, _ => Task.FromResult(3010), deadline.Token),
            CaptureState = () => throw new AssertionException("Service provisioning started.")
        };
        var invocation = Helper.SetupArguments.Parse(["--pipe", name, "--token", nonce]);
        var connected = pipe.WaitForConnectionAsync(deadline.Token);
        var handshake = Helper.Program.RunHandshakeAsync(invocation, () => package, host);
        try
        {
            if (await Task.WhenAny(connected, handshake) == handshake) await handshake;
            await connected;
            await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupRequest(NetworkSetupWire.Version, nonce, "install"),
                NetworkSetupWireJsonContext.Default.NetworkSetupRequest, deadline.Token);
            await using var client = new CpuTemperatureClient(_ => throw new IOException("No installed service."),
                (_, _, token) => NetworkSetupBroker.Sensor.ExpectAsync(pipe, "ready", token), () => true);
            var result = await client.ChangeAsync(true, deadline.Token);
            Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(false, expected)));
            if (installerPending)
            {
                Assert.That(lease.CanRead, Is.True);
                Assert.That(handshake.IsCompleted, Is.False);
                installerExit.SetResult();
                Assert.CatchAsync<OperationCanceledException>(async () => await handshake.WaitAsync(deadline.Token));
            }
            else
            {
                var failure =
                    Assert.ThrowsAsync<Helper.SetupFailure>(async () => await handshake.WaitAsync(deadline.Token));
                Assert.That(failure!.ErrorCode, Is.EqualTo(3010));
            }

            Assert.That(lease.CanRead, Is.False);
        }
        finally
        {
            installerExit.TrySetResult();
            await pipe.DisposeAsync();
            try
            {
                await handshake.WaitAsync(deadline.Token);
            }
            catch (Exception)
            {
                /* The expected handshake failure is asserted above. */
            }
        }
    }

    [Test]
    public async Task CancelledElevationWaitDisposesALateProcess()
    {
        using var token = new CancellationTokenSource();
        using var process = new ObservedProcess();
        var launch = new TaskCompletionSource<Process>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = SetupHelperLaunch.AwaitAsync(launch.Task, token.Token);
        token.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await waiting);
        launch.SetResult(process);
        await process.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class ObservedProcess : Process
    {
        internal TaskCompletionSource Disposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Disposal.TrySetResult();
        }
    }

    private static HelperPackage.NetworkSetupPackage CreatePackage(TempPackageFiles files)
    {
        var manifest = new HelperPackage.NetworkSetupManifest(1, "5.2.3", "win-x64", NetworkSetupWire.Version,
            new("WinMon.SensorSetup.exe", "", 0), new("sensor-service.zip", "", 0));
        // This owned fixture never reaches extraction or signature verification.
        var constructor = typeof(HelperPackage.NetworkSetupPackage)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        return (HelperPackage.NetworkSetupPackage)constructor.Invoke([
            manifest, files.Open("helper"), files.Open("archive")
        ]);
    }

    private sealed class TempPackageFiles : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("WinMon-sensor-handshake-").FullName;

        internal FileStream Open(string name)
        {
            return File.Create(Path.Combine(_root, name));
        }

        public void Dispose()
        {
            Directory.Delete(_root, true);
        }
    }
}