using System.IO;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using WinMon.Preferences;

namespace WinMon.Tests;

[Apartment(ApartmentState.STA)]
public sealed class BackgroundCollectionOperationTests
{
    [TestCase(MessageBoxResult.Yes, "remove-and-clear")]
    [TestCase(MessageBoxResult.No, "remove")]
    [TestCase(MessageBoxResult.Cancel, null)]
    public async Task RemovalConfirmationSeparatesKeepingAndClearingHistory(MessageBoxResult choice, string? expected)
    {
        string? operation = null;
        await SettingsWindow.ConfirmCollectionRemovalAsync(choice, value =>
        {
            operation = value;
            return Task.FromResult(true);
        });
        Assert.That(operation, Is.EqualTo(expected));
    }

    [TestCase("install", false)]
    [TestCase("disable", false)]
    [TestCase("clear", true)]
    [TestCase("remove", true)]
    [TestCase("remove-and-clear", true)]
    public async Task SuccessfulMaintenanceNotifiesOnlyWhenHistoryMayHaveChanged(string operation, bool changesHistory)
    {
        var window = NewWindow();
        try
        {
            var notifications = 0;
            window.BackgroundCollectionCleared += () => notifications++;
            var result = await window.RunCollectionOperationAsync(operation, (request, token) =>
            {
                Assert.That(request, Is.EqualTo(operation));
                Assert.That(token.CanBeCanceled, Is.True);
                Assert.That(window.SaveButton.IsEnabled, Is.False);
                Assert.That(window.Section, Is.EqualTo(SettingsSection.BackgroundCollection));
                return Task.CompletedTask;
            }, UnexpectedFailure);
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(notifications, Is.EqualTo(changesHistory ? 1 : 0));
                Assert.That(window.SaveButton.IsEnabled, Is.True);
            });
        }
        finally { window.Close(); }
    }

    [Test]
    public async Task FailedOperationReportsFailureAndReleasesTheBusyState()
    {
        var window = NewWindow();
        try
        {
            var notices = 0;
            var notifications = 0;
            window.BackgroundCollectionCleared += () => notifications++;
            var failed = await window.RunCollectionOperationAsync("clear",
                (_, _) => Task.FromException(new IOException("archive in use")), () => notices++);
            var retried = await window.RunCollectionOperationAsync("clear",
                (_, _) => Task.CompletedTask, UnexpectedFailure);
            Assert.Multiple(() =>
            {
                Assert.That(failed, Is.False);
                Assert.That(retried, Is.True);
                Assert.That(notices, Is.EqualTo(1));
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(window.SaveButton.IsEnabled, Is.True);
            });
        }
        finally { window.Close(); }
    }

    [Test]
    public async Task BusyWindowRejectsAnotherOperationAndClosingCancelsTheRunningRequest()
    {
        var window = NewWindow();
        var closed = false;
        try
        {
            CancellationToken observed = default;
            var pending = window.RunCollectionOperationAsync("clear", (_, token) =>
            {
                observed = token;
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            }, UnexpectedFailure);

            Assert.That(await window.RunCollectionOperationAsync("remove",
                (_, _) => throw new AssertionException("A second setup request ran while busy."), UnexpectedFailure),
                Is.False);
            window.Close();
            closed = true;
            Assert.That(observed.IsCancellationRequested, Is.True);
            Assert.That(await pending, Is.False);
        }
        finally
        {
            if (!closed) window.Close();
        }
    }

    private static SettingsWindow NewWindow() => new(new MonitorPreferences(), () => []);

    private static void UnexpectedFailure() => Assert.Fail("The operation unexpectedly showed a failure notice.");
}
