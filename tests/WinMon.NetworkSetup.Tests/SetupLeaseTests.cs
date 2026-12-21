using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class SetupLeaseTests
{
    private const string User = "S-1-5-21-1-2-3-1001";

    [TestCase(false)]
    [TestCase(true)]
    public async Task RemovingAnAbsentInstallationHoldsItsLeaseUntilTheTransactionEnds(bool commit)
    {
        var events = new List<string>();
        var host = CreateHost(events);

        await using (var removal = await SetupService.BeginAsync("remove", User, null!, CancellationToken.None, host))
        {
            Assert.That(events, Is.EqualTo(new[] { "prepare", "lock", "verify", "state", "registry" }));
            if (commit) await removal.CommitAsync(CancellationToken.None);
        }

        var expected = commit
            ? new[]
            {
                "prepare", "lock", "verify", "state", "registry", "stop-and-delete", "remove-registration", "release"
            }
            : new[] { "prepare", "lock", "verify", "state", "registry", "release" };
        Assert.That(events, Is.EqualTo(expected));
    }

    [Test]
    public void CancelledInstallReleasesTheLeaseBeforeReadingServiceState()
    {
        var events = new List<string>();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        var error = Assert.CatchAsync<OperationCanceledException>(async () =>
            await SetupService.BeginAsync("install", User, null!, canceled.Token, CreateHost(events)));

        Assert.That(error!.CancellationToken, Is.EqualTo(canceled.Token));
        Assert.That(events, Is.EqualTo(new[] { "prepare", "lock", "verify", "release" }));
    }

    [Test]
    public void RevokingForAnAbsentInstallationReleasesTheLeaseWithoutWriting()
    {
        var events = new List<string>();

        Assert.That(async () => await SetupService.RevokeAsync(User, CancellationToken.None, CreateHost(events)),
            Throws.TypeOf<UnauthorizedAccessException>());

        Assert.That(events, Is.EqualTo(new[] { "prepare", "lock", "verify", "state", "release" }));
    }

    private static SetupHost CreateHost(List<string> events)
    {
        return SetupTestHost.Guarded with
        {
            InstallDirectory = Path.Combine(Path.GetTempPath(), $"WinMon-SetupLease-{Guid.NewGuid():N}", "install"),
            PrepareParent = () => events.Add("prepare"),
            AcquireLock = (_, _) =>
            {
                events.Add("lock");
                return Task.FromResult<IDisposable>(new RecordingLease(events));
            },
            EnsureOwnedOrAbsent = () => events.Add("verify"),
            CaptureState = () =>
            {
                events.Add("state");
                return new(false, false, null);
            },
            CaptureRegistration = () =>
            {
                events.Add("registry");
                return null;
            },
            RestoreRegistration = value =>
            {
                Assert.That(value, Is.Null);
                events.Add("remove-registration");
            },
            StopAndDeleteOwned = _ => events.Add("stop-and-delete")
        };
    }

    private sealed class RecordingLease(List<string> events) : IDisposable
    {
        public void Dispose()
        {
            events.Add("release");
        }
    }
}
