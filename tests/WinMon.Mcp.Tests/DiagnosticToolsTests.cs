using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class DiagnosticToolsTests
{
    private sealed class Source(CapturedFrame frame) : IFrameSource
    {
        internal readonly CapturedFrame Frame = frame;

        public CapturedFrame Capture(SamplingOptions options)
        {
            return Frame;
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    private static ProcessUsage Process(int pid, long token, string name, double cpu)
    {
        return new ProcessUsage(pid, token, name, cpu, 200, 300)
            { ImagePath = "C:\\private\\secret.exe", PrivateBytes = 100 };
    }

    private static CapturedFrame Frame(params ProcessUsage[] processes)
    {
        return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 20, processes, 1)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample { UsedMemoryBytes = 100, TotalMemoryBytes = 200 }
        })
        {
            Connections = new NetworkConnectionsFrame(
                [
                    new NetworkConnection(10, 9007199254740993, TransportProtocol.Tcp,
                        new IPEndPoint(IPAddress.Parse("10.1.2.3"), 1234),
                        new IPEndPoint(IPAddress.Parse("192.168.1.2"), 443))
                ],
                NetworkAddressFamilyStatus.Success, new NetworkAddressFamilyStatus(false, 5))
        };
    }

    private static JsonElement Json(CallToolResult result)
    {
        return result.StructuredContent!.Value;
    }

    [Test]
    public async Task PortOwnerDisclosesOnlyRequestedPortAndConfirmsLifetime()
    {
        await using var owner = new SamplingOwner(() => new Source(Frame(Process(10, 9007199254740993, "owner", 1))),
            TimeProvider.System, TimeSpan.FromMilliseconds(5));
        var result = Json(await new DiagnosticTools(owner.Runtime).GetPortOwner(1234));
        Assert.Multiple(() =>
        {
            Assert.That(result.GetProperty("data").GetProperty("owners")[0].GetProperty("name").GetString(), Is.EqualTo("owner"));
            Assert.That(result.GetRawText(), Does.Not.Contain("10.1.2.3").And.Not.Contain("192.168.1.2"));
            Assert.That(result.GetProperty("data").GetProperty("partiallyAvailable").GetBoolean(), Is.True);
        });
    }

    [Test]
    public async Task SignatureRejectsReusedPidAndReadsOnlyConfirmedLifetime()
    {
        await using var owner = new SamplingOwner(() => new Source(Frame(Process(10, 2, "owner", 1))),
            TimeProvider.System, TimeSpan.FromMilliseconds(5));
        var reads = 0;
        var tools = new DiagnosticTools(owner.Runtime, readProcessSignature: (_, token) =>
        {
            reads++;
            Assert.That(token, Is.EqualTo(2));
            return new(ProcessSignatureStatus.Verified, "Publisher");
        });
        Assert.That(Json(await tools.GetProcessSignature(10, "1", "WindowsFileTime")).GetProperty("status").GetString(),
            Is.EqualTo("identityMismatch"));
        Assert.That(reads, Is.Zero);
        var result = Json(await tools.GetProcessSignature(10, "2", "WindowsFileTime"));
        Assert.That(result.GetProperty("data").GetProperty("signer").GetString(), Is.EqualTo("Publisher"));
        Assert.That(reads, Is.EqualTo(1));
    }

    [Test]
    public async Task ConnectionProjectionRetainsUnixDomainAndMatchesFullLifetime()
    {
        var unix = Process(42, 100, "unix-owner", 1) with
        {
            LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds
        };
        var frame = Frame(unix) with
        {
            Connections = new NetworkConnectionsFrame(
                [new NetworkConnection(42, 100, TransportProtocol.Udp,
                    new IPEndPoint(IPAddress.Loopback, 5050))
                    { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds }],
                NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success)
        };
        await using var owner = new SamplingOwner(() => new Source(frame), TimeProvider.System,
            TimeSpan.FromMilliseconds(5));

        var result = Json(await new DiagnosticTools(owner.Runtime).GetNetworkConnections(42, "100", "UnixMicroseconds"));
        var connection = result.GetProperty("data").GetProperty("connections")[0];
        Assert.Multiple(() =>
        {
            Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(connection.GetProperty("identity").GetProperty("domain").GetString(),
                Is.EqualTo("UnixMicroseconds"));
            Assert.That(connection.GetProperty("name").GetString(), Is.EqualTo("unix-owner"));
        });
    }

    private static HardwareInventorySnapshot Hardware(bool identifiers = true)
    {
        return new HardwareInventorySnapshot(1, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, "ok", identifiers, false,
            new("ok", false, [], new HardwareCpu([], null, 1, [])),
            new("ok", false, [], new HardwareMotherboards([new("Example", "Board", null, "serial-secret")])),
            new("ok", false, [], new HardwareMemory(null, null, 0, null, [])),
            new("ok", false, [], new HardwareGraphics([])), new("ok", false, [], new HardwareDisks([])),
            new("ok", false, [], new HardwareVolumes([new("C:\\", "volume-secret", "NTFS", null, null, false, false)])),
            new("ok", false, [],
                new HardwareNetwork([new("adapter-secret", "Adapter", null, null, null, 1, false, null)])));
    }

    [Test]
    public async Task HardwareIsIndependentFromSamplingAndOmitsIdentifiersUnlessRequested()
    {
        await using var owner =
            new SamplingOwner(() => new Source(Frame()), TimeProvider.System, TimeSpan.FromHours(1));
        var tools = new DiagnosticTools(owner.Runtime, (_, _) => Hardware(), approveSensitive: _ => true);

        var privateResult = Json(await tools.GetHardwareInfo());
        var publicResult = Json(await tools.GetHardwareInfo(true));

        Assert.Multiple(() =>
        {
            Assert.That(privateResult.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(privateResult.GetRawText(), Does.Not.Contain("secret"));
            Assert.That(publicResult.GetRawText(),
                Does.Contain("serial-secret").And.Contain("volume-secret").And.Contain("adapter-secret"));
        });
    }

    [Test]
    public async Task HardwareRejectsConcurrentCollection()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var owner =
            new SamplingOwner(() => new Source(Frame()), TimeProvider.System, TimeSpan.FromHours(1));
        var tools = new DiagnosticTools(owner.Runtime, (_, token) =>
        {
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return Hardware();
        }) { SlotWait = TimeSpan.Zero };
        var first = tools.GetHardwareInfo();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await tools.GetHardwareInfo();
        release.SetResult();
        await first;

        Assert.That(second.IsError, Is.True);
        Assert.That(Json(second).GetProperty("status").GetString(), Is.EqualTo("busy"));
        Assert.That(Json(second).GetProperty("retryAfterSeconds").GetInt32(), Is.EqualTo(5));
    }

    [Test]
    public async Task HardwareCancellationKeepsTheCollectionSlotUntilWorkerExits()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var owner =
            new SamplingOwner(() => new Source(Frame()), TimeProvider.System, TimeSpan.FromHours(1));
        var tools = new DiagnosticTools(owner.Runtime, (_, token) =>
        {
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return Hardware();
        }) { SlotWait = TimeSpan.Zero };
        using var cancellation = new CancellationTokenSource();
        var first = tools.GetHardwareInfo(cancellationToken: cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        Assert.ThrowsAsync<TaskCanceledException>(async () => await first);
        Assert.That(Json(await tools.GetHardwareInfo()).GetProperty("status").GetString(), Is.EqualTo("busy"));
        release.SetResult();
        await Task.Delay(50);
        Assert.That((await tools.GetHardwareInfo()).IsError, Is.Not.True);
    }

    [Test]
    public async Task HardwareExceptionsAreNotForwarded()
    {
        await using var owner =
            new SamplingOwner(() => new Source(Frame()), TimeProvider.System, TimeSpan.FromHours(1));
        var tools = new DiagnosticTools(owner.Runtime,
            (_, _) => throw new InvalidOperationException("private provider exception"));
        var response = await tools.GetHardwareInfo();
        Assert.That(Json(response).GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        Assert.That(Json(response).GetRawText(), Does.Not.Contain("private provider exception"));
    }

    [Test]
    public void HardwareResponseBoundsUnicodeAndNestedLists()
    {
        var name = new string('界', 512);
        var disks = Enumerable.Range(0, 256).Select(i => new HardwareDisk((ulong)i, name, name, null, null, null,
            null, Enumerable.Repeat("Z:", 256).ToArray())).ToArray();
        var snapshot = Hardware() with { Disks = new("ok", false, [], new HardwareDisks(disks)) };
        var result = Responses.HardwareResult(HardwareResponse.From(snapshot, false));
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(result, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(Json(result).GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(Json(result).GetRawText(), Does.Not.Contain("serial-secret"));
        });
    }

    [Test]
    public void HardwareResponseBoundsCpuNamesEvenWithoutDeviceRows()
    {
        var snapshot = Hardware() with
        {
            Cpu = new("ok", false, [],
                new HardwareCpu(Enumerable.Repeat(new string('界', 513), 256).ToArray(), null, null, []))
        };
        var result = Responses.HardwareResult(HardwareResponse.From(snapshot, false));
        var data = Json(result).GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(result, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(data.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("status").GetString(), Is.EqualTo("partial"));
            Assert.That(data.GetProperty("cpu").GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("cpu").GetProperty("status").GetString(), Is.EqualTo("partial"));
            Assert.That(data.GetProperty("cpu").GetProperty("data").GetProperty("names").GetArrayLength(),
                Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task ListsFilteredSortedBoundedProcessesAndPreservesOpaqueIdentityWithoutSecrets()
    {
        var source = new Source(Frame(Process(10, 9007199254740993, "alpha", 15),
            Process(20, 2, "beta", 30), Process(30, 3, "alphabet", 25)));
        await using var owner = new SamplingOwner(() => source, TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        var response = Json(await tools.ListProcesses(filter: "alpha", limit: 1));
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(response.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(response.GetProperty("data")[0].GetProperty("name").GetString(), Is.EqualTo("alphabet"));
            Assert.That(response.GetRawText(), Does.Not.Contain("secret.exe"));
        });
        var detail = Json(await tools.GetProcessDetails(10));
        Assert.That(detail.GetProperty("data").GetProperty("identity").GetProperty("startToken").GetString(),
            Is.EqualTo("9007199254740993"));
        Assert.That(Json(await tools.ListProcesses(filter: "absent")).GetProperty("data").GetArrayLength(), Is.Zero);
    }

    [Test]
    public async Task DetailsAndConnectionsRejectReusedPidAndMissingLifetimes()
    {
        await using var owner = new SamplingOwner(() => new Source(Frame(Process(10, 2, "new", 1))),
            TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        Assert.That(Json(await tools.GetProcessDetails(10, "1", "WindowsFileTime")).GetProperty("status").GetString(),
            Is.EqualTo("identityMismatch"));
        Assert.That(
            Json(await tools.GetNetworkConnections(10, "1", "WindowsFileTime")).GetProperty("status").GetString(),
            Is.EqualTo("identityMismatch"));
        Assert.That(Json(await tools.GetProcessDetails(99)).GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
        Assert.That(
            Json(await tools.SamplePerformance(pid: 10, expectedStartToken: "1", expectedDomain: "WindowsFileTime"))
                .GetProperty("status").GetString(), Is.EqualTo("identityMismatch"));
    }

    [Test]
    public async Task ConnectionsRequireEndpointOptInAndPreservePartialFamilyFailure()
    {
        await using var owner = new SamplingOwner(() => new Source(Frame(Process(10, 9007199254740993, "alpha", 1))),
            TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime, approveSensitive: _ => true);
        var safe = Json(await tools.GetNetworkConnections());
        Assert.Multiple(() =>
        {
            Assert.That(safe.GetRawText(), Does.Not.Contain("10.1.2.3").And.Not.Contain("192.168.1.2"));
            Assert.That(safe.GetProperty("data").GetProperty("partiallyAvailable").GetBoolean(), Is.True);
        });
        var disclosed = Json(await tools.GetNetworkConnections(includeEndpoints: true));
        Assert.That(disclosed.GetRawText(), Does.Contain("10.1.2.3").And.Contain("192.168.1.2"));
    }

    [Test]
    public async Task PidOnlyConnectionQueryExcludesEndpointsFromOlderLifetimes()
    {
        await using var owner = new SamplingOwner(() => new Source(Frame(Process(10, 2, "new", 1))),
            TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        var response = Json(await tools.GetNetworkConnections(10));
        Assert.That(response.GetProperty("data").GetProperty("connections").GetArrayLength(), Is.Zero);
        var unfiltered = Json(await tools.GetNetworkConnections());
        var old = unfiltered.GetProperty("data").GetProperty("connections")[0];
        Assert.That(old.GetProperty("name").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public void AvailabilityPreservesNullProcessCpuAndMissingSystemMetrics()
    {
        var process = ProcessMetrics.From(Process(1, 2, "unreadable", 0) with { CpuAvailable = false });
        Assert.Multiple(() =>
        {
            Assert.That(process.CpuPercent, Is.Null);
            Assert.That(process.MetricAvailability["cpuPercent"], Is.False);
            Assert.That(process.MetricAvailability["workingSetBytes"], Is.True);
            Assert.That(SystemMetrics.From(Frame().Full).MetricAvailability["gpuPercent"], Is.False);
        });
    }

    [Test]
    public async Task SlowCaptureDoesNotMakeAnOldObservationCurrent()
    {
        var frame = Frame() with
        {
            Full = Frame().Full with
            {
                MonotonicTimestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 3
            }
        };
        await using var owner =
            new SamplingOwner(() => new Source(frame), TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        var json = Json(await new DiagnosticTools(owner.Runtime).GetSystemSnapshot(default));
        Assert.Multiple(() =>
        {
            Assert.That(json.GetProperty("freshness").GetString(), Is.EqualTo("stale"));
            Assert.That(json.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
            Assert.That(json.GetProperty("data").ValueKind, Is.EqualTo(JsonValueKind.Null));
        });
    }

    [Test]
    public async Task SamplingUsesSharedOneSecondFramesAndStopsAtThePinnedLifetime()
    {
        var clock = new AdvancingClock();
        var captures = 0;
        var source = new TimedSource(() =>
        {
            clock.Advance();
            var count = Interlocked.Increment(ref captures);
            return Frame(Process(10, count < 6 ? 1 : 2, "example", 10)) with
            {
                Full = Frame(Process(10, count < 6 ? 1 : 2, "example", 10)).Full with { Timestamp = clock.GetUtcNow() }
            };
        });
        await using var owner = new SamplingOwner(() => source, clock, TimeSpan.FromMilliseconds(20));
        await owner.StartAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        var response = Json(await tools.SamplePerformance(10, 10, 10).WaitAsync(TimeSpan.FromSeconds(3)));
        var data = response.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("notObserved"));
            Assert.That(data.GetProperty("identity").GetProperty("startToken").GetString(), Is.EqualTo("1"));
            Assert.That(data.GetProperty("actualDurationSeconds").GetDouble(), Is.LessThan(10));
            Assert.That(data.GetProperty("metrics").GetProperty("processCpuPercent").GetProperty("average").GetDouble(),
                Is.EqualTo(10));
            Assert.That(data.GetProperty("trend").GetArrayLength(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SamplingCompletesTenSecondBucketWithOneSecondCadence()
    {
        var clock = new AdvancingClock();
        var source = new TimedSource(() =>
        {
            clock.Advance();
            return Frame() with { Full = Frame().Full with { Timestamp = clock.GetUtcNow() } };
        });
        await using var owner = new SamplingOwner(() => source, clock, TimeSpan.FromMilliseconds(10));
        await owner.StartAsync(default);
        var response =
            Json(await new DiagnosticTools(owner.Runtime).SamplePerformance(10, 10).WaitAsync(TimeSpan.FromSeconds(3)));
        var data = response.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(data.GetProperty("trend").GetArrayLength(), Is.EqualTo(1));
            Assert.That(
                data.GetProperty("metrics").GetProperty("cpuPercent").GetProperty("validSampleCount").GetInt32(),
                Is.EqualTo(10));
            Assert.That(data.GetProperty("metrics").GetProperty("cpuPercent").GetProperty("coverage").GetDouble(),
                Is.EqualTo(1));
        });
    }

    [TestCase(false, TestName = "DelayedMcpConsumerKeepsRecordedSystemSamples")]
    [TestCase(true, TestName = "DelayedMcpConsumerRecognizesRecordedProcessExit")]
    public async Task SamplingUsesQueuedFramesWhenConsumerIsDelayed(bool processExits)
    {
        var clock = new AdvancingClock();
        using var releaseBurst = new ManualResetEventSlim();
        using var releaseConsumer = new ManualResetEventSlim();
        using var releaseLastCapture = new ManualResetEventSlim();
        var captures = 0;
        var source = new TimedSource(() =>
        {
            var count = Interlocked.Increment(ref captures);
            if (count == 3 && !releaseBurst.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Consumer did not start.");
            if (count == 13 && !releaseLastCapture.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Consumer did not finish.");
            clock.Advance();
            var frame = processExits && count >= 3 ? Frame() : Frame(Process(10, 1, "example", 10));
            return frame with { Full = frame.Full with { Timestamp = clock.GetUtcNow() } };
        });
        await using var owner = new SamplingOwner(() => source, clock, TimeSpan.FromMilliseconds(10));
        await using var request = await owner.Runtime.AcquireAsync(default);
        Assert.That(await owner.Runtime.CurrentAsync(default), Is.Not.Null);
        var scheduler = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 1);
        var sampling = await Task.Factory.StartNew(
            () => new DiagnosticTools(owner.Runtime).SamplePerformance(10, 10, processExits ? 10 : null),
            CancellationToken.None, TaskCreationOptions.None, scheduler.ExclusiveScheduler);
        var blocked = Task.Factory.StartNew(() =>
        {
            releaseBurst.Set();
            if (!releaseConsumer.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Consumer was not released.");
        }, CancellationToken.None, TaskCreationOptions.None, scheduler.ExclusiveScheduler);
        try
        {
            Assert.That(SpinWait.SpinUntil(() => owner.Runtime.ReadAfter(0).Length >= 12, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(owner.Runtime.IsFresh(owner.Runtime.ReadAfter(0).Single(frame => frame.Sequence == 3)), Is.False);
            releaseConsumer.Set();
            var response = Json(await sampling.WaitAsync(TimeSpan.FromSeconds(5)));
            var data = response.GetProperty("data");
            if (processExits)
            {
                Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("notObserved"));
                Assert.That(data.GetProperty("actualDurationSeconds").GetDouble(), Is.EqualTo(1));
                Assert.That(data.GetProperty("identity").GetProperty("startToken").GetString(), Is.EqualTo("1"));
            }
            else
            {
                var cpu = data.GetProperty("metrics").GetProperty("cpuPercent");
                Assert.That(response.GetProperty("status").GetString(), Is.EqualTo("ok"));
                Assert.That(cpu.GetProperty("validSampleCount").GetInt32(), Is.EqualTo(10));
                Assert.That(cpu.GetProperty("coverage").GetDouble(), Is.EqualTo(1));
            }
        }
        finally
        {
            releaseConsumer.Set();
            releaseLastCapture.Set();
            await blocked.WaitAsync(TimeSpan.FromSeconds(5));
            scheduler.Complete();
            await scheduler.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class AdvancingClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => 1000;

        public override long GetTimestamp()
        {
            return Interlocked.Read(ref _ticks);
        }

        public override DateTimeOffset GetUtcNow()
        {
            return DateTimeOffset.UnixEpoch.AddMilliseconds(GetTimestamp());
        }

        internal void Advance()
        {
            Interlocked.Add(ref _ticks, 1000);
        }
    }

    private sealed class TimedSource(Func<CapturedFrame> capture) : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options)
        {
            return capture();
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    [Test]
    public async Task RejectsInvalidLimitsFiltersSortsAndIdentityPairsBeforeCollection()
    {
        await using var owner =
            new SamplingOwner(() => throw new AssertionException("Must not collect"), TimeProvider.System);
        var tools = new DiagnosticTools(owner.Runtime);
        CallToolResult[] results =
        [
            await tools.ListProcesses(limit: 0), await tools.ListProcesses(limit: 201),
            await tools.ListProcesses("0"), await tools.ListProcesses("bad"),
            await tools.ListProcesses("Cpu,Memory"),
            await tools.ListProcesses(filter: new string('x', 257)),
            await tools.GetProcessDetails(-1), await tools.GetProcessDetails(1, "123"),
            await tools.GetProcessDetails(1, "001", "WindowsFileTime"),
            await tools.GetNetworkConnections(expectedStartToken: "1", expectedDomain: "WindowsFileTime"),
            await tools.SamplePerformance(61), await tools.SamplePerformance(3, 2)
        ];
        Assert.That(results.All(result => Json(result).GetProperty("status").GetString() == "invalidInput"), Is.True);
    }

    [Test]
    public async Task FourSamplingSlotsAreSharedAndCancellationReleasesThemWithoutStoppingSnapshots()
    {
        await using var owner =
            new SamplingOwner(() => new Source(Frame()), TimeProvider.System, TimeSpan.FromMilliseconds(5));
        await owner.StartAsync(default);
        await owner.Runtime.CurrentAsync(default);
        var tools = new DiagnosticTools(owner.Runtime);
        using var cancel = new CancellationTokenSource();
        var pending = Enumerable.Range(0, 4).Select(_ => tools.SamplePerformance(60, cancellationToken: cancel.Token))
            .ToArray();
        Assert.That(Json(await tools.SamplePerformance()).GetProperty("status").GetString(), Is.EqualTo("busy"));
        cancel.Cancel();
        foreach (var task in pending)
            Assert.That(async () => await task, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(Json(await tools.GetSystemSnapshot(default)).GetProperty("status").GetString(), Is.EqualTo("ok"));
        using var again = new CancellationTokenSource(30);
        Assert.That(async () => await tools.SamplePerformance(60, cancellationToken: again.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void BoundsCompleteWireResultIncludingDuplicatedTextAndUnicodeEscaping()
    {
        var entries = Enumerable.Range(1, 200)
            .Select(pid => ProcessMetrics.From(Process(pid, pid, new string('界', 512), 1))).ToArray();
        var response = new DiagnosticResponse(1, DateTimeOffset.UtcNow, "ok", "current", 1, false, 0, null, entries,
            ReturnedCount: entries.Length);
        var result = Responses.Result(response);
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(result, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(Json(result).GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(Json(result).GetProperty("returnedCount").GetInt32(), Is.GreaterThan(0).And.LessThan(200));
        });
    }

    [Test]
    public void BoundsTrendEntriesWhilePreservingSummaryAndRequiredMetadata()
    {
        var aggregate = new PerformanceAggregate(60, 1);
        for (var second = 1; second <= 60; second++)
            aggregate.Add(Frame().Full, null, second, true);
        var targets = new PerformanceTargets("C:", "adapter", "gpu", false);
        var data = new PerformanceResult(DateTimeOffset.UtcNow, 60, 60, 1, null, targets, targets, false,
            aggregate.Summary(), aggregate.Trend(60), [], "No process traffic");
        var result = Responses.Result(new DiagnosticResponse(1, DateTimeOffset.UtcNow, "ok", "current", 1,
            false, 0, null, data, ReturnedCount: 60));
        var json = Json(result);
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(result, Responses.Json).Length,
                Is.LessThanOrEqualTo(Responses.MaximumBytes));
            Assert.That(
                json.GetProperty("data").GetProperty("metrics").GetProperty("cpuPercent")
                    .GetProperty("validSampleCount").GetInt32(), Is.EqualTo(60));
            Assert.That(json.GetProperty("returnedCount").GetInt32(),
                Is.EqualTo(json.GetProperty("data").GetProperty("trend").GetArrayLength()));
            Assert.That(json.GetProperty("data").GetProperty("startingTargets").GetProperty("diskName").GetString(),
                Is.EqualTo("C:"));
        });
    }
}
