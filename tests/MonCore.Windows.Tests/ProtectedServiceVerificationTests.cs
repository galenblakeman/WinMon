using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class ProtectedServiceVerificationTests
{
    private static readonly ProtectedServiceEndpoint Endpoint = ProtectedServiceEndpoints.Sensor;

    private static readonly ProtectedServiceEndpoint[] Endpoints =
        [ProtectedServiceEndpoints.Network, ProtectedServiceEndpoints.Sensor];

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void LocalSystemCheck_MatchesCurrentProcessIdentity()
    {
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        Assert.That(ProtectedServiceIdentity.IsLocalSystem(process.SafeHandle, Endpoint, null!),
            Is.EqualTo(identity.IsSystem));
        Assert.That(process.SafeHandle.IsClosed, Is.False);
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void LocalSystemCheck_RejectsInvalidProcessHandle()
    {
        using var process = new SafeProcessHandle(IntPtr.Zero, false);
        Assert.That(ProtectedServiceIdentity.IsLocalSystem(process, Endpoint, null!), Is.False);
        Assert.That(process.IsClosed, Is.False);
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void ProcessOpenFailureKeepsItsNativeError()
    {
        var failure = Assert.Throws<Win32Exception>(() =>
            ProtectedServiceIdentity.NativeVerificationOperations.Instance.OpenProcess(0));
        Assert.That(failure!.NativeErrorCode, Is.EqualTo(87));
        Assert.That(failure.Message, Does.StartWith("Cannot inspect privileged service process."));
    }

    [TestCaseSource(nameof(Endpoints))]
    [NUnit.Framework.Category("Integration")]
    public async Task Verify_RejectsUnrelatedLocalPipeWithoutReadingIt(ProtectedServiceEndpoint endpoint)
    {
        var name = "WinMon-identity-test-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var accepted = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await accepted;
        Assert.That(ProtectedServiceIdentity.GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverId),
            Is.True);
        Assert.That(serverId, Is.EqualTo((uint)Environment.ProcessId));
        Exception? failure = null;
        try
        {
            ProtectedServiceIdentity.Verify(endpoint, client.SafePipeHandle);
        }
        catch (UnauthorizedAccessException exception)
        {
            failure = exception;
        }
        catch (InvalidOperationException exception)
        {
            failure = exception;
        }

        Assert.That(failure, Is.Not.Null);
        Assert.That(client.IsConnected, Is.True);
        Assert.That(client.SafePipeHandle.IsClosed, Is.False);
        byte[] marker = [19, 41, 73];
        var received = new byte[marker.Length];
        var receive = client.ReadExactlyAsync(received, timeout.Token);
        await server.WriteAsync(marker, timeout.Token);
        await receive;
        Assert.That(received, Is.EqualTo(marker));
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    [Explicit("Requires the running protected WinMon network service and pipe access.")]
    public async Task InstalledServicePipeIdentityAndScmPidAgreeWithoutProtocolRequests()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var pipe =
            await NetworkServiceClient.ConnectProtectedPipeAsync(NetworkServiceProtocol.PipeName, timeout.Token);
        Assert.That(ProtectedServiceIdentity.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var before), Is.True);
        Assert.That(before, Is.Not.EqualTo((uint)Environment.ProcessId));
        Assert.That(before, Is.GreaterThan(0));

        Assert.DoesNotThrow(() => ProtectedServiceIdentity.Verify(ProtectedServiceEndpoints.Network,
            pipe.SafePipeHandle));
        var observation = NetworkServiceProcess.Read();

        Assert.That(observation.Unreadable, Is.False);
        Assert.That(observation.ProcessId, Is.EqualTo(checked((int)before)));
        Assert.That(ProtectedServiceIdentity.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var after), Is.True);
        Assert.That(after, Is.EqualTo(before));
        Assert.That(pipe.SafePipeHandle.IsClosed, Is.False);
        Assert.That(pipe.IsConnected, Is.True);
    }

    [Test]
    public void Verify_DefaultBoundaryRejectsInvalidPipeAndNullEndpoint()
    {
        using var pipe = new SafePipeHandle(IntPtr.Zero, false);
        Assert.That(Assert.Throws<ArgumentNullException>(() => ProtectedServiceIdentity.Verify(null!, pipe))!.ParamName,
            Is.EqualTo("endpoint"));
        Assert.That(
            Assert.Throws<UnauthorizedAccessException>(() => ProtectedServiceIdentity.Verify(Endpoint, pipe))!.Message,
            Is.EqualTo("Cannot identify privileged service pipe server."));
        Assert.That(pipe.IsClosed, Is.False);
    }

    [Test]
    public void Verify_DefaultBoundaryKeepsInteropErrorsForClosedAndNullPipes()
    {
        var closed = new SafePipeHandle(IntPtr.Zero, false);
        closed.Dispose();
        Assert.That(Assert.Throws<ObjectDisposedException>(() => ProtectedServiceIdentity.Verify(Endpoint, closed))!
            .ObjectName, Is.EqualTo("Microsoft.Win32.SafeHandles.SafePipeHandle"));
        Assert.That(Assert.Throws<ArgumentNullException>(() => ProtectedServiceIdentity.Verify(Endpoint, null!))!
            .ParamName, Is.EqualTo("pHandle"));
    }

    [Test]
    public void Verify_AcceptsStableIdentityAndDisposesBothScopes()
    {
        using var pipe = new SafePipeHandle(IntPtr.Zero, false);
        var operations = new Operations();
        ProtectedServiceIdentity.Verify(Endpoint, pipe, operations);
        Assert.Multiple(() =>
        {
            Assert.That(operations.Calls,
                Is.EqualTo(new[]
                {
                    "pipe", "service", "trust", "status", "process", "times", "system", "status", "times",
                    "dispose process", "dispose service"
                }));
            Assert.That(pipe.IsClosed, Is.False);
        });
    }

    [TestCase("pipe", "Cannot identify privileged service pipe server.")]
    [TestCase("zero", "Cannot identify privileged service pipe server.")]
    [TestCase("trust", "Registered service configuration is not trusted.")]
    [TestCase("state", "Service pipe is not owned by the registered service.")]
    [TestCase("pid", "Service pipe is not owned by the registered service.")]
    [TestCase("initial times", "Service process is no longer running.")]
    [TestCase("initial exit", "Service process is no longer running.")]
    [TestCase("system", "Service identity changed.")]
    [TestCase("recheck times", "Service identity changed.")]
    [TestCase("recheck exit", "Service identity changed.")]
    [TestCase("creation", "Service identity changed.")]
    [TestCase("recheck state", "Service identity changed.")]
    [TestCase("recheck pid", "Service identity changed.")]
    public void Verify_RejectsUntrustedOrChangedIdentity(string failure, string message)
    {
        using var pipe = new SafePipeHandle(IntPtr.Zero, false);
        var operations = new Operations { Failure = failure };
        Assert.That(
            Assert.Throws<UnauthorizedAccessException>(() =>
                ProtectedServiceIdentity.Verify(Endpoint, pipe, operations))!.Message,
            Is.EqualTo(message));
        Assert.That(operations.Calls.Contains("dispose service"), Is.EqualTo(failure is not ("pipe" or "zero")));
        Assert.That(operations.Calls.Contains("dispose process"),
            Is.EqualTo(failure is not ("pipe" or "zero" or "trust" or "state" or "pid")));
        Assert.That(pipe.IsClosed, Is.False);
    }

    [Test]
    public void Verify_ProcessOpenFailureDisposesServiceAndPreservesError()
    {
        using var pipe = new SafePipeHandle(IntPtr.Zero, false);
        var operations = new Operations { Failure = "open process" };
        var error = Assert.Throws<Win32Exception>(() => ProtectedServiceIdentity.Verify(Endpoint, pipe, operations));
        Assert.That(error!.NativeErrorCode, Is.EqualTo(5));
        Assert.That(operations.Calls.Last(), Is.EqualTo("dispose service"));
    }

    private sealed class Operations : ProtectedServiceIdentity.IVerificationOperations,
        ProtectedServiceIdentity.IVerificationService, ProtectedServiceIdentity.IVerificationProcess
    {
        public string? Failure { get; init; }
        public List<string> Calls { get; } = [];
        private int _statuses;
        private int _times;
        private bool _processOpened;

        public bool GetPipeProcessId(SafePipeHandle pipe, out uint processId)
        {
            Calls.Add("pipe");
            processId = Failure == "zero" ? 0u : 42u;
            return Failure != "pipe";
        }

        public ProtectedServiceIdentity.IVerificationService OpenService(ProtectedServiceEndpoint endpoint)
        {
            Calls.Add("service");
            return this;
        }

        public bool IsTrusted(ProtectedServiceEndpoint endpoint)
        {
            Calls.Add("trust");
            return Failure != "trust";
        }

        public (uint State, uint ProcessId) Status()
        {
            Calls.Add("status");
            _statuses++;
            return ((Failure == "state" && _statuses == 1) || (Failure == "recheck state" && _statuses == 2) ? 1u : 4u,
                (Failure == "pid" && _statuses == 1) || (Failure == "recheck pid" && _statuses == 2) ? 43u : 42u);
        }

        public ProtectedServiceIdentity.IVerificationProcess OpenProcess(uint processId)
        {
            Calls.Add("process");
            Assert.That(processId, Is.EqualTo(42));
            if (Failure == "open process") throw new Win32Exception(5);
            _processOpened = true;
            return this;
        }

        public bool Times(out long creation, out long exit)
        {
            Calls.Add("times");
            _times++;
            creation = Failure == "creation" && _times == 2 ? 101 : 100;
            exit = (Failure == "initial exit" && _times == 1) || (Failure == "recheck exit" && _times == 2) ? 1 : 0;
            return !((Failure == "initial times" && _times == 1) || (Failure == "recheck times" && _times == 2));
        }

        public bool IsLocalSystem(ProtectedServiceEndpoint endpoint,
            ProtectedServiceIdentity.IVerificationService service)
        {
            Calls.Add("system");
            return Failure != "system";
        }

        void IDisposable.Dispose()
        {
            Calls.Add(_processOpened ? "dispose process" : "dispose service");
            _processOpened = false;
        }
    }
}