using System.Reflection;
using NUnit.Framework;
using WinMon.Updates;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void WindowUpdateInitializationHonorsTheDiagnosticGuardAndPublishesAnOwnedNotice(bool hasNotice)
    {
        using var ui = new UpdateUi(_directory, true);
        typeof(MainWindow).GetMethod("InitializeUpdates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(ui.Window)();
        Assert.That(ui.Field("_updateClient").GetValue(ui.Window), Is.Null);
        if (!UpdatePolicy.GitHubUpdatesEnabled) return;

        var monitored = new List<CancellationToken>();
        var before = UpdateUiState(ui.Window);
        ui.Window.StartUpdates(() => hasNotice ? "Owned startup update notice" : null, token =>
        {
            monitored.Add(token);
            return Task.CompletedTask;
        });
        Assert.That(ui.Field("_updateClient").GetValue(ui.Window), Is.TypeOf<UpdateClient>());
        Assert.That(monitored,
            Is.EqualTo(new[] { ((CancellationTokenSource)ui.Field("_updateLifetime").GetValue(ui.Window)!).Token }));
        if (hasNotice) Assert.That(ui.Window.UpdateStatusText.Text, Is.EqualTo("Owned startup update notice"));
        else Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void WindowUpdateNoticePollsOnceUnlessThisIsAnExpectedRestart(bool expectedRestart)
    {
        using var ui = new UpdateUi(_directory, true);
        var tokenField = typeof(UpdateRuntime).GetField("_resultToken", BindingFlags.Static | BindingFlags.NonPublic)!;
        var prior = tokenField.GetValue(null);
        try
        {
            tokenField.SetValue(null, expectedRestart ? Guid.NewGuid().ToString("N") : null);
            var calls = 0;
            var waits = 0;
            var hidden = new List<string>();
            FinishWindowCheck(ui.Window.PollCompletedUpdateNoticeAsync(
                () => ++calls == 1 ? null : "Owned completed update",
                _ =>
                {
                    waits++;
                    return Task.CompletedTask;
                },
                (notice, _) =>
                {
                    hidden.Add(notice);
                    return Task.CompletedTask;
                }));
            Assert.That(calls, Is.EqualTo(expectedRestart ? 2 : 1));
            Assert.That(waits, Is.EqualTo(1));
            Assert.That(hidden, Is.EqualTo(expectedRestart ? new[] { "Owned completed update" } : []));
            if (expectedRestart) Assert.That(ui.Window.UpdateStatusText.Text, Is.EqualTo("Owned completed update"));
        }
        finally
        {
            tokenField.SetValue(null, prior);
        }
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void WindowUpdateNoticeClosingSkipsBothRestartRetryModesAndPreservesExistingNotice(bool expectedRestart,
        bool canceled)
    {
        using var ui = new UpdateUi(_directory, true);
        var tokenField = typeof(UpdateRuntime).GetField("_resultToken", BindingFlags.Static | BindingFlags.NonPublic)
                         ?? throw new InvalidOperationException("Missing update restart identity");
        var priorToken = tokenField.GetValue(null);
        var lifetime = (CancellationTokenSource)ui.Field("_updateLifetime").GetValue(ui.Window)!;
        try
        {
            tokenField.SetValue(null, expectedRestart ? Guid.NewGuid().ToString("N") : null);
            Assert.That(UpdateRuntime.IsExpectedRestart, Is.EqualTo(expectedRestart));
            ui.Window.IsClosing = true;
            if (canceled) lifetime.Cancel();
            ui.Window.ShowUpdateStatus("owned existing notice", true);
            var before = UpdateUiState(ui.Window);
            var check = (typeof(MainWindow).GetMethod("ShowCompletedUpdateNoticeAsync",
                             BindingFlags.Instance | BindingFlags.NonPublic)
                         ?? throw new InvalidOperationException("Missing completed update notice callback"))
                .CreateDelegate<Func<Task>>(ui.Window);

            var task = check();
            Assert.That(task.IsCompletedSuccessfully, Is.True,
                "Closing must skip the notice consumer and all retry delays.");
            task.GetAwaiter().GetResult();
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
            ui.Window.ShowCompletedUpdateNotice();
            Assert.Multiple(() =>
            {
                Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
                Assert.That(ui.Window.IsClosing, Is.True);
                Assert.That(lifetime.IsCancellationRequested, Is.EqualTo(canceled));
                Assert.That(ui.Window.SamplingTask, Is.Null);
                Assert.That(File.Exists(Path.Combine(_directory, "settings.json")), Is.False);
            });
        }
        finally
        {
            tokenField.SetValue(null, priorToken);
        }
    }
}