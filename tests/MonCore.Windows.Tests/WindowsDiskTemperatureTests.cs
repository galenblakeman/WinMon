using System.Buffers.Binary;
using System.Diagnostics;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class WindowsDiskTemperatureTests
{
    [Test]
    public void Read_ThrottlesCompletedReadingsAndExpiresThem()
    {
        long now = 100 * Stopwatch.Frequency;
        var requests = new List<(string Volume, TaskCompletionSource<(double?, long)> Completion)>();
        var collector = new WindowsDiskTemperature(() => now, volume =>
        {
            var completion = new TaskCompletionSource<(double?, long)>();
            requests.Add((volume, completion));
            return completion.Task;
        });

        Assert.That(collector.Read("C:"), Is.Null);
        Assert.That(collector.Read("c:"), Is.Null);
        Assert.That(requests.Select(request => request.Volume), Is.EqualTo(new[] { "C:" }));
        requests[0].Completion.SetResult((42, now));
        Assert.That(collector.Read("c:"), Is.EqualTo(42));
        now += 15 * Stopwatch.Frequency;
        Assert.That(collector.Read("C:"), Is.EqualTo(42));
        Assert.That(requests, Has.Count.EqualTo(2));
        now += 15 * Stopwatch.Frequency;
        Assert.That(collector.Read("C:"), Is.EqualTo(42));
        now++;
        Assert.That(collector.Read("C:"), Is.Null);
    }

    [Test]
    public void Read_DiscardsChangedVolumeAndFaultedResultsBeforeRetrying()
    {
        long now = 100 * Stopwatch.Frequency;
        var requests = new List<(string Volume, TaskCompletionSource<(double?, long)> Completion)>();
        var collector = new WindowsDiskTemperature(() => now, volume =>
        {
            var completion = new TaskCompletionSource<(double?, long)>();
            requests.Add((volume, completion));
            return completion.Task;
        });
        collector.Read("C:");
        Assert.That(collector.Read("D:"), Is.Null);
        Assert.That(requests, Has.Count.EqualTo(1));
        requests[0].Completion.SetResult((55, now));
        Assert.That(collector.Read("D:"), Is.Null);
        Assert.That(requests.Select(request => request.Volume), Is.EqualTo(new[] { "C:", "D:" }));
        requests[1].Completion.SetException(new IOException("unavailable"));
        Assert.That(collector.Read("D:"), Is.Null);
        now += 15 * Stopwatch.Frequency;
        Assert.That(collector.Read("D:"), Is.Null);
        Assert.That(requests, Has.Count.EqualTo(3));
        requests[2].Completion.SetResult((36, now));
        Assert.That(collector.Read("D:"), Is.EqualTo(36));
        collector.Reset();
        Assert.That(collector.Read("invalid"), Is.Null);
        Assert.That(requests, Has.Count.EqualTo(3));
    }

    [Test]
    public void CompositeTemperature_UsesIndexZeroRatherThanAnotherSensor()
    {
        var descriptor = Descriptor(2);
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(24), 2);
        BinaryPrimitives.WriteInt16LittleEndian(descriptor.AsSpan(26), 61);
        BinaryPrimitives.WriteInt16LittleEndian(descriptor.AsSpan(42), 39);
        Assert.That(WindowsDiskTemperature.CompositeTemperature(descriptor), Is.EqualTo(39));
    }

    [Test]
    public void CompositeTemperature_RejectsTruncationAndTheUnavailableSentinel()
    {
        var descriptor = Descriptor(1);
        BinaryPrimitives.WriteInt16LittleEndian(descriptor.AsSpan(26), short.MinValue);
        Assert.Multiple(() =>
        {
            Assert.That(WindowsDiskTemperature.CompositeTemperature(descriptor.AsSpan(0, 32)), Is.Null);
            Assert.That(WindowsDiskTemperature.CompositeTemperature(descriptor), Is.Null);
        });
    }

    private static byte[] Descriptor(ushort count)
    {
        var bytes = new byte[24 + 16 * count];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), count);
        return bytes;
    }
}
