using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

public sealed class ProcessExitOpenRetryTests
{
    [Test]
    public void NormalOpenDoesNotEnablePrivilegeAndTransfersTheHandleToItsCaller()
    {
        using var handle = new SafeProcessHandle(new IntPtr(123), false);
        Assert.That(NativeService.OpenProcessForExitWithRetry(42, id =>
        {
            Assert.That(id, Is.EqualTo(42));
            return (handle, 0);
        }, () => throw new AssertionException("A successful open must not adjust privileges.")), Is.SameAs(handle));
        Assert.That(handle.IsClosed, Is.False);
    }

    [TestCase(0)]
    [TestCase(5)]
    [TestCase(87)]
    public void AccessDeniedRetriesOnceAndRestoresPrivilegeBeforeReturningOrThrowing(int retryError)
    {
        var calls = new List<string>();
        using var first = new SafeProcessHandle(IntPtr.Zero, true);
        using var second = new SafeProcessHandle(retryError == 0 ? new IntPtr(123) : IntPtr.Zero, false);
        var opened = 0;
        SafeProcessHandle Run() => NativeService.OpenProcessForExitWithRetry(42, _ =>
        {
            calls.Add("open");
            if (opened++ == 0) return (first, 5);
            Assert.That(first.IsClosed, Is.True);
            return (second, retryError);
        }, () =>
        {
            calls.Add("enable");
            return new Scope(() => calls.Add("restore"));
        });
        if (retryError == 0)
        {
            Assert.That(Run(), Is.SameAs(second));
            Assert.That(second.IsClosed, Is.False);
        }
        else
        {
            Assert.That(Assert.Throws<Win32Exception>(() => Run())!.NativeErrorCode, Is.EqualTo(retryError));
            Assert.That(second.IsClosed, Is.True);
        }
        Assert.That(calls, Is.EqualTo(new[] { "open", "enable", "open", "restore" }));
    }

    [TestCase(6)]
    [TestCase(87)]
    public void OtherNativeFailuresDoNotEnablePrivilege(int code)
    {
        using var invalid = new SafeProcessHandle(IntPtr.Zero, true);
        var error = Assert.Throws<Win32Exception>(() => NativeService.OpenProcessForExitWithRetry(42,
            _ => (invalid, code), () => throw new AssertionException("Only access denial permits retry.")))!;
        Assert.That(error.NativeErrorCode, Is.EqualTo(code));
        Assert.That(invalid.IsClosed, Is.True);
    }

    [Test]
    public void RestorationFailureClosesTheAcquiredHandleAndPreventsFileReplacement()
    {
        using var invalid = new SafeProcessHandle(IntPtr.Zero, true);
        using var opened = new SafeProcessHandle(new IntPtr(123), false);
        var count = 0;
        var error = new Win32Exception(1300);
        Assert.That(Assert.Throws<Win32Exception>(() => NativeService.OpenProcessForExitWithRetry(42,
            _ => ++count == 1 ? (invalid, 5) : (opened, 0), () => new Scope(() => throw error))), Is.SameAs(error));
        Assert.That(opened.IsClosed, Is.True);
    }

    [Test]
    public void UnavailablePrivilegeStopsBeforeRetry()
    {
        using var invalid = new SafeProcessHandle(IntPtr.Zero, true);
        var opens = 0;
        Assert.That(Assert.Throws<Win32Exception>(() => NativeService.OpenProcessForExitWithRetry(42,
            _ => { opens++; return (invalid, 5); }, () => throw new Win32Exception(1300)))!.NativeErrorCode,
            Is.EqualTo(1300));
        Assert.That(opens, Is.EqualTo(1));
        Assert.That(invalid.IsClosed, Is.True);
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
