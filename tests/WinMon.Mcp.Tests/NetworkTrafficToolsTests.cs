using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using ModelContextProtocol.Protocol;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class NetworkTrafficToolsTests
{
    [Test]
    public async Task InvalidAndCancelledRequestsDoNotSubscribeAndUnavailableServiceIsExplicit()
    {
        var connects = 0;
        await using var owner = new SamplingOwner(() => new Source(), TimeProvider.System, TimeSpan.FromMilliseconds(5),
            () => new NetworkTrafficClient(_ =>
            {
                connects++;
                throw new IOException("not installed");
            }));
        var tools = new DiagnosticTools(owner.Runtime);
        Assert.That((await tools.GetProcessNetworkTraffic(limit: 0)).IsError, Is.True);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await tools.GetProcessNetworkTraffic(cancellationToken: cancelled.Token));
        Assert.That(connects, Is.Zero);
        await owner.StartAsync(default);
        var response = (await tools.GetProcessNetworkTraffic()).StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
            Assert.That(response.GetProperty("data").GetProperty("serviceState").GetString(),
                Is.EqualTo("Unavailable"));
            Assert.That(response.TryGetProperty("retryAfterSeconds", out _), Is.False);
            Assert.That(response.GetProperty("data").GetProperty("processes").GetArrayLength(), Is.Zero);
        });
    }

    [TestCase("networkServiceUpdateRequired", "unavailable")]
    [TestCase(null, "notObserved")]
    public async Task BackgroundTrafficSaysWhyNothingWasRecorded(string? issue, string status)
    {
        await using var owner = QueryHarness.GuardedOwner();
        var tools = new DiagnosticTools(owner.Runtime,
            backgroundDataDirectory: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            findTrafficRecordingIssue: () => issue);
        var response = (await tools.GetBackgroundAppTraffic()).StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("status").GetString(), Is.EqualTo(status));
            Assert.That(response.GetProperty("data").GetProperty("recordingIssue").GetString(), Is.EqualTo(issue));
        });
    }

    private sealed class Connection : INetworkTrafficConnection
    {
        internal readonly Channel<ProcessNetworkSnapshot> Snapshots = Channel.CreateUnbounded<ProcessNetworkSnapshot>();
        internal readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SubscribeAsync(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        public Task<ProcessNetworkSnapshot> SnapshotAsync(CancellationToken token)
        {
            return Snapshots.Reader.ReadAsync(token).AsTask();
        }

        public ValueTask DisposeAsync()
        {
            Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task IdleReleasesTrafficAndOnlyAnotherTrafficRequestResubscribes()
    {
        var connections = new List<Connection>();
        await using var owner = new SamplingOwner(() => new Source(), TimeProvider.System, TimeSpan.FromMilliseconds(5),
            () => new NetworkTrafficClient(_ =>
            {
                var connection = new Connection();
                connections.Add(connection);
                return Task.FromResult<INetworkTrafficConnection>(connection);
            }), TimeSpan.FromMilliseconds(40));
        var tools = new DiagnosticTools(owner.Runtime);
        var first = (await tools.GetProcessNetworkTraffic()).StructuredContent!.Value;
        Assert.That(first.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(first.GetProperty("collectionError").GetString(), Is.EqualTo("warmingUp"));
        Assert.That(first.GetProperty("retryAfterSeconds").GetInt32(), Is.EqualTo(10));
        await connections[0].Disposed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await tools.GetSystemSnapshot(default);
        Assert.That(connections, Has.Count.EqualTo(1));
        Assert.That(owner.Runtime.TrafficState, Is.EqualTo("NotStarted"));
        var second = (await tools.GetProcessNetworkTraffic()).StructuredContent!.Value;
        Assert.That(connections, Has.Count.EqualTo(2));
        Assert.That(second.GetProperty("data").GetProperty("sessionId").GetString(),
            Is.Not.EqualTo(first.GetProperty("data").GetProperty("sessionId").GetString()));
    }

    private sealed class Source : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options)
        {
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 10,
                [new ProcessUsage(42, 100, "worker", 10) { ImagePath = "C:\\private\\secret.exe" }], 0));
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    [Test]
    public async Task TrafficUsesSessionCountersPreservesIdentityAndQualityAndNeverDisclosesEndpointsOrPaths()
    {
        var connection = new Connection();
        var connects = 0;
        await using var owner = new SamplingOwner(() => new Source(), TimeProvider.System, TimeSpan.FromMilliseconds(5),
            () => new NetworkTrafficClient(_ =>
            {
                connects++;
                return Task.FromResult<INetworkTrafficConnection>(connection);
            }));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        await tools.GetSystemSnapshot(default);
        Assert.That(connects, Is.Zero, "Ordinary diagnostics do not subscribe to traffic.");
        await tools.GetProcessNetworkTraffic();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var generation = Guid.NewGuid();
        var qpc = Stopwatch.GetTimestamp() - 2 * Stopwatch.Frequency;

        ProcessNetworkSnapshot Snapshot(int sequence, long received)
        {
            return new ProcessNetworkSnapshot(generation, sequence,
                qpc + sequence * Stopwatch.Frequency / 10, Stopwatch.Frequency, qpc - 5 * Stopwatch.Frequency, qpc,
                ProcessNetworkQuality.Incomplete, 0, 0,
                [
                    new ProcessNetworkReading(42, 100, received, 200, 100, 50),
                    new ProcessNetworkReading(42, 99, received / 2, 100, null, null)
                ]);
        }

        await connection.Snapshots.Writer.WriteAsync(Snapshot(1, 100), timeout.Token);
        await WaitUntil(frame => frame.Network?.Processes.Count > 0);
        await connection.Snapshots.Writer.WriteAsync(Snapshot(2, 600), timeout.Token);
        await WaitUntil(frame => frame.Network?.Processes.Any(row => row.ReceivedBytes == 500) == true);

        JsonElement Json(CallToolResult result)
        {
            return result.StructuredContent!.Value;
        }

        var response = Json(await tools.GetProcessNetworkTraffic("received", 1));
        var row = response.GetProperty("data").GetProperty("processes")[0];
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(row.GetProperty("receivedBytes").GetInt64(), Is.EqualTo(500));
            Assert.That(row.GetProperty("identity").GetProperty("startToken").GetString(), Is.EqualTo("100"));
            Assert.That(row.GetProperty("name").GetString(), Is.EqualTo("worker"));
            Assert.That(
                response.GetProperty("data").GetProperty("quality").GetInt32() & (int)ProcessNetworkQuality.Incomplete,
                Is.Not.Zero);
            Assert.That(response.GetRawText(), Does.Not.Contain("secret.exe").And.Not.Contain("localEndpoint"));
            Assert.That(connects, Is.EqualTo(1));
            Assert.That(response.GetProperty("truncated").GetBoolean(), Is.True);
        });
        var pinned =
            Json(await tools.GetProcessNetworkTraffic(pid: 42, expectedStartToken: "100",
                expectedDomain: "WindowsFileTime"));
        Assert.That(pinned.GetProperty("returnedCount").GetInt32(), Is.EqualTo(1),
            "Other lifetimes of this PID must be excluded.");
        Assert.That(Json(await tools.GetProcessNetworkTraffic(pid: 42, expectedStartToken: "98",
                expectedDomain: "WindowsFileTime"))
            .GetProperty("status").GetString(), Is.EqualTo("identityMismatch"));
        Assert.That(Json(await tools.GetProcessNetworkTraffic(pid: 99)).GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
        Assert.That(Json(await tools.GetProcessNetworkTraffic(limit: 0)).GetProperty("status").GetString(),
            Is.EqualTo("invalidInput"));

        async Task WaitUntil(Func<PublishedFrame, bool> condition)
        {
            long sequence = 0;
            while (true)
            {
                var frames = owner.Runtime.ReadAfter(sequence);
                if (frames.Any(condition)) return;
                if (frames.Length > 0) sequence = frames[^1].Sequence;
                await owner.Runtime.WaitForChangeAsync(sequence, timeout.Token);
            }
        }
    }
}
