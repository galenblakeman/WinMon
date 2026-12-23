using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class McpArchiveExtensionsTests
{
    [Test]
    public async Task SensitiveToolsRequireServerHeldApprovalBeforeReadingOrRecording()
    {
        await using var owner = QueryHarness.GuardedOwner();
        var tools = new DiagnosticTools(owner.Runtime);
        var folder = _folder;
        var incident = Path.Combine(folder, "approval-test.wmincident");
        var replies = new[]
        {
            await tools.GetNetworkConnections(includeEndpoints: true),
            await tools.GetHardwareInfo(true),
            await tools.ReadCaptureReport(folder, "WinMon-capture_2026-12-22_12-00-00_o+0000_cpu.txt", true),
            await tools.ReadIncidentBundle(incident),
            await tools.CompareIncidentBundles(incident, Path.Combine(folder, "second.wmincident")),
            await tools.RecordIncident(incident, durationSeconds: 1),
            await tools.StartIncidentWatch(folder, "Cpu", 50)
        };
        Assert.That(replies.All(reply => reply.IsError == true &&
            Json(reply).GetProperty("status").GetString() == "approvalRequired"), Is.True);
        Assert.That(File.Exists(incident), Is.False);
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private string _folder = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("WinMonMcpArchiveExtensions-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_folder, true);
    }

    [Test]
    public async Task RecorderStatusReportsArchiveBoundsCoverageAndRecentObservation()
    {
        var file = await WriteTrends();
        await using var owner = OfflineOwner(Start.AddMinutes(3));
        var reply = Json(await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).GetRecorderStatus(file));
        var data = reply.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("retainedFirstMinuteUtc").GetDateTimeOffset(), Is.EqualTo(Start));
            Assert.That(data.GetProperty("retainedLastMinuteUtc").GetDateTimeOffset(), Is.EqualTo(Start.AddMinutes(2)));
            Assert.That(data.GetProperty("lastObservedMinuteUtc").GetDateTimeOffset(), Is.EqualTo(Start.AddMinutes(2)));
            Assert.That(data.GetProperty("lastHourCpuCoverage").GetDouble(), Is.EqualTo(15d / 3600));
            Assert.That(data.GetProperty("archiveLastWriteUtc").GetDateTimeOffset().Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(data.GetRawText(), Does.Not.Contain(_folder));
        });
    }

    [Test]
    public async Task ParallelArchiveAndIncidentReadsAllSucceed()
    {
        var trends = await WriteTrends();
        var incident = Path.Combine(_folder, "parallel.wmincident");
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(new MonitorSample(Start, 50, [], 0, false, 1), null, [], null, null)], CaptureMetric.Cpu, 0)
            .Save(incident, false);
        var second = Path.Combine(_folder, "parallel-second.wmincident");
        File.Copy(incident, second);
        await using var owner = OfflineOwner(Start.AddMinutes(3));
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var calls = Enumerable.Range(0, 5).SelectMany(_ => new Func<Task<CallToolResult>>[]
        {
            () => tools.GetRecorderStatus(trends),
            () => tools.GetNetworkReliability(Start.AddHours(-1), Start, trends),
            () => tools.GetResourceTrends("Cpu", 1, Start.AddMinutes(3), filePath: trends),
            () => tools.GetResourceTrendSummary(["Cpu"], Start.AddHours(-1).AddMinutes(3), Start.AddMinutes(3), trends),
            () => tools.ReadIncidentBundle(incident),
            () => tools.CompareIncidentBundles(incident, second)
        });
        var replies = await Task.WhenAll(calls.Select(call => Task.Run(call))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.That(replies.Select(reply => Json(reply).GetProperty("status").GetString()),
            Has.None.EqualTo("busy").And.None.EqualTo("invalidInput"));
    }

    [Test]
    public async Task RecorderStatusDistinguishesMissingAndInvalidArchives()
    {
        var file = Path.Combine(_folder, "missing.json.gz");
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That(Json(await tools.GetRecorderStatus(file)).GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
        await File.WriteAllTextAsync(file, "corrupt");
        Assert.That(Json(await tools.GetRecorderStatus(file)).GetProperty("status").GetString(),
            Is.EqualTo("unavailable"));
        Assert.That((await tools.GetRecorderStatus("relative.json.gz")).IsError, Is.True);
    }

    [Test]
    public async Task MultiMetricSummarySharesWindowAndRetainsPeakAndCoverage()
    {
        var file = await WriteTrends();
        await using var owner = OfflineOwner();
        var reply = Json(await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).GetResourceTrendSummary(["Cpu", "MemoryPercent"], Start,
            Start.AddHours(1), file));
        var data = reply.GetProperty("data");
        var metrics = data.GetProperty("metrics");
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("sinceUtc").GetDateTimeOffset(), Is.EqualTo(Start));
            Assert.That(data.GetProperty("untilUtc").GetDateTimeOffset(), Is.EqualTo(Start.AddHours(1)));
            Assert.That(metrics.GetArrayLength(), Is.EqualTo(2));
            Assert.That(metrics[0].GetProperty("metric").GetString(), Is.EqualTo("Cpu"));
            Assert.That(metrics[0].GetProperty("observedSeconds").GetDouble(), Is.EqualTo(15));
            Assert.That(metrics[0].GetProperty("weightedAverage").GetDouble(), Is.EqualTo(100d / 3).Within(.001));
            Assert.That(metrics[0].GetProperty("peak").GetProperty("peak").GetDouble(), Is.EqualTo(70));
            Assert.That(metrics[0].GetProperty("points").GetArrayLength(), Is.Zero);
            Assert.That(metrics[1].GetProperty("weightedAverage").GetDouble(), Is.EqualTo(50));
        });
    }

    [TestCase("duplicate")]
    [TestCase("unknown")]
    [TestCase("empty")]
    public async Task TrendSummaryRejectsInvalidMetricSets(string kind)
    {
        string[] metrics = kind switch
        {
            "duplicate" => ["Cpu", "cpu"], "unknown" => ["unknown"], "empty" => [],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await using var owner = OfflineOwner();
        var reply = await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).GetResourceTrendSummary(metrics, Start, Start.AddHours(1));
        Assert.That(reply.IsError, Is.True);
        Assert.That(Json(reply).GetProperty("status").GetString(), Is.EqualTo("invalidInput"));
    }

    [Test]
    public async Task TrendSummaryRejectsMisalignedOrOverlongWindows()
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That((await tools.GetResourceTrendSummary(["Cpu"], Start.AddSeconds(1), Start.AddHours(1))).IsError,
            Is.True);
        Assert.That((await tools.GetResourceTrendSummary(["Cpu"], Start, Start.AddHours(169))).IsError, Is.True);
    }

    [Test]
    public async Task TrendSummaryReportsUnavailableForCorruptArchive()
    {
        var file = Path.Combine(_folder, "corrupt-trends.bin");
        await File.WriteAllTextAsync(file, "corrupt");
        await using var owner = OfflineOwner();

        var reply = Json(await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).GetResourceTrendSummary(["Cpu"], Start,
            Start.AddHours(1), file));

        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
    }

    [Test]
    public void DetailedHistoryLoadsOnlyPagedProcessesAcrossChunks()
    {
        var file = Path.Combine(_folder, "history.bin");
        var samples = Enumerable.Range(0, RestartHistory.ChunkSamples + 5)
            .Select(i => Sample(Start.AddSeconds(i / 2), i + 1)).ToArray();
        Assert.That(RestartHistory.SaveNormal(file, "test", samples, RestartClock.System), Is.True);
        using var stream = File.OpenRead(file);
        var start = Start.AddSeconds(1);
        var end = Start.AddSeconds(4);
        var page = RestartHistory.ReadNormalPage(stream, RestartClock.System, out _, start, end, 2, 3)!;
        Assert.That(page.Samples.Select(s => s.Timestamp), Is.EqualTo(samples.Select(s => s.Timestamp)));
        Assert.That(page.Samples.SelectMany(s => s.Processes).Select(p => p.CpuPercent),
            Is.EqualTo(new double[] { 5, 6, 7 }));
        var query = DetailedHistoryQuery.Read(page.Samples, start, end, 2, 3);
        Assert.That(query.MatchingObservations, Is.EqualTo(6));
        Assert.That(query.NextOffset, Is.EqualTo(5));
        stream.Position = 0;
        var machine = RestartHistory.ReadNormalPage(stream, RestartClock.System, out _, start, end, 0, 3, true)!;
        Assert.That(machine.Samples.SelectMany(s => s.Processes), Is.Empty);
        stream.Position = 0;
        var full = RestartHistory.ReadNormalSamples(stream, RestartClock.System, out _)!;
        Assert.That(full.Samples.SelectMany(s => s.Processes).Count(), Is.EqualTo(samples.Length));
    }

    [Test]
    public async Task DetailedHistoryPagesSavedSamplesWithoutDisclosingPaths()
    {
        var file = Path.Combine(_folder, "history.bin");
        var samples = Enumerable.Range(0, 3).Select(index => Sample(Start.AddSeconds(index + 1), index + 1)).ToArray();
        Assert.That(RestartHistory.SaveNormal(file, "test", samples, RestartClock.System), Is.True);
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var first = Json(await tools.GetDetailedHistory(Start, Start.AddSeconds(4), "Cpu", limit: 2, top: 1,
            filePath: file));
        var data = first.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(first.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("matchingObservations").GetInt32(), Is.EqualTo(3));
            Assert.That(data.GetProperty("points").GetArrayLength(), Is.EqualTo(2));
            Assert.That(data.GetProperty("nextOffset").GetInt32(), Is.EqualTo(2));
            Assert.That(first.GetRawText(), Does.Not.Contain("private-secret"));
        });
        var second = Json(await tools.GetDetailedHistory(Start, Start.AddSeconds(4), "Cpu", offset: 2, filePath: file));
        Assert.That(second.GetProperty("data").GetProperty("points")[0].GetProperty("index").GetInt32(), Is.EqualTo(2));
        var filtered = Json(await tools.GetDetailedHistory(Start, Start.AddSeconds(4), "Cpu", filePath: file,
            application: "worker"));
        Assert.That(filtered.GetProperty("data").GetProperty("points")[0].GetProperty("processes").GetArrayLength(), Is.EqualTo(1));
        var noMatch = Json(await tools.GetDetailedHistory(Start, Start.AddSeconds(4), "Cpu", filePath: file,
            application: "private-secret"));
        Assert.That(noMatch.GetProperty("data").GetProperty("points")[0].GetProperty("processes").GetArrayLength(), Is.Zero);
    }

    [TestCase("{\"PrimaryDrive\":\"C:\",\"SecondaryDrive\":\"d:\"}", "C:", "D:")]
    [TestCase("{\"PrimaryDrive\":\"D:\",\"SecondaryDrive\":\"d:\"}", "D:", null)]
    [TestCase("{\"SecondaryDrive\":\"D:/folder\"}", null, null)]
    [TestCase("{\"SecondaryDrive\":null}", null, null)]
    [TestCase("{", null, null)]
    public void SamplingDrivesRespectDesktopSelection(string json, string? primary, string? secondary)
    {
        var file = Path.Combine(_folder, "settings.json");
        File.WriteAllText(file, json);
        Assert.That(SamplingOwner.ReadDrives(file), Is.EqualTo((primary, secondary)));
    }

    private sealed class DriveSource : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options) => new(new MonitorSample(DateTimeOffset.UtcNow, 5, [], 0)
        {
            Resources = new ResourceSample
            {
                UsedMemoryBytes = 1, TotalMemoryBytes = 100,
                DiskName = options.PrimaryDrive ?? "", DiskActivePercent = 4,
                SecondaryDiskName = options.SecondaryDrive ?? "", SecondaryDiskActivePercent = 0,
                SecondaryDiskWriteBytesPerSecond = 1024
            }
        });
        public void Reset() { }
        public void Dispose() { }
    }

    [Test]
    public async Task DesktopDrivesReachLiveSnapshot()
    {
        var file = Path.Combine(_folder, "settings.json");
        File.WriteAllText(file, """{"PrimaryDrive":"C:","SecondaryDrive":"D:"}""");
        await using var owner = new SamplingOwner(() => new DriveSource(), TimeProvider.System,
            TimeSpan.FromMilliseconds(100), settingsPath: file);
        await owner.StartAsync(default);
        var snapshot = Json(await new DiagnosticTools(owner.Runtime).GetSystemSnapshot(default));
        Assert.That(snapshot.GetProperty("data").ValueKind, Is.EqualTo(JsonValueKind.Object), snapshot.GetRawText());
        var disks = snapshot.GetProperty("data").GetProperty("disks");
        Assert.That(disks.GetArrayLength(), Is.EqualTo(2));
        Assert.That(disks[0].GetProperty("name").GetString(), Is.EqualTo("C:"));
        Assert.That(disks[1].GetProperty("name").GetString(), Is.EqualTo("D:"));
        Assert.That(disks[1].GetProperty("activePercent").GetDouble(), Is.Zero);
        Assert.That(disks[1].GetProperty("writeBytesPerSecond").GetDouble(), Is.EqualTo(1024));
    }

    [TestCase("checkpointMissing")]
    [TestCase("checkpointInvalid")]
    [TestCase("checkpointNewerVersion")]
    public async Task DetailedHistoryExplainsUnavailableCheckpoint(string reason)
    {
        var file = Path.Combine(_folder, "private-history.bin");
        if (reason == "checkpointInvalid") File.WriteAllBytes(file, [0]);
        if (reason == "checkpointNewerVersion")
        {
            Assert.That(RestartHistory.SaveNormal(file, "test", [Sample(Start, 1)], RestartClock.System), Is.True);
            using var writer = new BinaryWriter(File.OpenWrite(file));
            writer.Seek(4, SeekOrigin.Begin);
            writer.Write(RestartHistory.FormatVersion + 1);
        }
        await using var owner = OfflineOwner();
        var reply = Json(await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true)
            .GetDetailedHistory(Start, Start.AddSeconds(1), filePath: file));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(reply.GetProperty("collectionError").GetString(), Is.EqualTo(reason));
        Assert.That(reply.GetRawText(), Does.Not.Contain("private-history"));
    }

    [Test]
    public async Task DetailedHistoryRejectsUnsupportedMetricAndWindow()
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That((await tools.GetDetailedHistory(Start, Start.AddHours(2))).IsError, Is.True);
        Assert.That((await tools.GetDetailedHistory(Start, Start.AddMinutes(1), "Process")).IsError, Is.True);
        Assert.That((await tools.GetDetailedHistory(Start, Start.AddMinutes(1), pid: 42)).IsError, Is.True);
        Assert.That((await tools.GetDetailedHistory(Start, Start.AddMinutes(1), filePath: "history.txt")).IsError,
            Is.True);
    }

    [TestCase("relative.wmincident", "Cpu", 1, null, 1)]
    [TestCase("C:\\temp\\capture.txt", "Cpu", 1, null, 1)]
    [TestCase("C:\\temp\\capture.wmincident", "Process", 1, null, 1)]
    [TestCase("C:\\temp\\capture.wmincident", "Cpu", 0, null, 1)]
    [TestCase("C:\\temp\\capture.wmincident", "Cpu", 1, null, 2)]
    [TestCase("C:\\temp\\capture.wmincident", "Cpu", 1, -1d, 1)]
    public async Task RecordIncidentRejectsInvalidInput(string path, string metric, int duration, double? threshold,
        int hold)
    {
        await using var owner = OfflineOwner();
        var reply = await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).RecordIncident(path, metric, duration, threshold, hold);
        Assert.That(reply.IsError, Is.True);
        Assert.That(Json(reply).GetProperty("status").GetString(), Is.EqualTo("invalidInput"));
    }

    [Test]
    public async Task RecordIncidentWritesBoundedBundleAndRedactsOutput()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "capture.wmincident");
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 1);
        await harness.Publish(80);
        var reply = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        var data = reply.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("fileName").GetString(), Is.EqualTo("capture.wmincident"));
            Assert.That(data.GetProperty("observationCount").GetInt32(), Is.EqualTo(1));
            Assert.That(data.GetProperty("thresholdTriggered").GetBoolean(), Is.False);
            Assert.That(reply.GetRawText(), Does.Not.Contain(_folder).And.Not.Contain("private-secret"));
            Assert.That(File.Exists(file), Is.True);
        });
        var bundle = Json(await harness.Tools.ReadIncidentBundle(file)).GetProperty("data");
        Assert.That(bundle.GetProperty("eventCoverage").EnumerateArray().Select(row => row.GetProperty("status").GetString()),
            Is.All.EqualTo("NotCollected"));
        var saved = IncidentRecording.Load(file);
        Assert.That(saved.Observations, Has.Length.EqualTo(1));
        Assert.That(saved.SelectedIndex, Is.Zero);
    }

    [Test]
    public async Task RecordIncidentCanCaptureMoreThanSixtySeconds()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "long.wmincident");
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 65);
        for (var index = 0; index < 65; index++) await harness.Publish(40);
        var reply = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
        Assert.That(IncidentRecording.Load(file).Observations.Length, Is.EqualTo(65));
    }

    [Test]
    public async Task RecordIncidentKeepsProcessTrafficWithoutEndpointFlows()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "traffic.wmincident");
        var network = new ProcessNetworkFrame(Stopwatch.Frequency, Stopwatch.Frequency,
            ProcessNetworkQuality.Provisional, [new(42, 100, 100, 200, 10, 20)])
        {
            Flows = [new ProcessNetworkFlowReading(42, 100, TransportProtocol.Tcp,
                "127.0.0.1:5000", "127.0.0.1:443", 10, 20, 1, 2)]
        };
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 1);
        await harness.Publish(40, network);
        var reply = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
        var saved = IncidentRecording.Load(file).Observations[0].Network;
        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.Not.Null);
            Assert.That(saved?.Processes[0].ReceivedBytes, Is.EqualTo(100));
            Assert.That(saved?.Flows, Is.Empty);
            Assert.That(saved?.CurrentFlows, Is.Null);
        });
    }

    [TestCase(50d, "ok", true)]
    [TestCase(90d, "notObserved", false)]
    public async Task RecordIncidentRequiresSustainedThresholdBeforeWriting(double threshold, string status,
        bool expectedFile)
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "threshold.wmincident");
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 1, threshold: threshold);
        await harness.Publish(80);
        var reply = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo(status));
        Assert.That(File.Exists(file), Is.EqualTo(expectedFile));
        if (expectedFile)
            Assert.That(IncidentRecording.Load(file).Trigger?.Threshold, Is.EqualTo(threshold));
    }

    [Test]
    public async Task RecordIncidentSupportsTargetedApplicationThreshold()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "targeted.wmincident");
        var pending = harness.Tools.RecordIncident(file, "ApplicationCpu", 1, 1, 1, "app.exe");
        await harness.Publish(80);
        var reply = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
        var saved = IncidentRecording.Load(file);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Metric, Is.EqualTo(CaptureMetric.Cpu));
            Assert.That(saved.Trigger?.Metric, Is.EqualTo(CaptureMetric.ApplicationCpu));
            Assert.That(saved.Trigger?.Target, Is.EqualTo("app.exe"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task NetworkIncidentStartsWithAColdSamplingOwner(bool watch)
    {
        var trafficStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var harness = CaptureHarness.CreateCold(() => new NetworkTrafficClient(async token =>
        {
            trafficStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The test traffic source never connects.");
        }));

        if (watch)
        {
            var started = Json(await harness.Tools.StartIncidentWatch(_folder, "ApplicationNetwork", 10, 1,
                target: "app.exe"));
            Assert.That(started.GetProperty("status").GetString(), Is.EqualTo("ok"));
            try
            {
                await trafficStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                await harness.Tools.StopIncidentWatch();
            }
        }
        else
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var pending = harness.Tools.RecordIncident(Path.Combine(_folder, "network.wmincident"), "ApplicationNetwork",
                10, 10, 1, "app.exe", cancel.Token);
            try
            {
                await trafficStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                cancel.Cancel();
            }

            Assert.That(async () => await pending.WaitAsync(TimeSpan.FromSeconds(5)),
                Throws.InstanceOf<OperationCanceledException>());
        }

        Assert.That(Directory.GetFiles(_folder, "*.wmincident"), Is.Empty);
    }

    [Test]
    public async Task RecordIncidentRejectsMissingTargetAndUntriggeredLongDuration()
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var file = Path.Combine(_folder, "targeted.wmincident");
        Assert.That((await tools.RecordIncident(file, "ApplicationCpu", 1, 1)).IsError, Is.True);
        Assert.That((await tools.RecordIncident(file, durationSeconds: 301)).IsError, Is.True);
        Assert.That((await tools.RecordIncident(file, "Cpu", 3601, 80)).IsError, Is.True);
    }

    [Test]
    public async Task IncidentWatchSavesOneBoundedCaptureAndReportsItsFilename()
    {
        await using var harness = await CaptureHarness.Create();
        var start = Json(await harness.Tools.StartIncidentWatch(_folder, "Cpu", 50, 1, 60, 1));
        Assert.That(start.GetProperty("status").GetString(), Is.EqualTo("ok"));
        for (var index = 0; index < 35; index++) await harness.Publish(80);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        JsonElement status;
        do
        {
            status = Json(harness.Tools.GetIncidentWatchStatus()).GetProperty("data");
            if (status.GetProperty("status").GetString() == "completed") break;
            await Task.Delay(10, deadline.Token);
        } while (true);
        Assert.Multiple(() =>
        {
            Assert.That(status.GetProperty("status").GetString(), Is.EqualTo("completed"));
            Assert.That(status.GetProperty("savedCount").GetInt32(), Is.EqualTo(1));
        });
        var name = status.GetProperty("lastFileName").GetString()!;
        var saved = IncidentRecording.Load(Path.Combine(_folder, name));
        Assert.That(saved.Trigger?.Metric, Is.EqualTo(CaptureMetric.Cpu));
        Assert.That(saved.Observations.Length, Is.InRange(15, 47));
    }

    [Test]
    public async Task IncidentWatchCanStopWithoutSavingAnUnfiredCapture()
    {
        await using var harness = await CaptureHarness.Create();
        var started = Json(await harness.Tools.StartIncidentWatch(_folder, "Cpu", 90, 1));
        Assert.That(started.GetProperty("status").GetString(), Is.EqualTo("ok"));
        var stopped = Json(await harness.Tools.StopIncidentWatch()).GetProperty("data");
        Assert.That(stopped.GetProperty("status").GetString(), Is.EqualTo("stopped"));
        Assert.That(Directory.GetFiles(_folder, "*.wmincident"), Is.Empty);
    }

    [Test]
    public async Task IncidentWatchRearmsAfterRecoveryAndSavesASecondCapture()
    {
        await using var harness = await CaptureHarness.Create();
        var started = Json(await harness.Tools.StartIncidentWatch(_folder, "Cpu", 50, 1, 90, 2));
        Assert.That(started.GetProperty("status").GetString(), Is.EqualTo("ok"));
        for (var index = 0; index < 20; index++) await harness.Publish(80);
        await WaitForSavedCount(harness.Tools, 1);
        await harness.Publish(10);
        for (var index = 0; index < 20; index++) await harness.Publish(80);
        var status = await WaitForSavedCount(harness.Tools, 2);
        Assert.That(status.GetProperty("status").GetString(), Is.EqualTo("completed"));
        Assert.That(Directory.GetFiles(_folder, "*.wmincident"), Has.Length.EqualTo(2));
    }

    private static async Task<JsonElement> WaitForSavedCount(DiagnosticTools tools, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var status = Json(tools.GetIncidentWatchStatus()).GetProperty("data");
            if (status.GetProperty("savedCount").GetInt32() == count) return status;
            await Task.Delay(10, deadline.Token);
        }
    }

    [Test]
    public async Task RecordIncidentDoesNotReplaceAnExistingFile()
    {
        var file = Path.Combine(_folder, "existing.wmincident");
        await File.WriteAllTextAsync(file, "existing contents");
        await using var owner = OfflineOwner();
        var reply = Json(await new DiagnosticTools(owner.Runtime, approveSensitive: _ => true).RecordIncident(file, durationSeconds: 1));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("fileExists"));
        Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo("existing contents"));
    }

    [Test]
    public async Task RecordIncidentRejectsAConcurrentRecordingWithoutReplacingTheFirst()
    {
        await using var harness = await CaptureHarness.Create();
        var firstFile = Path.Combine(_folder, "first.wmincident");
        var first = harness.Tools.RecordIncident(firstFile, durationSeconds: 1);
        var second = Json(await harness.Tools.RecordIncident(Path.Combine(_folder, "second.wmincident"),
            durationSeconds: 1));
        Assert.That(second.GetProperty("status").GetString(), Is.EqualTo("busy"));
        await harness.Publish(80);
        Assert.That(Json(await first.WaitAsync(TimeSpan.FromSeconds(5))).GetProperty("status").GetString(),
            Is.EqualTo("ok"));
        Assert.That(File.Exists(firstFile), Is.True);
    }

    [Test]
    public async Task RecordIncidentDeadlineLeavesNoPartialFile()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "timed-out.wmincident");
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 1);
        harness.AdvanceClock();
        harness.AdvanceClock();
        harness.AdvanceClock();
        var result = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("incomplete"));
        Assert.That(File.Exists(file), Is.False);
    }

    [Test]
    public async Task RecordIncidentDoesNotReplaceFileCreatedDuringRecording()
    {
        await using var harness = await CaptureHarness.Create();
        var file = Path.Combine(_folder, "raced.wmincident");
        var pending = harness.Tools.RecordIncident(file, durationSeconds: 1);
        await File.WriteAllTextAsync(file, "foreign contents");
        await harness.Publish(80);
        var result = Json(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("fileExists"));
        Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo("foreign contents"));
    }


    private async Task<string> WriteTrends()
    {
        var file = Path.Combine(_folder, "resource-trends.json.gz");
        var buckets = new[]
        {
            Bucket(Start, 70, 30), Bucket(Start.AddMinutes(1), 20, 50), Bucket(Start.AddMinutes(2), 10, 70)
        };
        await ResourceTrendArchive.SaveAsync(file, new ResourceTrendArchiveState(3, Start.AddMinutes(3), buckets));
        return file;
    }

    private static ResourceTrendBucket Bucket(DateTimeOffset minute, double cpu, double memory)
    {
        return new ResourceTrendBucket(minute, new Dictionary<ResourceTrendMetric, ResourceTrendValue>
        {
            [ResourceTrendMetric.Cpu] = Value(cpu, minute),
            [ResourceTrendMetric.MemoryPercent] = Value(memory, minute)
        });
    }

    private static ResourceTrendValue Value(double value, DateTimeOffset minute)
    {
        return new(value * 5, 5, value, value, "private-device", ResourceTrendBreak.None)
        {
            DeviceId = "private-id", DeviceLabel = "private-label", PeakUtcTicks = minute.AddSeconds(5).UtcTicks
        };
    }

    private static MonitorSample Sample(DateTimeOffset timestamp, int sequence)
    {
        var process = new ProcessUsage(42, 100, "worker", sequence) { ImagePath = @"C:\private-secret\app.exe" };
        return new MonitorSample(timestamp, sequence, [process], 0, MonotonicTimestamp: sequence * Stopwatch.Frequency)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample { UsedMemoryBytes = (ulong)sequence, TotalMemoryBytes = 100 }
        };
    }

    private static SamplingOwner OfflineOwner(DateTimeOffset? now = null)
    {
        return new SamplingOwner(() => throw new AssertionException("Saved evidence must not start live sampling"),
            now is null ? TimeProvider.System : new StaticClock(now.Value));
    }

    private static JsonElement Json(CallToolResult result) => result.StructuredContent!.Value;

    private sealed class StaticClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CaptureClock : TimeProvider
    {
        private readonly SamplingOwnerTests.ManualClock _inner = new();
        public override long TimestampFrequency => _inner.TimestampFrequency;
        public override long GetTimestamp() => _inner.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => Start.AddTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _inner.CreateTimer(callback, state, dueTime, period);
        internal void Advance() => _inner.Advance(TimeSpan.FromSeconds(1));
    }

    private sealed class CaptureSource : IFrameSource
    {
        internal readonly BlockingCollection<CapturedFrame> Frames = [];
        public CapturedFrame Capture(SamplingOptions options) => Frames.Take();
        public void Reset() { }
        // The harness owns the queue until sampling has joined.
        public void Dispose() { }
    }

    private sealed class CaptureHarness : IAsyncDisposable
    {
        private readonly CaptureSource _source = new();
        private readonly CaptureClock _clock = new();
        private IAsyncDisposable? _lease;
        internal SamplingOwner Owner { get; }
        internal DiagnosticTools Tools { get; }

        private CaptureHarness(Func<NetworkTrafficClient>? createTraffic = null)
        {
            Owner = new SamplingOwner(() => _source, _clock, TimeSpan.FromTicks(1), createTraffic);
            Tools = new DiagnosticTools(Owner.Runtime, approveSensitive: _ => true);
        }

        internal static CaptureHarness CreateCold(Func<NetworkTrafficClient>? createTraffic = null)
        {
            var result = new CaptureHarness(createTraffic);
            result._source.Frames.Add(Frame(Start, 10));
            result._source.Frames.Add(Frame(Start, 10));
            return result;
        }

        internal static async Task<CaptureHarness> Create()
        {
            var result = CreateCold();
            result._lease = await result.Owner.Runtime.AcquireAsync(default);
            await result.Owner.Runtime.CurrentAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            return result;
        }

        internal async Task Publish(double cpu, ProcessNetworkFrame? network = null)
        {
            var sequence = Owner.Runtime.ReadAfter(0).Last().Sequence;
            _clock.Advance();
            _source.Frames.Add(Frame(_clock.GetUtcNow(), cpu) with { ObservedNetwork = network });
            await Owner.Runtime.WaitForChangeAsync(sequence, default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        internal void AdvanceClock() => _clock.Advance();


        private static CapturedFrame Frame(DateTimeOffset timestamp, double cpu)
        {
            return new CapturedFrame(new MonitorSample(timestamp, cpu,
                [new ProcessUsage(42, 100, "private-secret", cpu) { ImagePath = @"C:\private-secret\app.exe" }], 0)
            {
                IntervalSeconds = 1, Resources = new ResourceSample()
            });
        }

        public async ValueTask DisposeAsync()
        {
            var stop = Owner.StopAsync(default);
            _source.Frames.CompleteAdding();
            await stop.WaitAsync(TimeSpan.FromSeconds(5));
            if (_lease is not null) await _lease.DisposeAsync();
            await Owner.DisposeAsync();
            _source.Frames.Dispose();
        }
    }
}
