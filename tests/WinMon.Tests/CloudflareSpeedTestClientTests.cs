using System.Globalization;
using System.Net;
using NUnit.Framework;
using WinMon.SpeedTest;
using System.Net.Http;

namespace WinMon.Tests;

[TestFixture]
public sealed class CloudflareSpeedTestClientTests
{
    [Test]
    public async Task MeasuresCloudflareWithHttpsProbesAndCountsBothTransferDirections()
    {
        var requests = new List<(HttpMethod Method, string Path, int Bytes)>();
        var payload = new byte[25_000_000];
        using var http = new HttpClient(new Handler((request, _) =>
        {
            var uri = request.RequestUri!;
            Assert.That(uri.GetLeftPart(UriPartial.Authority), Is.EqualTo("https://speed.cloudflare.com"));
            Assert.That(uri.Query, Does.StartWith("?bytes="));
            var bytes = int.Parse(uri.Query.AsSpan("?bytes=".Length), CultureInfo.InvariantCulture);
            requests.Add((request.Method, uri.AbsolutePath, bytes));
            if (request.Method == HttpMethod.Post)
            {
                Assert.That(request.Content?.Headers.ContentLength, Is.EqualTo(bytes));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new MemoryStream(payload, 0, bytes, false))
            });
        }));
        var updates = new Updates();

        var result = await CloudflareSpeedTestClient.RunAsync(http, updates, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(requests.Take(4), Is.All.EqualTo((HttpMethod.Get, "/__down", 0)));
            Assert.That(requests.Skip(4).Where(request => request.Method == HttpMethod.Get)
                .Select(request => request.Path), Is.All.EqualTo("/__down"));
            Assert.That(requests.Where(request => request.Method == HttpMethod.Post)
                .Select(request => request.Path), Is.All.EqualTo("/__up"));
            Assert.That(result.Bytes, Is.EqualTo(requests.Sum(request => request.Bytes)));
            Assert.That(result.DownloadMbps, Is.GreaterThan(0));
            Assert.That(result.UploadMbps, Is.GreaterThan(0));
            Assert.That(result.LatencyMs, Is.GreaterThan(0));
            Assert.That(updates.Items.Where(update => update.Point is null).Select(update => update.Phase),
                Is.EqualTo(new[] { SpeedTestPhase.Latency, SpeedTestPhase.Download, SpeedTestPhase.Upload }));
            Assert.That(updates.Items[0].Server, Is.EqualTo("speed.cloudflare.com"));
            Assert.That(updates.Items.Count(update => update.Point is not null), Is.EqualTo(requests.Count - 4));
        });
    }

    [Test]
    public void RejectsIncompleteDownloadBeforeStartingUpload()
    {
        var requests = new List<HttpMethod>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            requests.Add(request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        Assert.ThrowsAsync<InvalidDataException>(() =>
            CloudflareSpeedTestClient.RunAsync(http, new Updates(), CancellationToken.None));
        Assert.That(requests, Has.Count.EqualTo(5));
        Assert.That(requests, Is.All.EqualTo(HttpMethod.Get));
    }

    [Test]
    public async Task CancellationInterruptsAnActiveCloudflareRequest()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        var run = CloudflareSpeedTestClient.RunAsync(http, new Updates(), cancellation.Token);
        await started.Task.WaitAsync(cancellation.Token);
        await cancellation.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(() => run);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return send(request, cancellationToken);
        }
    }

    private sealed class Updates : IProgress<SpeedTestUpdate>
    {
        internal List<SpeedTestUpdate> Items { get; } = [];

        public void Report(SpeedTestUpdate value)
        {
            Items.Add(value);
        }
    }
}