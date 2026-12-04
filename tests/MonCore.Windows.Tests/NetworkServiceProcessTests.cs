using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class NetworkServiceProcessTests
{
    [Test]
    [Category("Integration")]
    public void Read_DefaultBoundaryReturnsAConsistentObservation()
    {
        var observation = NetworkServiceProcess.Read();
        if (observation.ProcessId is { } pid)
        {
            Assert.That(pid, Is.GreaterThan(0));
            Assert.That(observation.Unreadable, Is.False);
        }
    }

    [TestCase(false, 0, false, 0u, 0u, null, true)]
    [TestCase(true, 1060, false, 0u, 0u, null, false)]
    [TestCase(true, 5, false, 0u, 0u, null, true)]
    [TestCase(true, 0, false, 0u, 0u, null, true)]
    [TestCase(true, 0, true, 1u, 42u, null, false)]
    [TestCase(true, 0, true, 4u, 0u, null, false)]
    [TestCase(true, 0, true, 4u, 42u, 42, false)]
    [TestCase(true, 0, true, 2u, 42u, 42, false)]
    public void Read_DistinguishesUnavailableMissingStoppedAndRunning(
        bool managerValid, int openError, bool querySucceeded, uint state, uint processId, int? expectedPid,
        bool unreadable)
    {
        var manager = new NetworkServiceProcess.Handle(managerValid ? new IntPtr(1) : IntPtr.Zero);
        var service = new NetworkServiceProcess.Handle(openError == 0 ? new IntPtr(2) : IntPtr.Zero);
        var opened = false;
        var queried = false;
        var result = NetworkServiceProcess.Read(() => manager, actual =>
        {
            Assert.That(actual, Is.SameAs(manager));
            opened = true;
            return (service, openError);
        }, actual =>
        {
            Assert.That(actual, Is.SameAs(service));
            queried = true;
            return (querySucceeded, state, processId);
        });
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(new NetworkServiceProcessStatus(expectedPid, unreadable)));
            Assert.That(manager.IsClosed, Is.True);
            Assert.That(opened, Is.EqualTo(managerValid));
            Assert.That(queried, Is.EqualTo(managerValid && openError == 0));
            if (managerValid) Assert.That(service.IsClosed, Is.True);
        });
        if (!managerValid) service.Dispose();
    }

    [Test]
    public void Read_RejectsAnOutOfRangeProcessIdAndClosesBothHandles()
    {
        var manager = new NetworkServiceProcess.Handle(new IntPtr(1));
        var service = new NetworkServiceProcess.Handle(new IntPtr(2));
        Assert.Throws<OverflowException>(() => NetworkServiceProcess.Read(() => manager,
            _ => (service, 0), _ => (true, 4, uint.MaxValue)));
        Assert.That(manager.IsClosed, Is.True);
        Assert.That(service.IsClosed, Is.True);
    }
}