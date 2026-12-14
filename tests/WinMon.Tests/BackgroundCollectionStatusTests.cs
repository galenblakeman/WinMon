using System.Threading;
using System.Windows;
using System.Windows.Automation;
using NUnit.Framework;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class BackgroundCollectionStatusTests
{
    [TestCase(false, false, false, false, false, false, nameof(Strings.SettingsOff), nameof(Strings.SettingsOff))]
    [TestCase(false, false, false, true, false, false, nameof(Strings.Unavailable), nameof(Strings.BackgroundCollectionNeedsAttention))]
    [TestCase(true, false, true, false, false, false, nameof(Strings.SettingsOn), nameof(Strings.BackgroundCollectionStarting))]
    [TestCase(true, false, false, false, false, false, nameof(Strings.Unavailable), nameof(Strings.BackgroundCollectionNeedsAttention))]
    [TestCase(true, true, false, false, false, true, nameof(Strings.Unavailable), nameof(Strings.BackgroundCollectionNeedsAttention))]
    [TestCase(true, true, false, false, true, false, nameof(Strings.SettingsOn), nameof(Strings.SettingsOn))]
    [TestCase(true, true, false, false, true, true, nameof(Strings.SettingsOn), nameof(Strings.ResourceTrendsSaveError))]
    public void IndicatorAndDescriptionReflectServiceAndReadingHealth(bool enabled, bool running, bool starting,
        bool inaccessible, bool fresh, bool failed, string indicator, string description)
    {
        var status = new BackgroundCollectionStatus(new(true, enabled, running, starting, inaccessible),
            null, failed, fresh);
        Assert.Multiple(() =>
        {
            Assert.That(status.Indicator, Is.EqualTo(Strings.Get(indicator)));
            Assert.That(status.Description, Is.EqualTo(Strings.Get(description)));
        });
    }

    [TestCase(false, false, false, false, true, false, false, false)]
    [TestCase(true, true, false, false, true, true, false, false)]
    [TestCase(false, false, true, false, false, true, false, true)]
    [TestCase(true, false, false, false, false, true, false, true)]
    [TestCase(true, true, false, true, false, true, false, true)]
    [TestCase(true, true, false, false, false, false, true, false)]
    [TestCase(true, true, false, false, false, true, true, true)]
    public void RepairProbesForUpdatesOnlyWhenNeeded(bool enabled, bool running, bool inaccessible, bool failed,
        bool busy, bool updateAvailable, bool probes, bool allowed)
    {
        var status = new BackgroundCollectionStatus(new(true, enabled, running, false, inaccessible),
            null, failed, running);
        var queried = false;
        var repair = status.CanRepair(busy, () => { queried = true; return updateAvailable; });
        Assert.Multiple(() =>
        {
            Assert.That(repair, Is.EqualTo(allowed));
            Assert.That(queried, Is.EqualTo(probes));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void DisabledServiceOperationsLeaveTheSettingsEntryUnavailable()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        try
        {
            window.ConfigureBackgroundCollection(false);
            window.ShowSection(SettingsSection.BackgroundCollection);
            Assert.That(AutomationProperties.GetName((DependencyObject)window.Navigation.SelectedItem),
                Does.EndWith(Strings.Unavailable));
            Assert.That(window.BackgroundCollectionCheckBox.IsEnabled, Is.False);
        }
        finally { window.Close(); }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void SettingsRefreshUpdatesSidebarAndKeepsThePendingCheckboxEdit()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        try
        {
            window.ShowSection(SettingsSection.BackgroundCollection);
            var row = (DependencyObject)window.Navigation.SelectedItem;
            var collecting = new BackgroundCollectionStatus(new(true, true, true, false, false),
                DateTimeOffset.UtcNow, false, true);
            window.ApplyCollectionStatus(collecting, resetCheckBox: false);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.True);
            Assert.That(AutomationProperties.GetName(row), Does.EndWith(Strings.SettingsOn));

            window.BackgroundCollectionCheckBox.IsChecked = false;
            window.ApplyCollectionStatus(collecting with { Fresh = false }, resetCheckBox: false);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.False);
            Assert.That(AutomationProperties.GetName(row), Does.EndWith(Strings.Unavailable));

            window.ApplyCollectionStatus(collecting, resetCheckBox: true);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.True);
        }
        finally { window.Close(); }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void PendingDisableSurvivesAnInaccessiblePollAndAServiceStateChange()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        try
        {
            var collecting = new BackgroundCollectionStatus(new(true, true, true, false, false),
                DateTimeOffset.UtcNow, false, true);
            window.ApplyCollectionStatus(collecting, false);
            window.BackgroundCollectionCheckBox.IsChecked = false;
            window.ApplyCollectionStatus(new(new(false, false, false, false, true), null, false, false), false);
            window.ApplyCollectionStatus(collecting, false);
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.False);
            Assert.That(window.BackgroundCollectionCheckBox.IsEnabled, Is.True);
        }
        finally { window.Close(); }
    }

    [Test]
    public void LastReadingOmitsMissingValuesAndFormatsARecordedTimestamp()
    {
        var status = new BackgroundCollectionStatus(default, null, false, false);
        var time = new DateTimeOffset(2026, 12, 12, 12, 10, 0, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(status.Reading, Is.Empty);
            Assert.That((status with { LastSample = DateTimeOffset.MinValue }).Reading, Is.Empty);
            Assert.That((status with { LastSample = time }).Reading, Is.EqualTo(
                Strings.Format(Strings.BackgroundCollectionLastReading, time.ToLocalTime().ToString("g"))));
        });
    }

    [Test]
    public async Task MissingServiceDoesNotReadTheHealthFile()
    {
        var status = await BackgroundCollectionStatus.ReadAsync(() => Task.FromResult(default(BackgroundCollectionController.State)),
            () => throw new AssertionException("Missing service must not read health."), TimeProvider.System);
        Assert.That(status.Indicator, Is.EqualTo(Strings.SettingsOff));
    }

    [TestCase(null, false, false)]
    [TestCase(19, false, true)]
    [TestCase(20, false, false)]
    [TestCase(-1, false, false)]
    [TestCase(1, true, true)]
    public async Task HealthFreshnessHasAnInclusiveStartAndExclusiveDeadline(int? age, bool failed, bool fresh)
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch);
        var sample = age is { } seconds ? clock.GetUtcNow().AddSeconds(-seconds) : (DateTimeOffset?)null;
        var status = await BackgroundCollectionStatus.ReadAsync(
            () => Task.FromResult(new BackgroundCollectionController.State(true, true, true, false, false)),
            () => Task.FromResult<(DateTimeOffset LastSample, bool CheckpointFailed)?>(
                sample is { } reading ? (reading, failed) : null), clock);
        Assert.Multiple(() =>
        {
            Assert.That(status.Fresh, Is.EqualTo(fresh));
            Assert.That(status.LastSample, Is.EqualTo(sample));
            Assert.That(status.CheckpointFailed, Is.EqualTo(failed));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public async Task PollingCoalescesReadsAndDiscardsResultsAfterTheWindowCloses()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        var closed = false;
        try
        {
            var pending = new TaskCompletionSource<BackgroundCollectionStatus>();
            var refresh = window.RefreshCollectionStatusAsync(true, () => pending.Task);
            await window.RefreshCollectionStatusAsync(true,
                () => throw new AssertionException("Polling must skip a pending read."));
            await window.RefreshCollectionStatusAsync(false,
                () => throw new AssertionException("Unavailable collection must not read."));
            window.Close();
            closed = true;
            pending.SetResult(new(new(true, true, true, false, false), DateTimeOffset.UnixEpoch, false, true));
            await refresh;
            Assert.That(window.BackgroundCollectionCheckBox.IsChecked, Is.False);
            await window.RefreshCollectionStatusAsync(true,
                () => throw new AssertionException("A closed window must not read."));
        }
        finally
        {
            if (!closed) window.Close();
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
