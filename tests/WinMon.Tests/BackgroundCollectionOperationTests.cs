using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Monitoring;
using WinMon.Resources;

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
    [TestCase("enable", false)]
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
                Assert.That(window.SaveButton.Content, Is.EqualTo(Strings.Saving));
                Assert.That(window.Section, Is.EqualTo(SettingsSection.BackgroundCollection));
                return Task.CompletedTask;
            }, UnexpectedFailure);
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(notifications, Is.EqualTo(changesHistory ? 1 : 0));
                Assert.That(window.SaveButton.IsEnabled, Is.True);
                Assert.That(window.SaveButton.Content, Is.EqualTo(Strings.Save));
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
                (_, _) => Task.FromException(new IOException("archive in use")), error =>
                {
                    Assert.That(BackgroundCollectionError.Describe(error), Does.Contain("archive in use"));
                    notices++;
                });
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

    [Test]
    public async Task SavingTheEnabledChoiceUsesEnableRatherThanRepair()
    {
        var window = NewWindow();
        try
        {
            window.ApplyCollectionStatus(new(new(true, false, false, false, false), null, false, false), false);
            window.BackgroundCollectionCheckBox.IsChecked = true;
            string? requested = null;
            Assert.That(await window.SaveBackgroundCollectionAsync(true, async (operation, _) =>
            {
                requested = operation;
                Assert.That(window.SaveButton.Content, Is.EqualTo(Strings.Saving));
                Assert.That(window.BackgroundCollectionStatusText, Is.EqualTo(Strings.BackgroundCollectionStarting));
                await window.RefreshCollectionStatusAsync(true,
                    () => Task.FromResult(new BackgroundCollectionStatus(default, null, false, false)));
                Assert.That(window.BackgroundCollectionStatusText, Is.EqualTo(Strings.BackgroundCollectionStarting));
            }, UnexpectedFailure), Is.True);
            Assert.That(requested, Is.EqualTo("enable"));
        }
        finally { window.Close(); }
    }

    [Test]
    public async Task FailedDisableKeepsTheUncheckedDraftAndRetrySendsDisableAgain()
    {
        var window = NewWindow();
        try
        {
            var collecting = new BackgroundCollectionStatus(new(true, true, true, false, false),
                DateTimeOffset.UtcNow, false, true);
            window.ApplyCollectionStatus(collecting, false);
            window.BackgroundCollectionCheckBox.IsChecked = false;
            var operations = new List<string>();
            var failure = new NetworkSetupFailedException("prepare", unchecked((int)0x80070002),
                "Could not find installed-files.json.");
            Assert.That(await window.SaveBackgroundCollectionAsync(true, (operation, _) =>
            {
                operations.Add(operation);
                return Task.FromException(failure);
            }, error => Assert.That(error, Is.SameAs(failure))), Is.False);
            window.ApplyCollectionStatus(collecting, false);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.False);
            window.ApplyCollectionStatus(new(new(false, false, false, false, true), null, false, false), false);
            Assert.That(await window.SaveBackgroundCollectionAsync(true, (operation, _) =>
            {
                operations.Add(operation);
                return Task.CompletedTask;
            }, UnexpectedFailure), Is.True);
            Assert.That(operations, Is.EqualTo(new[] { "disable", "disable" }));
            window.ApplyCollectionStatus(new(new(true, false, false, false, false), null, false, false), true);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.False);
        }
        finally { window.Close(); }
    }

    [Test]
    public void SetupFailureShowsTheHelperDetailPhaseAndExactCode()
    {
        var text = BackgroundCollectionError.Describe(new NetworkSetupFailedException("prepare",
            unchecked((int)0x80070002), "Could not find installed-files.json."));
        Assert.That(text, Is.EqualTo(Strings.Format(Strings.BackgroundCollectionOperationFailed,
            Strings.Format(Strings.BackgroundCollectionSetupError, "prepare", "Could not find installed-files.json.",
                unchecked((int)0x80070002)))));
        Assert.That(text, Does.Contain("80070002"));
    }

    [TestCase(5)]
    [TestCase(unchecked((int)0x80070005))]
    public void SetupFailureWithoutHelperDetailUsesTheSystemMessage(int code)
    {
        var expected = code < 0 ? Marshal.GetExceptionForHR(code, new IntPtr(-1))!.Message
            : new Win32Exception(code).Message;
        var text = BackgroundCollectionError.Describe(new NetworkSetupFailedException("prepare", code));

        Assert.That(text, Is.EqualTo(Strings.Format(Strings.BackgroundCollectionOperationFailed,
            Strings.Format(Strings.BackgroundCollectionSetupError, "prepare", expected, code))));
    }

    private static void UnexpectedFailure(Exception error) => Assert.Fail($"Unexpected failure notice: {error}");
}
