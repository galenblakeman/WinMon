using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[Category("Integration")]
public sealed class FrozenAppTests
{
    /// <summary>Blocks a real window's thread for longer than the five seconds Windows waits.</summary>
    [Test]
    public void WindowsReportsABlockedWindowAndItsRecovery()
    {
        var release = false;
        using var shown = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var window = new Window { Width = 100, Height = 100, ShowActivated = false, Left = -2000 };
            window.Show();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                shown.Set();
                // Waiting on an event would not do: .NET keeps handling messages while a UI thread waits on one.
                for (var i = 0; i < 600 && !Volatile.Read(ref release); i++) Thread.Sleep(50);
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.That(shown.Wait(TimeSpan.FromSeconds(10)), Is.True);
            var provider = new WindowsAppWindowProvider();
            Assert.That(Frozen(), Is.False, "A window is not frozen until Windows has waited for it.");
            Assert.That(SpinWait.SpinUntil(() => Pause() && Frozen(), TimeSpan.FromSeconds(15)), Is.True);
            Volatile.Write(ref release, true);
            Assert.That(SpinWait.SpinUntil(() => Pause() && !Frozen(), TimeSpan.FromSeconds(10)), Is.True);

            bool Frozen()
            {
                Assert.That(provider.Capture(), Does.Contain(Environment.ProcessId));
                return provider.NotResponding.Contains(Environment.ProcessId);
            }
        }
        finally
        {
            Volatile.Write(ref release, true);
            Dispatcher.FromThread(thread)?.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(10));
        }

        static bool Pause()
        {
            Thread.Sleep(100);
            return true;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ProcessRowShowsAFrozenAppInPlaceOfItsWindowType(bool grouped)
    {
        var usage = new ProcessUsage(1, 10, "editor", 1) { HasAppWindow = true, NotResponding = true };
        var row = new ProcessRow();
        row.Update(usage, [], 120, false, null, grouped);
        Assert.That(TestTree.Visual<TextBlock>(row).Select(text => text.Text),
            Does.Contain(Strings.FlightRecorderCrashNotResponding));
        row.Update(usage with { NotResponding = false }, [], 120, false, null, grouped);
        Assert.That(TestTree.Visual<TextBlock>(row).Select(text => text.Text), Does.Contain(Strings.ProcessKindApp));
    }

    [Test]
    public void SettingsPageRoundTripsTheRuleApartFromTheOthers()
    {
        var preferences = new AutoCapturePreferences
        {
            NotResponding = CaptureRuleSetting.NotResponding with { Enabled = true, Seconds = 12, AlertOnly = true }
        }.Normalized();
        var section = new AutoCaptureSection(preferences, @"C:\WinMon-test\Reports", "C:", null);

        var read = section.Read(out var error, out _);

        Assert.That(error, Is.Null);
        Assert.That(read!.NotResponding, Is.EqualTo(preferences.NotResponding));
        Assert.That(read.Rules, Is.EqualTo(preferences.Rules));
    }

    [Test]
    public async Task SettingsFileKeepsTheRuleOutOfTheListOlderVersionsRead()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.FrozenApp.").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            await File.WriteAllTextAsync(path, """{ "AutoCapture": { "Enabled": true, "NotResponding": null } }""");
            var store = new PreferenceStore(path);
            var loaded = await store.LoadAsync();
            Assert.That(loaded.AutoCapture.NotResponding, Is.EqualTo(CaptureRuleSetting.NotResponding));

            var rule = CaptureRuleSetting.NotResponding with { Enabled = true, Seconds = 8 };
            await store.SaveAsync(loaded with { AutoCapture = loaded.AutoCapture with { NotResponding = rule } });
            var saved = await store.LoadAsync();
            Assert.That(saved.AutoCapture.NotResponding, Is.EqualTo(rule));
            Assert.That(saved.AutoCapture.Rules.Select(item => item.Metric),
                Does.Not.Contain(CaptureMetric.AppNotResponding));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
