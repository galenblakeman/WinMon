using NUnit.Framework;
using WinMon.NetworkSetup;
using WinMon.NetworkSetup.Tests;

namespace WinMon.CollectionSetup.Tests;

public sealed class SetupBeginTests
{
    private const string User = "S-1-5-21-1-2-3-1001";

    [TestCase("INSTALL")]
    [TestCase("revoke")]
    [TestCase("")]
    public void RejectsUnknownOperationsBeforeTouchingTheHost(string operation)
    {
        var fixture = new Fixture();
        Assert.That(async () => await fixture.BeginAsync(operation), Throws.TypeOf<InvalidDataException>());
        Assert.That(fixture.Calls, Is.Empty);
    }

    [Test]
    public void LockFailureRemainsUnwrapped()
    {
        var original = new IOException("lock refused");
        var fixture = new Fixture { LockError = original };
        Assert.That(Assert.ThrowsAsync<IOException>(async () => await fixture.BeginAsync("clear")),
            Is.SameAs(original));
        Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock" }));
    }

    [Test]
    public void OwnershipFailureReleasesTheLeaseAndKeepsThePreparePhase()
    {
        var original = new IOException("ownership check");
        var fixture = new Fixture { OwnershipError = original };
        var failure = Assert.ThrowsAsync<SetupFailure>(async () => await fixture.BeginAsync("install"))!;
        Assert.Multiple(() =>
        {
            Assert.That(failure.InnerException, Is.SameAs(original));
            Assert.That(failure.Phase, Is.EqualTo("prepare"));
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "release" }));
        });
    }

    [Test]
    public void CancellationAfterAcquiringTheLeaseStopsInstallBeforeReadingState()
    {
        using var cancelled = new CancellationTokenSource();
        var fixture = new Fixture { LockAcquired = cancelled.Cancel };
        var failure = Assert.ThrowsAsync<OperationCanceledException>(
            async () => await fixture.BeginAsync("install", cancelled.Token))!;
        Assert.Multiple(() =>
        {
            Assert.That(failure.CancellationToken, Is.EqualTo(cancelled.Token));
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "release" }));
        });
    }

    [Test]
    public void InstallRejectsAnOwnedServiceWithNoOwnedFilesBeforeReadingRegistrationOrPackage()
    {
        var fixture = new Fixture();
        var failure = Assert.ThrowsAsync<SetupFailure>(async () => await fixture.BeginAsync("install"))!;
        Assert.Multiple(() =>
        {
            Assert.That(failure.Phase, Is.EqualTo("prepare"));
            Assert.That(failure.InnerException, Is.TypeOf<UnauthorizedAccessException>());
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "release" }));
        });
    }

    [TestCase("disable")]
    [TestCase("clear")]
    [TestCase("remove")]
    [TestCase("remove-and-clear")]
    public void MaintenanceRejectsAnUnprovisionedRequesterBeforeAnyMutation(string operation)
    {
        var fixture = new Fixture { AllowedUsers = [] };
        var failure = Assert.ThrowsAsync<SetupFailure>(async () => await fixture.BeginAsync(operation))!;
        Assert.Multiple(() =>
        {
            Assert.That(failure.InnerException, Is.TypeOf<UnauthorizedAccessException>());
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "policy", "release" }));
        });
    }

    [TestCase("disable")]
    [TestCase("clear")]
    public void MissingCollectionServiceSkipsPolicyAndReleasesTheLease(string operation)
    {
        var fixture = new Fixture { State = new(false, false, null) };
        var failure = Assert.ThrowsAsync<SetupFailure>(async () => await fixture.BeginAsync(operation))!;
        Assert.Multiple(() =>
        {
            Assert.That(failure.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "release" }));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DisableHoldsTheLeaseAndDoesNotChangeServiceStateUntilCommit(bool commit)
    {
        var fixture = new Fixture();
        await using (var transaction = await fixture.BeginAsync("disable"))
        {
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "policy" }));
            if (commit) await transaction.CommitAsync(CancellationToken.None);
            Assert.That(fixture.Calls, Does.Not.Contain("release"));
        }
        Assert.That(fixture.Calls.Skip(5), Is.EqualTo(commit
            ? new[] { "automatic:False", "stop", "release" } : new[] { "release" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClearRestoresAutomaticCollectionAfterSuccessOrWriteFailure(bool fails)
    {
        var original = new IOException("archive removal");
        var fixture = new Fixture { State = new(true, false, null, 2), ClearError = fails ? original : null };
        await using (var transaction = await fixture.BeginAsync("clear"))
        {
            if (fails)
                Assert.That(Assert.ThrowsAsync<IOException>(() => transaction.CommitAsync(CancellationToken.None)),
                    Is.SameAs(original));
            else await transaction.CommitAsync(CancellationToken.None);
        }
        Assert.That(fixture.Calls.Skip(5),
            Is.EqualTo(new[] { "automatic:False", "stop", "clear", "restore:True:2", "release" }));
    }

    [Test]
    public async Task DisableRestoresThePreviousServiceStateWhenStopFails()
    {
        var original = new IOException("stop failed");
        var fixture = new Fixture { StopError = original };
        await using (var transaction = await fixture.BeginAsync("disable"))
        {
            var error = Assert.ThrowsAsync<SetupFailure>(() => transaction.CommitAsync(CancellationToken.None))!;
            Assert.That(error.Phase, Is.EqualTo("stop"));
            Assert.That(error.InnerException, Is.SameAs(original));
        }
        Assert.That(fixture.Calls.Skip(5),
            Is.EqualTo(new[] { "automatic:False", "stop", "restore:True:2", "release" }));
    }

    [TestCase("remove", false)]
    [TestCase("remove", true)]
    [TestCase("remove-and-clear", false)]
    [TestCase("remove-and-clear", true)]
    public async Task RemovingStaleRegistrationWaitsForCommitAndHonorsHistoryChoice(string operation, bool commit)
    {
        var fixture = new Fixture { State = new(false, false, null), AllowRemoval = true };
        await using (var transaction = await fixture.BeginAsync(operation))
        {
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "policy", "registration" }));
            if (commit) await transaction.CommitAsync(CancellationToken.None);
        }
        var expected = new List<string>();
        if (commit)
        {
            if (operation == "remove-and-clear") expected.Add("clear");
            expected.AddRange(["delete-service", "revoke-counters", "remove-registration"]);
        }
        expected.Add("release");
        Assert.That(fixture.Calls.Skip(6), Is.EqualTo(expected));
    }

    [Test]
    public async Task MissingServiceClearFailureDoesNotRemoveInstallationOrRestoreAMissingService()
    {
        var error = new IOException("history is locked");
        var fixture = new Fixture { State = new(false, false, null), AllowRemoval = true, ClearError = error };
        await using var transaction = await fixture.BeginAsync("remove-and-clear");
        Assert.That(Assert.ThrowsAsync<IOException>(() => transaction.CommitAsync(CancellationToken.None)),
            Is.SameAs(error));
        await transaction.DisposeAsync();
        Assert.That(fixture.Calls.Skip(6), Is.EqualTo(new[] { "clear", "release" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ClearingHistoryForRemovalRestoresServiceOnlyOnFailure(bool fails)
    {
        var original = new IOException("archive could not be cleared");
        var state = new NativeService.ServiceState(true, true, null, 2);
        var calls = new List<string>();
        var host = SetupTestHost.Guarded with
        {
            SetCollectionAutomatic = automatic => calls.Add($"automatic:{automatic}"),
            StopOwnedIfRunning = _ => calls.Add("stop"),
            ClearCollectionData = () =>
            {
                calls.Add("clear");
                if (fails) throw original;
            },
            RestoreService = (restored, _) =>
            {
                Assert.That(restored, Is.EqualTo(state));
                calls.Add("restore");
            }
        };
        if (fails)
            Assert.That(Assert.Throws<IOException>(() => SetupService.ClearHistoryForRemoval(state, host)),
                Is.SameAs(original));
        else SetupService.ClearHistoryForRemoval(state, host);

        Assert.That(calls, Is.EqualTo(fails
            ? new[] { "automatic:False", "stop", "clear", "restore" }
            : new[] { "automatic:False", "stop", "clear" }));
    }

    [TestCase("uninstall", false)]
    [TestCase("uninstall", true)]
    [TestCase("uninstall-and-clear", false)]
    [TestCase("uninstall-and-clear", true)]
    public async Task AppUninstallHandlesRetainedHistoryWithoutAUserPolicyAndWaitsForCommit(string operation, bool commit)
    {
        var fixture = new Fixture { State = new(false, false, null), AllowedUsers = [], AllowRemoval = true };
        await using (var transaction = await fixture.BeginAsync(operation))
        {
            Assert.That(fixture.Calls, Is.EqualTo(new[] { "parent", "lock", "owned", "state", "registration" }));
            if (commit) await transaction.CommitAsync(CancellationToken.None);
        }
        var expected = new List<string>();
        if (commit)
        {
            if (operation == "uninstall-and-clear") expected.Add("clear");
            expected.AddRange(["delete-service", "revoke-counters", "remove-registration"]);
        }
        expected.Add("release");
        Assert.That(fixture.Calls.Skip(5), Is.EqualTo(expected));
    }

    private sealed class Fixture
    {
        internal readonly List<string> Calls = [];
        internal NativeService.ServiceState State { get; init; } = new(true, true, null, 2);
        internal string[] AllowedUsers { get; init; } = [User];
        internal Exception? LockError { get; init; }
        internal Exception? OwnershipError { get; init; }
        internal Exception? StopError { get; init; }
        internal Exception? ClearError { get; init; }
        internal bool AllowRemoval { get; init; }
        internal Action? LockAcquired { get; init; }

        private readonly string _absentDirectory =
            Path.Combine(Path.GetTempPath(), $"WinMon.CollectionSetup.Tests.{Guid.NewGuid():N}", "Collection");

        internal Task<SetupTransaction> BeginAsync(string operation, CancellationToken token = default) =>
            SetupService.BeginAsync(operation, User, null!, token, SetupTestHost.Guarded with
            {
                InstallDirectory = _absentDirectory,
                PrepareParent = () => Calls.Add("parent"),
                AcquireLock = (_, _) =>
                {
                    Calls.Add("lock");
                    if (LockError is not null) throw LockError;
                    LockAcquired?.Invoke();
                    return Task.FromResult<IDisposable>(new Lease(Calls));
                },
                EnsureOwnedOrAbsent = () => Record("owned", OwnershipError),
                CaptureState = () => { Calls.Add("state"); return State; },
                ReadCollectionUsers = _ => { Calls.Add("policy"); return AllowedUsers; },
                SetCollectionAutomatic = enabled => Calls.Add($"automatic:{enabled}"),
                StopOwnedIfRunning = _ => Record("stop", StopError),
                ClearCollectionData = () => Record("clear", ClearError),
                RestoreService = (state, _) => Calls.Add($"restore:{state.WasRunning}:{state.StartType}"),
                CaptureRegistration = () =>
                {
                    RequireRemoval();
                    Calls.Add("registration");
                    return null;
                },
                StopAndDeleteOwned = _ =>
                {
                    RequireRemoval();
                    Calls.Add("delete-service");
                },
                RevokeCollectionCounterAccess = () => Calls.Add("revoke-counters"),
                RestoreRegistration = entries =>
                {
                    RequireRemoval();
                    Assert.That(entries, Is.Null);
                    Calls.Add("remove-registration");
                }
            });

        private void RequireRemoval()
        {
            Assert.That(AllowRemoval, Is.True, "Unexpected removal or registration access.");
        }

        private void Record(string call, Exception? error)
        {
            Calls.Add(call);
            if (error is not null) throw error;
        }

        private sealed class Lease(List<string> calls) : IDisposable
        {
            public void Dispose() => calls.Add("release");
        }
    }
}
