using System.Diagnostics;
using NUnit.Framework;

namespace WinMon.NetworkService.Tests;

[TestFixture]
public sealed class ProcessOwnerProbeTests
{
    [Test]
    [Category("Integration")]
    public void TryRead_ReturnsCurrentProcessLifetimeAndUserSid()
    {
        using var process = Process.GetCurrentProcess();

        var read = ProcessOwnerProbe.Instance.TryRead(process.Id, out var owner);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.True);
            Assert.That(owner.ProcessId, Is.EqualTo(process.Id));
            Assert.That(owner.CreationTicks, Is.EqualTo(process.StartTime.ToUniversalTime().ToFileTimeUtc()));
            Assert.That(owner.Sid, Is.Not.Empty);
            Assert.That(ProcessOwnerProbe.Instance.ReadCreation(process.Id, out var created),
                Is.EqualTo(ProcessCreationStatus.Running));
            Assert.That(created, Is.EqualTo(owner.CreationTicks));
        });
    }

    [Test]
    public void TryRead_RejectsInvalidPid()
    {
        Assert.That(ProcessOwnerProbe.Instance.TryRead(-1, out _), Is.False);
    }
}