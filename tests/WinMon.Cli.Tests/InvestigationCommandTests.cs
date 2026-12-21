using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Cli.Tests;

[TestFixture]
public sealed class InvestigationCommandTests
{
    [Test]
    [Category("Integration")]
    public async Task IncidentRecordWritesThePeakFromAnUntriggeredCapture()
    {
        using var directory = new FixtureDirectory();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var path = directory.File("recorded.wmincident");
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        var tick = Stopwatch.GetTimestamp();
        var samples = new[]
        {
            Sample(start, 10) with { MonotonicTimestamp = tick },
            Sample(start.AddSeconds(1), 80) with { MonotonicTimestamp = tick + Stopwatch.Frequency }
        };
        var result = await CliCommand.Create(() => new SequenceSource(samples), output, error)
            .Parse(["incident", "record", path, "--metric", "Cpu", "--duration", "1"]).InvokeAsync();

        Assert.That(result, Is.Zero, error.ToString());
        var recording = IncidentRecording.Load(path);
        Assert.Multiple(() =>
        {
            Assert.That(output.ToString().Trim(), Is.EqualTo(path));
            Assert.That(recording.Metric, Is.EqualTo(CaptureMetric.Cpu));
            Assert.That(recording.SelectedIndex, Is.EqualTo(1));
            Assert.That(recording.Observations.Select(row => row.Sample.TotalCpuPercent),
                Is.EqualTo(new[] { 10d, 80d }));
            Assert.That(recording.Trigger, Is.Null);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task IncidentInspectSelectsPeakAndMapsSavedEventsWithoutStartingSampling()
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("window.wmincident");
        var start = DateTimeOffset.UtcNow.AddSeconds(-30);
        var worker = new ProcessUsage(10, 100, "worker", 40);
        var before = Sample(start, 10) with { Processes = [worker with { CpuPercent = 2 }] };
        var peak = Sample(start.AddSeconds(10), 90) with { Processes = [worker] };
        var after = Sample(start.AddSeconds(20), 20);
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(before, null, [], null, null), new(peak, null, [], null, null), new(after, null, [], null, null)],
            CaptureMetric.Cpu, 0)
        {
            WindowsEvents = new IncidentEventResult(
                [
                    new(peak.Timestamp, "Test provider", 42, IncidentEventLevel.Warning, "Saved message",
                        worker.ProcessId, worker.CreationTicks)
                ],
                [
                    new("Application", IncidentEventCoverageStatus.Complete),
                    new("System", IncidentEventCoverageStatus.Complete)
                ], false)
        }.Save(path);

        using var json = await InvokeJson(["incident", "inspect", path, "--peak", "--format", "json"]);
        var report = json.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(report.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(1));
            Assert.That(report.GetProperty("value").GetDouble(), Is.EqualTo(90));
            Assert.That(report.GetProperty("comparison").GetProperty("before").GetProperty("average").GetDouble(),
                Is.EqualTo(10));
            Assert.That(report.GetProperty("comparison").GetProperty("after").GetProperty("average").GetDouble(),
                Is.EqualTo(20));
            Assert.That(report.GetProperty("contributors")[0].GetProperty("process").GetProperty("pid").GetInt32(),
                Is.EqualTo(10));
            Assert.That(report.GetProperty("events")[0].GetProperty("observationIndex").GetInt32(), Is.EqualTo(1));
            Assert.That(report.GetProperty("events")[0].GetProperty("process").GetProperty("pid").GetInt32(),
                Is.EqualTo(10));
        });
    }

    [Test]
    [Category("Integration")]
    [TestCase(CaptureMetric.PagingReadsPerSecond, 42, "reads/s")]
    [TestCase(CaptureMetric.CommitUtilizationPercent, 60, "%")]
    public async Task IncidentInspectReportsMachineMemoryPressureWithoutProcessAttribution(
        CaptureMetric metric, double expected, string unit)
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("pressure.wmincident");
        var sample = Sample(DateTimeOffset.UtcNow, 80) with
        {
            Processes = [new ProcessUsage(10, 100, "worker", 40)],
            Resources = new ResourceSample { PagingReadsPerSecond = 42, CommittedBytes = 60, CommitLimitBytes = 100 }
        };
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(sample, null, [], null, null)], CaptureMetric.Cpu, 0).Save(path);

        using var json = await InvokeJson(["incident", "inspect", path, "--metric", metric.ToString(), "--format", "json"]);
        var report = json.RootElement;
        var comparison = report.GetProperty("comparison");
        Assert.Multiple(() =>
        {
            Assert.That(report.GetProperty("value").GetDouble(), Is.EqualTo(expected));
            Assert.That(report.GetProperty("resourceUnit").GetString(), Is.EqualTo(unit));
            Assert.That(report.GetProperty("contributorUnit").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(report.GetProperty("contributors").GetArrayLength(), Is.Zero);
            Assert.That(comparison.GetProperty("during").GetProperty("average").GetDouble(), Is.EqualTo(expected));
            Assert.That(comparison.GetProperty("processes").GetArrayLength(), Is.Zero);
        });
    }

    [Test]
    public async Task ThresholdRecordingKeepsLeadAndTailAndSelectsTheTrigger()
    {
        // Synthetic capture ticks advance the incident after the third sample without waiting 15 real seconds.
        var start = DateTimeOffset.UtcNow;
        var monotonic = Stopwatch.GetTimestamp();

        MonitorSample At(int seconds, double cpu)
        {
            return Sample(start.AddSeconds(seconds), cpu) with
            {
                MonotonicTimestamp = monotonic + seconds * Stopwatch.Frequency
            };
        }

        using var source = new SequenceSource([At(0, 10), At(1, 95), At(16, 10)]);
        var record = await IncidentCommands.Collect(() => source,
            new CaptureRuleSetting(CaptureMetric.Cpu, true, 90, 1),
            true, 10, false, CancellationToken.None, FastSampling);
        Assert.That(record, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(record!.SelectedIndex, Is.EqualTo(1));
            Assert.That(record.Observations.Select(row => row.Sample.TotalCpuPercent),
                Is.EqualTo(new[] { 10d, 95d, 10d }));
        });
    }

    [Test]
    public async Task IncidentWatchRearmsAfterRecoveryAndKeepsOnlyTheNewestBundle()
    {
        using var directory = new FixtureDirectory();
        var manual = directory.File("manual.wmincident");
        var similar = directory.File("WinMon-cli-incident-manual.wmincident");
        File.WriteAllText(manual, "manual capture");
        File.WriteAllText(similar, "another capture");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var output = new CancelAfterIncidents(cancellation, 2);
        using var error = new StringWriter();
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        var tick = Stopwatch.GetTimestamp();

        MonitorSample At(int second, double cpu)
        {
            return Sample(start.AddSeconds(second), cpu) with
            {
                MonotonicTimestamp = tick + second * Stopwatch.Frequency
            };
        }

        using var source = new SequenceSource([At(0, 10), At(1, 95), At(17, 96), At(18, 10), At(19, 97), At(34, 98)]);
        var sourceCreations = 0;

        var exit = await CliCommand.Create(TimeProvider.System, () =>
            {
                sourceCreations++;
                return source;
            }, output, error, reportInterval: FastSampling)
            .Parse(["incident", "watch", directory.Path, "--threshold", "90", "--for", "1", "--keep", "1"])
            .InvokeAsync(cancellationToken: cancellation.Token);

        Assert.That(exit, Is.EqualTo(130), error.ToString());
        Assert.That(output.Paths, Has.Count.EqualTo(2), error.ToString());
        var latest = IncidentRecording.Load(output.Paths[1]);
        Assert.Multiple(() =>
        {
            Assert.That(sourceCreations, Is.EqualTo(1));
            Assert.That(output.Recordings[0].Observations.Select(frame => frame.Sample.Timestamp),
                Is.EqualTo(new[] { start, start.AddSeconds(1) }));
            Assert.That(latest.Observations[latest.SelectedIndex].Sample.Timestamp, Is.EqualTo(start.AddSeconds(19)));
            Assert.That(latest.Observations.Select(frame => frame.Sample.TotalCpuPercent),
                Is.EqualTo(new[] { 10d, 95d, 96d, 10d, 97d, 98d }));
            Assert.That(latest.Trigger?.Value, Is.EqualTo(97));
            Assert.That(File.Exists(output.Paths[0]), Is.False);
            Assert.That(File.ReadAllText(manual), Is.EqualTo("manual capture"));
            Assert.That(File.ReadAllText(similar), Is.EqualTo("another capture"));
        });
    }

    [Test]
    public void IncidentWatchReconcilesRetentionAtStartupAndRejectsAnotherWriter()
    {
        using var directory = new FixtureDirectory();
        string oldest, newest;
        using (var first = new RetainedIncidentFolder(directory.Path, 2))
        {
            oldest = first.NextPath();
            File.WriteAllText(oldest, "first");
            first.Retain(oldest);
            newest = first.NextPath();
            File.WriteAllText(newest, "second");
            first.Retain(newest);
            File.SetCreationTimeUtc(newest, DateTime.UtcNow.AddDays(-1));
            Assert.That(() => new RetainedIncidentFolder(directory.Path, 1).Dispose(), Throws.TypeOf<IOException>());
            Assert.That(File.Exists(oldest), Is.True);
        }

        using var restarted = new RetainedIncidentFolder(directory.Path, 1);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(oldest), Is.False);
            Assert.That(File.ReadAllText(newest), Is.EqualTo("second"));
        });
    }

    [Test]
    [Category("Integration")]
    public void IncidentRetentionRetriesAnOpenBundleAndStillPrunesOtherExpiredBundles()
    {
        using var directory = new FixtureDirectory();
        string open, expired;
        using (var initial = new RetainedIncidentFolder(directory.Path, 2))
        {
            open = initial.NextPath();
            File.WriteAllText(open, "open");
            initial.Retain(open);
            expired = initial.NextPath();
            File.WriteAllText(expired, "expired");
            initial.Retain(expired);
        }

        var warnings = 0;
        using var reader = File.OpenRead(open);
        using var restarted = new RetainedIncidentFolder(directory.Path, 1, () => warnings++);
        var latest = restarted.NextPath();
        File.WriteAllText(latest, "latest");
        restarted.Retain(latest);
        restarted.Prune();
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(open), Is.True);
            Assert.That(File.Exists(expired), Is.False);
            Assert.That(File.Exists(latest), Is.True);
            Assert.That(warnings, Is.EqualTo(1));
        });

        reader.Dispose();
        restarted.Prune();
        Assert.That(File.Exists(open), Is.False);
        Assert.That(File.ReadAllText(latest), Is.EqualTo("latest"));
    }

    [Test]
    public async Task IncidentInspectKeepsScopedTriggerWhenViewingAnotherObservation()
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("worker.wmincident");
        var start = DateTimeOffset.UtcNow;

        MonitorSample At(int second, ulong privateBytes)
        {
            return Sample(start.AddSeconds(second), 20) with
            {
                Processes = [new ProcessUsage(42, 100, "worker", 10) { PrivateBytes = privateBytes }]
            };
        }

        using var source = new SequenceSource([At(0, 512 * 1024), At(1, 2 * 1024 * 1024), At(17, 0)]);
        var record = await IncidentCommands.Collect(() => source,
            new CaptureRuleSetting(CaptureMetric.ApplicationMemory, true, 1, 1) { Target = "worker" },
            true, 10, false, CancellationToken.None, FastSampling);
        Assert.That(record, Is.Not.Null);
        record!.Save(path);

        using var json = await InvokeJson(["incident", "inspect", path, "--index", "0", "--format", "json"]);
        var report = json.RootElement;
        var trigger = report.GetProperty("trigger");
        Assert.Multiple(() =>
        {
            Assert.That(report.GetProperty("metric").GetString(), Is.EqualTo("Memory"));
            Assert.That(report.GetProperty("selectedIndex").GetInt32(), Is.Zero);
            Assert.That(trigger.GetProperty("observationIndex").GetInt32(), Is.EqualTo(1));
            Assert.That(trigger.GetProperty("timestamp").GetDateTimeOffset(), Is.EqualTo(start.AddSeconds(1)));
            Assert.That(trigger.GetProperty("metric").GetString(), Is.EqualTo("ApplicationMemory"));
            Assert.That(trigger.GetProperty("target").GetString(), Is.EqualTo("worker"));
            Assert.That(trigger.GetProperty("threshold").GetDouble(), Is.EqualTo(1));
            Assert.That(trigger.GetProperty("holdSeconds").GetInt32(), Is.EqualTo(1));
            Assert.That(trigger.GetProperty("value").GetDouble(), Is.EqualTo(2));
            Assert.That(trigger.GetProperty("unit").GetString(), Is.EqualTo("MiB"));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task HistoryExportReadsOldSnapshotAndLeavesPendingWriterFileAlone()
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("history.bin");
        var destination = directory.File("resources.csv");
        var now = DateTimeOffset.UtcNow.AddHours(-2);
        var tick = Stopwatch.GetTimestamp();
        var frames = new[]
        {
            Sample(now.AddSeconds(-20), 12) with { MonotonicTimestamp = tick - 20 * Stopwatch.Frequency },
            Sample(now.AddSeconds(-1), 87) with { MonotonicTimestamp = tick - Stopwatch.Frequency }
        };
        Assert.That(RestartHistory.SaveNormal(path, "5.2.4", frames, RestartClock.System), Is.True);
        var pending = directory.File(".history.bin." + Guid.NewGuid().ToString("N") + ".tmp");
        await File.WriteAllTextAsync(pending, "active writer");
        var original = await File.ReadAllBytesAsync(path);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = await CliCommand.Create(output: output, error: error)
            .Parse(["history", "export", "--file", path, "--output", destination, "--seconds", "5"]).InvokeAsync();
        Assert.That(result, Is.Zero, error.ToString());
        var csv = await File.ReadAllLinesAsync(destination);
        Assert.Multiple(() =>
        {
            Assert.That(csv, Has.Length.EqualTo(2));
            Assert.That(csv[0], Does.Contain("cpu_percent"));
            Assert.That(csv[1], Does.Contain(",87,"));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            Assert.That(File.ReadAllText(pending), Is.EqualTo("active writer"));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task HistoryExportPreservesArchiveWhenTheDestinationUsesAnotherPathForm()
    {
        using var directory = new FixtureDirectory();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var path = directory.File("history.bin");
        var sample = Sample(DateTimeOffset.UtcNow, 42) with { MonotonicTimestamp = Stopwatch.GetTimestamp() };
        Assert.That(RestartHistory.SaveNormal(path, "5.2.4", [sample], RestartClock.System), Is.True);
        var original = await File.ReadAllBytesAsync(path);
        var destination = @"\\?\" + path;
        Assert.That(Path.GetFullPath(destination), Is.Not.EqualTo(Path.GetFullPath(path)));

        var result = await CliCommand.Create(output: output, error: error)
            .Parse(["history", "export", "--file", path, "--output", destination]).InvokeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(1));
            Assert.That(output.ToString(), Is.Empty);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task HistoryInvestigateSelectsTheRequestedTimeInAnOldSnapshot()
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("history.bin");
        var now = DateTimeOffset.UtcNow.AddHours(-2);
        var tick = Stopwatch.GetTimestamp();
        var requested = now.AddSeconds(-15);
        var earlier = Sample(requested, 12) with { MonotonicTimestamp = tick - 15 * Stopwatch.Frequency };
        var peak = Sample(now.AddSeconds(-1), 87) with { MonotonicTimestamp = tick - Stopwatch.Frequency };
        Assert.That(RestartHistory.SaveNormal(path, "5.2.4", [earlier, peak], RestartClock.System), Is.True);

        using var json = await InvokeJson([
            "history", "investigate", "--file", path,
            "--at", requested.AddMilliseconds(500).ToString("O"), "--format", "json"
        ]);
        Assert.Multiple(() =>
        {
            Assert.That(json.RootElement.GetProperty("timestamp").GetDateTimeOffset(), Is.EqualTo(requested));
            Assert.That(json.RootElement.GetProperty("value").GetDouble(), Is.EqualTo(12));
            Assert.That(json.RootElement.GetProperty("observationCount").GetInt32(), Is.EqualTo(2));
            Assert.That(File.Exists(path), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task TrendsDistinguishMissingMinutesFromMeasuredZeroAndExposePeakTime()
    {
        using var directory = new FixtureDirectory();
        var path = directory.File("trends.json.gz");
        var end = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var start = end.AddMinutes(-2);
        var peak = start.AddSeconds(45);
        var bucket = new ResourceTrendBucket(start,
            new Dictionary<ResourceTrendMetric, ResourceTrendValue>
            {
                [ResourceTrendMetric.Cpu] = new(0, 55, 0, 0, "", ResourceTrendBreak.None)
                    { PeakUtcTicks = peak.UtcTicks }
            });
        await ResourceTrendArchive.SaveAsync(path, new ResourceTrendArchiveState(3, end, [bucket]));
        using var json =
            await InvokeJson(["history", "trends", "--file", path, "--format", "json"], new FixedClock(end));
        var rows = json.RootElement.GetProperty("minutes");
        Assert.Multiple(() =>
        {
            Assert.That(rows.GetArrayLength(), Is.EqualTo(1440));
            Assert.That(rows[1438].GetProperty("average").GetDouble(), Is.Zero);
            Assert.That(rows[1438].GetProperty("observedSeconds").GetDouble(), Is.EqualTo(55));
            Assert.That(rows[1438].GetProperty("peakUtc").GetDateTimeOffset(), Is.EqualTo(peak));
            Assert.That(rows[1439].GetProperty("average").ValueKind, Is.EqualTo(JsonValueKind.Null));
        });

        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = CliCommand.Create(new FixedClock(end), output: output, error: error);
        Assert.That(await command.Parse(["history", "trends", "--file", path]).InvokeAsync(), Is.Zero,
            error.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(output.ToString(), Does.Contain("2026-01-01T11:58"));
            Assert.That(output.ToString(), Does.Not.Contain("2026-01-01T11:59"));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task WatchRestoresRecentSamplesWithoutFeedingThemIntoLiveUsageOrTrends()
    {
        using var directory = new FixtureDirectory();
        var sample = Sample(DateTimeOffset.UtcNow.AddSeconds(-1), 42) with
        {
            MonotonicTimestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency,
            Processes = [new ProcessUsage(17, 100, "worker", 42)],
            IntervalCpuTicks = 1000
        };

        MonitorSession Session()
        {
            return new MonitorSession(() => new SequenceSource([sample]), () => new SamplingOptions(),
                callback => callback(), retainUsageHistory: true);
        }

        var first = Session();
        using (var recording = new WatchRecording(first, directory.Path, true, true))
        using (var stop = new CancellationTokenSource())
        {
            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            first.LiveSampleRecorded += _ => published.TrySetResult();
            var run = first.Run(stop.Token);
            try
            {
                await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                first.Close();
                await stop.CancelAsync();
                await run;
            }

            recording.Save(first);
        }

        var second = Session();
        var trendsPath = directory.File(HistoryCommands.CliTrendsFile);
        var originalTrends = await File.ReadAllBytesAsync(trendsPath);
        using (var recording = new WatchRecording(second, directory.Path, true, true))
        {
            Assert.Multiple(() =>
            {
                Assert.That(second.History.Samples.Single().TotalCpuPercent, Is.EqualTo(42));
                Assert.That(second.HasLiveSample, Is.False);
                Assert.That(second.Usage.MachineBusyTicks, Is.Zero);
            });
            recording.Save(second);
        }

        Assert.That(await File.ReadAllBytesAsync(trendsPath), Is.EqualTo(originalTrends));
        Assert.That(File.Exists(directory.File(HistoryCommands.CliHistoryFile)), Is.True);
    }

    [Test]
    public void TrafficGroupsKnownAppsByPathAndKeepsReusedPidSeparate()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-10);
        var worker = new ProcessUsage(9, 100, "worker", 0) { ImagePath = @"C:\Program Files\Worker.exe" };
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Provisional,
                [new(9, 100, 10, 15, 3, 4), new(10, 200, 20, 25, null, 2), new(9, 300, 4, 3, null, null)])
            { Owners = [worker, worker with { ProcessId = 10, CreationTicks = 200 }] };
        var initial = network with { Processes = [], Owners = [] };
        var report = TrafficCommand.CreateReport(
            [new(Sample(start, 2), null, [], initial), new(Sample(start.AddSeconds(10), 2), null, [], network)],
            NetworkTrafficState.Active, 10, "received", "", 0);
        Assert.Multiple(() =>
        {
            Assert.That(report.Available, Is.True);
            Assert.That(report.MatchedApps, Is.EqualTo(2));
            Assert.That(report.Apps[0].ReceivedBytes, Is.EqualTo(30));
            Assert.That(report.Apps[0].SendBytesPerSecond, Is.EqualTo(6));
            Assert.That(report.Apps[0].ReceiveRateLifetimes, Is.EqualTo(1));
            Assert.That(report.Apps[1].Name, Is.Null);
            Assert.That(report.Apps[1].Lifetimes.Single().CreationTicks, Is.EqualTo(300));
            Assert.That(report.Apps[1].ReceiveBytesPerSecond, Is.Null);
        });
    }

    [Test]
    public void TrafficCollectorPreservesCoverageForOneCounterSession()
    {
        var session = new MonitorSession(() => throw new InvalidOperationException(), () => new SamplingOptions(),
            _ => { });
        var collector = new TrafficCommand.TrafficCollector(2);
        var start = DateTimeOffset.UtcNow;
        var counterSession = Guid.NewGuid();
        for (var second = 0; second <= 2; second++)
        {
            var sample = Sample(start.AddSeconds(second), 0);
            var frame = new ProcessNetworkFrame(second + 1, 1, ProcessNetworkQuality.None,
                [new(7, 70, 10 * second, 0, 10, 0)]) { CounterSessionId = counterSession };
            session.Record(sample, network: frame);
            collector.Observe(session, sample);
        }

        var report =
            TrafficCommand.CreateReport(collector.Complete(), NetworkTrafficState.Active, 2, "received", "", 20);

        Assert.Multiple(() =>
        {
            Assert.That(report.ObservedSeconds, Is.EqualTo(2));
            Assert.That(report.Incomplete, Is.False);
            Assert.That(report.Apps.Single().ReceivedBytes, Is.EqualTo(20));
        });
    }

    [Test]
    public void TrafficNeverReusesStaleRatesAfterCollectionLoss()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-1);
        var frame = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.None, [new(1, 20, 5, 5, 3, 3)]);
        var report = TrafficCommand.CreateReport(
            [new(Sample(start, 2), null, [], frame), new(Sample(start.AddSeconds(1), 2), null, [], null)],
            NetworkTrafficState.Unavailable, 1, "received", "", 20);
        Assert.Multiple(() =>
        {
            Assert.That(report.Available, Is.False);
            Assert.That(report.Incomplete, Is.True);
            Assert.That(report.Apps, Is.Empty);
        });
    }

    [Test]
    public void TrafficFiltersKnownOwnerAndSortsRequestedRate()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-4);
        var alpha = new ProcessUsage(7, 70, "alpha", 0) { AppName = "Alpha", ImagePath = @"C:\Alpha.exe" };
        var beta = new ProcessUsage(8, 80, "beta", 0) { AppName = "Beta", ImagePath = @"C:\Beta.exe" };
        var initial = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.None, []);
        var current = new ProcessNetworkFrame(5, 1, ProcessNetworkQuality.None,
            [new(7, 70, 5, 15, 2, 9), new(8, 80, 20, 4, 8, 1)]) { Owners = [alpha, beta] };

        ConnectionCapture[] captures =
            [new(Sample(start, 2), null, [], initial), new(Sample(start.AddSeconds(4), 2), null, [], current)];
        var sorted = TrafficCommand.CreateReport(captures, NetworkTrafficState.Active, 4, "send", "", 0);
        var report = TrafficCommand.CreateReport(captures, NetworkTrafficState.Active, 4, "send", "beta", 1);

        Assert.Multiple(() =>
        {
            Assert.That(sorted.Apps.Select(app => app.Name), Is.EqualTo(new[] { "Alpha", "Beta" }));
            Assert.That(report.MatchedApps, Is.EqualTo(1));
            Assert.That(report.Apps, Has.Count.EqualTo(1));
            Assert.That(report.Apps[0].Name, Is.EqualTo("Beta"));
            Assert.That(report.Apps[0].SendBytesPerSecond, Is.EqualTo(1));
            Assert.That(report.Apps[0].ReceivedBytes, Is.EqualTo(20));
        });
    }

    [Test]
    public void TrafficExcludesWarmingUpIntervalsFromTotals()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-2);
        var warmingUp = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.WarmingUp, [new(7, 70, 50, 50, 2, 2)]);
        var current = new ProcessNetworkFrame(3, 1, ProcessNetworkQuality.None, [new(7, 70, 70, 70, 3, 3)]);

        var report = TrafficCommand.CreateReport(
            [new(Sample(start, 2), null, [], warmingUp), new(Sample(start.AddSeconds(2), 2), null, [], current)],
            NetworkTrafficState.Active, 2, "received", "", 0);

        Assert.Multiple(() =>
        {
            Assert.That(report.Incomplete, Is.True);
            Assert.That(report.Available, Is.True);
            Assert.That(report.ObservedSeconds, Is.Zero);
            Assert.That(report.Apps.Single().ReceivedBytes, Is.EqualTo(70));
        });
    }

    private static MonitorSample Sample(DateTimeOffset time, double cpu)
    {
        return new MonitorSample(time, cpu, [], 0) { IntervalSeconds = 1 };
    }

    private static async Task<JsonDocument> InvokeJson(string[] args, TimeProvider? clock = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = await CliCommand.Create(clock ?? TimeProvider.System,
                () => throw new AssertionException("Reading an archive must not create a sampler."), output, error)
            .Parse(args).InvokeAsync();
        Assert.That(result, Is.Zero, error.ToString());
        return JsonDocument.Parse(output.ToString());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    private sealed class CancelAfterIncidents(CancellationTokenSource cancellation, int count) : StringWriter
    {
        internal List<string> Paths { get; } = [];
        internal List<IncidentRecording> Recordings { get; } = [];

        public override void WriteLine(string? value)
        {
            Paths.Add(value!);
            Recordings.Add(IncidentRecording.Load(value!));
            if (Paths.Count == count) cancellation.Cancel();
        }
    }

    // The fixture samples carry their own times, so they need not arrive a real second apart.
    private static readonly TimeSpan FastSampling = TimeSpan.FromMilliseconds(10);

    private sealed class SequenceSource(MonitorSample[] samples) : IFrameSource
    {
        private int _next;

        public CapturedFrame Capture(SamplingOptions options)
        {
            return new CapturedFrame(samples[Math.Min(_next++, samples.Length - 1)]);
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("winmon-cli-investigation-");
        internal string Path => _directory.FullName;

        internal string File(string name)
        {
            return System.IO.Path.Combine(Path, name);
        }

        public void Dispose()
        {
            _directory.Delete(true);
        }
    }
}
