using System.Diagnostics;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class CollectionSensorReaderTests
{
    [Test]
    public async Task FreshSnapshot_ProvidesCpuTemperatureAndFans()
    {
        using var reader = new CollectionSensorReader(_ => Task.FromResult<ISensorTemperatureConnection>(
            new Connection(() => Snapshot(Stopwatch.GetTimestamp()))), new FastTime());
        var (cpu, fans) = await WaitForReading(reader);
        Assert.Multiple(() =>
        {
            Assert.That(cpu!.Celsius, Is.EqualTo(55));
            Assert.That(fans.Single().Rpm, Is.EqualTo(1200));
        });
    }

    [Test]
    public async Task UnavailableService_IsRetriedWithoutFailingCollection()
    {
        var attempts = 0;
        using var reader = new CollectionSensorReader(_ =>
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Sensor service is not installed.");
            return Task.FromResult<ISensorTemperatureConnection>(
                new Connection(() => Snapshot(Stopwatch.GetTimestamp())));
        }, new FastTime());
        Assert.That(reader.Read(Stopwatch.GetTimestamp()).Cpu, Is.Null);
        var (cpu, _) = await WaitForReading(reader);
        Assert.Multiple(() =>
        {
            Assert.That(cpu, Is.Not.Null);
            Assert.That(Volatile.Read(ref attempts), Is.GreaterThanOrEqualTo(2));
        });
    }

    [Test]
    public async Task StaleSnapshot_IsNotRecorded()
    {
        var read = new TaskCompletionSource();
        using var reader = new CollectionSensorReader(_ => Task.FromResult<ISensorTemperatureConnection>(
            new Connection(() =>
            {
                read.TrySetResult();
                return Snapshot(Stopwatch.GetTimestamp() - 10 * Stopwatch.Frequency);
            })), new FastTime());
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (cpu, fans) = reader.Read(Stopwatch.GetTimestamp());
        Assert.Multiple(() =>
        {
            Assert.That(cpu, Is.Null);
            Assert.That(fans, Is.Empty);
        });
    }

    private static async Task<(CpuTemperatureReading? Cpu, IReadOnlyList<HardwareFanReading> Fans)> WaitForReading(
        CollectionSensorReader reader)
    {
        var deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var reading = reader.Read(Stopwatch.GetTimestamp());
            if (reading.Cpu is not null) return reading;
            await Task.Delay(10);
        }

        throw new TimeoutException("No sensor reading arrived.");
    }

    private static SensorSnapshot Snapshot(long updatedAt) =>
        new(Guid.Parse("8b1d6f4e-6c55-4b7e-9d11-1f7c2f0b2a01"), 1, updatedAt, Stopwatch.Frequency,
            SensorServiceQuality.Complete,
            new("cpu/0", "CPU", "cpu/0/temp", "CPU Package", 55, "test", updatedAt))
        {
            Fans = [new HardwareFanReading("CPU fan", 1200, true) { SensorId = "fan/0" }]
        };

    private sealed class Connection(Func<SensorSnapshot> snapshot) : ISensorTemperatureConnection
    {
        public Task SubscribeAsync(CancellationToken token) => Task.CompletedTask;
        public Task<SensorSnapshot> SnapshotAsync(CancellationToken token) => Task.FromResult(snapshot());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Shortens the reader's poll and retry delays so the tests do not wait real minutes.
    private sealed class FastTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, Shorten(dueTime), Shorten(period));

        private static TimeSpan Shorten(TimeSpan value) =>
            value == Timeout.InfiniteTimeSpan ? value : TimeSpan.FromMilliseconds(1);
    }
}
