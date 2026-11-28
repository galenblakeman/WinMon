using System.Diagnostics;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using Volume = MonCore.Windows.Monitoring.WindowsNvmeHealth.Volume;

namespace WinMon.SensorService.Tests;

[TestFixture]
public sealed class NvmeHealthSamplerTests
{
    [Test]
    public async Task BlockedNvmeReadDoesNotDelayCpuSnapshotsOrStartASecondRead()
    {
        var volume = new Volume("D:", "original", 7);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var sampler = new NvmeHealthSampler(_ => [volume], (_, _) =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            return [Wear("D:", 91)];
        });
        var interval = TimeSpan.FromMilliseconds(40);
        var budget = TimeSpan.FromMilliseconds(300);
        await using var worker = new SensorCollectorWorker(new CpuProvider(), interval, budget, sampler);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var first = worker.Snapshot.Sequence;
            var elapsed = Stopwatch.StartNew();
            await WaitUntilAsync(() => worker.Snapshot.Sequence >= first + 3 && elapsed.Elapsed >= budget);
            TestContext.Progress.WriteLine($"CPU published {worker.Snapshot.Sequence - first} passes during {elapsed.Elapsed.TotalMilliseconds:F0} ms of blocked storage.");
            Assert.Multiple(() =>
            {
                Assert.That(worker.Snapshot.Quality, Is.EqualTo(SensorCollectorQuality.Complete));
                Assert.That(worker.Snapshot.CpuTemperature?.Celsius, Is.EqualTo(51));
                Assert.That(worker.Snapshot.Sensors, Is.Null);
                Assert.That(Volatile.Read(ref calls), Is.EqualTo(1));
            });
        }
        finally { release.TrySetResult(); }
    }

    [Test]
    public async Task DriveLetterRemapDropsOnlyTheOldVolumeWhileItsReplacementIsRead()
    {
        var before = new Volume("D:", "original", 7);
        var after = new Volume("D:", "replacement", 7);
        var unchanged = new Volume("E:", "unaffected", 8);
        var remapped = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampler = new NvmeHealthSampler(_ => Volatile.Read(ref remapped) == 0 ? [before, unchanged] : [after, unchanged],
            (volumes, _) =>
            {
                if (volumes.Contains(before)) return [Wear("D:", 91), Wear("E:", 3)];
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                return [Wear("D:", 12), Wear("E:", 3)];
            });

        await using var worker = new SensorCollectorWorker(new CpuProvider(), TimeSpan.FromMilliseconds(25),
            TimeSpan.FromSeconds(2), sampler);
        try
        {
            await WaitUntilAsync(() => worker.Snapshot.Sensors is [ { Target: "D:", Value: 91 }, { Target: "E:", Value: 3 } ]);
            Volatile.Write(ref remapped, 1);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => worker.Snapshot.Sensors is [ { Target: "E:", Value: 3 } ]);
            release.TrySetResult();
            await WaitUntilAsync(() => worker.Snapshot.Sensors is [ { Target: "D:", Value: 12 }, { Target: "E:", Value: 3 } ]);
        }
        finally { release.TrySetResult(); }
    }

    private static HardwareSensorReading Wear(string letter, double value) =>
        new(HardwareSensorKind.NvmeEnduranceUsed, letter, null, value, Stopwatch.GetTimestamp());

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class CpuProvider : ISensorProvider
    {
        public Task OpenAsync(CancellationToken token) => Task.CompletedTask;

        public Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(CancellationToken token) =>
            Task.FromResult<(SensorReading?, CpuPackagePowerReading?)>((
                new SensorReading("cpu/0", "CPU", "package", "CPU Package", 51, "test", Stopwatch.GetTimestamp()), null));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
