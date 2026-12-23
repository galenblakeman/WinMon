using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class BackgroundTrafficViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 13, 30, 0, TimeSpan.Zero);

    private static BackgroundTrafficFrame Frame(int hours = 24, string? issue = null, int unreadable = 0)
    {
        var archive = AppTrafficArchive.Restore(new AppTrafficArchiveState(1,
        [
            new(Now.AddHours(-3).AddMinutes(-30), 1800, false,
                [new(@"C:\sync.exe", "sync.exe", 1000, 9000), new(@"C:\browser.exe", "browser.exe", 6000, 100)]),
            new(Now.AddMinutes(-30), 1800, false,
            [
                new(@"C:\browser.exe", "browser.exe", 2000, 0),
                new(AppTrafficArchive.OtherAppsKey, "", 50_000, 50_000)
            ])
        ]), ProcessIdentityPolicy.Windows.Comparer);
        var since = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.Zero).AddHours(-hours);
        return new BackgroundTrafficFrame(hours,
            new BackgroundAppTrafficResult(archive.Query(since, Now), since, Now, true, 1, unreadable, 0), issue,
            Names: new Dictionary<string, string>(ProcessIdentityPolicy.Windows.Comparer)
                { [@"c:\BROWSER.exe"] = "Browser" });
    }

    private static ConnectionsView View(BackgroundTrafficFrame frame, ConnectionSort sort = ConnectionSort.Receive)
    {
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, sort, BackgroundHours: frame.Hours));
        view.UpdateBackground(frame);
        return view;
    }

    private static string[] Names(ConnectionsView view) =>
        view.BackgroundTraffic.DisplayedRows.Select(row => row.Name).ToArray();

    [Test]
    public void RankingSearchAndTopApplyWithOtherAppsLast()
    {
        if (BackgroundTrafficUnsupported()) return;
        var view = View(Frame());
        Assert.That(Names(view), Is.EqualTo(new[] { "Browser", "sync.exe", Strings.UsageOtherApps }));
        view.Rank.SelectedIndex = (int)ConnectionSort.Sent;
        Assert.That(Names(view), Is.EqualTo(new[] { "sync.exe", "Browser", Strings.UsageOtherApps }));
        view.SearchText = "browser.exe";
        Assert.That(Names(view), Is.EqualTo(new[] { "Browser" }));
        view.SearchText = "absent";
        Assert.That(view.BackgroundTraffic.Notice.Text, Is.EqualTo(Strings.BackgroundTrafficNoMatches));
        view.SearchText = "";
        view.SetTopCount(1);
        view.UpdateBackground(Frame());
        Assert.That(Names(view), Is.EqualTo(new[] { "sync.exe" }));
    }

    [TestCase(24, 20, 23)]
    [TestCase(168, 27, 27)]
    public void BarsSeparateTrafficIdleAndUnrecordedTime(int hours, int first, int last)
    {
        if (BackgroundTrafficUnsupported()) return;
        var view = View(Frame(hours));
        var browser = view.BackgroundTraffic.DisplayedRows.Single(row => row.Name == "Browser").Bars;
        var sync = view.BackgroundTraffic.DisplayedRows.Single(row => row.Name == "sync.exe").Bars;
        Assert.That(browser, Has.Count.EqualTo(hours == 24 ? 24 : 28));
        Assert.That(browser[0], Is.Null, "Unrecorded time is a gap, not zero.");
        Assert.That(browser[first] + (first == last ? 0 : browser[last]), Is.EqualTo(8100));
        Assert.That(sync[last], Is.EqualTo(first == last ? 10_000 : 0));
    }

    [Test]
    public void CoverageAndSetupStateNameWhatIsMissing()
    {
        if (BackgroundTrafficUnsupported()) return;
        var view = View(Frame(issue: "networkServiceNotInstalled", unreadable: 1)).BackgroundTraffic;
        Assert.That(view.CoverageText.Text, Does.StartWith("Recorded for 4%")
            .And.Contain(Strings.AiBackgroundTrafficOtherAccounts));
        Assert.That(view.SetupMessage.Text, Is.EqualTo(Strings.BackgroundTrafficNoNetwork));
        SettingsSection? section = null;
        view.SettingsRequested += value => section = value;
        view.SetupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(section, Is.EqualTo(SettingsSection.ProcessTraffic));
        view.Update(new BackgroundTrafficFrame(24, Failed: true), new BackgroundTrafficOptions(ConnectionSort.Sent, 0, ""));
        Assert.That((view.Notice.Text, view.CoverageText.Text), Is.EqualTo((Strings.BackgroundTrafficReadFailed, "")));
    }

    [Test]
    public void PeriodsSwitchModesAndKeepTheLiveChoices()
    {
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, ConnectionSort.Tcp, TrafficSeconds: 1800));
        if (!NetworkSetupBroker.Supported)
        {
            Assert.That(view.TrafficPeriod.Items, Has.Count.EqualTo(4), "The Store app has no background collection.");
            return;
        }

        view.TrafficPeriod.SelectedIndex = 6;
        Assert.That(view.Settings, Is.EqualTo(
            new ConnectionListSettings(10, ConnectionSort.Tcp, TrafficSeconds: 1800, BackgroundHours: 24)));
        Assert.That((view.ShowsBackground, view.Rows.Visibility, view.AppsOnly.Visibility),
            Is.EqualTo((true, Visibility.Collapsed, Visibility.Collapsed)));
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Received));

        view.Update(null, [], true);
        Assert.That((view.ShowsBackground, view.TrafficPeriod.SelectedIndex, view.Settings.BackgroundHours),
            Is.EqualTo((false, 2, 24)), "Capture shows its own moment and keeps the choice for later.");
        view.UpdateBackground(Frame());
        Assert.That((view.ShowsBackground, view.TrafficPeriod.SelectedIndex), Is.EqualTo((true, 6)));

        view.TrafficPeriod.SelectedIndex = 4;
        Assert.That(view.TrafficPeriod.SelectedIndex, Is.EqualTo(6), "The heading cannot be chosen.");
        view.TrafficPeriod.SelectedIndex = 0;
        Assert.That((view.ShowsBackground, view.Rows.Visibility, view.Settings.TrafficSeconds),
            Is.EqualTo((false, Visibility.Visible, 60)));
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Tcp));
    }

    [Test]
    public void SelectionSurvivesARefreshAndCopiesItsDetails()
    {
        if (BackgroundTrafficUnsupported()) return;
        var view = View(Frame());
        view.BackgroundTraffic.Rows.SelectedItem = view.BackgroundTraffic.DisplayedRows[0];
        view.UpdateBackground(Frame());
        Assert.That(view.SelectionName.Text, Is.EqualTo("Browser"));
        Assert.That(view.SelectedConnection, Is.Null);
        string? copied = null;
        view.CopyRequested += text => copied = text;
        view.CopyDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(copied, Does.Contain(@"C:\browser.exe").And.Contain("8.0 KB")
            .And.Contain(Strings.FlightRecorderTrend24Hours).And.Contain("Recorded for 4%"));
    }

    [Test]
    public void RowMenuOffersOnlyWhatTheRowSupports()
    {
        if (BackgroundTrafficUnsupported()) return;
        var view = View(Frame()).BackgroundTraffic;
        var calls = new List<string>();
        view.PropertiesRequested += row => calls.Add("properties " + row.Name);
        view.CopyRequested += row => calls.Add("copy " + row.Name);
        view.UsageRequested += process => calls.Add("usage " + process.ImagePath);
        view.CanShowInUsage = process => process.ImagePath == @"C:\browser.exe";

        foreach (var item in Items(view.DisplayedRows[0], false))
        {
            Assert.That(item.IsEnabled, Is.True);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        Assert.That(calls, Is.EqualTo(new[] { "properties Browser", "copy Browser", @"usage C:\browser.exe" }));
        Assert.That(Items(view.DisplayedRows[1], true).Single().IsEnabled, Is.False, "Usage has no such app.");
        Assert.That(Items(view.DisplayedRows[2], true).Single().IsEnabled, Is.False, "Other apps have no path.");

        MenuItem[] Items(BackgroundTrafficRow row, bool moreOnly) =>
            view.CreateMenu(row, moreOnly).Items.OfType<MenuItem>().ToArray();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WindowReadsRecordedTrafficOnceAndShowsAFailedRead(bool succeeds)
    {
        if (BackgroundTrafficUnsupported()) return;
        using var ui = new TestMainWindow(true);
        var window = ui.Window;
        var reads = 0;
        window.BackgroundTrafficReaderForFixture = (hours, _) =>
        {
            Assert.That(hours, Is.EqualTo(24));
            Interlocked.Increment(ref reads);
            return succeeds ? Task.FromResult(Frame().Result!) : throw new IOException("fixture");
        };
        window.Preferences = window.Preferences with { ConnectionBackgroundHours = 24 };
        window.ConnectionView.Load(window.ConnectionView.Settings with { BackgroundHours = 24 });
        window.ConnectionsTab.IsChecked = true;
        window.RefreshVisiblePresentation();
        var view = window.ConnectionView.BackgroundTraffic;
        TestDispatcher.PumpUntil(() => succeeds
            ? view.DisplayedRows.Count == 3 : view.Notice.Text == Strings.BackgroundTrafficReadFailed);
        window.RefreshVisiblePresentation();
        Assert.That(reads, Is.EqualTo(1), "Another read waits for the one-minute interval.");
    }

    [Test]
    public void WindowShowsBackgroundTrafficAndNavigationReturnsToLiveConnections()
    {
        if (BackgroundTrafficUnsupported()) return;
        using var ui = new TestMainWindow(true);
        var window = ui.Window;
        window.Preferences = window.Preferences with { ConnectionBackgroundHours = 24 };
        window.ConnectionView.Load(window.ConnectionView.Settings with { BackgroundHours = 24 });
        window.ConnectionsTab.IsChecked = true;
        window.SetBackgroundTrafficForFixture(Frame());
        Assert.That(window.ConnectionView.BackgroundTraffic.DisplayedRows, Has.Count.EqualTo(3));
        window.ConnectionView.ShowApp(new ProcessUsage(1, 1, "missing", 0));
        Assert.That((window.ConnectionView.ShowsBackground, window.Preferences.ConnectionBackgroundHours),
            Is.EqualTo((false, 0)));
    }

    private static bool BackgroundTrafficUnsupported()
    {
        if (NetworkSetupBroker.Supported) return false;
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, ConnectionSort.Tcp, BackgroundHours: 24));
        Assert.That((view.ShowsBackground, view.TrafficPeriod.Items.Count), Is.EqualTo((false, 4)),
            "The Store app has no background collection.");
        return true;
    }
}
