using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
[Category("Integration")]
public sealed class RestartHistoryTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private const long Frequency = 10_000_000;
    private const long SavedAt = 5_000_000_000;
    private const long SavedTickCount = 500_000;
    private static readonly DateTimeOffset Anchor = DateTimeOffset.Parse("2026-10-24T12:00:00+01:00");
    private string _directory = "";

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Path.Combine(Path.GetTempPath(), "WinMon.RestartHistoryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Directory.Delete(_directory, true);
    }

    [Test]
    public void RoundTrip_KeepsEveryFieldOfEverySample()
    {
        var samples = Samples(130);
        var path = SaveWith(samples);

        var restored = RestartHistory.Read(path, Token, Later(10));

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(Json(restored!.Samples), Is.EqualTo(Json(samples)));
            Assert.That(restored.Samples.SelectMany(s => s.Processes).Select(p => p.HasHadAppWindow),
                Is.EqualTo(samples.SelectMany(s => s.Processes).Select(p => p.HasHadAppWindow)));
            Assert.That(restored.Samples.Select(s => s.Timestamp.Offset),
                Is.EqualTo(samples.Select(s => s.Timestamp.Offset)), "Displayed times keep their offset.");
            Assert.That(restored.Usage, Is.Null);
            Assert.That(File.Exists(path), Is.False, "The file is deleted once read.");
        });
    }

    [Test]
    public void NormalRestart_RestoresRecentSamplesAfterClockReset()
    {
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        var samples = Samples(5);
        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", samples, Later(0)), Is.True);
        var rebooted = new RestartClock(() => Frequency * 10, () => 10_000, Frequency);

        var restored = RestartHistory.ReadNormal(path, rebooted, Anchor.AddSeconds(9), 600);

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored!.Value.Samples.Select(s => s.Timestamp),
                Is.EqualTo(samples.Select(s => s.Timestamp)));
            Assert.That(restored.Value.Samples.Select(s => s.MonotonicTimestamp), Is.Ordered.Ascending);
            Assert.That(restored.Value.Samples[0].MonotonicTimestamp, Is.GreaterThan(0));
            Assert.That(restored.Value.Samples[^1].MonotonicTimestamp,
                Is.EqualTo(rebooted.Timestamp() + restored.Value.LiveOffset - Frequency * 5));
            Assert.That(File.Exists(path), Is.False);
        });
    }

    [Test]
    public void DesktopCheckpointKeepsRecoveryFileAcrossRestoresAndCleansInterruptedWrites()
    {
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", Samples(5), Later(0)), Is.True);
        var temporary = Path.Combine(_directory, $".{RestartHistory.NormalFileName}.interrupted.tmp");
        File.WriteAllText(temporary, "partial");

        var first = RestartHistory.ReadNormalCheckpoint(path, Later(0), Anchor.AddSeconds(8), 600);
        var second = RestartHistory.ReadNormalCheckpoint(path, Later(0), Anchor.AddSeconds(9), 600);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(temporary), Is.False);
            Assert.That(File.Exists(path), Is.True);
            Assert.That(first?.Samples.Count, Is.EqualTo(5));
            Assert.That(second?.Samples.Select(sample => sample.Timestamp),
                Is.EqualTo(first?.Samples.Select(sample => sample.Timestamp)));
        });
    }

    [Test]
    public void NormalRestart_TrimsExpiredSamplesAndRejectsClockErrors()
    {
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        var clock = Later(0);
        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", Samples(5), clock), Is.True);
        var retained = RestartHistory.ReadNormal(path, clock, Anchor.AddSeconds(7), 5);
        Assert.That(retained!.Value.Samples.Select(s => s.Timestamp),
            Is.EqualTo(new[] { Anchor.AddSeconds(2), Anchor.AddSeconds(3), Anchor.AddSeconds(4) }));

        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", Samples(5), clock), Is.True);
        Assert.That(RestartHistory.ReadNormal(path, clock, Anchor.AddHours(1), 600), Is.Null);
        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", Samples(5), clock), Is.True);
        Assert.That(RestartHistory.ReadNormal(path, clock, Anchor.AddSeconds(-10), 600), Is.Null);
        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public void NormalRestart_RejectsDamagedHeaderStringLength()
    {
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        Assert.That(RestartHistory.SaveNormal(path, "3.3.0", Samples(5), Later(0)), Is.True);
        var bytes = File.ReadAllBytes(path);
        // Magic (4) and version (4) precede the version string; five continuation bytes are an invalid 7-bit length.
        bytes.AsSpan(8, 5).Fill(0xFF);
        File.WriteAllBytes(path, bytes);

        using (var stream = File.OpenRead(path))
            Assert.That(RestartHistory.ReadNormalArchive(stream, Later(0)), Is.Null);
        Assert.That(RestartHistory.ReadNormal(path, Later(0), Anchor.AddSeconds(5), 600), Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NormalRestart_MissingSnapshotHonorsTemporaryCleanupFlag(bool consume)
    {
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        var temporary = Path.Combine(_directory, $".{RestartHistory.NormalFileName}.interrupted.tmp");
        File.WriteAllText(temporary, "unfinished save");

        var restored = RestartHistory.ReadNormal(path, Later(0), Anchor, 600, consume);

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Null);
            Assert.That(File.Exists(temporary), Is.EqualTo(!consume));
        });
    }

    [Test]
    public void RoundTrip_GuardsEverySettableProperty()
    {
        // Rich() sets every property by reflection; a property the format forgets fails the round trip above.
        var sample = Samples(1)[0];
        Assert.Multiple(() =>
        {
            foreach (var property in SettablePersistedResources())
                Assert.That(property.GetValue(sample.Resources), Is.Not.EqualTo(Default(property.PropertyType)),
                    property.Name);
            // Numbered last so fixtures written before format 9 keep their values.
            foreach (var property in Settable(typeof(ProcessUsage))
                         .OrderBy(property => property.Name == nameof(ProcessUsage.GpuMemoryBytes)))
                Assert.That(property.GetValue(sample.Processes[0]), Is.Not.EqualTo(Default(property.PropertyType)),
                    property.Name);
        });
    }

    [Test]
    public void RoundTrip_CarriesTheUsageLedger()
    {
        var ledger = new UsageLedger(Anchor);
        var running = Valid(1, [Process(7, 70, "app", 20, @"C:\app.exe"), Process(8, 80, "tool", 10)]);
        ledger.Add(running);
        ledger.Add(Valid(2, [Process(7, 70, "app", 20, @"C:\app.exe")]));
        var path = SaveWith(Samples(3), ledger.Export());

        var restored = RestartHistory.Read(path, Token, Later(10))!;
        var copy = new UsageLedger(DateTimeOffset.MinValue);
        copy.Restore(restored.Usage!);
        var restoredApps = copy.Apps;
        var savedApps = ledger.Apps;
        copy.Add(Valid(3, [Process(7, 70, "app", 20, @"C:\app.exe")]));
        ledger.Add(Valid(3, [Process(7, 70, "app", 20, @"C:\app.exe")]));

        Assert.Multiple(() =>
        {
            Assert.That(copy.Since, Is.EqualTo(Anchor));
            Assert.That(restoredApps, Is.EquivalentTo(savedApps.Select(a => a with { Running = 0 })),
                "Running waits for the first sample after the restart.");
            Assert.That(copy.Apps, Is.EquivalentTo(ledger.Apps),
                "A process running through the restart is not counted again.");
            Assert.That(copy.MachineBusyTicks, Is.EqualTo(ledger.MachineBusyTicks));
            Assert.That(copy.RememberedLifetimes, Is.EqualTo(ledger.RememberedLifetimes));
        });
    }

    [Test]
    public void RoundTrip_PreservesTemperatureIdentityLimitsAndDiskReadings()
    {
        var sample = Valid(1, []) with
        {
            Resources = new ResourceSample
            {
                CpuClockMhz = 4200,
                CpuTemperature = new(Guid.NewGuid(), "cpu/0", "CPU", "package", "CPU Package", 55,
                    "LibreHardwareMonitorLib 0.9.6"),
                CpuPerformanceLimitPercent = 62,
                CpuPerformanceLimitFlags = 2,
                HardwareFans = [new HardwareFanReading("CPU Fan", 1200, true)],
                DiskTemperatureCelsius = 40,
                SecondaryDiskTemperatureCelsius = 45,
                ThermalZones = [new ThermalZoneReading("zone", 55, false)],
                GpuThermals = [new GpuThermalReading("gpu/0", "GPU", 65, 1000, 30, 80, 90)]
            }
        };

        var restored = RestartHistory.Read(SaveWith([sample]), Token, Later(10))!.Samples.Single().Resources;
        Assert.Multiple(() =>
        {
            Assert.That(restored.CpuClockMhz, Is.EqualTo(4200));
            Assert.That(restored.CpuTemperature, Is.EqualTo(sample.Resources.CpuTemperature));
            Assert.That(restored.CpuPerformanceLimitPercent, Is.EqualTo(62));
            Assert.That(restored.CpuPerformanceLimitFlags, Is.EqualTo(2));
            Assert.That(restored.HardwareFans, Is.Empty);
            Assert.That(restored.DiskTemperatureCelsius, Is.EqualTo(40));
            Assert.That(restored.SecondaryDiskTemperatureCelsius, Is.EqualTo(45));
            Assert.That(restored.ThermalZones, Is.EqualTo(sample.Resources.ThermalZones));
            Assert.That(restored.GpuThermals, Is.EqualTo(sample.Resources.GpuThermals));
        });
    }

    [TestCase("ffffffffffffffffffffffffffffffff", 0, 0, TestName = "Read_RejectsAnotherUpdatesToken")]
    [TestCase(Token, 301, 301, TestName = "Read_RejectsAnOldFile")]
    [TestCase(Token, -1, -1, TestName = "Read_RejectsAFileFromTheFuture")]
    [TestCase(Token, 10, 13, TestName = "Read_RejectsClocksThatDisagree")]
    public void Read_RejectsTheWholeFile(string token, double timerSeconds, double tickSeconds)
    {
        var path = SaveWith(Samples(5));

        var clock = new RestartClock(() => SavedAt + (long)(timerSeconds * Frequency),
            () => SavedTickCount + (long)(tickSeconds * 1000), Frequency);

        Assert.Multiple(() =>
        {
            Assert.That(RestartHistory.Read(path, token, clock), Is.Null);
            Assert.That(File.Exists(path), Is.False, "A rejected file is deleted too.");
        });
    }

    [Test]
    public void Read_RejectsAChangedHeader()
    {
        var path = SaveWith(Samples(5));
        var bytes = File.ReadAllBytes(path);
        bytes[9] ^= 0x01;
        File.WriteAllBytes(path, bytes);

        Assert.That(RestartHistory.Read(path, Token, Later(10)), Is.Null);
    }

    [Test]
    public void ReadInvestigation_RejectsMoreThanOneChunkOfFrames()
    {
        var json = System.Text.Encoding.UTF8.GetBytes($"[{string.Join(',', Enumerable.Repeat("null", RestartHistory.ChunkSamples + 1))}]");
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write(json.Length);
            writer.Write(json);
        }
        stream.Position = 0;
        using var reader = new BinaryReader(stream);

        Assert.That(() => RestartHistory.ReadInvestigation(reader), Throws.TypeOf<System.Text.Json.JsonException>());
    }

    [Test]
    public void Read_ADamagedChunkKeepsOnlyTheNewerHistory()
    {
        var samples = Samples(RestartHistory.ChunkSamples * 5);
        var path = SaveWith(samples);
        var bytes = File.ReadAllBytes(path);
        var chunks = Chunks(bytes);
        // Chunk 0 is the ledger; chunks 1 and 2 are the newest samples, and chunk 3 is damaged.
        bytes[chunks[3].Payload + 2] ^= 0xFF;
        File.WriteAllBytes(path, bytes);

        var restored = RestartHistory.Read(path, Token, Later(10))!;

        Assert.That(Json(restored.Samples),
            Is.EqualTo(Json(samples.TakeLast(RestartHistory.ChunkSamples * 2).ToArray())));
    }

    [Test]
    public void Read_ADamagedLedgerStillRestoresTheSamples()
    {
        var ledger = new UsageLedger(Anchor);
        ledger.Add(Valid(1, [Process(7, 70, "app", 20)]));
        var samples = Samples(70);
        var path = SaveWith(samples, ledger.Export());
        var bytes = File.ReadAllBytes(path);
        bytes[Chunks(bytes)[0].Payload + 1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);

        var restored = RestartHistory.Read(path, Token, Later(10))!;

        Assert.Multiple(() =>
        {
            Assert.That(restored.Usage, Is.Null);
            Assert.That(Json(restored.Samples), Is.EqualTo(Json(samples)));
        });
    }

    [Test]
    public void Read_IgnoresWallClockChangesBetweenSaveAndRestore()
    {
        // Sample times an hour ahead of anything else: only the monotonic clocks are checked.
        var samples = Samples(3).Select(s => s with { Timestamp = s.Timestamp.AddHours(1) }).ToArray();
        var path = SaveWith(samples);

        Assert.That(RestartHistory.Read(path, Token, Later(10))!.Samples, Has.Count.EqualTo(3));
    }

    [Test]
    public void Save_StopsStartingChunksAtItsCutOffAndKeepsTheNewest()
    {
        var samples = Samples(RestartHistory.ChunkSamples * 10);
        var path = Path.Combine(_directory, RestartHistory.FileName);

        // Each clock read advances 0.2 s: the start, the header, then one read before each chunk.
        var saved = RestartHistory.Save(path, Token, "test", samples, null, Stepping(0.2));
        var restored = RestartHistory.Read(path, Token, Later(10, SavedAt + Frequency / 5))!;

        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.True);
            Assert.That(Json(restored.Samples),
                Is.EqualTo(Json(samples.TakeLast(RestartHistory.ChunkSamples * 4).ToArray())));
        });
    }

    [Test]
    public void Save_PastTheDeadlineLeavesNoFile()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);

        var saved = RestartHistory.Save(path, Token, "test", Samples(600), null, Stepping(0.5));

        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.False);
            Assert.That(Directory.EnumerateFileSystemEntries(_directory), Is.Empty, "The temporary file is deleted.");
        });
    }

    [Test]
    public void Read_AMissingFileIsNotAnError()
    {
        Assert.That(RestartHistory.Read(Path.Combine(_directory, "missing.bin"), Token, Later(10)), Is.Null);
    }

    [Test]
    public void Restore_TrimsToTheNewVersionsRetention()
    {
        var path = SaveWith(Samples(90));
        var history = new MonitorHistory(30);

        foreach (var sample in RestartHistory.Read(path, Token, Later(10))!.Samples) history.Add(sample);

        Assert.That(history.Samples.Select(s => s.MonotonicTimestamp),
            Is.EqualTo(Samples(90).TakeLast(30).Select(s => s.MonotonicTimestamp)));
    }

    [Test]
    public void Read_CarriesTheSaversHistoryOffsetToLiveSamples()
    {
        // After a reboot the saving process rebased history ahead of the Stopwatch clock; its newest live sample was
        // taken one second before the save.
        const long offset = Frequency * 600;
        var shift = SavedAt - Frequency * 105 + offset;
        var shifted = Samples(5).Select(s => s with { MonotonicTimestamp = s.MonotonicTimestamp + shift }).ToArray();
        var clock = Later(10);

        var restored = RestartHistory.Read(SaveWith(shifted), Token, clock)!;
        var unshifted = RestartHistory.Read(SaveWith(Samples(5)), Token, clock)!;

        Assert.Multiple(() =>
        {
            Assert.That(restored.LiveOffset, Is.EqualTo(offset - Frequency));
            Assert.That(clock.Timestamp() + restored.LiveOffset,
                Is.GreaterThan(restored.Samples[^1].MonotonicTimestamp), "Live samples follow restored ones.");
            Assert.That(unshifted.LiveOffset, Is.Zero);
        });
    }

    [Test]
    public void Fixture_FormatVersion1StillReads()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", FixtureName), path);

        var restored = RestartHistory.Read(path, Token, Later(10));

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(Json(restored!.Samples), Is.EqualTo(Json(OldSamples(75).Select(sample => sample with
            {
                Processes = sample.Processes.Select(process => process with { FileVersion = "", ProductVersion = "" })
                    .ToArray()
            }))));
            Assert.That(restored.Usage!.Apps.Select(a => a.Key), Is.EquivalentTo(new[] { @"C:\app.exe", "tool" }));
        });
    }

    [Test]
    public void Fixture_FormatVersion2StillReadsWithoutLogicalProcessorPercents()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v2.bin"), path);

        var restored = RestartHistory.Read(path, Token, Later(10));

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(Json(restored!.Samples), Is.EqualTo(Json(OldSamples(75))));
            Assert.That(restored.Samples.All(sample => sample.LogicalProcessorPercents is null), Is.True);
        });
    }

    [Test]
    public void Fixture_FormatVersion3StillReadsNewMemoryFieldsAsUnavailable()
    {
        // Generated from the retained pre-v4 MonCore with:
        // & artifacts/restart-history-v3-generator/bin/Release/net10.0-windows/restart-history-v3-generator.exe
        //     tests/MonCore.Tests/Fixtures/restart-history-v3.bin
        var path = Path.Combine(_directory, RestartHistory.FileName);
        var fixture = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v3.bin");
        Assert.That(BitConverter.ToInt32(File.ReadAllBytes(fixture), 4), Is.EqualTo(3));
        File.Copy(fixture, path);

        var restored = RestartHistory.Read(path, Token, Later(10));

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored!.Samples.Single().Resources.CachedBytes, Is.EqualTo(100));
            Assert.That(restored.Samples.Single().LogicalProcessorPercents, Is.EqualTo(new double?[] { 12.5, null }));
            Assert.That(restored.Samples.Single().Resources.PagingReadsPerSecond, Is.Null);
            Assert.That(restored.Samples.Single().Resources.StandbyBytes, Is.Null);
            Assert.That(restored.Samples.Single().Resources.ModifiedBytes, Is.Null);
            Assert.That(restored.Samples.Single().Resources.FreeBytes, Is.Null);
            Assert.That(restored.Samples.Single().Resources.CompressionStoreBytes, Is.Null);
        });
    }

    [Test]
    public void Read_RestoresLogicalProcessorPercents()
    {
        var sample = Valid(1, []) with { LogicalProcessorPercents = new double?[] { 12.5, null, 87.5 } };
        var restored = RestartHistory.Read(SaveWith([sample]), Token, Later(10));

        Assert.That(restored!.Samples.Single().LogicalProcessorPercents, Is.EqualTo(sample.LogicalProcessorPercents));
    }

    [Test]
    public void Read_RestoresCombinedProcessIoFromCheckpoint()
    {
        var process = Process(7, 70, "app", 20) with
        {
            IoBytesPerSecond = 30,
            ReadIoBytesPerSecond = 10,
            WriteIoBytesPerSecond = 20
        };
        var restored = RestartHistory.Read(SaveWith([Valid(1, [process])]), Token, Later(10));

        var restoredProcess = restored!.Samples.Single().Processes.Single();
        Assert.Multiple(() =>
        {
            Assert.That(restoredProcess.IoBytesPerSecond, Is.EqualTo(30));
            Assert.That(restoredProcess.ReadIoBytesPerSecond, Is.Null);
            Assert.That(restoredProcess.WriteIoBytesPerSecond, Is.Null);
        });
    }

    [Test]
    public void Read_RejectsNegativePagingReadRate()
    {
        var sample = Valid(1, []) with { Resources = new ResourceSample { PagingReadsPerSecond = -1 } };

        Assert.That(RestartHistory.Read(SaveWith([sample]), Token, Later(10))!.Samples, Is.Empty,
            "A malformed paging rate must not surface as a reading.");
    }

    [TestCase(4)]
    [TestCase(5)]
    public void Fixture_ThermalFormatReadsPreviousAndCurrentVersions(int version)
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", $"restart-history-v{version}.bin"),
            path);
        var resources = RestartHistory.Read(path, Token, Later(10))!.Samples.Single().Resources;
        Assert.That(resources.CpuClockMhz, Is.EqualTo(4300));
        Assert.That(resources.PagingReadsPerSecond, Is.EqualTo(12.5));
        Assert.That(resources.NetworkProbe, Is.Null);
        if (version == 4)
        {
            Assert.That(resources.CpuTemperature, Is.Null);
            Assert.That(resources.CpuPerformanceLimitPercent, Is.Null);
            Assert.That(resources.GpuThermals, Is.Empty);
        }
        else
        {
            Assert.That(resources.CpuTemperature!.Celsius, Is.EqualTo(55));
            Assert.That(resources.CpuTemperature.SensorName, Is.EqualTo("CPU Package"));
            Assert.That(resources.CpuPerformanceLimitPercent, Is.EqualTo(62));
            Assert.That(resources.CpuPerformanceLimitFlags, Is.EqualTo(2));
        }
    }

    [Test]
    public void Fixture_FormatVersion6RetainsNetworkProbe()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v6.bin"), path);
        var samples = RestartHistory.Read(path, Token, Later(10))!.Samples;
        Assert.That(samples.Where(sample => sample.Resources.NetworkProbe is not null)
                .Select(sample => sample.Resources.NetworkProbe),
            Is.EqualTo(new[] { new NetworkProbeReading("router.example", NetworkProbeOutcome.Reply, 23) }));
    }

    [Test]
    public void ResourceOnlyProvenanceSurvivesNormalCheckpointsAndReadOnlyReadersLeaveTheFileIntact()
    {
        var samples = Samples(5);
        samples[1] = samples[1] with { ResourceOnly = true, Processes = [] };
        var path = Path.Combine(_directory, RestartHistory.NormalFileName);
        Assert.That(RestartHistory.SaveNormal(path, "test", samples, Fixed()), Is.True);
        var restored = RestartHistory.ReadNormal(path, Later(10), Anchor.AddSeconds(10), 600, consume: false);
        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored!.Value.Samples[1].ResourceOnly, Is.True);
            Assert.That(restored.Value.Samples[0].ResourceOnly, Is.False);
            Assert.That(File.Exists(path), Is.True);
        });
    }

    [Test]
    public void Fixture_FormatVersion7RetainsResourceOnlyProvenance()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v7.bin"), path);
        var restored = RestartHistory.Read(path, Token, Later(10));
        Assert.That(restored!.Samples[0].ResourceOnly, Is.True);
    }

    [Test]
    public void Fixture_FormatVersion8RetainsFrozenApps()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v8.bin"), path);
        var restored = RestartHistory.Read(path, Token, Later(10));
        Assert.That(Json(restored!.Samples.Skip(1)), Is.EqualTo(Json(Samples(75).Skip(1).Select(sample => sample with
        {
            Processes = [.. sample.Processes.Select(process => process with { GpuMemoryBytes = null })]
        }))));
        Assert.That(restored.Samples[1].Processes.Select(process => process.NotResponding), Is.All.True);
        Assert.That(restored.Samples[1].Processes.Select(process => process.GpuMemoryBytes), Is.All.Null);
    }

    [Test]
    public void Fixture_FormatVersion9RetainsProcessGpuMemory()
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        File.Copy(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "restart-history-v9.bin"), path);
        var restored = RestartHistory.Read(path, Token, Later(10));
        Assert.That(restored!.Samples[1].Processes.Select(process => process.GpuMemoryBytes),
            Is.All.EqualTo(3UL << 30));
        Assert.That(Json(restored.Samples.Skip(2)), Is.EqualTo(Json(Samples(75).Skip(2))));
    }

    // Regenerates the checked-in fixture. Run it only when deliberately introducing a new format version.
    [Test]
    [Explicit("Writes the format fixture into the source tree.")]
    public void Fixture_Write()
    {
        var ledger = new UsageLedger(Anchor);
        ledger.Add(Valid(1, [Process(7, 70, "app", 20, @"C:\app.exe"), Process(8, 80, "tool", 10)]));
        var path = Path.Combine(SourceDirectory(), "Fixtures", $"restart-history-v{RestartHistory.FormatVersion}.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var samples = Samples(75);
        samples[0] = samples[0] with
        {
            ResourceOnly = true,
            Processes = [],
            Resources = samples[0].Resources with
            {
                NetworkProbe = new("router.example", NetworkProbeOutcome.Reply, 23)
            }
        };
        samples[1] = samples[1] with
        {
            Processes = [.. samples[1].Processes.Select(process => process with { GpuMemoryBytes = 3UL << 30 })]
        };
        Assert.That(RestartHistory.Save(path, Token, "fixture", samples, ledger.Export(), Fixed()), Is.True);
    }

    private const string FixtureName = "restart-history-v1.bin";

    private string SaveWith(IReadOnlyList<MonitorSample> samples, UsageLedgerState? usage = null)
    {
        var path = Path.Combine(_directory, RestartHistory.FileName);
        Assert.That(RestartHistory.Save(path, Token, "test", samples, usage, Fixed()), Is.True);
        return path;
    }

    private static RestartClock Fixed()
    {
        return new RestartClock(() => SavedAt, () => SavedTickCount, Frequency);
    }

    private static RestartClock Later(double seconds, long savedAt = SavedAt)
    {
        return new RestartClock(() => savedAt + (long)(seconds * Frequency),
            () => SavedTickCount + (long)(seconds * 1000), Frequency);
    }

    private static RestartClock Stepping(double seconds)
    {
        var now = SavedAt;
        return new RestartClock(() =>
        {
            var current = now;
            now += (long)(seconds * Frequency);
            return current;
        }, () => SavedTickCount, Frequency);
    }

    private static List<(int Kind, int Payload)> Chunks(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        reader.ReadBytes(8);
        reader.ReadString();
        reader.ReadString();
        reader.ReadBytes(24);
        var chunks = new List<(int, int)>();
        while (reader.BaseStream.Position < bytes.Length - 12)
        {
            var kind = reader.ReadByte();
            var length = reader.ReadInt32();
            reader.ReadUInt32();
            chunks.Add((kind, (int)reader.BaseStream.Position));
            reader.BaseStream.Position += length;
        }

        return chunks;
    }

    private static string Json(IEnumerable<MonitorSample> samples)
    {
        return JsonSerializer.Serialize(samples.ToArray());
    }

    // Every sample sets every property to a value that differs between samples; every 7th is a gap with nulls.
    private static MonitorSample[] Samples(int count)
    {
        return [.. Enumerable.Range(0, count).Select(i => i % 7 == 3 ? Gap(i) : Rich(i))];
    }

    private static MonitorSample[] OldSamples(int count)
    {
        return [.. Enumerable.Range(0, count).Select(i => i % 7 == 3 ? Gap(i) : OldRich(i))];
    }

    private static MonitorSample OldRich(int i)
    {
        var resources = new ResourceSample();
        var n = 0;
        foreach (var property in SettablePersistedResources().Where(property => property.Name is not
                     (nameof(ResourceSample.PagingReadsPerSecond) or nameof(ResourceSample.StandbyBytes) or
                     nameof(ResourceSample.ModifiedBytes) or nameof(ResourceSample.FreeBytes) or
                     nameof(ResourceSample.CompressionStoreBytes) or nameof(ResourceSample.GpuGraphicsClockMhz))))
            property.SetValue(resources, Value(property, i, ++n));
        ProcessUsage[] processes =
        [
            .. Enumerable.Range(0, 3).Select(p =>
            {
                var process = new ProcessUsage(p + 1, p + 10, "", 0);
                var m = 0;
                foreach (var property in Settable(typeof(ProcessUsage))
                             .Where(property => property.Name is not
                                 (nameof(ProcessUsage.NotResponding) or nameof(ProcessUsage.GpuMemoryBytes))))
                    property.SetValue(process, Value(property, i * 10 + p, ++m));
                return process;
            })
        ];
        return new MonitorSample(Anchor.AddSeconds(i), 12.5 + i, processes, i, false, Frequency * (100 + i))
        {
            Resources = resources,
            CompactedProcesses = 40 + i,
            IntervalSeconds = 1 + i / 1000d,
            IntervalCpuTicks = 120_000_000 + i
        };
    }

    private static MonitorSample Gap(int i)
    {
        return new MonitorSample(Anchor.AddSeconds(i), null, [], i, true, Frequency * (100 + i));
    }

    private static MonitorSample Rich(int i)
    {
        var resources = new ResourceSample();
        var n = 0;
        foreach (var property in SettablePersistedResources())
            property.SetValue(resources, Value(property, i, ++n));
        ProcessUsage[] processes =
        [
            .. Enumerable.Range(0, 3).Select(p =>
            {
                var process = new ProcessUsage(p + 1, p + 10, "", 0);
                var m = 0;
                // Numbered last so fixtures written before format 9 keep their values.
                foreach (var property in Settable(typeof(ProcessUsage))
                             .OrderBy(property => property.Name == nameof(ProcessUsage.GpuMemoryBytes)))
                    property.SetValue(process, Value(property, i * 10 + p, ++m));
                return process;
            })
        ];
        return new MonitorSample(Anchor.AddSeconds(i), 12.5 + i, processes, i, false, Frequency * (100 + i))
        {
            Resources = resources,
            CompactedProcesses = 40 + i,
            IntervalSeconds = 1 + i / 1000d,
            IntervalCpuTicks = 120_000_000 + i
        };
    }

    private static object Value(PropertyInfo property, int i, int n)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return type == typeof(string) ? $"{property.Name}-{i % 4}"
            : type == typeof(double) ? i + n / 8d
            : type == typeof(ulong) ? (ulong)(i * 1000 + n)
            : type == typeof(long) ? (long)(i * 1000 + n)
            : type == typeof(uint) ? (uint)(i * 1000 + n)
            : type == typeof(int) ? i * 1000 + n
            : type == typeof(bool) ? property.PropertyType == typeof(bool) || (i + n) % 2 == 0
            : type == typeof(IReadOnlyList<int>) ? new[] { i, n, i + n }
            : throw new NotSupportedException(property.Name);
    }

    private static IEnumerable<PropertyInfo> Settable(Type type)
    {
        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            // Binary checkpoints retain combined I/O. Portable metadata is rejected by Save
            // and covered by PortableIdentityTests.
            .Where(property => property.SetMethod is not null && property.Name is not
                (nameof(ProcessUsage.LifetimeDomain) or nameof(ProcessUsage.StartedAtUtc)
                or nameof(ProcessUsage.CpuAvailable) or nameof(ProcessUsage.ReadIoBytesPerSecond)
                or nameof(ProcessUsage.WriteIoBytesPerSecond)));
    }

    private static IEnumerable<PropertyInfo> SettablePersistedResources()
    {
        // These sensor fields and the GPU device instance ID are outside the restart-history format.
        return Settable(typeof(ResourceSample)).Where(property => property.Name is not
            (nameof(ResourceSample.CpuPerformanceLimitPercent) or nameof(ResourceSample.CpuPerformanceLimitFlags)
            or nameof(ResourceSample.ThermalZones) or nameof(ResourceSample.GpuThermals)
            or nameof(ResourceSample.CpuTemperature) or nameof(ResourceSample.DiskTemperature) or nameof(ResourceSample.SecondaryDiskTemperature)
            or nameof(ResourceSample.HardwareFans) or nameof(ResourceSample.DiskTemperatureCelsius)
            or nameof(ResourceSample.SecondaryDiskTemperatureCelsius) or nameof(ResourceSample.GpuDeviceInstanceId)
            or nameof(ResourceSample.NetworkProbe)));
    }

    private static object? Default(Type type)
    {
        return type == typeof(string)
            ? ""
            : type.IsValueType && Nullable.GetUnderlyingType(type) is null
                ? Activator.CreateInstance(type)
                : null;
    }

    private static ProcessUsage Process(int id, long creation, string name, double cpu, string path = "")
    {
        return new ProcessUsage(id, creation, name, cpu) { ImagePath = path };
    }

    private static MonitorSample Valid(int second, IReadOnlyList<ProcessUsage> processes)
    {
        return new MonitorSample(Anchor.AddSeconds(second), 50, processes, 0, false, Stopwatch.Frequency * second)
        {
            IntervalSeconds = 1,
            IntervalCpuTicks = 1_000
        };
    }

    private static string SourceDirectory([CallerFilePath] string file = "")
    {
        return Path.GetDirectoryName(file)!;
    }
}
