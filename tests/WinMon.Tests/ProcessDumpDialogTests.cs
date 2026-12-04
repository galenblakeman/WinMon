using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class ProcessDumpDialogTests
{
    private static readonly ProcessUsage Process = new(int.MaxValue, 1, "fixture:process", 0);

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void DumpWriteReportsTheResultAndRestoresControls(bool fullMemory, bool failWrite)
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        const string path = @"C:\Fixture\selected.dmp";
        using var release = new ManualResetEventSlim();
        var calls = new List<(ProcessUsage Process, string Path, bool Full)>();
        var window = new ProcessDumpDialog(Process, () => true, suggested =>
        {
            Assert.That(suggested, Does.StartWith($"fixture_process-{Process.ProcessId}-").And.EndWith(".dmp"));
            return path;
        }, (process, location, full) =>
        {
            calls.Add((process, location, full));
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Fixture did not release the write.");
            if (failWrite) throw new IOException("Fixture write failed");
        });
        var (create, close, full, status) = Controls(window);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            full.IsChecked = fullMemory;
            Click(create);
            Assert.Multiple(() =>
            {
                Assert.That(status.Text, Is.EqualTo(Strings.ProcessDumpWriting));
                Assert.That(create.IsEnabled, Is.False);
                Assert.That(close.IsEnabled, Is.False);
                Assert.That(full.IsEnabled, Is.False);
            });
            var pending = ProcessDumpDialog.WhenWritesFinishAsync();
            Assert.That(pending.IsCompleted, Is.False);
            release.Set();
            PumpUntil(() => pending.IsCompleted && create.IsEnabled);
            var expected = failWrite
                ? Strings.Format(Strings.ProcessDumpFailed, "Fixture write failed")
                : Strings.Format(Strings.ProcessDumpSaved, path);
            Assert.Multiple(() =>
            {
                Assert.That(status.Text, Is.EqualTo(expected));
                Assert.That(close.IsEnabled, Is.True);
                Assert.That(full.IsEnabled, Is.True);
                Assert.That(calls, Is.EqualTo(new[] { (Process, path, fullMemory) }));
                Assert.That(pending.IsCompletedSuccessfully, Is.True);
            });
        }
        finally
        {
            release.Set();
            if (!create.IsEnabled) PumpUntil(() => create.IsEnabled);
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [TestCase("unavailable", 0, 1)]
    [TestCase("cancelled", 1, 1)]
    [TestCase("revoked", 1, 2)]
    public void DumpChecksEligibilityBeforeAndAfterChoosingAFilename(string outcome, int picks, int checks)
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var pickCount = 0;
        var checkCount = 0;
        var window = new ProcessDumpDialog(Process, () => ++checkCount == 1 && outcome != "unavailable", _ =>
        {
            pickCount++;
            return outcome == "cancelled" ? null : "fixture.dmp";
        }, (_, _, _) => Assert.Fail("No dump should be written."));
        try
        {
            var (create, _, _, status) = Controls(window);
            Click(create);
            Assert.That(pickCount, Is.EqualTo(picks));
            Assert.That(checkCount, Is.EqualTo(checks));
            Assert.That(status.Text, Is.EqualTo(outcome == "cancelled" ? "" : Strings.ProcessDumpUnavailable));
        }
        finally
        {
            window.Close();
        }
    }

    private static (Button Create, Button Close, CheckBox Full, TextBlock Status) Controls(ProcessDumpDialog window)
    {
        var layout = (StackPanel)window.Content;
        var buttons = layout.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        return (buttons[0], buttons[1], layout.Children.OfType<CheckBox>().Single(),
            layout.Children.OfType<TextBlock>().Last());
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void PumpUntil(Func<bool> ready)
    {
        if (ready()) return;
        var elapsed = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => frame.Continue = !ready() && elapsed.Elapsed < TimeSpan.FromSeconds(5);
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        Assert.That(ready(), Is.True, "The dump dialog did not finish its simulated write.");
    }
}