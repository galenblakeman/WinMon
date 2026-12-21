using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Mcp;
using MonCore.Terminal;
using NUnit.Framework;
using System.Text.Json;

namespace MonCore.Headless.Tests;

[TestFixture]
public sealed class HeadlessRuntimeTests
{
    [Test]
    public void RequiresExplicitIdentityPolicy()
    {
        Assert.That(() => new HeadlessRuntime(() => new Source(), null!),
            Throws.ArgumentNullException.With.Property("ParamName").EqualTo("identityPolicy"));
    }

    [Test]
    public void PortableRuntimeDoesNotReferenceDesktopNativeTerminalOrMcpAssemblies()
    {
        var dependencies = typeof(HeadlessRuntime).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name).ToArray();
        Assert.That(dependencies, Does.Contain("MonCore"));
        Assert.That(dependencies, Does.Not.Contain("MonCore.Windows"));
        Assert.That(dependencies, Does.Not.Contain("PresentationFramework"));
        Assert.That(dependencies, Does.Not.Contain("Spectre.Console"));
        Assert.That(dependencies, Does.Not.Contain("ModelContextProtocol"));
    }

    [Test]
    public void PortableFrontendsDoNotReferenceWindowsOrDesktopAssemblies()
    {
        foreach (var frontend in new[] { typeof(TerminalTable).Assembly, typeof(McpResponseBudget).Assembly })
        {
            var dependencies = frontend.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
            Assert.That(dependencies, Does.Not.Contain("MonCore.Windows"), frontend.GetName().Name);
            Assert.That(dependencies, Does.Not.Contain("PresentationFramework"), frontend.GetName().Name);
        }
    }

    [Test]
    public void McpBudgetCountsBothStructuredAndTextCopies()
    {
        var result = McpResponseBudget.Fit(new Payload(new string('x', 200_000)),
            current => current with { Value = current.Value[..(current.Value.Length / 2)] },
            _ => false, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(result).Length,
                Is.LessThanOrEqualTo(McpResponseBudget.MaximumBytes));
            Assert.That(result.StructuredContent!.Value.GetProperty("value").GetString()!.Length,
                Is.LessThan(200_000));
            Assert.That(result.Content, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void TerminalTextRemovesControlAndFormatCharacters()
    {
        Assert.That(TerminalText.Fit("a\u001b\u200bb", 4), Is.EqualTo("ab"));
    }

    private sealed record Payload(string Value);

    [Test]
    public void ProcessQueryPreservesUnavailableMetricsAndExactPathGroups()
    {
        var upper = new ProcessUsage(10, 100, "worker", 0)
            { CpuAvailable = false, ImagePath = "/Applications/Worker",
                LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds };
        var lower = new ProcessUsage(11, 101, "worker", 0)
            { CpuAvailable = false, ImagePath = "/Applications/worker",
                LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds };
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 10, [upper, lower], 0)
            { IntervalSeconds = 1 };

        var result = HeadlessQueries.ListProcesses([sample], ProcessSort.Cpu, "", 1,
            ProcessIdentityPolicy.ExactPaths, grouped: true);
        var all = HeadlessQueries.ListProcesses([sample], ProcessSort.Cpu, "", 0,
            ProcessIdentityPolicy.ExactPaths, grouped: true);
        Assert.Multiple(() =>
        {
            Assert.That(result.Truncated, Is.True);
            Assert.That(result.Processes, Has.Count.EqualTo(1));
            Assert.That(all.Processes, Has.Count.EqualTo(2));
            Assert.That(all.Processes.Select(process => process.ImagePath),
                Is.EquivalentTo(new[] { "/Applications/Worker", "/Applications/worker" }));
            Assert.That(all.Processes, Has.All.Property("ObservedCpuPercent").Null);
        });
    }

    [Test]
    public async Task ConcurrentReadersShareOneSourceAndCancellationDoesNotStopAnotherLease()
    {
        var source = new Source();
        var creations = 0;
        await using var runtime = new HeadlessRuntime(() =>
        {
            Interlocked.Increment(ref creations);
            return source;
        }, ProcessIdentityPolicy.ExactPaths, interval: TimeSpan.FromMilliseconds(10));
        await using var lease = await runtime.AcquireAsync(default);
        using var cancelled = new CancellationTokenSource();
        var cancelledWait = runtime.WaitForChangeAsync(long.MaxValue, cancelled.Token);
        cancelled.Cancel();
        Assert.That(async () => await cancelledWait, Throws.InstanceOf<OperationCanceledException>());

        var readers = Enumerable.Range(0, 8).Select(_ => runtime.CurrentAsync(default)).ToArray();
        var frames = await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Multiple(() =>
        {
            Assert.That(frames, Has.All.Not.Null);
            Assert.That(frames.Min(frame => frame!.Sequence), Is.GreaterThanOrEqualTo(2));
            Assert.That(creations, Is.EqualTo(1));
            Assert.That(source.MaxConcurrentCaptures, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task IdleStopRestartsWithNewBaselineAndKeepsOnlyBoundedPublications()
    {
        var created = 0;
        await using var runtime = new HeadlessRuntime(() =>
        {
            Interlocked.Increment(ref created);
            return new Source();
        }, ProcessIdentityPolicy.ExactPaths, interval: TimeSpan.FromMilliseconds(1),
            idleTimeout: TimeSpan.FromMilliseconds(30));
        var first = await runtime.CurrentAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(first, Is.Not.Null);
        await Task.Delay(100);
        var second = await runtime.CurrentAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Multiple(() =>
        {
            Assert.That(created, Is.GreaterThanOrEqualTo(2));
            Assert.That(second!.Sequence, Is.GreaterThanOrEqualTo(first!.Sequence + 2));
            Assert.That(runtime.ReadAfter(0).Length, Is.LessThanOrEqualTo(120));
        });
    }

    [Test]
    public async Task TrafficRequiresALeaseBeforeCreatingTheProvider()
    {
        var creations = 0;
        var traffic = new FaultableTraffic();
        await using var runtime = new HeadlessRuntime(() => new Source(), ProcessIdentityPolicy.ExactPaths,
            createTraffic: () =>
            {
                creations++;
                return traffic;
            });

        Assert.That(runtime.EnableTraffic, Throws.TypeOf<InvalidOperationException>());
        Assert.That(creations, Is.Zero);
        await using var lease = await runtime.AcquireAsync(default);
        runtime.EnableTraffic();
        Assert.That(creations, Is.EqualTo(1));
    }

    [Test]
    public async Task IdleTrafficFailureDisposesTheProviderAndAllowsASecondLease()
    {
        var traffic = new FaultableTraffic(new IOException("Traffic failed."));
        await using var runtime = new HeadlessRuntime(() => new Source(), ProcessIdentityPolicy.ExactPaths,
            interval: TimeSpan.FromMilliseconds(5), idleTimeout: TimeSpan.Zero, createTraffic: () => traffic);
        var lease = await runtime.AcquireAsync(default);
        var first = await runtime.CurrentAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        runtime.EnableTraffic();
        await lease.DisposeAsync();
        await traffic.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await using var restarted = await runtime.AcquireAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        var second = await runtime.CurrentAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(second!.Sequence, Is.GreaterThanOrEqualTo(first!.Sequence + 2));
    }

    [Test]
    public async Task FinalInFlightFrameDoesNotReopenWaitsAfterStop()
    {
        using var releaseCapture = new ManualResetEventSlim();
        var source = new Source(releaseCapture);
        await using var runtime = new HeadlessRuntime(() => source, ProcessIdentityPolicy.ExactPaths);
        await using var lease = await runtime.AcquireAsync(default);
        try
        {
            await source.CaptureEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var waiter = runtime.WaitForChangeAsync(0, default);
            var stopped = runtime.StopAsync(default);
            Assert.That(async () => await waiter.WaitAsync(TimeSpan.FromSeconds(3)),
                Throws.InstanceOf<OperationCanceledException>());
            releaseCapture.Set();
            await stopped.WaitAsync(TimeSpan.FromSeconds(3));

            var last = runtime.ReadAfter(0).Single();
            Assert.That(async () => await runtime.WaitForChangeAsync(last.Sequence, default)
                .WaitAsync(TimeSpan.FromSeconds(3)), Throws.InstanceOf<OperationCanceledException>());
        }
        finally
        {
            releaseCapture.Set();
        }
    }

    private sealed class Source(ManualResetEventSlim? releaseCapture = null) : IFrameSource
    {
        private int _active;
        private int _max;
        internal TaskCompletionSource CaptureEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MaxConcurrentCaptures => Volatile.Read(ref _max);

        public CapturedFrame Capture(SamplingOptions options)
        {
            var active = Interlocked.Increment(ref _active);
            InterlockedExtensions.Max(ref _max, active);
            try
            {
                CaptureEntered.TrySetResult();
                if (releaseCapture is not null && !releaseCapture.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("The test did not release the capture.");
                return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 12, [], 0));
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public void Reset() { }
        public void Dispose() { }
    }

    private sealed class FaultableTraffic(Exception? failure = null) : IHeadlessTraffic
    {
        internal TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public HeadlessTrafficSample Sample => new(Guid.Empty, null, "Active");

        public Task Run(CancellationToken cancellationToken) => failure is null
            ? Task.Delay(Timeout.Infinite, cancellationToken)
            : Task.FromException(failure);

        public ValueTask DisposeAsync()
        {
            Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private static class InterlockedExtensions
    {
        internal static void Max(ref int target, int value)
        {
            int previous;
            do
            {
                previous = Volatile.Read(ref target);
                if (previous >= value) return;
            } while (Interlocked.CompareExchange(ref target, value, previous) != previous);
        }
    }
}
