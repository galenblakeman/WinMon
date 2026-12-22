using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
[Category("Integration")]
public sealed class IncidentRecordingTests
{
    private string _directory = "";
    private string FilePath => Path.Combine(_directory, "incident.wmincident");

    [SetUp]
    public void SetUp()
    {
        _directory = Directory.CreateTempSubdirectory("WinMonIncidentTests-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_directory, true);
    }

    private static IncidentRecording Recording()
    {
        var owner = new ProcessUsage(1, 123, "download", 2, 1234, 5678) { ImagePath = @"C:\apps\download.exe" };
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 50, [owner], 0,
            MonotonicTimestamp: 20 * Stopwatch.Frequency)
        {
            Resources = new()
            {
                ReceiveBytesPerSecond = 10, PagingReadsPerSecond = 12.5, StandbyBytes = 20,
                ModifiedBytes = 30, FreeBytes = 40, CompressionStoreBytes = 50
            }
        };
        var frame = new ProcessNetworkFrame(sample.MonotonicTimestamp, Stopwatch.Frequency,
                ProcessNetworkQuality.Provisional,
                [new(1, 123, 100, 200, 10, 20)])
            { Owners = [owner], CurrentLifetimes = new HashSet<ProcessLifetimeIdentity> { owner.Identity } };
        return new(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
        [
            new(sample, frame, [owner], null, null),
            new(sample with
            {
                Timestamp = sample.Timestamp.AddSeconds(1),
                MonotonicTimestamp = sample.MonotonicTimestamp + Stopwatch.Frequency,
                IsGap = true
            }, null, [], [owner], [])
        ], CaptureMetric.Network, 1);
    }

    [TestCase(NetworkProbeOutcome.Reply, 12L)]
    [TestCase(NetworkProbeOutcome.Timeout, null)]
    [TestCase(NetworkProbeOutcome.Unavailable, null)]
    public void SaveLoad_PreservesNetworkProbeBesideTraffic(NetworkProbeOutcome outcome, long? latency)
    {
        var source = Recording();
        var frame = source.Observations[0];
        var probe = new NetworkProbeReading("router.example", outcome, latency);
        source.Observations[0] = frame with
        {
            Sample = frame.Sample with { Resources = frame.Sample.Resources with { NetworkProbe = probe } }
        };
        source.Save(FilePath);
        var sample = IncidentRecording.Load(FilePath).Observations[0].Sample;
        Assert.Multiple(() =>
        {
            Assert.That(sample.Resources.NetworkProbe, Is.EqualTo(probe));
            Assert.That(sample.Resources.ReceiveBytesPerSecond, Is.EqualTo(10));
        });
    }

    [Test]
    public void SaveLoad_PreservesBoundedDiskTraceAndRejectsInventedAttribution()
    {
        var start = DateTimeOffset.UnixEpoch;
        var trace = new IncidentDiskTrace("D:", IncidentDiskTraceStatus.Recorded, start, start.AddSeconds(6),
            3, 600, 1, 0, false, [new IncidentDiskProcess(15, 1, "build.exe", 2, 125, 250)]);
        var recording = Recording() with { DiskTrace = trace };
        recording.Save(FilePath);
        var restored = IncidentRecording.Load(FilePath).DiskTrace!;
        Assert.Multiple(() =>
        {
            Assert.That(restored.Volume, Is.EqualTo("D:"));
            Assert.That(restored.Processes, Is.EqualTo(trace.Processes));
            Assert.That(restored.ObservedOperations, Is.EqualTo(3));
            Assert.That(restored.ObservedBytes, Is.EqualTo(600));
            Assert.That(restored.BoundaryOperations, Is.EqualTo(1));
        });
        var invalid = recording with { DiskTrace = trace with { ObservedOperations = 1 } };
        Assert.That(() => invalid.Save(FilePath), Throws.TypeOf<InvalidDataException>());
        Assert.That(IncidentRecording.Load(FilePath).DiskTrace?.ObservedOperations, Is.EqualTo(3));
    }

    [Test]
    public void SaveLoad_PreservesTriggeringProcessLifetime()
    {
        var source = Recording();
        var process = source.Observations[0].Sample.Processes.Single();
        var trigger = new IncidentTrigger(CaptureMetric.Process, 70, 5, 92, "", process.Identity, process.Name);
        source = source with { Metric = CaptureMetric.Cpu, SelectedIndex = 0, Trigger = trigger };
        source.Save(FilePath);

        Assert.That(IncidentRecording.Load(FilePath).Trigger, Is.EqualTo(trigger));
    }

    [TestCase("no-selection")]
    [TestCase("unknown-metric")]
    [TestCase("nonfinite-threshold")]
    [TestCase("nonfinite-value")]
    [TestCase("hold-too-short")]
    [TestCase("hold-too-long")]
    [TestCase("missing-target")]
    [TestCase("oversized-target")]
    [TestCase("oversized-process-name")]
    [TestCase("negative-pid")]
    [TestCase("negative-start-token")]
    [TestCase("unknown-lifetime-domain")]
    public void Save_RejectsInvalidTriggerBeforeCreatingFile(string kind)
    {
        var source = Recording();
        var process = source.Observations[0].Sample.Processes.Single();
        var trigger = new IncidentTrigger(CaptureMetric.Process, 70, 5, 92, "worker", process.Identity, process.Name);
        trigger = kind switch
        {
            "no-selection" => trigger,
            "unknown-metric" => trigger with { Metric = (CaptureMetric)int.MaxValue },
            "nonfinite-threshold" => trigger with { Threshold = double.NaN },
            "nonfinite-value" => trigger with { Value = double.PositiveInfinity },
            "hold-too-short" => trigger with { HoldSeconds = 0 },
            "hold-too-long" => trigger with { HoldSeconds = 301 },
            "missing-target" => trigger with { Target = null! },
            "oversized-target" => trigger with { Target = new string('t', 513) },
            "oversized-process-name" => trigger with { ProcessName = new string('p', 1025) },
            "negative-pid" => trigger with { Process = new(-1, process.Identity.StartToken, process.Identity.Domain) },
            "negative-start-token" => trigger with { Process = new(process.ProcessId, -1, process.Identity.Domain) },
            "unknown-lifetime-domain" => trigger with
            {
                Process = new(process.ProcessId, 123, (ProcessLifetimeDomain)int.MaxValue)
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        source = kind == "no-selection"
            ? source with { Observations = [], SelectedIndex = -1, Trigger = trigger }
            : source with { Trigger = trigger };

        Assert.Multiple(() =>
        {
            Assert.That(() => source.Save(FilePath),
                Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid incident trigger."));
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        });
    }

    [TestCase(1)]
    [TestCase(300)]
    public void SaveLoad_PreservesTriggerAtItsInclusiveLimits(int holdSeconds)
    {
        var trigger = new IncidentTrigger(CaptureMetric.PrimaryDiskLatency, 70, holdSeconds, 92,
            new string('t', 512), null, new string('p', 1024));
        var source = Recording() with { Trigger = trigger };

        source.Save(FilePath);

        Assert.That(IncidentRecording.Load(FilePath).Trigger, Is.EqualTo(trigger));
    }

    [Test]
    public void SaveLoad_PreservesProbeTriggerAndTheCompletedProbe()
    {
        var source = Recording() with { Metric = CaptureMetric.Network, SelectedIndex = 0 };
        var trigger = new IncidentTrigger(CaptureMetric.NetworkProbeTimeout, 1, 0, 1, "router", null, null)
            { ConsecutiveProbes = 3 };
        source = source with { Trigger = trigger };
        var first = source.Observations[0];
        var probe = new NetworkProbeReading("router", NetworkProbeOutcome.Timeout, null);
        source.Observations[0] = first with
        {
            Sample = first.Sample with { Resources = first.Sample.Resources with { NetworkProbe = probe } }
        };

        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Trigger, Is.EqualTo(trigger));
        Assert.That(loaded.Observations[loaded.SelectedIndex].Sample.Resources.NetworkProbe, Is.EqualTo(probe));
    }

    [Test]
    public void SaveLoad_PreservesDiskLatencySelectionAndReadings()
    {
        var source = Recording();
        var first = source.Observations[0];
        source.Observations[0] = first with
        {
            Sample = first.Sample with
            {
                Resources = first.Sample.Resources with
                {
                    SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = .035
                }
            }
        };
        source = source with { Metric = CaptureMetric.SecondaryDiskLatency, SelectedIndex = 0 };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Metric, Is.EqualTo(CaptureMetric.SecondaryDiskLatency));
            Assert.That(CaptureRules.Value(loaded.Metric, loaded.Observations[loaded.SelectedIndex].Sample),
                Is.EqualTo(35));
            Assert.That(IncidentTimeline.ProcessReadings(loaded.Observations[0].Sample, loaded.Metric).Single().Value,
                Is.EqualTo(5678));
        });
    }

    [Test]
    public void SaveLoad_PreservesCpuSensorIdentityAndValue()
    {
        var source = Recording();
        source = source with
        {
            Observations = source.Observations.Select(frame => frame with
            {
                Sample = frame.Sample with
                {
                    Resources = frame.Sample.Resources with
                    {
                        CpuClockMhz = 4300,
                        CpuTemperature = new(Guid.NewGuid(), "cpu-service-only", "CPU", "package", "CPU Package",
                            55, "LibreHardwareMonitorLib 0.9.6")
                    }
                }
            }).ToArray()
        };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        using var file = File.OpenRead(FilePath);
        using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(compressed);
        var json = reader.ReadToEnd();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Version, Is.EqualTo(IncidentRecording.CurrentVersion));
            Assert.That(loaded.Observations.All(frame => frame.Sample.Resources.CpuTemperature?.Celsius == 55),
                Is.True);
            Assert.That(loaded.Observations.All(frame => frame.Sample.Resources.CpuClockMhz == 4300), Is.True);
            Assert.That(json, Does.Contain("cpu-service-only"));
        });
    }

    [Test]
    public void SaveLoad_PreservesTimelineTrafficLifecycleSelectionAndPaths()
    {
        var source = Recording();
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Metric, Is.EqualTo(CaptureMetric.Network));
        Assert.That(loaded.SelectedIndex, Is.EqualTo(1));
        Assert.That(loaded.Observations, Has.Length.EqualTo(2));
        var first = loaded.Observations[0];
        Assert.That(first.Sample.Processes[0].ImagePath,
            Is.EqualTo(source.Observations[0].Sample.Processes[0].ImagePath));
        Assert.That(first.Sample.Resources.ReceiveBytesPerSecond, Is.EqualTo(10));
        Assert.That(first.Sample.Resources.PagingReadsPerSecond, Is.EqualTo(12.5));
        Assert.That(first.Sample.Resources.StandbyBytes, Is.EqualTo(20));
        Assert.That(first.Sample.Resources.ModifiedBytes, Is.EqualTo(30));
        Assert.That(first.Sample.Resources.FreeBytes, Is.EqualTo(40));
        Assert.That(first.Sample.Resources.CompressionStoreBytes, Is.EqualTo(50));
        Assert.That(first.Network!.Processes.Single(), Is.EqualTo(source.Observations[0].Network!.Processes.Single()));
        Assert.That(first.Network.CurrentLifetimes, Does.Contain(first.Sample.Processes[0].Identity));
        Assert.That(first.Started, Is.Null);
        Assert.That(loaded.Observations[1].Sample.IsGap, Is.True);
        Assert.That(loaded.Observations[1].Started!.Single().Identity, Is.EqualTo(first.Sample.Processes[0].Identity));
        Assert.That(loaded.Observations[1].Stopped, Is.Empty);
        Assert.That(loaded.Observations[1].Sample.MonotonicTimestamp - first.Sample.MonotonicTimestamp,
            Is.EqualTo(Stopwatch.Frequency));
        var capture = new ConnectionCapture(first.Sample, null, first.Owners, first.Network);
        Assert.That(IncidentTimeline.ProcessReadings(first.Sample, CaptureMetric.Network, capture).Single().Value,
            Is.EqualTo(30));
    }

    [Test]
    public void Load_RebasesForeignClockFrequencyWithoutChangingWallTime()
    {
        var source = Recording();
        source = source with
        {
            Frequency = 1000, Observations = source.Observations.Select((frame, index) => frame with
            {
                Sample = frame.Sample with { MonotonicTimestamp = 100_000 + index * 1000 }
            }).ToArray()
        };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Frequency, Is.EqualTo(Stopwatch.Frequency));
        Assert.That(loaded.Observations[0].Sample.Timestamp, Is.EqualTo(DateTimeOffset.UnixEpoch));
        Assert.That(loaded.Observations[0].Sample.MonotonicTimestamp, Is.EqualTo(Stopwatch.Frequency));
        Assert.That(loaded.Observations[1].Sample.MonotonicTimestamp, Is.EqualTo(2 * Stopwatch.Frequency));
    }

    [TestCase("unsupported-version")]
    [TestCase("invalid-frequency")]
    [TestCase("missing-observations")]
    [TestCase("null-frame")]
    [TestCase("missing-processes")]
    [TestCase("unordered")]
    [TestCase("invalid-selection")]
    [TestCase("invalid-metric")]
    [TestCase("missing-resource-name")]
    [TestCase("oversized-process-name")]
    [TestCase("negative-paging-read")]
    public void Load_RejectsInvalidRecording(string kind)
    {
        var source = Recording();
        source = source with
        {
            Observations = source.Observations.Select(frame => frame with { Network = null }).ToArray()
        };
        source = kind switch
        {
            "unsupported-version" => source with { Version = 999 },
            "invalid-frequency" => source with { Frequency = 0 },
            "missing-observations" => source with { Observations = null! },
            "null-frame" => source with { Observations = [null!], SelectedIndex = 0 },
            "missing-processes" => source with
            {
                Observations =
                [
                    source.Observations[0] with
                    {
                        Sample = source.Observations[0].Sample with { Processes = null! }
                    }
                ],
                SelectedIndex = 0
            },
            "unordered" => source with { Observations = source.Observations.Reverse().ToArray() },
            "invalid-selection" => source with { SelectedIndex = 2 },
            "missing-resource-name" => source with
            {
                SelectedIndex = 0, Observations =
                [
                    source.Observations[0] with
                    {
                        Sample = source.Observations[0].Sample with { Resources = new() { DiskName = null! } }
                    }
                ]
            },
            "oversized-process-name" => source with
            {
                SelectedIndex = 0, Observations =
                [
                    source.Observations[0] with
                    {
                        Sample = source.Observations[0].Sample with
                        {
                            Processes = [new(1, 1, new string('x', 1025), 0)]
                        }
                    }
                ]
            },
            "negative-paging-read" => source with
            {
                SelectedIndex = 0, Observations =
                [
                    source.Observations[0] with
                    {
                        Sample = source.Observations[0].Sample with
                        {
                            Resources = new() { PagingReadsPerSecond = -1 }
                        }
                    }
                ]
            },
            _ => source with { Metric = CaptureMetric.ApplicationCpu }
        };
        // Keep the malformed fixture independent of the writer's validation.
        WriteJson(JsonSerializer.Serialize(source));
        Assert.Throws<InvalidDataException>(() => IncidentRecording.Load(FilePath));
    }

    [Test]
    public void Load_RejectsOversizedTruncatedAndUnrelatedFiles()
    {
        using (var file = File.Create(FilePath))
        {
            file.SetLength(IncidentRecording.MaximumBytes + 1);
        }

        Assert.Throws<InvalidDataException>(() => IncidentRecording.Load(FilePath));
        WriteJson("{\"Version\":1,");
        Assert.That(() => IncidentRecording.Load(FilePath),
            Throws.InstanceOf<InvalidDataException>().With.InnerException.InstanceOf<JsonException>());
        WriteJson("{}");
        Assert.Throws<InvalidDataException>(() => IncidentRecording.Load(FilePath));
    }

    [Test]
    public void Load_RejectsTooManyObservationsDuringDeserialization()
    {
        WriteJson($$"""{"Version":3,"Frequency":10000000,"Observations":[{{string.Join(',', Enumerable.Repeat("null", 7201))}}],"Metric":0,"SelectedIndex":0}""");

        Assert.That(() => IncidentRecording.Load(FilePath),
            Throws.TypeOf<InvalidDataException>().With.InnerException.InstanceOf<JsonException>());
    }

    [Test]
    public void Save_InvalidRecordingPreservesExistingFileAndLeavesNoTemporary()
    {
        var source = Recording();
        source.Save(FilePath);
        var original = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidDataException>(() => (source with { Version = 999 }).Save(FilePath));
        Assert.That(File.ReadAllBytes(FilePath), Is.EqualTo(original));
        Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));
    }

    [TestCase("sample")]
    [TestCase("observation-owner")]
    [TestCase("network-owner")]
    [TestCase("started")]
    [TestCase("stopped")]
    public void Save_RejectsOversizedProcessNamesInEveryObservationCollection(string collection)
    {
        var source = Recording();
        var frame = source.Observations[0];
        var oversized = frame.Sample.Processes[0] with { Name = new string('p', 1025) };
        source.Observations[0] = collection switch
        {
            "sample" => frame with { Sample = frame.Sample with { Processes = [oversized] } },
            "observation-owner" => frame with { Owners = [oversized] },
            "network-owner" => frame with { Network = frame.Network! with { Owners = [oversized] } },
            "started" => frame with { Started = [oversized], Stopped = [] },
            "stopped" => frame with { Started = [], Stopped = [oversized] },
            _ => throw new ArgumentOutOfRangeException(nameof(collection))
        };

        Assert.Multiple(() =>
        {
            Assert.That(() => source.Save(FilePath),
                Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid incident display name."));
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        });
    }

    [Test]
    public void Load_RejectsCompressedExpansionBeyondDecodedLimit()
    {
        using (var file = File.Create(FilePath))
        using (var compressed = new GZipStream(file, CompressionLevel.Fastest))
        {
            var spaces = Enumerable.Repeat((byte)' ', 65536).ToArray();
            for (var written = 0L; written <= IncidentRecording.MaximumDecodedBytes; written += spaces.Length)
                compressed.Write(spaces);
        }

        Assert.That(new FileInfo(FilePath).Length, Is.LessThan(IncidentRecording.MaximumBytes));
        Assert.Throws<InvalidDataException>(() => IncidentRecording.Load(FilePath));
    }

    [Test]
    public void Save_RejectsOversizedOutputWithoutReplacingExistingFile()
    {
        var source = Recording();
        source.Save(FilePath);
        var original = File.ReadAllBytes(FilePath);
        var frame = source.Observations[0];
        var large = frame.Sample.Processes[0] with { ImagePath = new string('x', 65536) };
        var oversized = source with
        {
            SelectedIndex = 0, Observations =
            [
                frame with
                {
                    Sample = frame.Sample with { Processes = Enumerable.Repeat(large, 4097).ToArray() }
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => oversized.Save(FilePath));
        Assert.That(File.ReadAllBytes(FilePath), Is.EqualTo(original));
        Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));
    }

    [Test]
    public void SaveLoad_PreservesEventsAndCoverageAndUpgradesOldRecordings()
    {
        var source = Recording() with { Version = 1, WindowsEvents = Events() };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Version, Is.EqualTo(IncidentRecording.CurrentVersion));
        Assert.That(loaded.WindowsEvents.Events, Is.EqualTo(source.WindowsEvents.Events));
        Assert.That(loaded.WindowsEvents.Coverage, Is.EqualTo(source.WindowsEvents.Coverage));
        Assert.That(loaded.WindowsEvents.LimitReached, Is.True);
    }

    [Test]
    public void Load_VersionOneWithoutEventsReportsUnknownCoverage()
    {
        var json = JsonSerializer.SerializeToNode(WithoutTraffic() with { Version = 1 })!;
        json.AsObject().Remove("WindowsEvents");
        WriteJson(json.ToJsonString());
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.WindowsEvents.Events, Is.Empty);
        Assert.That(loaded.WindowsEvents.Coverage.Select(item => item.Status),
            Is.All.EqualTo(IncidentEventCoverageStatus.Unknown));
        loaded.Save(FilePath);
        Assert.That(IncidentRecording.Load(FilePath).Version, Is.EqualTo(IncidentRecording.CurrentVersion));
    }

    [TestCase("too-many")]
    [TestCase("null-event")]
    [TestCase("provider")]
    [TestCase("message-length")]
    [TestCase("message-lines")]
    [TestCase("level")]
    [TestCase("partial-identity")]
    [TestCase("invalid-identity")]
    [TestCase("coverage")]
    [TestCase("coverage-status")]
    [TestCase("missing-coverage")]
    [TestCase("duplicate-log")]
    [TestCase("null-result")]
    public void Load_RejectsMalformedEvents(string kind)
    {
        var events = Events();
        var item = events.Events[0];
        events = kind switch
        {
            "too-many" => events with { Events = Enumerable.Repeat(item, 501).ToArray() },
            "null-event" => events with { Events = [null!] },
            "provider" => events with { Events = [item with { Provider = new string('x', 257) }] },
            "message-length" => events with { Events = [item with { Message = new string('x', 301) }] },
            "message-lines" => events with { Events = [item with { Message = "first\nsecond" }] },
            "level" => events with { Events = [item with { Level = (IncidentEventLevel)999 }] },
            "partial-identity" => events with { Events = [item with { CreationTicks = null }] },
            "invalid-identity" => events with { Events = [item with { ProcessId = -1 }] },
            "coverage" => events with
            {
                Coverage = [new("Security", IncidentEventCoverageStatus.Complete), events.Coverage[1]]
            },
            "coverage-status" => events with
            {
                Coverage = [new("Application", (IncidentEventCoverageStatus)999), events.Coverage[1]]
            },
            "missing-coverage" => events with { Coverage = null! },
            "duplicate-log" => events with { Coverage = [events.Coverage[0], events.Coverage[0]] },
            _ => null!
        };
        WriteJson(JsonSerializer.Serialize(WithoutTraffic() with { WindowsEvents = events }));
        Assert.Throws<InvalidDataException>(() => IncidentRecording.Load(FilePath));
    }

    [Test]
    public void SaveLoad_AcceptsTheFullEventBudget()
    {
        var events = Events();
        (Recording() with
        {
            WindowsEvents = events with
            {
                Events = Enumerable.Repeat(events.Events[0], 500).ToArray()
            }
        }).Save(FilePath);
        Assert.That(IncidentRecording.Load(FilePath).WindowsEvents.Events, Has.Count.EqualTo(500));
    }

    [Test]
    public void SaveLoad_PreservesCrashSignatureInVersionTwoRecording()
    {
        var signature = new CrashSignature(CrashKind.Crash, "player.exe", "2.0", "app.dll", "1.0", 0xC0000005, 42);
        var source = Recording() with
        {
            WindowsEvents = Events() with
            {
                Events = [Events().Events[0] with { CrashSignature = signature }]
            }
        };

        source.Save(FilePath);

        Assert.That(IncidentRecording.Load(FilePath).WindowsEvents.Events.Single().CrashSignature,
            Is.EqualTo(signature));
    }

    [TestCase("application")]
    [TestCase("application-boundary")]
    [TestCase("control")]
    [TestCase("path")]
    [TestCase("version")]
    [TestCase("unknown-kind")]
    [TestCase("hang-fields")]
    [TestCase("crash-fields")]
    public void Load_RejectsInvalidCrashSignature(string kind)
    {
        var signature = new CrashSignature(CrashKind.Crash, "player.exe", "2.0", "app.dll", "1.0", 0xC0000005, 42);
        signature = kind switch
        {
            "application" => signature with { Application = new string('x', 261) },
            "application-boundary" => signature with { Application = new string('x', 260) },
            "control" => signature with { Module = "bad\n.dll" },
            "path" => signature with { Application = "C:\\apps\\player.exe" },
            "version" => signature with { ApplicationVersion = "invalid" },
            "unknown-kind" => signature with { Kind = (CrashKind)99 },
            "hang-fields" => signature with { Kind = CrashKind.Hang },
            _ => signature with { Offset = null }
        };
        var events = Events() with { Events = [Events().Events[0] with { CrashSignature = signature }] };
        WriteJson(JsonSerializer.Serialize(WithoutTraffic() with { WindowsEvents = events }));

        if (kind == "application-boundary")
            Assert.That(() => IncidentRecording.Load(FilePath), Throws.Nothing);
        else
            Assert.That(() => IncidentRecording.Load(FilePath), Throws.TypeOf<InvalidDataException>()
                .With.Message.EqualTo("Invalid incident event crash signature."));
    }

    [TestCase("negative-clock")]
    [TestCase("mixed-clocks")]
    [TestCase("negative-unavailable")]
    [TestCase("negative-compacted")]
    [TestCase("negative-interval")]
    [TestCase("nan-interval")]
    [TestCase("nan-paging")]
    [TestCase("missing-resources")]
    [TestCase("missing-owners")]
    [TestCase("partial-lifecycle")]
    [TestCase("processor-limit")]
    [TestCase("duplicate-traffic")]
    [TestCase("duplicate-lifetime")]
    [TestCase("span-limit")]
    [TestCase("invalid-process")]
    [TestCase("invalid-owners")]
    [TestCase("invalid-started")]
    [TestCase("invalid-stopped")]
    public void Save_InvalidObservationPreservesFileAndValidationError(string kind)
    {
        var source = Recording();
        source.Save(FilePath);
        var original = File.ReadAllBytes(FilePath);
        var first = source.Observations[0];
        var sample = first.Sample;
        var changed = kind switch
        {
            "negative-clock" => first with { Sample = sample with { MonotonicTimestamp = -1 } },
            "mixed-clocks" => first with { Sample = sample with { MonotonicTimestamp = 0 } },
            "negative-unavailable" => first with { Sample = sample with { UnavailableProcesses = -1 } },
            "negative-compacted" => first with { Sample = sample with { CompactedProcesses = -1 } },
            "negative-interval" => first with { Sample = sample with { IntervalSeconds = -1 } },
            "nan-interval" => first with { Sample = sample with { IntervalSeconds = double.NaN } },
            "nan-paging" => first with
            {
                Sample = sample with { Resources = sample.Resources with { PagingReadsPerSecond = double.NaN } }
            },
            "missing-resources" => first with { Sample = sample with { Resources = null! } },
            "missing-owners" => first with { Owners = null! },
            "partial-lifecycle" => first with { Started = [], Stopped = null },
            "processor-limit" => first with { Sample = sample with { LogicalProcessorPercents = new double?[4097] } },
            "duplicate-traffic" => first with
            {
                Network = first.Network! with
                {
                    Processes = [first.Network!.Processes[0], first.Network.Processes[0]]
                }
            },
            "duplicate-lifetime" => first with
            {
                Network = first.Network! with
                {
                    Processes = [first.Network!.Processes[0], first.Network.Processes[0] with { ImagePath = "other.exe" }]
                }
            },
            "span-limit" => first with
            {
                Sample = sample with
                {
                    MonotonicTimestamp = sample.MonotonicTimestamp - Stopwatch.Frequency
                }
            },
            "invalid-process" => first with
            {
                Sample = sample with { Processes = [sample.Processes[0] with { Name = null! }] }
            },
            "invalid-owners" => first with { Owners = [sample.Processes[0] with { Name = null! }] },
            "invalid-started" => first with { Started = [sample.Processes[0] with { Name = null! }], Stopped = [] },
            "invalid-stopped" => first with { Started = [], Stopped = [sample.Processes[0] with { Name = null! }] },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var second = source.Observations[1];
        if (kind == "span-limit")
            second = second with
            {
                Sample = second.Sample with
                {
                    MonotonicTimestamp = sample.MonotonicTimestamp + 86400L * Stopwatch.Frequency
                }
            };
        var invalid = source with { Observations = [changed, second] };
        var message = kind switch
        {
            "mixed-clocks" => "Incident observations must be ordered.",
            "duplicate-traffic" or "duplicate-lifetime" => "Invalid incident traffic or observation limit.",
            "span-limit" => "Incident span exceeds one day.",
            _ => "Invalid incident observation."
        };

        Assert.That(() => invalid.Save(FilePath), Throws.TypeOf<InvalidDataException>().With.Message.EqualTo(message));
        Assert.That(File.ReadAllBytes(FilePath), Is.EqualTo(original));
        Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SaveLoad_AcceptsOneDaySpanWithWallOrMonotonicClock(bool monotonic)
    {
        var source = WithoutTraffic();
        source = source with
        {
            Observations = source.Observations.Select((frame, index) => frame with
            {
                Sample = frame.Sample with
                {
                    Timestamp = DateTimeOffset.UnixEpoch.AddDays(index),
                    MonotonicTimestamp = monotonic ? (1 + index * 86400L) * Stopwatch.Frequency : 0
                }
            }).ToArray()
        };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Observations[1].Sample.Timestamp - loaded.Observations[0].Sample.Timestamp,
            Is.EqualTo(TimeSpan.FromDays(1)));
        Assert.That(loaded.Observations[0].Sample.MonotonicTimestamp, Is.EqualTo(monotonic ? Stopwatch.Frequency : 0));
    }

    [Test]
    public void SaveLoad_EmptyRecordingKeepsNoSelection()
    {
        var source = Recording() with { Observations = [], SelectedIndex = -1 };
        source.Save(FilePath);
        var loaded = IncidentRecording.Load(FilePath);
        Assert.That(loaded.Observations, Is.Empty);
        Assert.That(loaded.SelectedIndex, Is.EqualTo(-1));
    }

    private static IncidentEventResult Events()
    {
        return new IncidentEventResult(
            [new(DateTimeOffset.UnixEpoch, "Application Error", 1000, IncidentEventLevel.Error, "Crash", 1, 123)],
            [
                new("Application", IncidentEventCoverageStatus.Complete),
                new("System", IncidentEventCoverageStatus.TimedOut)
            ], true);
    }

    private static IncidentRecording WithoutTraffic()
    {
        var source = Recording();
        return source with
        {
            Observations = source.Observations.Select(frame => frame with { Network = null }).ToArray()
        };
    }

    private void WriteJson(string json)
    {
        using var file = File.Create(FilePath);
        using var compressed = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new StreamWriter(compressed);
        writer.Write(json);
    }
}
