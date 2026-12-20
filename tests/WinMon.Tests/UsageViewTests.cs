using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
public sealed class UsageViewTests
{
    [Test]
    [Apartment(ApartmentState.STA)]
    public void CalendarUsageHasCalendarLabelsAndUnknownRunningCounts()
    {
        var view = _view = new UsageView();
        view.ArchiveScope.SelectedIndex = 1;
        var frame = new UsageFrame([App("included", 100)], 1000, 0, Now.Date, Now.Date.AddDays(1), true, false)
            { Archived = true, Notice = "recorded coverage" };
        view.Update(frame);
        Assert.That(view.ResetUsage.IsEnabled, Is.False);
        Assert.That(view.ArchiveScope.IsEnabled, Is.True);
        Assert.That(view.Rows.Items.Cast<UsageDisplayRow>().Single().Processes, Does.Contain(Strings.MissingReading));
        Assert.That(UsageText.PeriodNote(frame),
            Does.Contain("recorded coverage").And.Not.Contain(Strings.UsagePeriodPartial));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void CaptureReportUsesPeriodTotalsAndCurrentSearch()
    {
        var view = _view = new UsageView();
        var frame = new UsageFrame([App("included", 100), App("excluded", 900)], 1000, 0,
            Now.AddMinutes(-2), Now, true, false);
        view.Update(frame);
        view.SearchText = "included";
        var report = view.CaptureReport(frame);
        Assert.That(report, Does.Contain("included").And.Not.Contain("excluded")
            .And.Contain(Strings.UsagePeriodPartial));
    }

    private UsageView? _view;

    [TearDown]
    public void UnloadView()
    {
        _view?.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        _view = null;
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-24T14:00:00Z");

    [Test]
    public void Visible_RanksByTheChosenColumnThenName()
    {
        AppUsage[] apps =
        [
            App("b", 100, 5, null, 1),
            App("a", 100, 9, 2, 3),
            App("c", 300, 1, 1, 2)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(Names(UsageSort.CpuTime), Is.EqualTo(new[] { "c", "a", "b" }), "Ties fall back to the name.");
            Assert.That(Names(UsageSort.Io), Is.EqualTo(new[] { "a", "b", "c" }));
            Assert.That(Names(UsageSort.GpuTime), Is.EqualTo(new[] { "a", "c", "b" }), "No GPU reading ranks last.");
            Assert.That(Names(UsageSort.Processes), Is.EqualTo(new[] { "a", "c", "b" }));
        });

        string[] Names(UsageSort sort)
        {
            return [.. UsageView.Visible(apps, new UsageListSettings(0, sort, false), "").Select(app => app.Name)];
        }
    }

    [Test]
    public void Visible_FiltersBeforeTheTopLimit()
    {
        AppUsage[] apps =
        [
            App("tool", 900) with { ImagePath = @"C:\Tools\tool.exe" },
            App("chrome", 500, isApp: true) with { AppName = "Google Chrome" },
            App("code", 400, isApp: true) with { ImagePath = @"C:\Apps\code.exe" },
            App("edge", 300, isApp: true)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(UsageView.Visible(apps, new UsageListSettings(2, UsageSort.CpuTime, true), "")
                .Select(app => app.Name), Is.EqualTo(new[] { "chrome", "code" }));
            Assert.That(UsageView.Visible(apps, new UsageListSettings(5, UsageSort.CpuTime, false), "google")
                .Select(app => app.Name), Is.EqualTo(new[] { "chrome" }), "Search covers the description.");
            Assert.That(UsageView.Visible(apps, new UsageListSettings(5, UsageSort.CpuTime, false), @"c:\apps")
                .Select(app => app.Name), Is.EqualTo(new[] { "code" }), "Search covers the path.");
        });
    }

    [Test]
    public void Text_FormatsTotalsWithoutDroppingHoursPastADay()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(UsageText.CpuTime(TimeSpan.FromHours(27.5).Ticks), Is.EqualTo("27:30:00"));
                Assert.That(UsageText.CpuTime(-5), Is.EqualTo("0:00:00"));
                Assert.That(UsageText.Bytes(999), Is.EqualTo("999 B"));
                Assert.That(UsageText.Bytes(4_800_000_000), Is.EqualTo("4.8 GB"));
                Assert.That(UsageText.Processes(App("a") with { Lifetimes = 41, Running = 18 }), Is.EqualTo("41 (18)"));
                Assert.That(UsageText.Share(1, 0), Is.EqualTo(Strings.MissingReading));
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Columns_KeepUnitsInTheValues()
    {
        var view = _view = new UsageView();
        view.Update(new UsageFrame([App("example", 100, 4_000_000)],
            1_000, 0, Now, Now, false));
        var headers = (Grid)view.FindName("ColumnHeaders");
        var shareHeader = headers.Children.OfType<TextBlock>().Single(header => Grid.GetColumn(header) == 2);
        var row = (UsageDisplayRow)view.Rows.Items[0];

        Assert.Multiple(() =>
        {
            Assert.That(shareHeader.Text, Is.EqualTo(Strings.UsageShare));
            Assert.That(row.Share, Does.EndWith("%"));
            Assert.That(row.Io, Does.EndWith("MB"));
        });
    }

    [Test]
    public void LastActive_IsNowWithinFiveSecondsOfTheNewestSample()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UsageText.LastActive(new SampleKey(1, Now.AddSeconds(-4)), Now), Is.EqualTo(Strings.UsageNow));
            Assert.That(UsageText.LastActive(new SampleKey(1, Now.AddSeconds(-30)), Now),
                Is.Not.EqualTo(Strings.UsageNow));
            Assert.That(UsageText.LastActive(null, Now), Is.EqualTo(Strings.MissingReading));
        });
    }

    [Test]
    public void Report_ListsTheVisibleAppsAndNotAttributedTime()
    {
        var frame = new UsageFrame([App("a", 600), App("b", 200)], 1_000, 200, Now.AddHours(-1), Now, false);

        var report = UsageText.Report(frame, new UsageListSettings(1, UsageSort.CpuTime, false), "");

        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain("\na\t"));
            Assert.That(report, Does.Not.Contain("\nb\t"), "The Top limit applies to the report too.");
            Assert.That(report, Does.Contain(Strings.UsageNotAttributed + "\t"));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void CaptureUsageExplainsPeriodAndPartialCoverageAndDisablesReset()
    {
        var view = _view = new UsageView();
        var frame = new UsageFrame([App("a", 600)], 1000, 400, Now.AddMinutes(-2), Now, true, false);
        view.Update(frame);
        Assert.Multiple(() =>
        {
            Assert.That(view.ResetUsage.IsEnabled, Is.False);
            Assert.That(view.CopyUsage.IsEnabled, Is.True);
            Assert.That(view.Notice.Text, Does.Contain(Strings.UsagePeriodPartial));
            Assert.That(UsageText.Report(frame, new(0, UsageSort.CpuTime, false), ""), Does.Contain(view.Notice.Text));
        });
        view.Update(frame with { Apps = [], Available = false });
        Assert.Multiple(() =>
        {
            Assert.That(view.Notice.Text, Is.EqualTo(Strings.UsagePeriodUnavailable));
            Assert.That(view.CopyUsage.IsEnabled, Is.False);
            Assert.That(view.NotAttributedCpu.Text, Is.EqualTo(Strings.MissingReading));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ProcessNavigationRevealsUsageBelowTheLimitAndFilters()
    {
        var view = _view = new UsageView();
        var apps = Enumerable.Range(1, 6).Select(i => App("app" + i, 100 - i) with
        {
            Key = "C:\\app" + i + ".exe", ImagePath = "C:\\app" + i + ".exe"
        }).ToArray();
        view.Load(new(5, UsageSort.CpuTime, true));
        view.Update(new UsageFrame(apps, 1000, 0, Now, Now, false));
        view.SearchText = "not-found";
        Assert.That(view.ShowApp(new(6, 6, "app6", 0) { ImagePath = "c:\\APP6.exe" }), Is.True);
        Assert.That((view.Rows.SelectedItem as UsageDisplayRow)?.Key, Is.EqualTo(apps[^1].Key));
        Assert.That(view.Settings.TopCount, Is.Zero);
        Assert.That(view.ShowApp(new(6, 99, "other", 0) { ImagePath = "C:\\other.exe" }), Is.False);
    }

    [Test]
    public void DisplayName_LabelsTheSharedRow()
    {
        Assert.That(UsageText.DisplayName(App(UsageLedger.OtherAppsKey) with { Name = "" }),
            Is.EqualTo(Strings.UsageOtherApps));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ActionBarTracksSelectedAppAcrossRefreshAndFilter()
    {
        var view = _view = new UsageView { CanShowInProcesses = _ => true };
        var first = App("first", 200) with { ImagePath = @"C:\Apps\first.exe" };
        var second = App("second", 100) with { ImagePath = @"C:\Apps\second.exe" };
        view.Update(new UsageFrame([first, second], 300, 0, Now, Now, false));
        Assert.That(view.CopyDetails.IsEnabled, Is.False);

        view.Rows.SelectedItem = view.Rows.Items.Cast<UsageDisplayRow>().Single(row => row.Key == first.Key);
        string? propertiesName = null;
        string? propertiesDetails = null;
        string? copied = null;
        view.PropertiesRequested += (name, details) =>
        {
            propertiesName = name;
            propertiesDetails = details;
        };
        view.CopyRequested += details => copied = details;
        view.Update(new UsageFrame([first with { CpuTicks = 50 }, second with { CpuTicks = 300 }],
            350, 0, Now, Now, false));
        view.Properties.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.CopyDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Multiple(() =>
        {
            Assert.That((view.Rows.SelectedItem as UsageDisplayRow)?.Key, Is.EqualTo(first.Key));
            Assert.That(view.SelectionName.Text, Is.EqualTo("first"));
            Assert.That(propertiesName, Is.EqualTo("first"));
            Assert.That(propertiesDetails, Does.Contain("first"));
            Assert.That(copied, Does.Contain("first"));
            var location = view.CreateMoreMenu()!.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Strings.OpenFileLocation));
            Assert.That(location.IsEnabled, Is.True);
        });

        view.ActionsHidden = true;
        Assert.That(view.ActionBar.Visibility, Is.EqualTo(Visibility.Collapsed));
        view.SearchText = "second";
        Assert.Multiple(() =>
        {
            Assert.That(view.Rows.SelectedItem, Is.Null);
            Assert.That(view.CopyDetails.IsEnabled, Is.False);
            Assert.That(view.Properties.IsEnabled, Is.False);
            Assert.That(view.MoreActions.IsEnabled, Is.False);
            Assert.That(view.CreateMoreMenu(), Is.Null);
            Assert.That(view.ActionBar.Visibility, Is.EqualTo(Visibility.Collapsed));
        });
        view.ActionsHidden = false;
        Assert.That(view.ActionBar.Visibility, Is.EqualTo(Visibility.Visible));

        // The choice survives refreshes while its app is out of the list, and returns with it.
        view.Update(new UsageFrame([first, second with { CpuTicks = 400 }], 600, 0, Now, Now, false));
        view.SearchText = "";
        Assert.Multiple(() =>
        {
            Assert.That((view.Rows.SelectedItem as UsageDisplayRow)?.Key, Is.EqualTo(first.Key));
            Assert.That(view.CopyDetails.IsEnabled, Is.True);
        });
    }

    private static AppUsage App(string name, long cpu = 0, double io = 0, double? gpu = null, int lifetimes = 1,
        bool isApp = false)
    {
        return new AppUsage(name, name, "", "", "", cpu, io, gpu, lifetimes, 0, isApp, null);
    }
}
