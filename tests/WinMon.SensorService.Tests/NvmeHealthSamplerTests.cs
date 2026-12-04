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
            TestContext.Progress.WriteLine(
                $"CPU published {worker.Snapshot.Sequence - first} passes during {elapsed.Elapsed.TotalMilliseconds:F0} ms of blocked storage.");
            Assert.Multiple(() =>
            {
                Assert.That(worker.Snapshot.Quality, Is.EqualTo(SensorCollectorQuality.Complete));
                Assert.That(worker.Snapshot.CpuTemperature?.Celsius, Is.EqualTo(51));
                Assert.That(worker.Snapshot.Sensors, Is.Null);
                Assert.That(Volatile.Read(ref calls), Is.EqualTo(1));
            });
        }
        finally
        {
            release.TrySetResult();
        }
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
        var cpuStarted =
            new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishCpu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampler = new NvmeHealthSampler(
            _ => Volatile.Read(ref remapped) == 0 ? [before, unchanged] : [after, unchanged],
            (volumes, _) =>
            {
                if (volumes.Contains(before)) return [Wear("D:", 91), Wear("E:", 3)];
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                return [Wear("D:", 12), Wear("E:", 3)];
            });

        await using var worker = new SensorCollectorWorker(new CpuProvider(token =>
        {
            cpuStarted.TrySetResult(token);
            return publishCpu.Task.WaitAsync(token);
        }), TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10), sampler);
        try
        {
            var lifetime = await cpuStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await sampler.RequestRefresh(lifetime).WaitAsync(TimeSpan.FromSeconds(5));
            publishCpu.SetResult();
            await WaitUntilAsync(() => worker.Snapshot.Sensors is
                [{ Target: "D:", Value: 91 }, { Target: "E:", Value: 3 }]);
            var beforeRemap = worker.Snapshot;
            await sampler.RequestRefresh(lifetime).WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref remapped, 1);
            var replacement = sampler.RequestRefresh(lifetime);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var invalidated = worker.Snapshot;
            Assert.That(invalidated.Sensors, Is.EqualTo(new[] { beforeRemap.Sensors![1] }));
            Assert.That(invalidated.Sequence, Is.EqualTo(beforeRemap.Sequence));
            Assert.That(invalidated.Revision, Is.GreaterThan(beforeRemap.Revision));
            release.TrySetResult();
            await replacement.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(sampler.ReadCached(lifetime),
                Has.Some.Matches<HardwareSensorReading>(reading => reading.Target == "D:" && reading.Value == 12));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static HardwareSensorReading Wear(string letter, double value)
    {
        return new HardwareSensorReading(HardwareSensorKind.NvmeEnduranceUsed, letter, null, value,
            Stopwatch.GetTimestamp());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class CpuProvider(Func<CancellationToken, Task>? beforeRead = null) : ISensorProvider
    {
        public Task OpenAsync(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public async Task<(SensorReading? Temperature, CpuPackagePowerReading? PackagePower)> ReadCpuAsync(
            CancellationToken token)
        {
            if (beforeRead is not null) await beforeRead(token);
            return (new SensorReading("cpu/0", "CPU", "package", "CPU Package", 51, "test", Stopwatch.GetTimestamp()),
                null);
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}