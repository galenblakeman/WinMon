using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

[TestFixture]
[NUnit.Framework.Category("Integration")]
public sealed class CollectionTrafficRecorderTests
{
    private const string User = "S-1-5-21-1-2-3-1001";
    private const string Other = "S-1-5-21-1-2-3-1002";
    private const string LocalSystem = "S-1-5-18";
    private static readonly Guid Generation = Guid.Parse("4f0c1a3e-2b6d-4e9f-8a71-5c3d2e1f0a9b");
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 3, 0, 2, TimeSpan.Zero);
    private DirectoryInfo _root = null!;

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("WinMon.Traffic-");

    [TearDown]
    public void TearDown() => _root.Delete(true);

    [Test]
    public async Task Observe_SplitsEachAccountsAppsFromSystemTraffic()
    {
        var recorder = await Load();
        recorder.Observe(Snapshot(0, Reading(10, User, @"C:\Apps\browser.exe", 100, 10),
            Reading(11, LocalSystem, @"C:\Windows\svchost.exe", 1000, 0)), Now);
        recorder.Observe(Snapshot(2, Reading(10, User, @"C:\Apps\browser.exe", 400, 30),
            Reading(11, LocalSystem, @"C:\Windows\svchost.exe", 1500, 0), Reading(12, Other, null, 7, 0)), Now);
        await recorder.FlushAsync();

        var user = await Read(User);
        var other = await Read(Other);
        var system = await Read(null);
        Assert.Multiple(() =>
        {
            Assert.That(user.Apps.Single(), Is.EqualTo(new AppTrafficApp(@"C:\Apps\browser.exe", "browser.exe", 300, 20)));
            Assert.That(user.ObservedSeconds, Is.EqualTo(2));
            Assert.That(other.Apps.Single(), Is.EqualTo(new AppTrafficApp("", "", 7, 0)),
                "A process whose path is unknown is kept, without a name.");
            Assert.That(system.Apps.Single().ReceivedBytes, Is.EqualTo(500));
            Assert.That(system.Apps.Select(app => app.Key), Does.Not.Contain(@"C:\Apps\browser.exe"));
        });
    }

    [Test]
    public async Task Observe_TreatsANewGenerationAsABaselineAndCounterDropsAsIncomplete()
    {
        var recorder = await Load();
        recorder.Observe(Snapshot(0, Reading(10, User, "a.exe", 100, 0)), Now);
        recorder.Observe(Snapshot(2, Reading(10, User, "a.exe", 50, 0)), Now);
        recorder.Observe(Snapshot(4, Reading(10, User, "a.exe", 80, 0)) with { Generation = Guid.NewGuid() }, Now);
        await recorder.FlushAsync();

        var hour = await Read(User);
        Assert.Multiple(() =>
        {
            Assert.That(hour.Incomplete, Is.True);
            Assert.That(hour.Apps, Is.Empty);
            Assert.That(hour.ObservedSeconds, Is.EqualTo(2), "The new generation's first snapshot adds no time.");
        });
    }

    [Test]
    public async Task Observe_SkipsUnavailableSnapshotsAndReadingsWithoutAnOwner()
    {
        var recorder = await Load();
        recorder.Observe(Snapshot(0, Reading(10, null, "a.exe", 1, 0)), Now);
        recorder.Observe(Snapshot(2, Reading(10, null, "a.exe", 9, 0)), Now);
        recorder.Observe(Snapshot(4, Reading(10, User, "a.exe", 9, 0)) with
        {
            Quality = ProcessNetworkQuality.Unavailable
        }, Now);
        await recorder.FlushAsync();
        Assert.That(_root.EnumerateFiles("app-traffic-*"), Is.Empty);
    }

    [Test]
    public async Task LoadAsync_ContinuesSavedArchivesAndSetsDamagedOnesAside()
    {
        var first = await Load();
        first.Observe(Snapshot(0, Reading(10, User, "a.exe", 1, 0)), Now);
        first.Observe(Snapshot(2, Reading(10, User, "a.exe", 5, 0)), Now);
        await first.FlushAsync();
        File.WriteAllText(Path.Combine(_root.FullName, BackgroundCollection.AppTrafficFileName(Other)), "damaged");

        var second = await Load();
        second.Observe(Snapshot(10, Reading(10, User, "a.exe", 5, 0)), Now.AddSeconds(10));
        second.Observe(Snapshot(12, Reading(10, User, "a.exe", 8, 0)), Now.AddSeconds(12));
        await second.FlushAsync();

        Assert.Multiple(async () =>
        {
            Assert.That((await Read(User)).Apps.Single().ReceivedBytes, Is.EqualTo(7));
            Assert.That(_root.EnumerateFiles("*.invalid-*").Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunAsync_PollsAndCheckpointsAfterFiveMinutes()
    {
        using var clock = new ManualClock();
        using var stop = new CancellationTokenSource();
        var connection = new Connection(() => Snapshot(0, Reading(10, User, "a.exe", 100, 0)),
            () => Snapshot(2, Reading(10, User, "a.exe", 130, 0)), () => Snapshot(4, Reading(10, User, "a.exe", 150, 0)));
        var run = (await Load(_ => Task.FromResult<INetworkTrafficConnection>(connection), clock)).RunAsync(stop.Token);
        await clock.NextTimer();
        clock.Advance(CollectionTrafficRecorder.PollInterval);
        await clock.NextTimer();
        var early = _root.EnumerateFiles("app-traffic-*").Any();
        clock.Advance(CollectionTrafficRecorder.CheckpointInterval);
        await clock.NextTimer();
        var saved = await Read(User);
        await stop.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(early, Is.False, "Traffic is saved only at a checkpoint.");
            Assert.That(saved.Apps.Single().ReceivedBytes, Is.EqualTo(50));
            Assert.That(clock.Delays, Is.All.EqualTo(CollectionTrafficRecorder.PollInterval));
            Assert.That(connection.Subscriptions, Is.EqualTo(1));
            Assert.That(connection.Disposed, Is.True);
        });
    }

    [Test]
    [NonParallelizable]
    public async Task RunAsync_WarnsOncePerOutageAndRestartsFromABaseline()
    {
        using var clock = new ManualClock();
        using var stop = new CancellationTokenSource();
        using var warnings = new WarningListener();
        var first = new Connection(() => Snapshot(0, Reading(10, User, "a.exe", 100, 0)),
            () => throw new IOException("service stopped"));
        var second = new Connection(() => Snapshot(2, Reading(10, User, "a.exe", 400, 0)),
            () => Snapshot(4, Reading(10, User, "a.exe", 450, 0)), () => throw new TimeoutException("service hung"));
        var attempts = 0;
        var recorder = await Load(_ => ++attempts switch
        {
            1 => Task.FromResult<INetworkTrafficConnection>(first),
            2 => throw new System.ComponentModel.Win32Exception(2),
            3 => Task.FromResult<INetworkTrafficConnection>(second),
            _ => throw new UnauthorizedAccessException()
        }, clock);
        Trace.Listeners.Add(warnings);
        try
        {
            var run = recorder.RunAsync(stop.Token);
            await clock.NextTimer();
            clock.Advance(CollectionTrafficRecorder.PollInterval);
            await clock.NextTimer();
            clock.Advance(CollectionTrafficRecorder.RetryDelay);
            await clock.NextTimer();
            var firstOutage = warnings.Count;
            clock.Advance(CollectionTrafficRecorder.RetryDelay);
            await clock.NextTimer();
            clock.Advance(CollectionTrafficRecorder.PollInterval);
            await clock.NextTimer();
            clock.Advance(CollectionTrafficRecorder.PollInterval);
            await clock.NextTimer();
            // Cancelling during the retry delay ends the loop without another attempt.
            await stop.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            await recorder.FlushAsync();

            var hour = await Read(User);
            Assert.Multiple(() =>
            {
                Assert.That(firstOutage, Is.EqualTo(1), "Repeated failures in one outage warn once.");
                Assert.That(warnings.Count, Is.EqualTo(2), "A new outage after a recovery warns again.");
                Assert.That(attempts, Is.EqualTo(3));
                Assert.That(hour.Apps.Single().ReceivedBytes, Is.EqualTo(50),
                    "Traffic during the outage is unobserved, even for the same service generation.");
                Assert.That(first.Disposed && second.Disposed, Is.True);
            });
        }
        finally
        {
            Trace.Listeners.Remove(warnings);
        }
    }

    [Test]
    public void Security_LetsOnlyTheOwningAccountReadItsFile()
    {
        var user = CollectionTrafficRecorder.Security(User);
        var system = CollectionTrafficRecorder.Security(null);
        static string[] Readers(FileSecurity security) => security
            .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(rule => rule.IdentityReference.Value).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(user.AreAccessRulesProtected, Is.True, "Directory read grants must not reach the file.");
            Assert.That(Readers(user), Does.Contain(User));
            Assert.That(Readers(system), Does.Not.Contain(User));
            Assert.That(Readers(system), Is.EquivalentTo(new[]
            {
                "S-1-5-32-544", LocalSystem, BackgroundCollection.ServiceSid, "S-1-3-4"
            }));
        });
    }

    [TestCase(User, "app-traffic-" + User + ".json.gz")]
    [TestCase("S-1-12-1-1-2-3-4", "app-traffic-S-1-12-1-1-2-3-4.json.gz")]
    [TestCase(LocalSystem, "app-traffic-system.json.gz")]
    [TestCase("S-1-5-80-1-2-3-4-5", "app-traffic-system.json.gz")]
    [TestCase(@"..\S-1-5-21-1", "app-traffic-system.json.gz")]
    [TestCase(null, "app-traffic-system.json.gz")]
    public void AppTrafficFileName_GivesUserAccountsTheirOwnFile(string? sid, string expected)
    {
        Assert.That(BackgroundCollection.AppTrafficFileName(sid), Is.EqualTo(expected));
        Assert.That(BackgroundCollection.IsAppTrafficFile(expected), Is.True);
    }

    private Task<CollectionTrafficRecorder> Load(
        Func<CancellationToken, Task<INetworkTrafficConnection>>? connect = null, TimeProvider? clock = null) =>
        CollectionTrafficRecorder.LoadAsync(_root.FullName,
            connect ?? (_ => throw new InvalidOperationException("Not connected in this test.")),
            clock ?? TimeProvider.System, CancellationToken.None,
            (path, _) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096,
                FileOptions.Asynchronous));

    private async Task<AppTrafficHour> Read(string? sid)
    {
        var archive = await AppTrafficArchive.LoadAsync(
            Path.Combine(_root.FullName, BackgroundCollection.AppTrafficFileName(sid)));
        return archive.Snapshot().Hours.Single();
    }

    private static ProcessNetworkSnapshot Snapshot(int second, params ProcessNetworkReading[] readings) =>
        new(Generation, second + 1, second * Stopwatch.Frequency, Stopwatch.Frequency, 0, 0,
            ProcessNetworkQuality.Provisional, 0, 0, readings);

    private static ProcessNetworkReading Reading(int processId, string? owner, string? path, long received, long sent) =>
        new(processId, 1000 + processId, received, sent, null, null) { OwnerSid = owner, ImagePath = path };

    private sealed class Connection(params Func<ProcessNetworkSnapshot>[] snapshots) : INetworkTrafficConnection
    {
        private int _next;
        internal int Subscriptions { get; private set; }
        internal bool Disposed { get; private set; }

        public Task SubscribeAsync(CancellationToken token)
        {
            Subscriptions++;
            return Task.CompletedTask;
        }

        public Task<ProcessNetworkSnapshot> SnapshotAsync(CancellationToken token) =>
            Task.FromResult(snapshots[_next++]());

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class WarningListener : TraceListener
    {
        internal int Count { get; private set; }

        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id,
            string? format, params object?[]? args)
        {
            if (format?.StartsWith("Background app traffic is unavailable", StringComparison.Ordinal) == true) Count++;
        }

        public override void Write(string? message) { }
        public override void WriteLine(string? message) { }
    }
}
