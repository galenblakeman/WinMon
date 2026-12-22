using System.Diagnostics;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[Category("Integration")]
public sealed class AlertOnlyRulesTests
{
    [Test]
    public void AlertsNotifyAndSaveNothing()
    {
        using var ui = new TestMainWindow();
        var window = ui.Window;
        var folder = Path.Combine(Path.GetTempPath(), "WinMon.Alerts." + Guid.NewGuid().ToString("N"));
        window.Preferences = window.Preferences with
        {
            AutoCapture = new AutoCapturePreferences
            {
                Enabled = true, Folder = folder,
                Rules = [new CaptureRuleSetting(CaptureMetric.Cpu, true, 90, 2) { AlertOnly = true }],
                Alerts = [new AlertSetting(AlertCondition.ApplicationExited, true, 2) { Target = "editor" }]
            }
        };

        for (var second = 0; second < 5; second++)
        {
            ProcessUsage[] processes = [new(4, 1, second == 0 ? "editor" : "other", 0, 0, 0)];
            var sample = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), 95, processes, 0,
                MonotonicTimestamp: (1000L + second) * Stopwatch.Frequency) { IntervalSeconds = 1 };
            window.Session.Record(sample);
            window.ObserveForCaptures(sample);
        }

        Assert.That(window.CaptureMarkers, Is.Empty);
        Assert.That(Directory.Exists(folder), Is.False);
        Assert.That(window.RecentAlerts.Select(alert => alert.Rule).Skip(1),
            Is.EqualTo(new[] { Strings.Format(Strings.AlertApplicationExited, "editor") }));
        Assert.That(window.RecentAlerts[0].Rule, Does.StartWith(Strings.CPU));
        Assert.That(window.CreateCapturesMenu().Items.OfType<MenuItem>().Select(item => item.Header),
            Does.Contain(Strings.AlertsRecent));
    }

    [Test]
    public void SettingsPageRoundTripsAlertsAndAddsAPendingOne()
    {
        var preferences = new AutoCapturePreferences
        {
            Enabled = true,
            Rules = [new CaptureRuleSetting(CaptureMetric.Memory, true, 80, 5) { AlertOnly = true }],
            Alerts =
            [
                new AlertSetting(AlertCondition.PrimaryDiskSpace, true, 20) { FreeGiB = 12.5 },
                new AlertSetting(AlertCondition.ServiceStopped, true, 10) { Target = "Spooler" }
            ]
        }.Normalized();
        var section = new AutoCaptureSection(preferences, @"C:\WinMon-test\Reports", "C:", null);

        var read = section.Read(out var error, out _);
        Assert.That(error, Is.Null);
        Assert.That(read!.Alerts, Is.EqualTo(preferences.Alerts));
        Assert.That(read.Rules, Is.EqualTo(preferences.Rules));

        section.AlertTarget.Text = " editor.exe ";
        Assert.That(section.Read(out _, out _)!.Alerts[^1],
            Is.EqualTo(new AlertSetting(AlertCondition.ApplicationExited, true, 10) { Target = "editor.exe" }));
        section.AlertTarget.Text = "EDITOR.EXE";
        Assert.That(section.Read(out error, out var invalid), Is.Null);
        Assert.That(error, Is.EqualTo(Strings.AlertDuplicate));
        Assert.That(invalid, Is.SameAs(section.AlertTarget));
        Assert.That(section.CaptureTabs.SelectedItem, Is.SameAs(section.AlertsTab));
    }

    [Test]
    public async Task OlderSettingsOpenWithoutAlertsAndNewOnesRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.AlertSettings.").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            await File.WriteAllTextAsync(path, """
                { "AutoCapture": { "Enabled": true, "Rules": [ { "Metric": "Cpu", "Enabled": true, "Threshold": 70, "Seconds": 4 } ] } }
                """);
            var store = new PreferenceStore(path);
            var loaded = await store.LoadAsync();
            Assert.That(loaded.AutoCapture.Alerts, Is.EqualTo(AlertSetting.Defaults));
            Assert.That(loaded.AutoCapture.Rules[0].AlertOnly, Is.False);

            AlertSetting[] alerts =
            [
                .. AlertSetting.Defaults,
                new AlertSetting(AlertCondition.ApplicationExited, true, 6) { Target = "editor.exe" }
            ];
            await store.SaveAsync(loaded with { AutoCapture = loaded.AutoCapture with { Alerts = alerts } });
            Assert.That((await store.LoadAsync()).AutoCapture.Alerts, Is.EqualTo(alerts));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
