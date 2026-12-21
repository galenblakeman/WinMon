using System.Diagnostics;
using System.Collections.Concurrent;
using System.ComponentModel;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Tests;

[TestFixture]
public sealed class CpuTemperatureClientTests
{
    [Test]
    public async Task DefaultClientDoesNotConnectUntilEnabled()
    {
        await using var client = new CpuTemperatureClient();
        Assert.That(client.State, Is.EqualTo(SensorSetupBroker.Supported
            ? SensorMonitoringState.Disabled
            : SensorMonitoringState.StoreUnavailable));
        Assert.That(client.Reading, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GpuDiscoveryPublishesOnlyUniqueAdaptersAndThrottlesRepeatedSnapshots(bool fail)
    {
        var initial = Complete(Guid.NewGuid(), 1);
        initial = initial with
        {
            Sensors =
            [
                new(HardwareSensorKind.GpuTemperature, "fixture", "GPU", 43, initial.UpdatedAt)
                    { SensorId = "gpu/temperature" }
            ]
        };
        var discoveryCalls = 0;
        var connection = new FakeConnection(initial, initial with { Sequence = 2 });
        var delay = new ControlledDelay();
        await using var client = new CpuTemperatureClient(
            _ => Task.FromResult<ISensorTemperatureConnection>(connection),
            (_, _, _) => throw new AssertionException("The fixture must not launch setup."),
            () => false, delay: delay.WaitAsync, discoverGpuDevices: () =>
            {
                discoveryCalls++;
                if (fail) throw new IOException("Fixture GPU discovery failure");
                return
                [
                    new("primary", "Primary GPU", "adapter-a"),
                    new("duplicate-one", "Duplicate 1", "adapter-b"), new("duplicate-two", "Duplicate 2", "ADAPTER-B")
                ];
            });
        Assert.That((await client.RestoreAsync(true, CancellationToken.None)).Success, Is.True);
        Assert.That(client.GetGpuHardwareId("ADAPTER-A"), Is.EqualTo(fail ? null : "primary"));
        Assert.That(client.GetGpuHardwareId("adapter-b"), Is.Null);
        await delay.WaitForPendingAsync();
        delay.ReleaseNext();
        await connection.WaitForSnapshotsAsync(2).WaitAsync(TimeSpan.FromSeconds(5));
        await delay.WaitForPendingAsync();
        Assert.That(discoveryCalls, Is.EqualTo(1));
    }

    [TestCase(SensorServiceQuality.Complete, true)]
    [TestCase(SensorServiceQuality.Partial, true)]
    [TestCase(SensorServiceQuality.Failed, false)]
    public async Task SetupWaitsForACompletedPassBeforeCommit(SensorServiceQuality quality, bool succeeds)
    {
        var generation = Guid.NewGuid();
        var started = Complete(generation, 1) with { Quality = SensorServiceQuality.Starting, CpuTemperature = null };
        var ready = Complete(generation, 2);
        if (quality != SensorServiceQuality.Complete)
            ready = ready with { Quality = quality, CpuTemperature = null };
        var connection = new FakeConnection(started, ready);
        var committed = false;
        var installed = false;
        var delay = new ControlledDelay();
        await using var client = new CpuTemperatureClient(
            _ => installed
                ? Task.FromResult<ISensorTemperatureConnection>(connection)
                : throw new IOException("Service missing"),
            async (_, verify, token) =>
            {
                installed = true;
                await verify(token);
                committed = true;
            }, () => true, delay: delay.WaitAsync);

        var enable = client.ChangeAsync(true, CancellationToken.None);
        await delay.WaitForPendingAsync();
        Assert.That(committed, Is.False, "Starting cannot commit the transaction.");
        Assert.That(enable.IsCompleted, Is.False);
        delay.ReleaseNext();
        var result = await enable.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Multiple(() =>
        {
            Assert.That(committed, Is.EqualTo(succeeds));
            Assert.That(result.Success, Is.EqualTo(succeeds));
            Assert.That(connection.Disposed, Is.EqualTo(!succeeds));
        });
    }

    [Test]
    public async Task LatchedFailurePromptsRepairAndRepairReprovisionsTheService()
    {
        var generation = Guid.NewGuid();
        var failed = Complete(generation, 2) with { Quality = SensorServiceQuality.Failed, CpuTemperature = null };
        var latched = failed with { RestartRequired = true };
        var original = new FakeConnection(Complete(generation, 1), failed, latched);
        var blocked = new FakeConnection(latched);
        var repaired = new FakeConnection(Complete(Guid.NewGuid(), 1));
        var connections = new Queue<ISensorTemperatureConnection>([original, blocked, repaired]);
        var setups = 0;
        var delay = new ControlledDelay();
        await using var client = new CpuTemperatureClient(_ => Task.FromResult(connections.Dequeue()),
            async (_, verify, token) =>
            {
                await verify(token);
                setups++;
            }, () => true, delay: delay.WaitAsync);

        await client.RestoreAsync(true, CancellationToken.None);
        await delay.WaitForPendingAsync();
        delay.ReleaseNext();
        await WaitForAsync(() => client.State == SensorMonitoringState.Unavailable);
        await delay.WaitForPendingAsync();
        delay.ReleaseNext();
        await WaitForAsync(() => client.State == SensorMonitoringState.ServiceRestartRequired);
        Assert.That(client.Reading, Is.Null);

        var result = await client.ChangeAsync(true, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(setups, Is.EqualTo(1));
            Assert.That(blocked.Disposed, Is.True);
            Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(true, SensorMonitoringState.Active)));
        });
    }

    [TestCase(5, SensorMonitoringState.PawnIoSetupFailed)]
    [TestCase(3010, SensorMonitoringState.RestartRequired)]
    public async Task PawnIoSetupFailurePreventsEnableAndReportsTheOutcome(int exitCode, SensorMonitoringState expected)
    {
        await using var client = new CpuTemperatureClient(_ => throw new IOException("Service missing"),
            (_, _, _) => throw new NetworkSetupFailedException("pawnio", exitCode), () => true);

        var result = await client.ChangeAsync(true, CancellationToken.None);

        Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(false, expected)));
        Assert.That(client.Reading, Is.Null);
    }

    [TestCase("success")]
    [TestCase("cancelled")]
    [TestCase("failed")]
    [NUnit.Framework.Category("Integration")]
    public async Task InstallerEnablesSensorsOnlyAfterSuccessfulSetup(string outcome)
    {
        var folder = Path.Combine(Path.GetTempPath(), "WinMon.SensorInstaller." + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PreferenceStore(Path.Combine(folder, "settings.json"));
            await store.SaveAsync(new MonitorPreferences
                { TopProcessCount = 20, ProcessNetworkMonitoringEnabled = true });
            var installed = false;
            var setupCalls = 0;
            var connection = new FakeConnection(Complete(Guid.NewGuid(), 1));
            await using var client = new CpuTemperatureClient(_ => installed
                    ? Task.FromResult<ISensorTemperatureConnection>(connection)
                    : throw new IOException("Service not installed"),
                async (operation, verify, token) =>
                {
                    setupCalls++;
                    Assert.That(operation, Is.EqualTo("install"));
                    Assert.That((await store.LoadAsync()).CpuTemperatureMonitoringEnabled, Is.False);
                    if (outcome == "cancelled") throw new Win32Exception(1223);
                    if (outcome == "failed") throw new IOException("Setup failed");
                    installed = true;
                    await verify(token);
                }, () => true, delay: (_, token) => Task.Delay(Timeout.Infinite, token));
            var result = await App.InstallSensorServiceAsync(client, store);
            var saved = await store.LoadAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(outcome == "success" ? 0 : 1));
                Assert.That(saved.CpuTemperatureMonitoringEnabled, Is.EqualTo(outcome == "success"));
                Assert.That(saved.ProcessNetworkMonitoringEnabled, Is.True);
                Assert.That(saved.TopProcessCount, Is.EqualTo(20));
                Assert.That(setupCalls, Is.EqualTo(1));
            });
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Test]
    public async Task ExplicitEnableReplacesAnOlderCompatibleServiceButRestoreKeepsIt()
    {
        var outdated = true;
        var setups = 0;
        await using var client = new CpuTemperatureClient(
            _ => Task.FromResult<ISensorTemperatureConnection>(new FakeConnection(Complete(Guid.NewGuid(), 1))),
            async (operation, verify, token) =>
            {
                setups++;
                Assert.That(operation, Is.EqualTo("install"));
                outdated = false;
                await verify(token);
            }, () => true, delay: (_, token) => Task.Delay(Timeout.Infinite, token), outdated: () => outdated);

        Assert.That((await client.RestoreAsync(true, CancellationToken.None)).Success, Is.True);
        Assert.That(setups, Is.Zero, "Startup restore never prompts on its own.");
        Assert.That(client.ServiceUpdateAvailable, Is.True);
        var result = await client.ChangeAsync(true, CancellationToken.None);
        await client.ChangeAsync(true, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True);
            Assert.That(setups, Is.EqualTo(1));
            Assert.That(client.ServiceUpdateAvailable, Is.False);
            Assert.That(client.Reading, Is.Not.Null);
        });
    }

    [Test]
    public async Task DeclinedInitialEnable_DoesNotLeaveBackgroundMonitoringEnabled()
    {
        var connects = 0;
        var delays = 0;
        await using var client = new CpuTemperatureClient(_ =>
            {
                connects++;
                throw new IOException("not installed");
            },
            (_, _, _) => Task.FromException(new Win32Exception(1223)), () => true,
            delay: (_, token) =>
            {
                delays++;
                return Task.Delay(Timeout.Infinite, token);
            });
        Assert.That((await client.ChangeAsync(true, CancellationToken.None)).State,
            Is.EqualTo(SensorMonitoringState.Cancelled));
        await client.RemoveAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(client.Reading, Is.Null);
            Assert.That(connects, Is.EqualTo(1));
            Assert.That(delays, Is.Zero);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedOrDeclinedRemoval_ResumesEnabledMonitoringWithoutAnotherSetupPrompt(bool declined)
    {
        var first = new FakeConnection(Complete(Guid.NewGuid(), 1));
        var second = new FakeConnection(Complete(Guid.NewGuid(), 1, name: "resumed"));
        var connections = new Queue<ISensorTemperatureConnection>([first, second]);
        var setupCalls = 0;
        var delay = new ControlledDelay();
        await using var client = new CpuTemperatureClient(_ => Task.FromResult(connections.Dequeue()),
            (operation, _, _) =>
            {
                setupCalls++;
                Assert.That(operation, Is.EqualTo("remove"));
                return Task.FromException(declined ? new Win32Exception(1223) : new IOException("remove failed"));
            }, () => true, delay: delay.WaitAsync);
        await client.ChangeAsync(true, CancellationToken.None);
        var result = await client.RemoveAsync(CancellationToken.None);
        Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(false,
            declined ? SensorMonitoringState.Cancelled : SensorMonitoringState.Failed)));
        Assert.That(client.Reading, Is.Null);
        delay.ReleaseNext();
        await WaitForAsync(() => client.State == SensorMonitoringState.Active);
        Assert.Multiple(() =>
        {
            Assert.That(client.Reading?.SensorName, Is.EqualTo("resumed"));
            Assert.That(first.Disposed, Is.True);
            Assert.That(setupCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Restore_ProtocolMismatchRequiresRepairWithoutSetupOrRetryPolling()
    {
        var setupCalls = 0;
        var delays = 0;
        await using var client = new CpuTemperatureClient(_ =>
                Task.FromException<ISensorTemperatureConnection>(new SensorServiceProtocolMismatchException(2, 1)),
            (_, _, _) =>
            {
                setupCalls++;
                return Task.CompletedTask;
            }, () => true,
            delay: (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            });
        Assert.That(await client.RestoreAsync(true, CancellationToken.None),
            Is.EqualTo(new SensorMonitoringChangeResult(false, SensorMonitoringState.UpdateRequired)));
        Assert.Multiple(() =>
        {
            Assert.That(client.Reading, Is.Null);
            Assert.That(setupCalls, Is.Zero);
            Assert.That(delays, Is.Zero);
        });
    }

    [Test]
    public async Task Poll_ProtocolMismatchDiscardsReadingAndStopsUntilExplicitRepair()
    {
        var connection = new FakeConnection(Complete(Guid.NewGuid(), 1),
            new SensorServiceProtocolMismatchException(2, 1));
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);
        delay.ReleaseNext();
        await WaitForAsync(() => client.State == SensorMonitoringState.UpdateRequired);
        Assert.Multiple(() =>
        {
            Assert.That(client.Reading, Is.Null);
            Assert.That(connection.Disposed, Is.True);
            Assert.That(connection.SnapshotCalls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Enable_ConnectsSubscribesAndPublishesTheFreshReading()
    {
        var connection = new FakeConnection(Complete(Guid.NewGuid(), 1));
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);

        var result = await client.ChangeAsync(true, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(true, SensorMonitoringState.Active)));
            Assert.That(connection.SubscribeCalls, Is.EqualTo(1));
            Assert.That(client.Reading?.Celsius, Is.EqualTo(52.5));
        });
    }

    [Test]
    public async Task Snapshot_StaleOrPartialReadingIsUnavailableRatherThanStarting()
    {
        var now = Stopwatch.GetTimestamp();
        var stale = Complete(Guid.NewGuid(), 1, now - 6 * Stopwatch.Frequency);
        var partial = stale with { Quality = SensorServiceQuality.Partial, CpuTemperature = null };
        foreach (var snapshot in new[] { stale, partial })
        {
            await using var client =
                Client(_ => Task.FromResult<ISensorTemperatureConnection>(new FakeConnection(snapshot)),
                    new ControlledDelay());
            var result = await client.ChangeAsync(true, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(result.State, Is.EqualTo(SensorMonitoringState.Unavailable));
                Assert.That(client.Reading, Is.Null);
            });
        }
    }

    [Test]
    public async Task Display_HoldsForTwoMissedCyclesAndFreshSampleResetsTheHold()
    {
        var first = Complete(Guid.NewGuid(), 1);
        var miss = first with { Sequence = 2, Quality = SensorServiceQuality.Partial, CpuTemperature = null };
        var resumed = Complete(first.Generation, 5);
        var connection = new FakeConnection(first, miss, miss, miss with { Sequence = 3 }, miss with { Sequence = 4 },
            resumed, miss with { Sequence = 6 });
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);

        for (var reply = 2; reply <= 5; reply++)
        {
            delay.ReleaseNext();
            await delay.WaitForPendingAsync();
            var readings = client.GetReadings(first.UpdatedAt + 4 * Stopwatch.Frequency);
            Assert.Multiple(() =>
            {
                Assert.That(client.Reading, Is.Null);
                Assert.That(readings.Fresh, Is.Null);
                Assert.That(readings.Display?.Celsius, Is.EqualTo(reply < 5 ? 52.5 : (double?)null));
            });
        }

        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.GetDisplayReading(Stopwatch.GetTimestamp()), Is.EqualTo(client.Reading));
        Assert.That(client.Reading, Is.Not.Null);
        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.GetDisplayReading(resumed.UpdatedAt + 7 * Stopwatch.Frequency), Is.Not.Null);
        Assert.That(client.GetDisplayReading(resumed.UpdatedAt + 8 * Stopwatch.Frequency), Is.Null);
    }

    [Test]
    public async Task FanDisplay_HoldsMissingChannelsAcrossRevisionsAndTwoMisses()
    {
        var baseline = Complete(Guid.NewGuid(), 1);
        var board = new FanChannelPreference(null, "board/fan/1", "CPU fan");
        var gpu = new FanChannelPreference("gpu", "fan/1", "GPU fan");
        var first = baseline with
        {
            Fans = [new("CPU fan", 0, true) { SensorId = board.SensorId }],
            Sensors = [new(HardwareSensorKind.GpuFan, gpu.Source, gpu.Name, 1400, baseline.UpdatedAt)
                { SensorId = gpu.SensorId }]
        };
        var miss = baseline with { Sequence = 2 };
        var connection = new FakeConnection(first, miss, miss with { Revision = 1 }, miss with { Sequence = 3 },
            miss with { Sequence = 4 });
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);

        for (var pass = 0; pass < 3; pass++)
        {
            delay.ReleaseNext();
            await delay.WaitForPendingAsync();
            var now = first.UpdatedAt + 7 * Stopwatch.Frequency;
            Assert.Multiple(() =>
            {
                Assert.That(client.Fans, Is.Empty);
                Assert.That(client.HardwareSensors, Is.Empty);
                Assert.That(client.GetDisplayFanRpm(null, now), Is.Zero);
                Assert.That(client.GetDisplayFanRpm(board, now), Is.Zero);
                Assert.That(client.GetDisplayFanRpm(gpu, now), Is.EqualTo(1400));
                Assert.That(client.GetDisplayFanRpm(gpu with { SensorId = "other" }, now), Is.Null);
                Assert.That(client.GetDisplayFanRpm(gpu, now + Stopwatch.Frequency), Is.Null);
            });
        }

        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.GetDisplayFanRpm(board, Stopwatch.GetTimestamp()), Is.Null);
        Assert.That(client.GetDisplayFanRpm(gpu, Stopwatch.GetTimestamp()), Is.Null);
    }

    [Test]
    public void DuplicateFanChannelsDoNotReuseAnEarlierReading()
    {
        var sample = Complete(Guid.NewGuid(), 1);
        var board = new FanChannelPreference(null, "board/fan/1", "CPU fan");
        var gpu = new FanChannelPreference("gpu", "fan/1", "GPU fan");
        var earlier = sample with
        {
            Fans = [new("CPU fan", 900, true) { SensorId = board.SensorId }],
            Sensors = [new(HardwareSensorKind.GpuFan, gpu.Source, gpu.Name, 1400, sample.UpdatedAt)
                { SensorId = gpu.SensorId }]
        };
        var current = earlier with
        {
            Sequence = 2,
            Fans = [earlier.Fans![0], earlier.Fans[0] with { Rpm = 1200 }],
            Sensors = [earlier.Sensors![0], earlier.Sensors[0] with { Value = 1500 }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(SensorDisplayHold.FanRpm(current, [earlier], board, sample.UpdatedAt), Is.Null);
            Assert.That(SensorDisplayHold.FanRpm(current, [earlier], gpu, sample.UpdatedAt), Is.Null);
        });
    }

    [Test]
    public void AutomaticGpuFanDisplay_ClearsOnThirdMissExpiryAndAdapterChange()
    {
        var display = new GpuFanDisplay();
        var now = DateTimeOffset.UtcNow;
        display.Observe("adapter", 0, now);
        display.Observe("adapter", null, now.AddSeconds(1));
        display.Observe("adapter", null, now.AddSeconds(2));
        Assert.That(display.Read("adapter", now.AddSeconds(7)), Is.Zero);
        Assert.That(display.Read("adapter", now.AddSeconds(8)), Is.Null);

        display.Observe("adapter", null, now.AddSeconds(3));
        Assert.That(display.Read("adapter", now.AddSeconds(3)), Is.Null);

        display.Observe("adapter", 900, now.AddSeconds(4));
        Assert.That(display.Read("adapter", now.AddSeconds(4)), Is.EqualTo(900));
        display.Observe("other", null, now.AddSeconds(5));
        Assert.That(display.Read("other", now.AddSeconds(5)), Is.Null);
        Assert.That(display.Read("adapter", now.AddSeconds(5)), Is.Null);
    }

    [Test]
    public async Task Poll_AcceptsAnNvmeRemovalWithinTheSameCpuPass()
    {
        var first = Complete(Guid.NewGuid(), 1) with
        {
            Sensors =
            [
                new HardwareSensorReading(HardwareSensorKind.NvmeEnduranceUsed, "D:", null, 91,
                    Stopwatch.GetTimestamp())
            ]
        };
        first = first with { UpdatedAt = Stopwatch.GetTimestamp() };
        var revision = first with { Revision = 1, Sensors = null };
        var connection = new FakeConnection(first, revision, first);
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);
        Assert.That(client.HardwareSensors.Single().Target, Is.EqualTo("D:"));

        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.HardwareSensors, Is.Empty);
        Assert.That(client.Reading?.Celsius, Is.EqualTo(52.5));

        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.HardwareSensors, Is.Empty);
    }

    [TestCase("generation")]
    [TestCase("sensor")]
    [TestCase("failed")]
    [TestCase("disconnect")]
    public async Task Display_InvalidationClearsThePreviousReading(string invalidation)
    {
        var first = Complete(Guid.NewGuid(), 1);
        var miss = first with { Sequence = 2, Quality = SensorServiceQuality.Partial, CpuTemperature = null };
        object invalidated = invalidation switch
        {
            "generation" => miss with { Generation = Guid.NewGuid() },
            "sensor" => miss with
            {
                Sequence = 3,
                CpuTemperature = first.CpuTemperature! with { SensorId = "other", Celsius = null, LastReadAt = 0 }
            },
            "failed" => miss with { Sequence = 3, Quality = SensorServiceQuality.Failed },
            _ => new IOException("pipe closed")
        };
        var connection = new FakeConnection(first, miss, invalidated);
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);
        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.GetDisplayReading(Stopwatch.GetTimestamp()), Is.Not.Null);

        delay.ReleaseNext();
        await delay.WaitForPendingAsync();
        Assert.That(client.GetDisplayReading(Stopwatch.GetTimestamp()), Is.Null);
    }

    [Test]
    public async Task Poll_RetiresAnOlderGenerationAfterANewerGenerationArrives()
    {
        var first = Complete(Guid.NewGuid(), 1);
        var newer = Complete(Guid.NewGuid(), 1);
        var oldAgain = Complete(first.Generation, 99, name: "retired");
        var connection = new FakeConnection(first, newer, oldAgain);
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);

        delay.ReleaseNext();
        await connection.WaitForSnapshotsAsync(2);
        delay.ReleaseNext();
        await connection.WaitForSnapshotsAsync(3);

        Assert.Multiple(() =>
        {
            Assert.That(client.Reading?.Generation, Is.EqualTo(newer.Generation));
            Assert.That(client.Reading?.SensorName, Is.Not.EqualTo("retired"));
        });
    }

    [Test]
    public async Task Poll_FailureClearsTheCachedReadingAndReconnects()
    {
        var first = new FakeConnection(Complete(Guid.NewGuid(), 1), new IOException("pipe closed"));
        var second = new FakeConnection(Complete(Guid.NewGuid(), 1, name: "reconnected"));
        var connections = new Queue<ISensorTemperatureConnection>([first, second]);
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult(connections.Dequeue()), delay);
        await client.ChangeAsync(true, CancellationToken.None);

        delay.ReleaseNext();
        await first.WaitForSnapshotsAsync(2);
        await WaitForAsync(() => client.State == SensorMonitoringState.Unavailable);
        Assert.That(client.Reading, Is.Null);

        delay.ReleaseNext();
        await second.WaitForSnapshotsAsync(1);
        Assert.Multiple(() =>
        {
            Assert.That(client.State, Is.EqualTo(SensorMonitoringState.Active));
            Assert.That(client.Reading?.SensorName, Is.EqualTo("reconnected"));
        });
    }

    [Test]
    public async Task Disable_ClearsTheReadingStopsPollingAndDisposesTheConnection()
    {
        var connection = new FakeConnection(Complete(Guid.NewGuid(), 1));
        var delay = new ControlledDelay();
        await using var client = Client(_ => Task.FromResult<ISensorTemperatureConnection>(connection), delay);
        await client.ChangeAsync(true, CancellationToken.None);

        var result = await client.ChangeAsync(false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(new SensorMonitoringChangeResult(true, SensorMonitoringState.Disabled)));
            Assert.That(client.Reading, Is.Null);
            Assert.That(connection.Disposed, Is.True);
        });
    }

    [Test]
    public async Task Enable_UsesSetupThenReportsCancellationAndUnsupportedStoreWithoutAReading()
    {
        var setupCalls = 0;
        var connection = new FakeConnection(Complete(Guid.NewGuid(), 1));
        var attempts = 0;
        await using var setupClient = new CpuTemperatureClient(_ =>
            {
                if (attempts++ == 0) throw new IOException("not installed");
                return Task.FromResult<ISensorTemperatureConnection>(connection);
            }, async (operation, continuation, token) =>
            {
                setupCalls++;
                Assert.That(operation, Is.EqualTo("install"));
                await continuation(token);
            },
            () => true, delay: new ControlledDelay().WaitAsync);
        Assert.That((await setupClient.ChangeAsync(true, CancellationToken.None)).Success, Is.True);
        Assert.That(setupCalls, Is.EqualTo(1));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await using var cancelledClient = Client(_ => throw new IOException("not reached"), new ControlledDelay());
        Assert.That(await cancelledClient.ChangeAsync(true, cancelled.Token),
            Is.EqualTo(new SensorMonitoringChangeResult(false, SensorMonitoringState.Cancelled)));

        await using var storeClient = new CpuTemperatureClient(_ => throw new IOException(),
            (_, _, _) => Task.CompletedTask,
            () => false, false, new ControlledDelay().WaitAsync);
        var storeResult = await storeClient.ChangeAsync(true, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(storeResult,
                Is.EqualTo(new SensorMonitoringChangeResult(false, SensorMonitoringState.StoreUnavailable)));
            Assert.That(storeClient.Reading, Is.Null);
        });
    }

    private static CpuTemperatureClient Client(Func<CancellationToken, Task<ISensorTemperatureConnection>> connect,
        ControlledDelay delay)
    {
        return new CpuTemperatureClient(connect, (_, _, _) => Task.CompletedTask, () => false, delay: delay.WaitAsync);
    }

    private static SensorSnapshot Complete(Guid generation, long sequence, long? timestamp = null,
        string name = "CPU Package")
    {
        var now = timestamp ?? Stopwatch.GetTimestamp();
        return new SensorSnapshot(generation, sequence, now, Stopwatch.Frequency, SensorServiceQuality.Complete,
            new CpuSensorReading("cpu/0", "CPU", "cpu/0/temp", name, 52.5, "LibreHardwareMonitorLib 0.9.6", now));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                throw new TimeoutException("Expected poll state was not reached.");
            await Task.Yield();
        }
    }

    private sealed class ControlledDelay
    {
        private readonly ConcurrentQueue<TaskCompletionSource> _waiters = new();

        public Task WaitForPendingAsync()
        {
            return WaitForAsync(() => !_waiters.IsEmpty);
        }

        public Task WaitAsync(TimeSpan _, CancellationToken token)
        {
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => waiter.TrySetCanceled(token));
            _waiters.Enqueue(waiter);
            return waiter.Task;
        }

        public void ReleaseNext()
        {
            while (_waiters.TryDequeue(out var waiter))
                if (waiter.TrySetResult())
                    return;
            throw new InvalidOperationException("No pending delay to release.");
        }
    }

    private sealed class FakeConnection(params object[] replies) : ISensorTemperatureConnection
    {
        private readonly Queue<object> _replies = new(replies);
        private readonly TaskCompletionSource _snapshots = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SubscribeCalls { get; private set; }
        public int SnapshotCalls { get; private set; }
        public bool Disposed { get; private set; }

        public Task SubscribeAsync(CancellationToken token)
        {
            SubscribeCalls++;
            return Task.CompletedTask;
        }

        public Task<SensorSnapshot> SnapshotAsync(CancellationToken token)
        {
            SnapshotCalls++;
            if (SnapshotCalls >= 1) _snapshots.TrySetResult();
            var reply = _replies.Dequeue();
            return reply switch
            {
                SensorSnapshot snapshot => Task.FromResult(snapshot),
                Exception error => Task.FromException<SensorSnapshot>(error),
                _ => throw new AssertionException("Unexpected sensor reply.")
            };
        }

        public async Task WaitForSnapshotsAsync(int count)
        {
            while (SnapshotCalls < count)
            {
                await _snapshots.Task;
                await Task.Yield();
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
