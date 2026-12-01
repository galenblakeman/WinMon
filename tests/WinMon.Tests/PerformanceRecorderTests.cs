using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

[TestFixture]
public sealed class PerformanceRecorderTests
{
    private string _folder = null!;

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("WinMon.PerformanceRecorderTests.").FullName;

    [TearDown]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task RecordingWritesVersionedLinesAndRejectsStaleGenerations()
    {
        var recorder = CreateRecorder();
        Assert.That(recorder.GetStatus().State, Is.EqualTo(PerformanceRecordingState.Idle));
        Assert.That(await recorder.StartAsync(), Is.True);
        var previous = recorder.ActiveGeneration;
        WriteDashboard(recorder, 1, previous);
        Assert.That(await recorder.StopAsync(PerformanceStopReason.User), Is.True);
        Assert.That(await recorder.StartAsync(), Is.True);
        WriteDashboard(recorder, 2, previous);
        WriteDashboard(recorder, 3, recorder.ActiveGeneration);
        Assert.That(await recorder.StopAsync(PerformanceStopReason.User), Is.True);

        var lines = ReadRecording();
        Assert.Multiple(() =>
        {
            Assert.That(lines.Select(line => line.GetProperty("kind").GetString()),
                Is.EqualTo(new[] { "header", "dashboard", "footer" }));
            Assert.That(lines[0].GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(lines[0].GetProperty("sampleIntervalMs").GetDouble(), Is.EqualTo(1000));
            Assert.That(lines[1].GetProperty("drainId").GetInt64(), Is.EqualTo(3));
            Assert.That(lines[2].GetProperty("reason").GetString(), Is.EqualTo(nameof(PerformanceStopReason.User)));
        });
    }

    [Test]
    public async Task RecordingKeepsCollectorOutcomesAndBothLossCountersDistinct()
    {
        var recorder = CreateRecorder();
        Assert.That(await recorder.StartAsync(), Is.True);
        var generation = recorder.ActiveGeneration;
        var stamp = Stopwatch.GetTimestamp();
        var collector = new CollectorPerformanceObservation(
            ServiceEnumerationTicks: 0, ServiceEnumerationOutcome: CollectorStageOutcome.Available,
            CpuTicks: Stopwatch.Frequency / 100, CpuOutcome: CollectorStageOutcome.Unavailable,
            ResourceTicks: 0, ResourceOutcome: CollectorStageOutcome.NotMeasured,
            ConnectionsTicks: 0, ConnectionsOutcome: CollectorStageOutcome.NotMeasured,
            ServiceTreeTicks: 0, ServiceTreeOutcome: CollectorStageOutcome.NotMeasured);
        recorder.Record(new SamplePerformanceObservation(generation, stamp, AttemptId: 3, DueTimestamp: stamp,
            StartedAt: stamp, PreviousStartedAt: 0, CapturedAt: stamp, CompactedAt: 0, collector,
            ProcessCount: 0, EndpointCount: 0, SamplingError.CpuUnavailable, ScheduleReset: true));
        recorder.Record(new DrainPerformanceObservation(generation, stamp, DrainId: 5, PostedAt: stamp,
            StartedAt: stamp, CompletedAt: stamp, FirstAttemptId: 3, LastAttemptId: 3, OldestQueuedAt: stamp,
            FrameCount: 1, AttributedFrameCount: 1, UnattributedFrameCount: 0, PendingCount: 2, EvictedFrames: 4,
            SyntheticGaps: 1, HistoryTicks: 0, SubscriberTicks: Stopwatch.Frequency / 100));
        Assert.That(await recorder.StopAsync(PerformanceStopReason.User), Is.True);

        var records = ReadRecording();
        var sample = records[1];
        var drain = records[2];
        Assert.Multiple(() =>
        {
            Assert.That(sample.GetProperty("outcome").GetString(), Is.EqualTo("CpuUnavailable"));
            Assert.That(sample.GetProperty("serviceEnumeration").GetProperty("durationMs").GetDouble(), Is.Zero);
            Assert.That(sample.GetProperty("cpuProcess").GetProperty("outcome").GetString(), Is.EqualTo("Unavailable"));
            Assert.That(sample.GetProperty("systemResources").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(sample.GetProperty("compactionMs").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(drain.GetProperty("evictedFrames").GetInt32(), Is.EqualTo(4));
            Assert.That(drain.GetProperty("droppedRecords").GetInt64(), Is.Zero);
            Assert.That(drain.GetProperty("subscriberMs").GetDouble(), Is.EqualTo(10).Within(0.01));
        });
    }

    [Test]
    public async Task DeadlineFinalizesWithoutIncomingMeasurements()
    {
        var recorder = new PerformanceRecorder(TimeSpan.FromSeconds(1), () => _folder,
            duration: TimeSpan.FromMilliseconds(100));
        Assert.That(await recorder.StartAsync(), Is.True);
        await WaitForState(recorder, PerformanceRecordingState.Complete);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.ActiveGeneration, Is.Zero);
            Assert.That(ReadRecording()[^1].GetProperty("reason").GetString(),
                Is.EqualTo(nameof(PerformanceStopReason.Deadline)));
        });
    }

    [Test]
    public async Task FileLimitReservesFooterAndRetentionPreservesUnrelatedFiles()
    {
        const int fileLimit = 800;
        var recorder = new PerformanceRecorder(TimeSpan.FromSeconds(1), () => _folder, fileLimit: fileLimit);
        var unrelated = Path.Combine(_folder, "performance-other.jsonl");
        File.WriteAllText(unrelated, "unrelated");
        for (var session = 0; session < 5; session++)
        {
            Assert.That(await recorder.StartAsync(), Is.True);
            WriteDashboard(recorder, session, recorder.ActiveGeneration);
            await WaitForState(recorder, PerformanceRecordingState.Complete);
        }

        var recordings = Recordings();
        Assert.Multiple(() =>
        {
            Assert.That(recordings, Has.Length.EqualTo(4));
            Assert.That(recordings.Select(path => new FileInfo(path).Length), Is.All.LessThanOrEqualTo(fileLimit));
            Assert.That(File.ReadAllText(unrelated), Is.EqualTo("unrelated"));
            var footer = ReadRecording()[^1];
            Assert.That(footer.GetProperty("reason").GetString(), Is.EqualTo(nameof(PerformanceStopReason.FileLimit)));
            Assert.That(footer.GetProperty("recordsOmittedAtLimit").GetInt64(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task StalledWriterDropsRecordsAndKeepsLeaseUntilItFinishes()
    {
        using var release = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new PerformanceRecorder(TimeSpan.FromSeconds(1), () => _folder, queueLimit: 2,
            openFile: path => new ControlledFile(path, () =>
            {
                blocked.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Writer fixture timed out.");
            }),
            finalizationBudget: TimeSpan.FromMilliseconds(750));

        Assert.That(await recorder.StartAsync(), Is.True);
        try
        {
            var generation = recorder.ActiveGeneration;
            WriteDashboard(recorder, 1, generation);
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            WriteDashboard(recorder, 2, generation);
            WriteDashboard(recorder, 3, generation);
            WriteDashboard(recorder, 4, generation);

            Assert.That(recorder.GetStatus().DroppedRecords, Is.EqualTo(1));
            Assert.That(await recorder.StopAsync(PerformanceStopReason.User), Is.False);
            Assert.That(recorder.ActiveGeneration, Is.Zero);
            Assert.That(recorder.GetStatus().State, Is.EqualTo(PerformanceRecordingState.Stopping));
            Assert.That(await recorder.StartAsync(), Is.False);
            var otherRecorder = CreateRecorder();
            Assert.That(await otherRecorder.StartAsync(), Is.False);
        }
        finally
        {
            release.Set();
            await WaitForState(recorder, PerformanceRecordingState.Incomplete);
        }

        var footer = ReadRecording()[^1];
        Assert.Multiple(() =>
        {
            Assert.That(footer.GetProperty("reason").GetString(),
                Is.EqualTo(nameof(PerformanceStopReason.FinalizationTimeout)));
            Assert.That(footer.GetProperty("droppedRecords").GetInt64(), Is.EqualTo(1));
            Assert.That(footer.GetProperty("recordsWritten").GetInt64(), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task WriteFailureLeavesReadableHeaderAndReleasesLease()
    {
        var recorder = new PerformanceRecorder(TimeSpan.FromSeconds(1), () => _folder,
            openFile: path => new ControlledFile(path, () => throw new IOException("Fixture write failed.")));
        Assert.That(await recorder.StartAsync(), Is.True);
        WriteDashboard(recorder, 1, recorder.ActiveGeneration);
        await WaitForState(recorder, PerformanceRecordingState.Incomplete);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.ActiveGeneration, Is.Zero);
            Assert.That(recorder.GetStatus().Reason, Is.EqualTo(PerformanceStopReason.WriteFailure));
            Assert.That(ReadRecording().Select(line => line.GetProperty("kind").GetString()),
                Is.EqualTo(new[] { "header" }));
        });

        var replacement = CreateRecorder();
        Assert.That(await replacement.StartAsync(), Is.True);
        Assert.That(await replacement.StopAsync(PerformanceStopReason.Exit), Is.True);
        Assert.That(await replacement.StartAsync(), Is.False);
    }

    private PerformanceRecorder CreateRecorder() => new(TimeSpan.FromSeconds(1), () => _folder);

    private static void WriteDashboard(PerformanceRecorder recorder, long drain, long generation)
    {
        var stamp = Stopwatch.GetTimestamp();
        recorder.Record(new DashboardPerformanceObservation(generation, stamp, drain, stamp - 1, stamp,
            IsVisible: true, ChartType: 1, ActivityTab: 0));
    }

    private string[] Recordings() => Directory.GetFiles(_folder, "performance-*-*.jsonl")
        .OrderBy(path => path, StringComparer.Ordinal).ToArray();

    private JsonElement[] ReadRecording() => File.ReadLines(Recordings()[^1]).Select(line =>
    {
        using var document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }).ToArray();

    private static async Task WaitForState(PerformanceRecorder recorder, PerformanceRecordingState state)
    {
        var started = Stopwatch.GetTimestamp();
        while (recorder.GetStatus().State != state && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
            await Task.Delay(10);
        Assert.That(recorder.GetStatus().State, Is.EqualTo(state));
    }

    private sealed class ControlledFile(string path, Action beforeSecondWrite)
        : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)
    {
        private int _writes;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (++_writes == 2) beforeSecondWrite();
            base.Write(buffer);
        }
    }
}
