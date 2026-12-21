using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
[Category("Integration")]
public sealed class StoppedServiceCharacterizationTests
{
    private static readonly Func<string?, string?, uint, SafeScHandle> OpenManager =
        NativeService.OpenScManager;

    private static readonly Func<SafeScHandle, string, uint, SafeScHandle> OpenService =
        NativeService.OpenService;

    private static readonly Func<SafeScHandle, ServiceStatusProcess> Status =
        NativeService.Status;

    private static readonly Action<SafeScHandle, CancellationToken> Stop =
        NativeService.Stop;

    [Test]
    public void AlreadyStoppedServiceReturnsIdempotentlyWithQueryOnlyAccessAndCallerOwnership()
    {
        using var manager = OpenManager(null, null, 1);
        Assert.That(manager.IsInvalid, Is.False);
        using var service = OpenService(manager, "RemoteRegistry", 4);
        if (service.IsInvalid) Assert.Ignore("A query-only RemoteRegistry handle is unavailable on this installation.");
        if (Status(service).State != 1) Assert.Ignore("This case requires an already stopped RemoteRegistry service.");
        Stop(service, CancellationToken.None);
        Stop(service, CancellationToken.None);
        Assert.That(Status(service).State, Is.EqualTo(1));
        Assert.That(service.IsClosed, Is.False);
        Assert.That(service.IsInvalid, Is.False);
        Assert.That(manager.IsClosed, Is.False);
    }

}
