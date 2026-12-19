using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class WindowsIncidentDiskTraceTests
{
    [Test]
    public async Task PrecancelledTraceReturnsUnavailable()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var trace = await WindowsIncidentDiskTrace.CaptureAsync("C:", cancellation.Token);

        Assert.That(trace.Status, Is.EqualTo(IncidentDiskTraceStatus.Unavailable));
        Assert.That(trace.Volume, Is.EqualTo("C:"));
        Assert.That(trace.Processes, Is.Empty);
    }

#if !WINMON_STORE
    [Test]
    public async Task InvalidVolumeDoesNotStartATrace()
    {
        var trace = await WindowsIncidentDiskTrace.CaptureAsync("invalid volume", CancellationToken.None);

        Assert.That(trace.Status, Is.AnyOf(IncidentDiskTraceStatus.RequiresAdministrator,
            IncidentDiskTraceStatus.VolumeUnavailable));
        Assert.That(trace.StartUtc, Is.Null);
        Assert.That(trace.Processes, Is.Empty);
    }

    [TestCase(0L, 1L, true)]
    [TestCase(-1L, 1L, false)]
    [TestCase(0L, 0L, false)]
    [TestCase(long.MaxValue - 1, 1L, true)]
    [TestCase(long.MaxValue, 1L, false)]
    public void TraceExtentRequiresAPositiveLengthAndARepresentableEnd(long offset, long length, bool usable)
    {
        Assert.That(WindowsIncidentDiskTrace.IsUsableTraceExtent(offset, length), Is.EqualTo(usable));
    }

    [Test]
    public void TraceVolumeOpensOnlyDriveLettersAndReturnsTheValidatedExtent()
    {
        var calls = new List<string>();
        var extent = (Disk: 7u, Offset: 10L, Length: 30L);
        Assert.That(WindowsIncidentDiskTrace.ReadTraceVolume(@"\\server\share", Read), Is.Null);
        Assert.That(calls, Is.Empty);
        Assert.That(WindowsIncidentDiskTrace.ReadTraceVolume("C:", Read), Is.EqualTo((@"\\.\C:", extent)));
        Assert.That(calls, Is.EqualTo(new[] { @"\\.\C:" }));

        (uint Disk, long Offset, long Length)? Read(string path)
        {
            calls.Add(path);
            return extent;
        }
    }

    [Test]
    public async Task FailedStopDisposesBeforeWaitingAndSuppressesReaderFailure()
    {
        var reader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = false;
        var completion = WindowsIncidentDiskTrace.StopTraceReaderAsync(reader.Task, () => false, () => disposed = true);

        Assert.That(disposed, Is.True);
        Assert.That(completion.IsCompleted, Is.False);
        reader.SetException(new IOException("The native reader was closed."));

        Assert.That(await completion, Is.False);
    }

    [Test]
    public void SuccessfulStopPropagatesReaderFailureWithoutDisposing()
    {
        var disposed = false;
        var failure = new IOException("The reader failed.");
        var reader = Task.FromException(failure);

        Assert.That(Assert.ThrowsAsync<IOException>(async () =>
            await WindowsIncidentDiskTrace.StopTraceReaderAsync(reader, () => true, () => disposed = true)),
            Is.SameAs(failure));
        Assert.That(disposed, Is.False);
    }
#endif
}
