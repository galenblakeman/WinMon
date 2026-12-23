using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class ArchiveQueryCharacterizationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private string _desktop = "";
    private string _background = "";
    private string _folder = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("WinMonMcpArchiveQueries-").FullName;
        _desktop = Directory.CreateDirectory(Path.Combine(_folder, "desktop")).FullName;
        _background = Directory.CreateDirectory(Path.Combine(_folder, "background")).FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, true);

    [Test]
    public void MergedTrendsAreOrderedAndKeepMinutesFromEitherSource()
    {
        var desktop = Bucket(1, (ResourceTrendMetric.Cpu, Value(10)));
        var background = Bucket(0, (ResourceTrendMetric.Cpu, Value(20)));
        Assert.That(DiagnosticTools.MergeTrendBuckets([desktop], [background]), Is.EqualTo(new[] { background, desktop }));
    }

    [Test]
    public void MergedMinuteIsUntouchedWhenBackgroundAddsNothing()
    {
        var desktop = Bucket(0, (ResourceTrendMetric.Cpu, Value(10)));
        var background = Bucket(0, (ResourceTrendMetric.Cpu, Value(20)), (ResourceTrendMetric.MemoryPercent, Value(5, 0)));
        Assert.That(DiagnosticTools.MergeTrendBuckets([desktop], [background]).Single(), Is.SameAs(desktop));
        Assert.That(DiagnosticTools.MergeTrendBuckets([desktop], [background with { NetworkProbes = [] }]).Single(),
            Is.SameAs(desktop));
    }

    [Test]
    public void MergedMinuteFillsMissingAndUnobservedMetricsWithoutReplacingDesktopReadings()
    {
        var desktop = Bucket(0, (ResourceTrendMetric.Cpu, Value(10)), (ResourceTrendMetric.MemoryPercent, Value(1, 0)));
        var background = Bucket(0, (ResourceTrendMetric.Cpu, Value(20)), (ResourceTrendMetric.MemoryPercent, Value(30)),
            (ResourceTrendMetric.CommitUtilizationPercent, Value(40)));
        var merged = DiagnosticTools.MergeTrendBuckets([desktop], [background]).Single();
        Assert.Multiple(() =>
        {
            Assert.That(merged.StartUtc, Is.EqualTo(Start));
            Assert.That(merged.Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(10));
            Assert.That(merged.Values[ResourceTrendMetric.MemoryPercent].Average, Is.EqualTo(30));
            Assert.That(merged.Values[ResourceTrendMetric.CommitUtilizationPercent].Average, Is.EqualTo(40));
            Assert.That(merged.NetworkProbes, Is.Null);
            Assert.That(desktop.Values, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void MergedMinuteAddsProbeTargetsAndPrefersDesktopForTheSameTarget()
    {
        var desktop = Bucket(0) with { NetworkProbes = [new("Host", 1, 0, 0, 5, 5)] };
        var background = Bucket(0) with
        {
            NetworkProbes = [new("host", 9, 0, 0, 9, 9), new("other", 2, 0, 0, 6, 4)]
        };
        var merged = DiagnosticTools.MergeTrendBuckets([desktop], [background]).Single();
        Assert.That(merged.NetworkProbes, Is.EquivalentTo(new[] { desktop.NetworkProbes[0], background.NetworkProbes[1] }));
        merged = DiagnosticTools.MergeTrendBuckets([Bucket(0)], [background]).Single();
        Assert.That(merged.NetworkProbes, Is.EquivalentTo(background.NetworkProbes));
    }

    [Test]
    public async Task DetailedHistoryFallsBackToBackgroundResourcesWithoutProcesses()
    {
        Save(Path.Combine(_background, "recent-history.bin"), Sample(1));
        var reply = await History();
        AssertHistory(reply, "ok", "backgroundCollection", 1);
        Assert.That(reply.GetProperty("data").GetProperty("points")[0].GetProperty("processes").GetArrayLength(), Is.Zero);
    }

    [Test]
    public async Task DetailedHistoryPrefersDesktopAndFallsBackWhenItsWindowIsEmptyOrAGap()
    {
        Save(Path.Combine(_background, "recent-history.bin"), Sample(1), Sample(2));
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName), Sample(1));
        AssertHistory(await History(), "ok", "desktopCheckpoint", 1);
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName), Sample(500));
        AssertHistory(await History(), "ok", "backgroundCollection", 2);
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName), Sample(1) with { IsGap = true });
        AssertHistory(await History(), "ok", "backgroundCollection", 2);
    }

    [Test]
    public async Task DetailedHistoryKeepsDesktopWhenBackgroundHasNothingInTheWindow()
    {
        Save(Path.Combine(_background, "recent-history.bin"), Sample(500));
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName), Sample(500));
        AssertHistory(await History(), "notObserved", "desktopCheckpoint", 0);
    }

    [TestCase(false, false, "checkpointMissing")]
    [TestCase(false, true, "checkpointInvalid")]
    [TestCase(true, false, "checkpointInvalid")]
    public async Task DetailedHistoryReportsTheMostUsefulCheckpointError(bool desktopDamaged, bool backgroundDamaged,
        string expected)
    {
        if (desktopDamaged) File.WriteAllBytes(Path.Combine(_desktop, RestartHistory.NormalFileName), [0]);
        if (backgroundDamaged) File.WriteAllBytes(Path.Combine(_background, "recent-history.bin"), [0]);
        var reply = await History();
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(reply.GetProperty("collectionError").GetString(), Is.EqualTo(expected));
    }

    [Test]
    public async Task ProcessFiltersNeverUseTheProcessFreeBackgroundCheckpoint()
    {
        Save(Path.Combine(_background, "recent-history.bin"), Sample(1));
        var reply = await History(application: "worker");
        Assert.That(reply.GetProperty("collectionError").GetString(), Is.EqualTo("checkpointMissing"));
        reply = await History(pid: 42, token: "100", domain: "WindowsFileTime");
        Assert.That(reply.GetProperty("collectionError").GetString(), Is.EqualTo("checkpointMissing"));
    }

    [TestCase(42, "100", 1)]
    [TestCase(42, "101", 0)]
    [TestCase(43, "100", 0)]
    public async Task DetailedHistoryPinsOneProcessLifetime(int pid, string token, int expected)
    {
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName), Sample(1));
        var reply = await History(pid: pid, token: token, domain: "WindowsFileTime");
        var point = reply.GetProperty("data").GetProperty("points")[0];
        Assert.That(point.GetProperty("processes").GetArrayLength(), Is.EqualTo(expected));
        Assert.That(point.GetProperty("moreProcesses").GetBoolean(), Is.False);
    }

    [Test]
    public async Task FilteredHistoryReportsMoreMatchingProcessesThanRequested()
    {
        var worker = Sample(1).Processes[0];
        Save(Path.Combine(_desktop, RestartHistory.NormalFileName),
            Sample(1) with { Processes = [worker, worker with { ProcessId = 43 }] });
        var point = (await History(application: "worker", top: 1)).GetProperty("data").GetProperty("points")[0];
        Assert.That(point.GetProperty("processes").GetArrayLength(), Is.EqualTo(1));
        Assert.That(point.GetProperty("moreProcesses").GetBoolean(), Is.True);
    }

    [TestCase(11, "cpu-time", "", 20, null)]
    [TestCase(24, "memory", "", 20, null)]
    [TestCase(24, "io", null, 20, null)]
    [TestCase(24, "io", "", 0, null)]
    [TestCase(24, "io", "", 201, null)]
    [TestCase(24, "io", "", 20, "relative.json.gz")]
    public async Task RollingUsageRejectsInvalidRequests(int hours, string sort, string? filter, int limit, string? path)
    {
        await using var owner = QueryHarness.GuardedOwner();
        Assert.That((await Tools(owner).GetRollingUsage(hours, sort, filter!, limit, path)).IsError, Is.True);
        Assert.That((await Tools(owner).GetRollingUsage(24, filter: new string('x', 257))).IsError, Is.True);
    }

    [Test]
    public async Task RollingUsageOutsideTheRetainedPeriodIsNotObserved()
    {
        await RollingUsageArchive.SaveAsync(Path.Combine(_desktop, "usage-rolling.json.gz"), new(1, Start.AddMinutes(1), []));
        await using var owner = QueryHarness.GuardedOwner();
        var reply = Json(await Tools(owner).GetRollingUsage(12));
        var data = reply.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("notObserved"));
            Assert.That(reply.GetProperty("returnedCount").GetInt32(), Is.Zero);
            Assert.That(reply.GetProperty("truncated").GetBoolean(), Is.False);
            Assert.That(data.GetProperty("apps").GetArrayLength(), Is.Zero);
            Assert.That(data.GetProperty("complete").GetBoolean(), Is.False);
            Assert.That(data.GetProperty("observedSeconds").GetDouble(), Is.Zero);
            Assert.That(data.GetProperty("endUtc").GetDateTimeOffset() - data.GetProperty("startUtc").GetDateTimeOffset(),
                Is.EqualTo(TimeSpan.FromHours(12)));
        });
    }

    [TestCase("received", "big,Other apps")]
    [TestCase("sent", "Unknown app,big")]
    public async Task BackgroundTrafficRanksNamesAndTruncatesApps(string sort, string expected)
    {
        await using var owner = QueryHarness.GuardedOwner();
        await SaveTraffic(owner.Runtime.UtcNow,
            new("big", "big", 300, 20), new("blank", "", 100, 30), new(AppTrafficArchive.OtherAppsKey, "", 200, 10));
        var reply = Json(await Tools(owner).GetBackgroundAppTraffic(24, sort, 2));
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(reply.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(reply.GetProperty("returnedCount").GetInt32(), Is.EqualTo(2));
            Assert.That(string.Join(',', reply.GetProperty("data").GetProperty("apps").EnumerateArray()
                .Select(app => app.GetProperty("name").GetString())), Is.EqualTo(expected));
        });
    }

    [Test]
    public async Task BackgroundTrafficDistinguishesDamagedFilesFromUnobservedHours()
    {
        var file = Path.Combine(_background, BackgroundCollection.AppTrafficFileName("S-1-5-21-1-2-3-1001"));
        await File.WriteAllTextAsync(file, "damaged");
        await using var owner = QueryHarness.GuardedOwner();
        Assert.That(Json(await Tools(owner).GetBackgroundAppTraffic()).GetProperty("status").GetString(),
            Is.EqualTo("unavailable"));
        await SaveTraffic(owner.Runtime.UtcNow.AddDays(-3), new AppTrafficApp("big", "big", 1, 1));
        Assert.That(Json(await Tools(owner).GetBackgroundAppTraffic(1)).GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
    }

    [TestCase(0, "received", 20)]
    [TestCase(169, "received", 20)]
    [TestCase(24, "total", 20)]
    [TestCase(24, "sent", 0)]
    [TestCase(24, "sent", 201)]
    public async Task BackgroundTrafficRejectsInvalidRequests(int hours, string sort, int limit)
    {
        await using var owner = QueryHarness.GuardedOwner();
        Assert.That((await Tools(owner).GetBackgroundAppTraffic(hours, sort, limit)).IsError, Is.True);
    }

    [Test]
    public void EveryRemainingListResultKeepsItsFirstHalf()
    {
        var app = new BackgroundTrafficApp("a", false, false, 1, 1);
        var usage = new RollingUsageEntry("a", "a", 1, 1, null);
        var port = new PortOwnerObservation(1, null, null, "TCP", null);
        var startup = new StartupRegistrationObservation("a", "UserRun", "Enabled");
        AssertTrim(new BackgroundTrafficResult(Start, Start, null, null, 1, 1, 0, true, 1, 0, 0, "", Five(app,
            (item, index) => item with { ReceivedBytes = index })) { RecordingIssue = "issue" }, data => data.Apps);
        AssertTrim(new RollingUsageResult(Start, Start, null, null, 1, true, Five(usage,
            (item, index) => item with { CpuTicks = index })), data => data.Apps);
        AssertTrim(new PortOwnerResult(80, true, Five(port, (item, index) => item with { Pid = index })),
            data => data.Owners);
        AssertTrim(new StartupInventoryObservation(true, 5, 5, 0, 0, Five(startup,
            (item, index) => item with { Name = index.ToString() })), data => data.Entries);

        static T[] Five<T>(T item, Func<T, int, T> change) =>
            Enumerable.Range(0, 5).Select(index => change(item, index)).ToArray();

        static void AssertTrim<TResult, TItem>(TResult source, Func<TResult, TItem[]> items) where TResult : class
        {
            var (data, count) = Responses.TrimDiagnosticData(source);
            Assert.That(data, Is.TypeOf<TResult>());
            Assert.That(count, Is.EqualTo(2));
            Assert.That(items((TResult)data!), Is.EqualTo(items(source).Take(2)));
        }
    }

    [Test]
    public async Task DisposingToolsStopsARunningWatchAndIsSafeWithoutOne()
    {
        await using var owner = new SamplingOwner(() => new WaitingSource(), TimeProvider.System);
        await new DiagnosticTools(owner.Runtime).DisposeAsync();
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        Assert.That(Json(await tools.StartIncidentWatch(_folder, "Cpu", 90, 1)).GetProperty("status").GetString(),
            Is.EqualTo("ok"));
        await tools.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(Json(tools.GetIncidentWatchStatus()).GetProperty("data").GetProperty("status").GetString(),
            Is.EqualTo("stopped"));
        Assert.That(Directory.GetFiles(_folder, "*.wmincident"), Is.Empty);
    }

    [Test]
    public async Task RecordIncidentExplainsAMissingFolder()
    {
        await using var owner = QueryHarness.GuardedOwner();
        var reply = Json(await Tools(owner).RecordIncident(Path.Combine(_folder, "missing", "a.wmincident"), durationSeconds: 1));
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(reply.GetProperty("collectionError").GetString(), Is.EqualTo("folderNotFound"));
    }

    private DiagnosticTools Tools(SamplingOwner owner) => new(owner.Runtime, diagnosisDataDirectory: _desktop,
        backgroundDataDirectory: _background, findTrafficRecordingIssue: () => null, approveSensitive: _ => true);

    private async Task<JsonElement> History(string? application = null, int? pid = null, string? token = null,
        string? domain = null, int top = 3)
    {
        await using var owner = QueryHarness.GuardedOwner();
        return Json(await Tools(owner).GetDetailedHistory(Start, Start.AddSeconds(60), top: top, application: application,
            pid: pid, expectedStartToken: token, expectedDomain: domain));
    }

    private static void AssertHistory(JsonElement reply, string status, string source, int matching)
    {
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo(status), reply.GetRawText());
        Assert.That(reply.GetProperty("data").GetProperty("source").GetString(), Is.EqualTo(source));
        Assert.That(reply.GetProperty("data").GetProperty("matchingObservations").GetInt32(), Is.EqualTo(matching));
    }

    private async Task SaveTraffic(DateTimeOffset end, params AppTrafficApp[] apps)
    {
        var archive = new AppTrafficArchive();
        archive.Add(end, 2, false, apps);
        await AppTrafficArchive.SaveAsync(Path.Combine(_background,
            BackgroundCollection.AppTrafficFileName("S-1-5-21-1-2-3-1001")), archive.Snapshot());
    }

    private static void Save(string path, params MonitorSample[] samples) =>
        Assert.That(RestartHistory.SaveNormal(path, "test", samples, RestartClock.System), Is.True);

    private static MonitorSample Sample(int second) => new(Start.AddSeconds(second), second,
        [new ProcessUsage(42, 100, "worker", 5)], 0, MonotonicTimestamp: (second + 1) * Stopwatch.Frequency)
    {
        IntervalSeconds = 1, Resources = new ResourceSample { UsedMemoryBytes = 1, TotalMemoryBytes = 100 }
    };

    private static ResourceTrendBucket Bucket(int minute, params (ResourceTrendMetric Metric, ResourceTrendValue Value)[] values) =>
        new(Start.AddMinutes(minute), values.ToDictionary(item => item.Metric, item => item.Value));

    private static ResourceTrendValue Value(double value, double seconds = 5) =>
        new(value * seconds, seconds, value, value, "", ResourceTrendBreak.None);

    private static JsonElement Json(CallToolResult result) => result.StructuredContent!.Value;

    private sealed class WaitingSource : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options) => new(new MonitorSample(DateTimeOffset.UtcNow, 1, [], 0)
            { IntervalSeconds = 1, Resources = new ResourceSample() });
        public void Reset() { }
        public void Dispose() { }
    }
}
