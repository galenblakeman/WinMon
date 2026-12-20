using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void StartupMoreOffersOnlyAskAiWhenEnabledForTheSelectedEntry()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var view = window.StartupAppsView;
        view.Update([new StartupEntry("Example", StartupSource.UserRun, "example.exe", "Run")], true);
        view.Rows.SelectedIndex = -1;
        Assert.That(view.CreateMoreMenu(), Is.Null);
        view.Rows.SelectedIndex = 0;
        window.Preferences = window.Preferences with { Ai = window.Preferences.Ai with { Enabled = false } };
        Assert.That(view.CreateMoreMenu(), Is.Null);
        Assert.That(view.MoreActions.Visibility, Is.EqualTo(Visibility.Collapsed));

        window.Preferences = window.Preferences with { Ai = window.Preferences.Ai with { Enabled = true } };
        var item = view.CreateMoreMenu()!.Items.Cast<MenuItem>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(item.Header, Is.EqualTo(Strings.AskAi));
            Assert.That(view.MoreActions.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(view.MoreActions.IsEnabled, Is.True);
        });
    }

    [Test]
    public void StartupActivityPublishesOnlyTheFirstCompleteOpeningWindow()
    {
        using var ui = new UpdateUi(_directory);
        var window = ui.Window;
        var view = window.StartupAppsView;
        const string executable = @"C:Exampleapp.exe";
        var app = new AppUsage("app", "app", executable, "", "", 12_000_000, 3_400_000, null, 1, 0, true, null);
        var reads = 0;
        var load = new StartupLoadCapture(() =>
        {
            reads++;
            return [app];
        });
        ui.Field("_startupCapture").SetValue(window, load);
        view.Update([new StartupEntry("Example", StartupSource.UserRun, executable, "Run")], true);
        var record = typeof(MainWindow).GetMethod("CaptureStartupLoad", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<MonitorSample>>(window);
        var since = window.Session.Usage.Since;

        record(new MonitorSample(since.AddSeconds(119), 0, [], 0));
        Assert.That(AutomationProperties.GetHelpText(view.Rows), Does.Contain(Strings.StartupObserving));
        Assert.That(reads, Is.Zero);

        record(new MonitorSample(since.AddSeconds(120), 0, [], 0));
        var observed = AutomationProperties.GetHelpText(view.Rows);
        Assert.That(observed, Does.Contain(Strings.Format(Strings.StartupObservedWindowFormat, 120d)));
        record(new MonitorSample(since.AddSeconds(121), 0, [], 0));
        Assert.That(AutomationProperties.GetHelpText(view.Rows), Is.EqualTo(observed));
        Assert.That(reads, Is.EqualTo(1));
    }

    [Test]
    public void StartupKeyboardMenuUsesTheSelectedRowAndSuppressesOpeningWithoutOne()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var view = new StartupAppsView();
        var viewRows = view.Rows;
        view.Update(
        [
            new StartupEntry("Alpha", StartupSource.UserRun, "alpha.exe", "Run"),
            new StartupEntry("Beta", StartupSource.UserRun, "beta.exe", "Run")
        ], true);
        viewRows.SelectedIndex = -1;
        Assert.That(OpenMenu().Handled, Is.True);

        viewRows.SelectedIndex = 1;
        (string Name, string Details)? properties = null;
        string? copied = null;
        var managementRequests = 0;
        view.PropertiesRequested += (name, details) => properties = (name, details);
        view.CopyRequested += details => copied = details;
        view.ManageRequested += () => managementRequests++;

        Assert.That(OpenMenu().Handled, Is.False);
        var items = viewRows.ContextMenu.Items.OfType<MenuItem>().ToArray();
        Assert.That(items.Select(item => item.Header), Is.EqualTo(new[]
            { Strings.Properties, Strings.CopyDetails, Strings.StartupManageInWindows }));
        viewRows.SelectedIndex = 0;
        foreach (var item in items) item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.Multiple(() =>
        {
            Assert.That(properties?.Name, Is.EqualTo("Beta"));
            Assert.That(properties?.Details, Does.Contain("beta.exe").And.Not.Contain("alpha.exe"));
            Assert.That(copied, Is.EqualTo(properties?.Details));
            Assert.That(managementRequests, Is.EqualTo(1));
        });

        ContextMenuEventArgs OpenMenu()
        {
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null, [viewRows, true, -1d, -1d], null)!;
            viewRows.RaiseEvent(args);
            return args;
        }
    }

    [Test]
    [Category("Integration")]
    public void ReturningFromStartupSettingsDuringInventoryReadRefreshesAgain()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        ui.Window.StartupInventoryReaderForFixture = () =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 1)
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("The first startup inventory read was not released.");
            }
            return new StartupInventoryResult(
                [new StartupEntry("Example", StartupSource.UserRun, "example.exe", "Run",
                    State: read == 1 ? StartupState.Enabled : StartupState.Disabled)], true);
        };

        var first = ui.Window.RefreshStartupAppsForFixtureAsync();
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            ui.Window.ReturnFromStartupSettingsForFixture();
            release.Set();
            FinishWindowCheck(first);
            Assert.Multiple(() =>
            {
                Assert.That(reads, Is.EqualTo(2));
                Assert.That(ui.Window.StartupAppsView.StartupEnabledValue.Text, Is.EqualTo("0"));
                Assert.That(ui.Window.StartupAppsView.StartupDisabledValue.Text, Is.EqualTo("1"));
            });
        }
        finally
        {
            release.Set();
        }
    }

    [Test]
    public void PartialStartupInventoryMarksTheVisibleCounts()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        ui.Window.StartupAppsView.Update([], false);
        Assert.Multiple(() =>
        {
            Assert.That(ui.Window.StartupAppsView.StartupPartialValue.Text,
                Does.StartWith(Strings.StartupPartialLabel));
            Assert.That(ui.Window.StartupAppsView.StartupCounts.ToolTip,
                Is.EqualTo(Strings.StartupInventoryPartial));
        });

        ui.Window.StartupAppsView.Update([], true);
        Assert.Multiple(() =>
        {
            Assert.That(ui.Window.StartupAppsView.StartupPartialValue.Text, Is.Empty);
            Assert.That(ui.Window.StartupAppsView.StartupCounts.ToolTip, Is.Null);
        });
    }

    [Test]
    public void StartupInventoryReadFailureClearsStaleRowsAndMarksTheInventoryPartial()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var view = ui.Window.StartupAppsView;
        view.Update([new StartupEntry("Example", StartupSource.UserRun, "example.exe", "Run")], true);
        Assert.That(view.Rows.Items.Count, Is.EqualTo(1));
        ui.Window.StartupInventoryReaderForFixture = () => throw new IOException("Fixture inventory is unavailable.");

        FinishWindowCheck(ui.Window.RefreshStartupAppsForFixtureAsync());

        Assert.Multiple(() =>
        {
            Assert.That(view.Rows.Items, Is.Empty);
            Assert.That(view.StartupCounts.ToolTip, Is.EqualTo(Strings.StartupInventoryPartial));
        });
    }

    [Test]
    public void StartupStatusFilterCombinesWithSearchAndCountsVisibleRows()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var view = ui.Window.StartupAppsView;
        view.Update(
        [
            new StartupEntry("Alpha", StartupSource.UserRun, "alpha.exe", "Run", State: StartupState.Enabled),
            new StartupEntry("Beta", StartupSource.UserRun, "beta.exe", "Run", State: StartupState.Disabled),
            new StartupEntry("Gamma", StartupSource.UserRun, "gamma.exe", "Run", State: StartupState.Unknown)
        ], true);

        view.StatusFilter.SelectedIndex = 2;
        Assert.Multiple(() =>
        {
            Assert.That(view.Rows.Items.Count, Is.EqualTo(1));
            Assert.That(view.StartupTotalValue.Text, Is.EqualTo("1"));
            Assert.That(view.StartupDisabledValue.Text, Is.EqualTo("1"));
            Assert.That(ui.Window.Preferences.StartupStatusFilter, Is.EqualTo(2));
            Assert.That(view.Rows.SelectedItem, Is.Null);
        });

        view.SearchText = "Alpha";
        Assert.That(view.Rows.Items.Count, Is.Zero);
        Assert.That(view.Rows.SelectedItem, Is.Null);
        view.StatusFilter.SelectedIndex = 0;
        Assert.Multiple(() =>
        {
            Assert.That(view.Rows.Items.Count, Is.EqualTo(1));
            Assert.That(view.StartupEnabledValue.Text, Is.EqualTo("1"));
        });
        view.SearchText = "";
        view.StatusFilter.SelectedIndex = 1;
        Assert.That(view.Rows.Items.Count, Is.EqualTo(1));
        Assert.That(view.StartupEnabledValue.Text, Is.EqualTo("1"));
        view.StatusFilter.SelectedIndex = 3;
        Assert.That(view.Rows.Items.Count, Is.EqualTo(1));
        Assert.That(view.StartupUnknownValue.Text, Is.EqualTo("1"));
    }
}
