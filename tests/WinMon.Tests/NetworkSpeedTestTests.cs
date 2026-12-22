using System.Net;
using System.Net.Http;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using NUnit.Framework;
using WinMon.SpeedTest;

namespace WinMon.Tests;

[TestFixture]
public sealed class NetworkSpeedTestTests
{
    [TestCase(1_000_000L, 500_000L, 18000, 12000, false)]
    [TestCase(0L, 500_000L, null, null, true)]
    [TestCase(1_000_000L, 0L, 18000, null, false)]
    public async Task ProviderRunReportsPhasesAndCombinesUsableMeasurements(long downBytes, long upBytes,
        int? downLatencyUs, int? upLatencyUs, bool interrupted)
    {
        var download = new Uri("wss://sample.test/ndt/v7/download");
        var upload = new Uri("wss://sample.test/ndt/v7/upload");
        using var source = new CancellationTokenSource();
        var samples = new Samples();
        var calls = new List<(Uri Endpoint, SpeedTestPhase Phase)>();
        var result = await Ndt7Client.RunAsync(samples, token =>
        {
            Assert.That(token, Is.EqualTo(source.Token));
            Assert.That(samples.Updates.Single().Phase, Is.EqualTo(SpeedTestPhase.FindingServer));
            return Task.FromResult((download, upload));
        }, (endpoint, phase, progress, token) =>
        {
            Assert.That(progress, Is.SameAs(samples));
            Assert.That(token, Is.EqualTo(source.Token));
            Assert.That(samples.Updates.Last().Phase, Is.EqualTo(phase));
            calls.Add((endpoint, phase));
            return Task.FromResult(phase == SpeedTestPhase.Download
                ? new Ndt7Client.TransferResult(new(downBytes, 0.5), downLatencyUs, false)
                : new Ndt7Client.TransferResult(new(upBytes, 0.5), upLatencyUs, interrupted));
        }, source.Token);

        var latency = Math.Min(downLatencyUs ?? int.MaxValue, upLatencyUs ?? int.MaxValue);
        Assert.Multiple(() =>
        {
            Assert.That(calls,
                Is.EqualTo(new[] { (download, SpeedTestPhase.Download), (upload, SpeedTestPhase.Upload) }));
            Assert.That(samples.Updates[1].Server, Is.EqualTo("sample.test"));
            Assert.That(samples.Updates.Where(update => update.Mbps.HasValue).Select(update => update.Mbps),
                Is.EqualTo(downBytes > 0 ? new double?[] { 16 } : []));
            Assert.That(result.DownloadMbps, Is.EqualTo(downBytes > 0 ? 16d : (double?)null));
            Assert.That(result.UploadMbps, Is.EqualTo(upBytes > 0 ? 8d : (double?)null));
            Assert.That(result.LatencyMs, Is.EqualTo(latency == int.MaxValue ? null : (double?)(latency / 1000d)));
            Assert.That(result.Bytes, Is.EqualTo(downBytes + upBytes));
            Assert.That(result.Interrupted, Is.EqualTo(interrupted));
        });
    }

    [Test]
    public void ProviderRunRejectsAnEmptyExchange()
    {
        var samples = new Samples();
        var endpoint = new Uri("wss://sample.test/ndt/v7/download");
        Assert.ThrowsAsync<InvalidDataException>(async () => await Ndt7Client.RunAsync(samples,
            _ => Task.FromResult((endpoint, endpoint)),
            (_, _, _, _) => Task.FromResult(default(Ndt7Client.TransferResult)), CancellationToken.None));
        Assert.That(samples.Updates.Select(update => update.Phase),
            Is.EqualTo(new[] { SpeedTestPhase.FindingServer, SpeedTestPhase.Download, SpeedTestPhase.Upload }));
    }

    [Test]
    public void DefaultRunReportsDiscoveryBeforeItCanContactTheProvider()
    {
        var failure = new InvalidOperationException("Stop before discovery");
        var samples = new Samples(() => throw failure);
        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Ndt7Client.RunAsync(samples, CancellationToken.None)), Is.SameAs(failure));
        Assert.That(samples.Updates.Single().Phase, Is.EqualTo(SpeedTestPhase.FindingServer));
    }

    [Test]
    public void SelectsMatchingSecureEndpointsAndPreservesProviderTokens()
    {
        using var response = JsonDocument.Parse("""
                                                {"results":[
                                                  {"urls":{"wss:///ndt/v7/download":"wss://a.example.test/ndt/v7/download",
                                                           "wss:///ndt/v7/upload":"wss://b.example.test/ndt/v7/upload"}},
                                                  {"urls":{"wss:///ndt/v7/download":"ws://c.example.test/ndt/v7/download",
                                                           "wss:///ndt/v7/upload":"wss://c.example.test/ndt/v7/upload"}},
                                                  {"urls":{"wss:///ndt/v7/download":"wss://d.example.test/ndt/v7/download?access_token=down%2B",
                                                           "wss:///ndt/v7/upload":"wss://d.example.test/ndt/v7/upload?access_token=up%2F"}}
                                                ]}
                                                """);
        var (download, upload) = Ndt7Client.ReadEndpoints(response.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(download.AbsoluteUri, Is.EqualTo("wss://d.example.test/ndt/v7/download?access_token=down%2B"));
            Assert.That(upload.AbsoluteUri, Is.EqualTo("wss://d.example.test/ndt/v7/upload?access_token=up%2F"));
        });
    }

    [Test]
    public async Task LocatorRejectsOversizedResponseBeforeParsing()
    {
        const string valid = """{"results":[{"urls":{"wss:///ndt/v7/download":"wss://a.example.test/ndt/v7/download","wss:///ndt/v7/upload":"wss://a.example.test/ndt/v7/upload"}}]}""";
        var handler = new LocatorHandler(valid);
        var endpoints = await Ndt7Client.LocateAsync(handler, CancellationToken.None);
        Assert.That(endpoints.Download.Host, Is.EqualTo("a.example.test"));

        Assert.ThrowsAsync<HttpRequestException>(async () =>
            await Ndt7Client.LocateAsync(new LocatorHandler(valid + new string(' ', 128 * 1024)), CancellationToken.None));
    }

    [Test]
    public async Task DownloadCountsBinaryPayloadAndReadsServerLatency()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var (clientSocket, serverSocket) = await ConnectSocketsAsync(token);
        using var client = clientSocket;
        using var server = serverSocket;
        var samples = new Samples();
        var download = Ndt7Client.ExchangeAsync(client, SpeedTestPhase.Download, samples, token);

        var payload = new byte[128 * 1024];
        await server.SendAsync(payload.AsMemory(), WebSocketMessageType.Binary, true, token);
        await server.SendAsync("""{"TCPInfo":{"MinRTT":12000}}"""u8.ToArray().AsMemory(),
            WebSocketMessageType.Text, true, token);
        await server.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);
        var result = await download;

        Assert.Multiple(() =>
        {
            Assert.That(result.Counter.Bytes, Is.EqualTo(payload.Length));
            Assert.That(result.Counter.Mbps, Is.GreaterThan(0));
            Assert.That(result.MinRttUs, Is.EqualTo(12000));
            Assert.That(samples.Updates.Any(update => update.Point is { Phase: SpeedTestPhase.Download }), Is.True);
        });
    }

    [Test]
    public async Task OversizedReportIsDiscardedAndTheNextReportIsRead()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var (clientSocket, serverSocket) = await ConnectSocketsAsync(token);
        using var client = clientSocket;
        using var server = serverSocket;
        var download = Ndt7Client.ExchangeAsync(client, SpeedTestPhase.Download, new Samples(), token);
        var padding = new byte[64 * 1024];
        Array.Fill(padding, (byte)' ');
        await server.SendAsync(padding.AsMemory(), WebSocketMessageType.Text, false, token);
        await server.SendAsync("""{"TCPInfo":{"MinRTT":1000}}"""u8.ToArray().AsMemory(),
            WebSocketMessageType.Text, true, token);
        await server.SendAsync("""{"TCPInfo":{"MinRTT":15000}}"""u8.ToArray().AsMemory(),
            WebSocketMessageType.Text, true, token);
        await server.SendAsync(new byte[8192].AsMemory(), WebSocketMessageType.Binary, true, token);
        await server.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);
        var result = await download;
        Assert.That(result.Counter.Bytes, Is.EqualTo(8192));
        Assert.That(result.MinRttUs, Is.EqualTo(15000));
    }

    [Test]
    public async Task InterruptedUploadKeepsTheLastUsableReport()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var (clientSocket, serverSocket) = await ConnectSocketsAsync(token);
        using var client = clientSocket;
        using var server = serverSocket;
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upload = Ndt7Client.ExchangeAsync(client, SpeedTestPhase.Upload,
            new Samples(() => sampled.TrySetResult()), token);

        var report = """{"AppInfo":{"ElapsedTime":500000,"NumBytes":1000000},"TCPInfo":{"MinRTT":18000}}"""u8.ToArray();
        await server.SendAsync(report.AsMemory(), WebSocketMessageType.Text, true, token);
        await sampled.Task.WaitAsync(token);
        server.Abort();
        var result = await upload;

        Assert.Multiple(() =>
        {
            Assert.That(result.Interrupted, Is.True);
            Assert.That(result.Counter.Bytes, Is.EqualTo(1_000_000));
            Assert.That(result.Counter.Mbps, Is.EqualTo(16));
            Assert.That(result.MinRttUs, Is.EqualTo(18000));
        });
    }

    [Test]
    public async Task UserCancellationDoesNotTurnIntoAnInterruptedResult()
    {
        using var user = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (clientSocket, serverSocket) = await ConnectSocketsAsync(user.Token);
        using var client = clientSocket;
        using var server = serverSocket;
        var download = Ndt7Client.ExchangeAsync(client, SpeedTestPhase.Download, new Samples(), user.Token);

        await user.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await download);
    }

    [TestCase(false, TestName = "UploadUsesApplicationCountersAcrossFragmentedReports")]
    [TestCase(true, TestName = "UploadUsesMlabTcpCountersAcrossFragmentedReports")]
    public async Task UploadUsesServerReportedBytesAndTimeAcrossFragmentedReports(bool tcpCounters)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var (clientSocket, serverSocket) = await ConnectSocketsAsync(token);
        using var client = clientSocket;
        using var server = serverSocket;
        var samples = new Samples();
        var upload = Ndt7Client.ExchangeAsync(client, SpeedTestPhase.Upload, samples, token);

        var read = await server.ReceiveAsync(new byte[64 * 1024].AsMemory(), token);
        Assert.That(read.MessageType, Is.EqualTo(WebSocketMessageType.Binary));
        Assert.That(read.Count, Is.GreaterThanOrEqualTo(8192));
        var report = tcpCounters
            ? """{"TCPInfo":{"ElapsedTime":500000,"BytesReceived":1000000,"MinRTT":18000}}"""u8.ToArray()
            : """{"AppInfo":{"ElapsedTime":500000,"NumBytes":1000000},"TCPInfo":{"ElapsedTime":500000,"BytesReceived":1200000,"MinRTT":18000}}"""u8
                .ToArray();
        var split = report.Length / 2;
        await server.SendAsync(report.AsMemory(0, split),
            WebSocketMessageType.Text, false, token);
        await server.SendAsync(report.AsMemory(split),
            WebSocketMessageType.Text, true, token);
        // An older report cannot replace the most recent counters.
        var older = tcpCounters
            ? """{"TCPInfo":{"ElapsedTime":250000,"BytesReceived":2000000}}"""u8.ToArray()
            : """{"AppInfo":{"ElapsedTime":250000,"NumBytes":2000000}}"""u8.ToArray();
        await server.SendAsync(older.AsMemory(),
            WebSocketMessageType.Text, true, token);
        // A newer report from the other counter source must not change the series.
        var otherCounter = tcpCounters
            ? """{"AppInfo":{"ElapsedTime":750000,"NumBytes":2000000}}"""u8.ToArray()
            : """{"TCPInfo":{"ElapsedTime":750000,"BytesReceived":2000000}}"""u8.ToArray();
        await server.SendAsync(otherCounter.AsMemory(), WebSocketMessageType.Text, true, token);
        await server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
        var buffer = new byte[64 * 1024];
        do
        {
            read = await server.ReceiveAsync(buffer.AsMemory(), token);
        } while (read.MessageType != WebSocketMessageType.Close);
        // Drop the connection as a real server does; otherwise the client waits a second for it.
        server.Dispose();

        var result = await upload;

        Assert.Multiple(() =>
        {
            Assert.That(result.Counter.Bytes, Is.EqualTo(1_000_000));
            Assert.That(result.Counter.Mbps, Is.EqualTo(16));
            Assert.That(result.MinRttUs, Is.EqualTo(18000));
            Assert.That(samples.Updates.Single().Point, Is.EqualTo(new SpeedTestPoint(0.5, 16, SpeedTestPhase.Upload)));
        });
    }

    private static async Task<(WebSocket Client, WebSocket Server)> ConnectSocketsAsync(CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
            var server = await listener.AcceptTcpClientAsync(token);
            return (WebSocket.CreateFromStream(client.GetStream(), false, null, Timeout.InfiniteTimeSpan),
                WebSocket.CreateFromStream(server.GetStream(), true, null, Timeout.InfiniteTimeSpan));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private sealed class Samples(Action? onReport = null) : IProgress<SpeedTestUpdate>
    {
        internal List<SpeedTestUpdate> Updates { get; } = [];

        public void Report(SpeedTestUpdate value)
        {
            Updates.Add(value);
            onReport?.Invoke();
        }
    }

    private sealed class LocatorHandler(string response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.That(request.RequestUri?.Host, Is.EqualTo("locate.measurementlab.net"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        }
    }
}
