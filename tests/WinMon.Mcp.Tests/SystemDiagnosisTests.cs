using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class SystemDiagnosisTests
{
    private static readonly DateTimeOffset IncidentUtc = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void CpuPressureUsesContributorFromPeakSampleAndRemovesLabelsForSharing()
    {
        var start = IncidentUtc.AddSeconds(-2);
        var process = new ProcessUsage(42, 100, "compiler.exe", 70) { ImagePath = @"C:\work\private\compiler.exe" };
        var result = SystemDiagnosis.Analyze("slow", start, IncidentUtc,
        [
            new(start, 75, [new(88, 123, "earlier.exe", 75)], 0),
            new(IncidentUtc, 94, [process, new(43, 200, "unknown.exe", 98) { CpuAvailable = false }], 1)
        ], "liveSampling");
        var cpu = result.Measurements.Single(metric => metric.Metric == "cpu");
        var shared = result.ForSharing(false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Verdict, Is.EqualTo("resourcePressureObserved"));
            Assert.That(cpu.PeakUtc, Is.EqualTo(IncidentUtc));
            Assert.That(cpu.Peak, Is.EqualTo(94));
            Assert.That(cpu.ElevatedObservations, Is.EqualTo(1));
            Assert.That(cpu.Contributor, Is.EqualTo(new DiagnosisActor("compiler.exe", 70, "percent")));
            Assert.That(shared.Measurements.Single(metric => metric.Metric == "cpu").Contributor?.Name, Is.Null);
            Assert.That(result.NextCheck, Does.Contain("Windows Performance Recorder"));
            Assert.That(JsonSerializer.Serialize(result, Responses.Json), Does.Not.Contain("private"));
        });
    }

    [Test]
    public void CpuPressureWithMissingProcessNameKeepsThePeakWithoutAContributor()
    {
        var process = new ProcessUsage(42, 100, null!, 70);
        var result = SystemDiagnosis.Analyze("slow", IncidentUtc.AddSeconds(-1), IncidentUtc,
            [new(IncidentUtc, 94, [process], 1)], "liveSampling");
        var cpu = result.Measurements.Single(metric => metric.Metric == "cpu");

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Peak, Is.EqualTo(94));
            Assert.That(cpu.Contributor, Is.Null);
        });
    }

    [Test]
    public void HealthyReadingsAndMissingEvidenceProduceDifferentVerdicts()
    {
        var healthy = new MonitorSample(IncidentUtc, 20, [], 0)
        {
            Resources = new ResourceSample { DiskResponseSeconds = .003 }
        };
        var gap = healthy with { TotalCpuPercent = 100, IsGap = true };
        var unrelated = healthy with { TotalCpuPercent = 100, Timestamp = IncidentUtc.AddSeconds(-30) };
        var measured =
            SystemDiagnosis.Analyze("slow", IncidentUtc.AddSeconds(-5), IncidentUtc, [healthy], "liveSampling");
        var unknown = SystemDiagnosis.Analyze("slow", IncidentUtc.AddSeconds(-5), IncidentUtc, [gap, unrelated],
            "mcpSessionHistory");

        Assert.Multiple(() =>
        {
            Assert.That(measured.Verdict, Is.EqualTo("noPressureObserved"));
            Assert.That(measured.Measurements.Single(row => row.Metric == "diskLatency").Peak, Is.EqualTo(3));
            Assert.That(measured.Measurements.Single(row => row.Metric == "memoryCommit").Peak, Is.Null);
            Assert.That(unknown.Verdict, Is.EqualTo("insufficientEvidence"));
            Assert.That(unknown.Coverage[0], Is.EqualTo(new DiagnosisSource("mcpSessionHistory", "notObserved", 0, 1)));
            Assert.That(unknown.Measurements.All(row => row.Peak is null && row.Contributor is null), Is.True);
        });
    }

    [Test]
    public void VolumeProbeRecordsItsOwnTimestampAndRejectsStaleEvidence()
    {
        var context = SystemDiagnosis.Analyze("slow", IncidentUtc.AddSeconds(-5), IncidentUtc, [], "liveSampling");
        var stale = context.WithLiveVolumeProbe("C:", 80, IncidentUtc.AddSeconds(-6));
        var fresh = context.WithLiveVolumeProbe("C:", 80, IncidentUtc.AddSeconds(-1));
        var latency = fresh.Measurements.Single(row => row.Metric == "diskLatency");

        Assert.Multiple(() =>
        {
            Assert.That(stale.Verdict, Is.EqualTo("insufficientEvidence"));
            Assert.That(stale.Coverage[^1].Status, Is.EqualTo("notObserved"));
            Assert.That(fresh.Verdict, Is.EqualTo("resourcePressureObserved"));
            Assert.That(latency.Source, Is.EqualTo("liveVolumeProbe"));
            Assert.That(latency.Peak, Is.EqualTo(80));
            Assert.That(latency.PeakUtc, Is.EqualTo(IncidentUtc.AddSeconds(-1)));
            Assert.That(latency.Contributor, Is.Null);
            Assert.That(fresh.NextCheck, Does.Contain("physical I/O"));
        });
    }


    [Test]
    public void NearbyStorageEventProvidesContextWithoutAttributingCause()
    {
        var context = SystemDiagnosis.Analyze("freeze", IncidentUtc.AddSeconds(-15), IncidentUtc.AddSeconds(15),
            [], "mcpSessionHistory");
        var events = new IncidentEventResult(
            [
                new(IncidentUtc.AddSeconds(-16), "disk", 7, IncidentEventLevel.Error, "outside window"),
                new(IncidentUtc.AddSeconds(-1), "disk", 153, IncidentEventLevel.Warning, @"private C:\data")
            ],
            [new("System", IncidentEventCoverageStatus.TimedOut)], true);

        var result = DiagnosticTools.AddEventContext(context, events, "savedIncidentEvents", "");
        Assert.Multiple(() =>
        {
            Assert.That(result.Verdict, Is.EqualTo("eventContextOnly"));
            Assert.That(result.Events.Select(row => row.EventId), Is.EqualTo(new[] { 153 }));
            Assert.That(result.Coverage.Select(row => row.Status), Does.Contain("TimedOut").And.Contain("limited"));
            Assert.That(JsonSerializer.Serialize(result, Responses.Json), Does.Not.Contain("private"));
        });
    }

    [Test]
    public void CaptureLookupVerifiesActualTimesAndContinuesPastCorruptFiles()
    {
        var folder = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            Save("matched.wmincident", IncidentUtc.AddSeconds(-1));
            Save("unrelated.wmincident", IncidentUtc.AddMinutes(-12));
            File.WriteAllText(Path.Combine(folder.FullName, "corrupt.wmincident"), "invalid incident");
            var (recording, coverage, _) =
                DiagnosticTools.FindIncident(folder.FullName, IncidentUtc, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(recording?.Observations[0].Sample.Timestamp, Is.EqualTo(IncidentUtc.AddSeconds(-1)));
                Assert.That(coverage, Is.EqualTo(new DiagnosisSource("defaultCaptureLookup", "matched", 3, 1)));
            });

            void Save(string name, DateTimeOffset start)
            {
                var sample = new MonitorSample(start, 50, [], 0, MonotonicTimestamp: Stopwatch.Frequency);
                var end = sample with { Timestamp = start.AddSeconds(2), MonotonicTimestamp = Stopwatch.Frequency * 3 };
                new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                        [new(sample, null, [], null, null), new(end, null, [], null, null)], CaptureMetric.Cpu, 0)
                    .Save(Path.Combine(folder.FullName, name));
                File.SetLastWriteTimeUtc(Path.Combine(folder.FullName, name), IncidentUtc.UtcDateTime);
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Test]
    public void MissingCaptureFolderReportsNoObservation()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Captures");
        var (recording, coverage, _) = DiagnosticTools.FindIncident(path, IncidentUtc, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(recording, Is.Null);
            Assert.That(coverage.Status, Is.EqualTo("notObserved"));
        });
    }

    [Test]
    public void CoverageUsesClippedIntervalsWithoutDoubleCountingOverlap()
    {
        var resources = new ResourceSample
        {
            CommittedBytes = 20, CommitLimitBytes = 100, DiskResponseSeconds = .001, GpuPercent = 10
        };
        var first = new MonitorSample(IncidentUtc.AddSeconds(1), 20, [], 0)
            { IntervalSeconds = 2, Resources = resources };
        var overlapping = first with { Timestamp = IncidentUtc.AddSeconds(2) };
        var sparse = first with { Timestamp = IncidentUtc.AddSeconds(29), IntervalSeconds = 1 };
        var partial = SystemDiagnosis.Analyze("slow", IncidentUtc, IncidentUtc.AddSeconds(30),
            [first, overlapping, sparse], "mcpSessionHistory");
        var complete = SystemDiagnosis.Analyze("slow", IncidentUtc, IncidentUtc.AddSeconds(2),
            [first, overlapping], "mcpSessionHistory");
        var oneReading = SystemDiagnosis.Analyze("slow", IncidentUtc, IncidentUtc.AddSeconds(30),
            [sparse], "mcpSessionHistory");

        Assert.Multiple(() =>
        {
            Assert.That(oneReading.Coverage.Single().Status, Is.EqualTo("partial"));
            Assert.That(oneReading.Measurements.Select(row => row.ObservedSeconds), Is.All.EqualTo(1d));
            Assert.That(partial.Coverage.Single().Status, Is.EqualTo("partial"));
            Assert.That(partial.Measurements.Select(row => row.ObservedSeconds), Is.All.EqualTo(3d));
            Assert.That(complete.Coverage.Single().Status, Is.EqualTo("observed"));
            Assert.That(complete.Measurements.Select(row => row.ObservedSeconds), Is.All.EqualTo(2d));
        });
    }

    [Test]
    public void CaptureLookupPreservesEarlierObservationsAndFlagsRepeatedWallTime()
    {
        var folder = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            SaveCapture(folder.FullName, [
                Observation(0, 10, 1), Observation(1, 91, 2),
                Observation(-2, 20, 3), Observation(0, 50, 4)
            ]);
            var unique =
                DiagnosticTools.FindIncident(folder.FullName, IncidentUtc.AddSeconds(1), CancellationToken.None);
            var repeated = DiagnosticTools.FindIncident(folder.FullName, IncidentUtc, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(unique.Recording?.Observations[1].Sample.TotalCpuPercent, Is.EqualTo(91));
                Assert.That(unique.Coverage.Status, Is.EqualTo("matched"));
                Assert.That(repeated.Coverage.Status, Is.EqualTo("ambiguous"));
                Assert.That(repeated.Recording, Is.Null);
            });
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestCase(false, false, "desktopIncident", 92d, TestName = "HistoricalToolUsesSavedCapturePeak")]
    [TestCase(true, false, "desktopTrendMinutes", 71d,
        TestName = "HistoricalToolFallsBackToArchivedTrendWhenCaptureHasOnlyGaps")]
    [TestCase(true, true, "mcpSessionHistory", 96d, TestName = "HistoricalToolKeepsSessionPeakWhenCaptureHasOnlyGaps")]
    [TestCase(false, true, "mcpSessionHistory", 96d,
        TestName = "HistoricalToolKeepsHigherSessionPeakWhenCaptureHasReadings")]
    public async Task HistoricalToolSelectsResourceEvidenceAndKeepsSavedEvents(bool gap, bool seedSession,
        string expectedSource, double expectedPeak)
    {
        var folder = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            var captures = folder.CreateSubdirectory("Captures");
            var captureEnd = Observation(1, gap ? null : 92, 2, gap);
            if (!gap)
                captureEnd = captureEnd with
                {
                    Sample = captureEnd.Sample with
                    {
                        Resources = new ResourceSample { DiskResponseSeconds = .06 }
                    }
                };
            SaveCapture(captures.FullName, [Observation(-1, gap ? null : 40, 1, gap), captureEnd],
                new([new(IncidentUtc, "disk", 153, IncidentEventLevel.Warning, "private event text")],
                [
                    new("Application", IncidentEventCoverageStatus.Complete),
                    new("System", IncidentEventCoverageStatus.Complete)
                ], false));

            var archive = new ResourceTrendArchive();
            archive.Add(new MonitorSample(IncidentUtc.AddSeconds(5), 71, [], 0) { IntervalSeconds = 1 });
            await ResourceTrendArchive.SaveAsync(Path.Combine(folder.FullName, "resource-trends.json.gz"),
                archive.Snapshot());

            await using var owner = new SamplingOwner(
                () => seedSession
                    ? new HistoricalFrameSource()
                    : throw new AssertionException("History must not sample."),
                new HistoricalClock());
            var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: folder.FullName,
                readDiagnosisEvents: (_, _, _) =>
                    throw new AssertionException("Matching capture supplies saved events."));
            if (seedSession)
            {
                var snapshot = await tools.GetSystemSnapshot(CancellationToken.None);
                Assert.That(snapshot.StructuredContent!.Value.GetProperty("status").GetString(), Is.EqualTo("ok"));
            }

            var result = await tools.DiagnoseSystem(incidentUtc: IncidentUtc, includeNames: false);
            var envelope = result.StructuredContent!.Value;
            var data = envelope.GetProperty("data");
            var cpu = data.GetProperty("measurements").EnumerateArray()
                .Single(row => row.GetProperty("metric").GetString() == "cpu");
            var events = data.GetProperty("events");
            Assert.Multiple(() =>
            {
                Assert.That(envelope.GetProperty("freshness").GetString(), Is.EqualTo("historical"));
                Assert.That(data.GetProperty("verdict").GetString(), Is.EqualTo(expectedSource == "desktopTrendMinutes"
                    ? "aggregateContextOnly"
                    : "resourcePressureObserved"));
                Assert.That(cpu.GetProperty("source").GetString(), Is.EqualTo(expectedSource));
                Assert.That(cpu.GetProperty("peak").GetDouble(), Is.EqualTo(expectedPeak));
                if (!gap)
                {
                    var disk = data.GetProperty("measurements").EnumerateArray()
                        .Single(row => row.GetProperty("metric").GetString() == "diskLatency");
                    Assert.That(disk.GetProperty("source").GetString(), Is.EqualTo("desktopIncident"));
                    Assert.That(disk.GetProperty("peak").GetDouble(), Is.EqualTo(60));
                }

                Assert.That(events.GetArrayLength(), Is.EqualTo(1));
                Assert.That(events[0].GetProperty("source").GetString(), Is.EqualTo("savedIncidentEvents"));
                Assert.That(events[0].GetProperty("eventId").GetInt32(), Is.EqualTo(153));
                Assert.That(data.GetRawText(), Does.Not.Contain("private event text"));
            });
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task HistoricalDiagnosisReportsArchivedCommitAndPagingWithoutSubstitutingPhysicalMemory(
        bool hasDetailedCpu)
    {
        var root = Directory.CreateTempSubdirectory("WinMonDiagnosisMemory-");
        try
        {
            if (hasDetailedCpu)
                SaveCapture(root.CreateSubdirectory("Captures").FullName,
                    [Observation(-1, 25, 1), Observation(1, 40, 2)]);
            var archive = new ResourceTrendArchive();
            archive.Add(new MonitorSample(IncidentUtc.AddSeconds(5), 91, [], 0)
            {
                IntervalSeconds = 2,
                Resources = new ResourceSample
                {
                    UsedMemoryBytes = 250, TotalMemoryBytes = 1000, CommittedBytes = 960, CommitLimitBytes = 1000,
                    PagingReadsPerSecond = 128
                }
            });
            await ResourceTrendArchive.SaveAsync(Path.Combine(root.FullName, "resource-trends.json.gz"),
                archive.Snapshot());
            await using var owner = new SamplingOwner(() => throw new AssertionException("History must not sample."),
                new HistoricalClock());
            var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: root.FullName,
                readDiagnosisEvents: (_, _, _) => IncidentEventResult.Unknown);

            var result = await tools.DiagnoseSystem(incidentUtc: IncidentUtc);
            var diagnosis = result.StructuredContent!.Value.GetProperty("data");
            var measurements = diagnosis.GetProperty("measurements").EnumerateArray()
                .ToDictionary(row => row.GetProperty("metric").GetString()!);
            var commit = measurements["memoryCommit"];
            var paging = measurements["pagingReads"];
            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.GetProperty("verdict").GetString(),
                    Is.EqualTo(hasDetailedCpu ? "noPressureObserved" : "aggregateContextOnly"));
                Assert.That(measurements["cpu"].GetProperty("peak").GetDouble(), Is.EqualTo(hasDetailedCpu ? 40 : 91));
                if (!hasDetailedCpu)
                    Assert.That(measurements["physicalMemoryUsed"].GetProperty("peak").GetDouble(), Is.EqualTo(25));
                Assert.That(commit.GetProperty("peak").GetDouble(), Is.EqualTo(96));
                Assert.That(commit.GetProperty("source").GetString(), Is.EqualTo("desktopTrendMinutes"));
                Assert.That(commit.GetProperty("peakUtc").GetDateTimeOffset(), Is.EqualTo(IncidentUtc.AddSeconds(5)));
                Assert.That(commit.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(2));
                Assert.That(commit.GetProperty("triageThreshold").GetDouble(), Is.EqualTo(90));
                Assert.That(paging.GetProperty("peak").GetDouble(), Is.EqualTo(128));
                Assert.That(paging.GetProperty("unit").GetString(), Is.EqualTo("readsPerSecond"));
                Assert.That(paging.GetProperty("triageThreshold").ValueKind, Is.EqualTo(JsonValueKind.Null));
                Assert.That(paging.GetProperty("contributor").ValueKind, Is.EqualTo(JsonValueKind.Null));
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public void HistoricalPagingOnlyReportsContextAndKeepsMissingCommitUnobserved()
    {
        var start = IncidentUtc.AddSeconds(-2);
        var sample = new MonitorSample(IncidentUtc, null, [], 0)
        {
            Resources = new ResourceSample { PagingReadsPerSecond = 0, UsedMemoryBytes = 100, TotalMemoryBytes = 100 },
            IntervalSeconds = 1
        };
        var result = SystemDiagnosis.Analyze("slow", start, IncidentUtc, [sample], "desktopIncident", true);
        var paging = result.Measurements.Single(row => row.Metric == "pagingReads");
        Assert.Multiple(() =>
        {
            Assert.That(result.Verdict, Is.EqualTo("resourceContextOnly"));
            Assert.That(result.Measurements.Single(row => row.Metric == "memoryCommit").Peak, Is.Null);
            Assert.That(paging.Peak, Is.Zero);
            Assert.That(paging.ObservedSeconds, Is.EqualTo(1));
            Assert.That(paging.ElevatedObservations, Is.Null);
            Assert.That(result.Timeline!.Single().PagingReadsPerSecond, Is.Zero);
        });
    }

    [Test]
    public async Task HistoricalToolExcludesTheOtherPassThroughWallTime()
    {
        var folder = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            SaveCapture(folder.CreateSubdirectory("Captures").FullName,
                [Observation(-8, 99, 1), Observation(-2, 98, 2), Observation(-10, 30, 3), Observation(0, 40, 4)],
                new([], [
                    new("Application", IncidentEventCoverageStatus.Complete),
                    new("System", IncidentEventCoverageStatus.Complete)
                ], false));
            await using var owner = new SamplingOwner(() => throw new AssertionException("History must not sample."),
                new HistoricalClock());
            var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: folder.FullName);

            var result = await tools.DiagnoseSystem(incidentUtc: IncidentUtc);
            var data = result.StructuredContent!.Value.GetProperty("data");
            Assert.Multiple(() =>
            {
                Assert.That(data.GetProperty("verdict").GetString(), Is.EqualTo("noPressureObserved"));
                Assert.That(data.GetProperty("measurements")[0].GetProperty("peak").GetDouble(), Is.EqualTo(40));
                Assert.That(data.GetProperty("timeline").GetArrayLength(), Is.EqualTo(2));
            });
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Test]
    public async Task HistoricalToolCompletesSavedEventCoverageFromWindows()
    {
        var folder = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            var saved = new IncidentEvent(IncidentUtc.AddSeconds(-1), "disk", 153, IncidentEventLevel.Warning, "");
            var live = new IncidentEvent(IncidentUtc, "disk", 154, IncidentEventLevel.Warning, "");
            SaveCapture(folder.CreateSubdirectory("Captures").FullName,
                [Observation(-1, 30, 1), Observation(1, 40, 2)],
                new([saved], [
                    new("Application", IncidentEventCoverageStatus.Unknown),
                    new("System", IncidentEventCoverageStatus.TimedOut)
                ], false));
            await using var owner = new SamplingOwner(() => throw new AssertionException("History must not sample."),
                new HistoricalClock());
            var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: folder.FullName,
                readDiagnosisEvents: (_, _, _) => new([saved, live],
                [
                    new("Application", IncidentEventCoverageStatus.Complete),
                    new("System", IncidentEventCoverageStatus.Complete)
                ], false));

            var result = await tools.DiagnoseSystem(incidentUtc: IncidentUtc);
            var data = result.StructuredContent!.Value.GetProperty("data");
            var events = data.GetProperty("events").EnumerateArray().ToArray();
            var sources = data.GetProperty("coverage").EnumerateArray().ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(events.Select(row => row.GetProperty("eventId").GetInt32()),
                    Is.EqualTo(new[] { 153, 154 }));
                Assert.That(events.Select(row => row.GetProperty("source").GetString()),
                    Is.EqualTo(new[] { "savedIncidentEvents", "windowsEvents" }));
                Assert.That(sources.Select(row => row.GetProperty("source").GetString()),
                    Does.Contain("savedIncidentEvents/Application").And.Contain("windowsEvents/Application"));
            });
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Test]
    public async Task LiveDiagnosisProbesLatencyWithoutQueryingDiskTemperature()
    {
        await using var owner = new SamplingOwner(() => new HistoricalFrameSource(), new HistoricalClock(),
            TimeSpan.FromMilliseconds(50));
        var latencyCalls = 0;
        var temperatureCalls = 0;
        var tools = new DiagnosticTools(owner.Runtime,
            readVolumeLatency: (_, _) =>
            {
                Interlocked.Increment(ref latencyCalls);
                return Task.FromResult<(double?, DateTimeOffset?)>((60, IncidentUtc.AddSeconds(1)));
            },
            readVolumeTemperature: (_, _) =>
            {
                Interlocked.Increment(ref temperatureCalls);
                return Task.FromResult<double?>(null);
            });

        var result = await tools.DiagnoseSystem();
        var measurements = result.StructuredContent!.Value.GetProperty("data").GetProperty("measurements");
        Assert.Multiple(() =>
        {
            Assert.That(latencyCalls, Is.EqualTo(1));
            Assert.That(temperatureCalls, Is.Zero);
            Assert.That(measurements[2].GetProperty("peak").GetDouble(), Is.EqualTo(60));
        });
    }

    [TestCase(false, "explicitIncident")]
    [TestCase(true, "desktopIncident")]
    public async Task DiagnosisUsesExplicitBundleOrCaptureFolder(bool useFolder, string expectedSource)
    {
        var root = Directory.CreateTempSubdirectory("WinMonDiagnosis-");
        try
        {
            var defaultFolder = root.CreateSubdirectory("Captures");
            var customFolder = root.CreateSubdirectory("custom");
            var events = new IncidentEventResult([], [
                new("Application", IncidentEventCoverageStatus.Complete),
                new("System", IncidentEventCoverageStatus.Complete)
            ], false);
            SaveCapture(defaultFolder.FullName, [Observation(-1, 100, 1), Observation(1, 100, 2)], events);
            SaveCapture(customFolder.FullName, [Observation(-1, 93, 1), Observation(1, 92, 2)], events);
            await using var owner = new SamplingOwner(() => throw new AssertionException("History must not sample."),
                new HistoricalClock());
            var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: root.FullName,
                readDiagnosisEvents: (_, _, _) => throw new AssertionException("Use saved events."));
            var result = useFolder
                ? await tools.DiagnoseSystem(incidentUtc: IncidentUtc, captureFolder: customFolder.FullName)
                : await tools.DiagnoseSystem(incidentPath: Path.Combine(customFolder.FullName, "capture.wmincident"));
            var data = result.StructuredContent!.Value.GetProperty("data");
            var cpu = data.GetProperty("measurements").EnumerateArray()
                .Single(item => item.GetProperty("metric").GetString() == "cpu");
            var coverage = data.GetProperty("coverage").EnumerateArray()
                .Select(item => item.GetProperty("source").GetString()).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetProperty("source").GetString(), Is.EqualTo(expectedSource));
                Assert.That(cpu.GetProperty("peak").GetDouble(), Is.EqualTo(93));
                Assert.That(data.GetProperty("startUtc").GetDateTimeOffset(),
                    Is.EqualTo(IncidentUtc.AddSeconds(useFolder ? -15 : -16)));
                if (useFolder) Assert.That(coverage, Does.Contain("explicitCaptureLookup"));
                Assert.That(coverage, Does.Not.Contain("defaultCaptureLookup"));
                Assert.That(data.GetRawText(), Does.Not.Contain("capture.wmincident"));
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    [TestCase("unavailable", @"C:\missing.wmincident", null, true)]
    [TestCase("invalidInput", @"C:\capture.txt", null, true)]
    [TestCase("invalidInput", @"\\server\share\capture.wmincident", null, true)]
    [TestCase("invalidInput", @"C:\capture.wmincident", @"C:\Captures", true)]
    [TestCase("invalidInput", null, @"C:\Captures", false)]
    public async Task DiagnosisRejectsInvalidExplicitInputs(string status, string? file, string? folder, bool withTime)
    {
        await using var owner = new SamplingOwner(() => throw new AssertionException("History must not sample."),
            new HistoricalClock());
        var result = await new DiagnosticTools(owner.Runtime).DiagnoseSystem(incidentUtc: withTime ? IncidentUtc : null,
            incidentPath: file, captureFolder: folder);
        Assert.That(result.StructuredContent!.Value.GetProperty("status").GetString(), Is.EqualTo(status));
    }

    private static IncidentObservation Observation(int offset, double? cpu, int order, bool gap = false)
    {
        return new IncidentObservation(
            new MonitorSample(IncidentUtc.AddSeconds(offset), cpu, [], 0, gap, order * Stopwatch.Frequency)
                { IntervalSeconds = gap ? 0 : 1 }, null, [], null, null);
    }

    private static void SaveCapture(string folder, IncidentObservation[] observations,
        IncidentEventResult? events = null)
    {
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations, CaptureMetric.Cpu, 0)
        {
            WindowsEvents = events ?? IncidentEventResult.Unknown
        }.Save(Path.Combine(folder, "capture.wmincident"));
    }

    private sealed class HistoricalClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return IncidentUtc.AddMinutes(1);
        }
    }

    private sealed class HistoricalFrameSource : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options)
        {
            return new CapturedFrame(Observation(0, 96, 1).Sample);
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    [Test]
    public async Task RecurringCrashesReportOneSignatureAndCanWithholdApplicationName()
    {
        await using var owner = new SamplingOwner(() => throw new InvalidOperationException(), TimeProvider.System);
        var now = owner.Runtime.UtcNow;
        var signature = new CrashSignature(CrashKind.Crash, "sample-app.exe", "1.0", "faulting.dll", "1.0", 0xC0000005,
            42);
        var tools = new DiagnosticTools(owner.Runtime, readCrashes: (_, _, _) => new CrashEventResult(
            [
                new(now.AddHours(-2), "Application Error", 1000, IncidentEventLevel.Error, "private event",
                    CrashSignature: signature),
                new(now.AddHours(-1), "Application Error", 1000, IncidentEventLevel.Error, "private event",
                    CrashSignature: signature)
            ],
            new("Application", IncidentEventCoverageStatus.Complete), false, now.AddDays(-5)));

        var response = await tools.DiagnoseSystem("crash", application: "sample-app", includeNames: false);
        var json = response.StructuredContent!.Value.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(json.GetProperty("verdict").GetString(), Is.EqualTo("recurringFailureObserved"));
            Assert.That(json.GetProperty("failures")[0].GetProperty("count").GetInt32(), Is.EqualTo(2));
            Assert.That(json.GetProperty("failures")[0].GetProperty("exceptionCode").GetString(),
                Is.EqualTo("0xC0000005"));
            Assert.That(json.GetProperty("failureWindowEndUtc").GetDateTimeOffset(), Is.GreaterThanOrEqualTo(now));
            Assert.That(json.GetRawText(),
                Does.Not.Contain("sample-app").And.Not.Contain("faulting.dll").And.Not.Contain("private event"));
        });
    }
}
