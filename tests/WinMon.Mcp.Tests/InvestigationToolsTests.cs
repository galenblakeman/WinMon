using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class InvestigationToolsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private string _folder = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("WinMonMcpInvestigation-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_folder, true);
    }

    [Test]
    public async Task ReadsIncidentPagesWithSavedTrafficLifecycleAndRedactedEvents()
    {
        var file = Path.Combine(_folder, "capture.wmincident");
        var process = new ProcessUsage(42, 123, "worker", 25) { ImagePath = @"C:\private\secret.exe" };
        var sample = new MonitorSample(Start, 25, [process], 0, MonotonicTimestamp: Stopwatch.Frequency)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample { ReceiveBytesPerSecond = 10, SendBytesPerSecond = 20 }
        };
        var network = new ProcessNetworkFrame(Stopwatch.Frequency, Stopwatch.Frequency,
            ProcessNetworkQuality.Provisional,
            [new(42, 123, 100, 200, 10, 20)]);
        var later = sample with { Timestamp = Start.AddSeconds(1), MonotonicTimestamp = 2 * Stopwatch.Frequency };
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(sample, network, [process], [process], []), new(later, null, [], null, null)], CaptureMetric.Network,
            0)
        {
            DiskTrace = new IncidentDiskTrace("C:", IncidentDiskTraceStatus.Shortened, Start,
                Start.AddSeconds(1), 2, 500, 1, 0, false,
                [new IncidentDiskProcess(42, 123, "worker", 1, 100, 100)]),
            WindowsEvents = new IncidentEventResult(
                [
                    new(Start, "Example", 42, IncidentEventLevel.Warning, "secret event message", 42, 123),
                    new(later.Timestamp, "Example", 43, IncidentEventLevel.Information, "another secret")
                ],
                [
                    new("Application", IncidentEventCoverageStatus.Complete),
                    new("System", IncidentEventCoverageStatus.TimedOut)
                ], true)
        };
        recording.Save(file);
        File.WriteAllText(Path.Combine(_folder, "other.txt"), "unrelated");
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var listing = Json(await tools.ListIncidentBundles(_folder)).GetProperty("data");
        Assert.That(listing.EnumerateArray().Select(row => row.GetProperty("fileName").GetString()),
            Is.EqualTo(new[] { "capture.wmincident" }));

        var first = Json(await tools.ReadIncidentBundle(file, limit: 1, eventLimit: 1));
        var data = first.GetProperty("data");
        var point = data.GetProperty("points")[0];
        Assert.Multiple(() =>
        {
            Assert.That(first.GetProperty("freshness").GetString(), Is.EqualTo("historical"));
            Assert.That(first.GetRawText(),
                Does.Not.Contain("secret").And.Not.Contain("imagePath").And.Not.Contain("message"));
            Assert.That(data.GetProperty("selectedUtc").GetDateTimeOffset(), Is.EqualTo(Start));
            Assert.That(data.GetProperty("nextStartIndex").GetInt32(), Is.EqualTo(1));
            Assert.That(data.GetProperty("nextEventOffset").GetInt32(), Is.EqualTo(1));
            Assert.That(point.GetProperty("traffic")[0].GetProperty("receivedBytes").GetInt64(), Is.EqualTo(100));
            Assert.That(point.GetProperty("started")[0].GetProperty("identity").GetProperty("startToken").GetString(),
                Is.EqualTo("123"));
            Assert.That(point.GetProperty("processes")[0].GetProperty("metricValue").GetDouble(), Is.EqualTo(30));
            Assert.That(data.GetProperty("events")[0].GetProperty("observationIndex").GetInt32(), Is.Zero);
            Assert.That(data.GetProperty("eventSourceLimitReached").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("eventCoverage")[1].GetProperty("status").GetString(), Is.EqualTo("TimedOut"));
            var trace = data.GetProperty("diskTrace");
            Assert.That(trace.GetProperty("status").GetString(), Is.EqualTo("Shortened"));
            Assert.That(trace.GetProperty("observedBytes").GetInt64(), Is.EqualTo(500));
            Assert.That(trace.GetProperty("boundaryOperations").GetInt32(), Is.EqualTo(1));
            Assert.That(trace.GetProperty("processes")[0].GetProperty("startToken").GetString(), Is.EqualTo("123"));
            Assert.That(trace.GetProperty("processes")[0].GetProperty("readBytes").GetInt64(), Is.EqualTo(100));
        });
        var second = Json(await tools.ReadIncidentBundle(file, 1, eventOffset: 1)).GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(second.GetProperty("points")[0].GetProperty("started").ValueKind,
                Is.EqualTo(JsonValueKind.Null));
            Assert.That(second.GetProperty("points")[0].GetProperty("traffic").ValueKind,
                Is.EqualTo(JsonValueKind.Null));
            Assert.That(second.GetProperty("events")[0].GetProperty("eventId").GetInt32(), Is.EqualTo(43));
            Assert.That(second.GetProperty("nextStartIndex").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(second.GetProperty("nextEventOffset").ValueKind, Is.EqualTo(JsonValueKind.Null));
        });
        Assert.That((await tools.ReadIncidentBundle(file, 3)).IsError, Is.True);
    }

    [Test]
    public async Task InvalidOrCorruptIncidentReturnsNoContents()
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That((await tools.ReadIncidentBundle(@"\\host\share\capture.wmincident")).IsError, Is.True);
        Assert.That((await tools.ReadIncidentBundle(Path.Combine(_folder, "other.txt"))).IsError, Is.True);
        var file = Path.Combine(_folder, "corrupt.wmincident");
        await File.WriteAllTextAsync(file, "secret file contents");
        var result = Json(await tools.ReadIncidentBundle(file));
        Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(result.GetRawText(), Does.Not.Contain("secret"));
    }

    [Test]
    public async Task ComparesSavedIncidentReadingsAndReportsMissingCoverage()
    {
        var first = Path.Combine(_folder, "first.wmincident");
        var second = Path.Combine(_folder, "second.wmincident");
        SaveCpuIncident(first, [40, 60]);
        SaveCpuIncident(second, [null, 100]);
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);

        var reply = Json(await tools.CompareIncidentBundles(first, second));
        var data = reply.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("metric").GetString(), Is.EqualTo("Cpu"));
            Assert.That(data.GetProperty("first").GetProperty("average").GetDouble(), Is.EqualTo(50));
            Assert.That(data.GetProperty("second").GetProperty("peak").GetDouble(), Is.EqualTo(100));
            Assert.That(data.GetProperty("second").GetProperty("gapCount").GetInt32(), Is.EqualTo(1));
            Assert.That(data.GetProperty("second").GetProperty("observedCount").GetInt32(), Is.EqualTo(1));
            Assert.That(data.GetProperty("averageChange").GetDouble(), Is.EqualTo(50));
            Assert.That(data.GetProperty("peakChange").GetDouble(), Is.EqualTo(40));
            Assert.That(data.GetProperty("first").GetProperty("during").GetProperty("observations").GetInt32(),
                Is.EqualTo(2));
            Assert.That(reply.GetRawText(), Does.Not.Contain(_folder));
        });
        Assert.That((await tools.CompareIncidentBundles(first, first)).IsError, Is.True);
    }

    private static void SaveCpuIncident(string file, double?[] values)
    {
        var observations = values.Select((value, index) => new IncidentObservation(
            new MonitorSample(Start.AddSeconds(index), value, [], 0, value is null,
                MonotonicTimestamp: (index + 1) * Stopwatch.Frequency)
            { IntervalSeconds = 1 }, null, [], null, null)).ToArray();
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
            CaptureMetric.Cpu, 0).Save(file);
    }

    [Test]
    public async Task IncidentResponseBudgetPreservesSelectionAndResumableIndex()
    {
        var file = Path.Combine(_folder, "large.wmincident");
        var processes = Enumerable.Range(1, 10)
            .Select(pid => new ProcessUsage(pid, pid + 100, new string('界', 512), pid)).ToArray();
        var observations = Enumerable.Range(0, 31).Select(index => new IncidentObservation(
            new MonitorSample(Start.AddSeconds(index), 20, processes, 0,
                MonotonicTimestamp: (index + 1) * Stopwatch.Frequency),
            null, [], processes, [])).ToArray();
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations, CaptureMetric.Cpu,
            15).Save(file);
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var reply = await tools.ReadIncidentBundle(file, top: 10);
        var json = Json(reply);
        var data = json.GetProperty("data");
        var count = data.GetProperty("points").GetArrayLength();
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(reply, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(json.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(count, Is.InRange(1, 30));
            Assert.That(data.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(15));
            Assert.That(data.GetProperty("nextStartIndex").GetInt32(), Is.EqualTo(count));
        });
        var next = Json(await tools.ReadIncidentBundle(file, count, 1)).GetProperty("data");
        Assert.That(next.GetProperty("points")[0].GetProperty("index").GetInt32(), Is.EqualTo(count));
    }

    [Test]
    public async Task ResourceTrendsPageWithoutLosingWindowPeakOrCoverage()
    {
        var file = Path.Combine(_folder, "resource-trends.json.gz");
        var archive = new ResourceTrendArchive();
        foreach (var (minute, cpu, temperature) in new[] { (0, 70, 85), (2, 10, 50), (3, 20, 55) })
            archive.Add(new MonitorSample(Start.AddMinutes(minute).AddSeconds(5), cpu, [], 0)
            {
                IntervalSeconds = 5,
                Resources = new ResourceSample
                {
                    CpuTemperature = new CpuTemperatureReading(new Guid("83be5a04-3850-43f0-ac14-473ad031b944"),
                        "private-hardware-id", "cpu", "package", "CPU Package", temperature, "fixture")
                }
            });
        await ResourceTrendArchive.SaveAsync(file, archive.Snapshot());
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var end = Start.AddMinutes(4);
        var first = Json(await tools.GetResourceTrends("cpu", 168, end, filePath: file, limit: 2));
        var data = first.GetProperty("data");
        var cursor = data.GetProperty("nextBeforeUtc").GetDateTimeOffset();
        Assert.Multiple(() =>
        {
            Assert.That(data.GetProperty("sinceUtc").GetDateTimeOffset(), Is.EqualTo(end.AddDays(-7)));
            Assert.That(data.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(15));
            Assert.That(data.GetProperty("weightedAverage").GetDouble(), Is.EqualTo(100d / 3).Within(0.001));
            Assert.That(data.GetProperty("peak").GetProperty("peakUtc").GetDateTimeOffset(),
                Is.EqualTo(Start.AddSeconds(5)));
            Assert.That(data.GetProperty("points")[0].GetProperty("minuteUtc").GetDateTimeOffset(),
                Is.EqualTo(Start.AddMinutes(2)));
            Assert.That(first.GetProperty("truncated").GetBoolean(), Is.True);
        });
        var second = Json(await tools.GetResourceTrends("Cpu", 168, end, cursor, filePath: file))
            .GetProperty("data");
        Assert.That(second.GetProperty("points").GetArrayLength(), Is.EqualTo(1));
        Assert.That(second.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(15));
        Assert.That(second.GetProperty("nextBeforeUtc").ValueKind, Is.EqualTo(JsonValueKind.Null));

        var thermal = Json(await tools.GetResourceTrends("CpuTemperature", endUtc: end, filePath: file))
            .GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(thermal.GetProperty("aggregation").GetString(), Is.EqualTo("minutePeak"));
            Assert.That(thermal.GetProperty("peak").GetProperty("peak").GetDouble(), Is.EqualTo(85));
            Assert.That(thermal.GetProperty("weightedAverage").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(thermal.GetRawText(), Does.Not.Contain("private-hardware-id"));
        });

        archive.Add(new MonitorSample(Start.AddMinutes(3).AddSeconds(10), 30, [], 0) { IntervalSeconds = 5 });
        await ResourceTrendArchive.SaveAsync(file, archive.Snapshot());
        var rewritten = Json(await tools.GetResourceTrends("cpu", 168, end, filePath: file)).GetProperty("data");
        Assert.That(rewritten.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(20));
    }

    [Test]
    public async Task MissingAndInvalidTrendArchivesHaveDistinctStatuses()
    {
        var file = Path.Combine(_folder, "resource-trends.json.gz");
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That((await tools.GetResourceTrends("0", filePath: file)).IsError, Is.True);
        Assert.That((await tools.GetResourceTrends("Cpu", 169, filePath: file)).IsError, Is.True);
        Assert.That((await tools.GetResourceTrends("Cpu", endUtc: DateTimeOffset.MaxValue, filePath: file)).IsError,
            Is.True);
        Assert.That(Json(await tools.GetResourceTrends("Cpu", filePath: file)).GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
        await File.WriteAllTextAsync(file, "corrupt");
        Assert.That(Json(await tools.GetResourceTrends("Cpu", filePath: file)).GetProperty("status").GetString(),
            Is.EqualTo("unavailable"));
    }

    [TestCase("MemoryBytes", "bytes")]
    [TestCase("PrimaryDiskRead", "bytesPerSecond")]
    [TestCase("SecondaryDiskWrite", "bytesPerSecond")]
    [TestCase("Send", "bytesPerSecond")]
    [TestCase("CpuPerformanceLimited", "indicator")]
    [TestCase("GpuThermalLimited", "indicator")]
    [TestCase("CommitUtilizationPercent", "percent")]
    [TestCase("PagingReadsPerSecond", "readsPerSecond")]
    public async Task ResourceTrendReportsMetricUnitWithNoObservations(string metric, string unit)
    {
        var absent = Path.Combine(_folder, "absent.json.gz");
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);

        var reply = Json(await tools.GetResourceTrends(metric, endUtc: Start, filePath: absent));

        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("notObserved"));
        Assert.That(reply.GetProperty("data").GetProperty("unit").GetString(), Is.EqualTo(unit));
    }

    [Test]
    public async Task TrendBudgetPreservesPeakAndCursorAcrossTargetChanges()
    {
        var file = Path.Combine(_folder, "dense-resource-trends.json.gz");
        var label = new string('界', 256);
        var buckets = Enumerable.Range(0, 240).Select(index =>
        {
            var minute = Start.AddMinutes(index);
            var value = index == 0 ? 150 : 10;
            return new ResourceTrendBucket(minute, new Dictionary<ResourceTrendMetric, ResourceTrendValue>
            {
                [ResourceTrendMetric.PrimaryDiskLatency] = new(value * 5, 5, value, value, label,
                    index == 1 ? ResourceTrendBreak.ResourceChanged : ResourceTrendBreak.None)
                {
                    DeviceId = index == 0 ? "private-original" : "private-next",
                    DeviceLabel = label,
                    PeakUtcTicks = minute.AddSeconds(5).UtcTicks
                }
            });
        }).ToArray();
        var end = Start.AddHours(4);
        await ResourceTrendArchive.SaveAsync(file, new ResourceTrendArchiveState(3, end, buckets));
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var reply = await tools.GetResourceTrends("PrimaryDiskLatency", 4, end, limit: 240, filePath: file);
        var json = Json(reply);
        var data = json.GetProperty("data");
        var points = data.GetProperty("points");
        var cursor = data.GetProperty("nextBeforeUtc").GetDateTimeOffset();
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(reply, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(json.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(points.GetArrayLength(), Is.InRange(1, 239));
            Assert.That(cursor, Is.EqualTo(points[0].GetProperty("minuteUtc").GetDateTimeOffset()));
            Assert.That(data.GetProperty("targetsChanged").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("weightedAverage").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(data.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(239 * 5));
            Assert.That(data.GetProperty("peak").GetProperty("peak").GetDouble(), Is.EqualTo(150));
            Assert.That(data.GetRawText(), Does.Not.Contain("private"));
        });
        var next = Json(await tools.GetResourceTrends("PrimaryDiskLatency", 4, end, cursor,
            1, file)).GetProperty("data");
        Assert.That(next.GetProperty("points")[0].GetProperty("minuteUtc").GetDateTimeOffset(),
            Is.EqualTo(cursor.AddMinutes(-1)));
    }

    [Test]
    public async Task LiveResourceHealthUsesSelectedVolumeAndValidatedSensors()
    {
        string? requested = null;
        var connection = new SensorConnection();
        await using var owner =
            new SamplingOwner(() => new HealthFrames(), TimeProvider.System, TimeSpan.FromMilliseconds(10));
        var tools = new DiagnosticTools(owner.Runtime, readVolumeLatency: (volume, _) =>
            {
                requested = volume;
                return Task.FromResult<(double?, DateTimeOffset?)>((2.5, DateTimeOffset.UtcNow));
            }, readVolumeTemperature: (_, _) => Task.FromResult<double?>(40),
            connectSensors: _ => Task.FromResult<ISensorTemperatureConnection>(connection));
        Assert.That((await tools.GetLiveResourceHealth(@"C:\Windows")).IsError, Is.True);
        var result = Json(await tools.GetLiveResourceHealth("d:"));
        var data = result.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(requested, Is.EqualTo("D:"));
            Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("diskLatencyMilliseconds").GetDouble(), Is.EqualTo(2.5));
            Assert.That(data.GetProperty("diskTemperatureCelsius").GetDouble(), Is.EqualTo(40));
            Assert.That(data.GetProperty("cpuTemperatureCelsius").GetDouble(), Is.EqualTo(61));
            Assert.That(data.GetProperty("cpuPerformanceLimitPercent").GetDouble(), Is.EqualTo(80));
            Assert.That(data.GetProperty("gpus")[0].GetProperty("atOrAboveWarning").GetBoolean(), Is.True);
            Assert.That(data.GetRawText(), Does.Not.Contain("private"));
            Assert.That(connection.Subscribed && connection.Disposed, Is.True);
        });
    }

    [Test]
    public async Task LiveResourceHealthKeepsNativeReadingsWhenSensorsAreUnavailable()
    {
        await using var owner =
            new SamplingOwner(() => new HealthFrames(), TimeProvider.System, TimeSpan.FromMilliseconds(10));
        var tools = new DiagnosticTools(owner.Runtime,
            readVolumeLatency: (_, _) =>
                Task.FromResult<(double?, DateTimeOffset?)>((9, DateTimeOffset.UtcNow.AddMinutes(-1))),
            readVolumeTemperature: (_, _) => Task.FromResult<double?>(null),
            connectSensors: _ => throw new UnauthorizedAccessException("private service details"));
        var result = Json(await tools.GetLiveResourceHealth("C:"));
        var data = result.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("partial"));
            Assert.That(data.GetProperty("sensorServiceState").GetString(), Is.EqualTo("unavailable"));
            Assert.That(data.GetProperty("diskLatencyMilliseconds").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(data.GetProperty("cpuTemperatureCelsius").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(data.GetProperty("gpus")[0].GetProperty("temperatureCelsius").GetDouble(), Is.EqualTo(92));
            Assert.That(data.GetRawText(), Does.Not.Contain("private"));
        });
    }

    [Test]
    public async Task LiveResourceHealthKeepsLatencyWhileTemperatureProbeIsStalled()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pending = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        await using var owner =
            new SamplingOwner(() => new HealthFrames(), TimeProvider.System, TimeSpan.FromMilliseconds(10));
        var tools = new DiagnosticTools(owner.Runtime,
            readVolumeLatency: (volume, _) => Task.FromResult<(double?, DateTimeOffset?)>(
                (volume == "C:" ? 2.5 : 4.5, DateTimeOffset.UtcNow)),
            readVolumeTemperature: (_, _) =>
            {
                Interlocked.Increment(ref requests);
                return pending.Task;
            });
        try
        {
            var c = Json(await tools.GetLiveResourceHealth("C:", false, deadline.Token));
            var d = Json(await tools.GetLiveResourceHealth("D:", false, deadline.Token));
            Assert.Multiple(() =>
            {
                Assert.That(requests, Is.EqualTo(1));
                Assert.That(pending.Task.IsCompleted, Is.False);
                Assert.That(d.GetProperty("data").GetProperty("volume").GetString(), Is.EqualTo("D:"));
                Assert.That(c.GetProperty("data").GetProperty("diskLatencyMilliseconds").GetDouble(), Is.EqualTo(2.5));
                Assert.That(d.GetProperty("data").GetProperty("diskLatencyMilliseconds").GetDouble(), Is.EqualTo(4.5));
                foreach (var result in new[] { c, d })
                {
                    var data = result.GetProperty("data");
                    Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("partial"));
                    Assert.That(data.GetProperty("diskTemperatureCelsius").ValueKind, Is.EqualTo(JsonValueKind.Null));
                    Assert.That(data.GetProperty("cpuPerformanceLimitPercent").GetDouble(), Is.EqualTo(80));
                    Assert.That(data.GetProperty("gpus")[0].GetProperty("temperatureCelsius").GetDouble(),
                        Is.EqualTo(92));
                }
            });
        }
        finally
        {
            pending.TrySetResult(default);
        }
    }

    private static SamplingOwner OfflineOwner()
    {
        return new SamplingOwner(() => throw new AssertionException("Saved evidence must not start live sampling"),
            TimeProvider.System);
    }

    private static JsonElement Json(CallToolResult result)
    {
        return result.StructuredContent!.Value;
    }

    private sealed class HealthFrames : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options)
        {
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 20, [], 0)
            {
                Resources = new ResourceSample
                {
                    CpuPerformanceLimitPercent = 80, GpuId = "private-adapter-id",
                    GpuThermals = [new GpuThermalReading("private-adapter-id", "GPU", 92, null, null, 90, null)]
                }
            });
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class SensorConnection : ISensorTemperatureConnection
    {
        internal bool Subscribed { get; private set; }
        internal bool Disposed { get; private set; }

        public Task SubscribeAsync(CancellationToken token)
        {
            Subscribed = true;
            return Task.CompletedTask;
        }

        public Task<SensorSnapshot> SnapshotAsync(CancellationToken token)
        {
            var now = Stopwatch.GetTimestamp();
            return Task.FromResult(new SensorSnapshot(Guid.NewGuid(), 1, now, Stopwatch.Frequency,
                SensorServiceQuality.Complete,
                new CpuSensorReading("private-cpu-id", "cpu", "package", "CPU Package", 61, "fixture", now)));
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
