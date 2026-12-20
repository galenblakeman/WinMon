using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;
using Path = System.Windows.Shapes.Path;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SetUICulture("en")]
public sealed class ServicesViewTests
{
    [Test]
    public void CaptureReportUsesDisplayedHistoricalServicesAndReportsUnavailableHistory()
    {
        var view = new ServicesView();
        view.RestoreFilters(0, 0, false);
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], true);
        Assert.That(view.CaptureReport(), Does.Contain("agent").And.Contain(Strings.ProcessHistoricalView)
            .And.Contain(Strings.ServiceHostOnly));
        view.Update(null, [], true);
        Assert.That(view.CaptureReport(), Does.Contain(Strings.HistorySelectedUnavailable).And.Not.Contain("agent"));
    }

    [Test]
    public void ServiceFiltersRestoreWithoutEventsAndNotifyUserChangesIncludingSortFallback()
    {
        var view = new ServicesView { TopServiceCount = 0 };
        var changes = 0;
        view.FiltersChanged += () => changes++;
        view.RestoreFilters(3, 2, false);
        Assert.Multiple(() =>
        {
            Assert.That(view.SortColumn, Is.EqualTo(3));
            Assert.That(view.StatusFilterIndex, Is.EqualTo(2));
            Assert.That(view.IncludeWorkers, Is.False);
            Assert.That(changes, Is.Zero);
        });
        view.TopServiceCount = 5;
        Assert.That(view.SortColumn, Is.Zero, "Name sorting is only available with All.");
        Assert.That(changes, Is.EqualTo(1));
        ((ComboBox)view.FindName("Sort")).SelectedIndex = 1;
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 1;
        ((CheckBox)view.FindName("Workers")).IsChecked = true;
        Assert.That(changes, Is.EqualTo(4));
        view.TopServiceCount = 10;
        Assert.That(changes, Is.EqualTo(4), "Rebuilding sort labels must not emit transient selections.");
        Assert.That(view.SortColumn, Is.EqualTo(1));
    }

    [Test]
    public void MetricTicksNotifyChangedCellsWithoutRefreshingPinBindings()
    {
        var view = new ServicesView();
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], false);
        var row = ((ListBox)view.FindName("Rows")).Items.Cast<ServiceDisplayRow>()
            .Single(r => r.Service?.Name == "agent");
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        frame = SelectionFrame(2, 70);
        view.Update(frame, [frame], false);
        Assert.That(changed, Does.Contain(nameof(ServiceDisplayRow.Cpu)));
        Assert.That(changed, Does.Not.Contain(string.Empty).And.Not.Contain(nameof(ServiceDisplayRow.PinIcon))
            .And.Not.Contain(nameof(ServiceDisplayRow.PinAccessibleName)));
        changed.Clear();
        row.RefreshPinLabels();
        Assert.That(changed,
            Is.EqualTo(new[] { nameof(ServiceDisplayRow.PinLabel), nameof(ServiceDisplayRow.PinAccessibleName) }));
    }

    [Test]
    public void PinsPrecedeRankingWithoutDuplicatesAndRespectFilters()
    {
        var frame = SelectionFrame(1, 80);
        var view = new ServicesView { TopServiceCount = 5 };
        view.Update(frame, [frame], false);
        view.RestorePins(["other24"]);
        var rows = (ListBox)view.FindName("Rows");

        ServiceDisplayRow[] Shown()
        {
            return rows.Items.Cast<ServiceDisplayRow>().ToArray();
        }

        Assert.That(Shown(), Has.Length.EqualTo(6), "Pins do not consume the ranked limit.");
        Assert.That(Shown()[0].Service!.Name, Is.EqualTo("other24"));
        Assert.That(Shown()[1].RankedLabel, Is.Not.Empty);
        Assert.That(Shown().Select(r => r.Key).Distinct().Count(), Is.EqualTo(6));
        var changed = 0;
        view.PinsChanged += () => changed++;
        view.TogglePin(Shown().Single(r => r.Service?.Name == "agent"));
        Assert.That(view.SavedPins, Is.EqualTo(new[] { "other24", "agent" }));
        view.PinnedOnly = true;
        Assert.That(Shown().Select(r => r.Service!.Name), Is.EqualTo(view.SavedPins));
        Assert.That(Shown().All(r => r.Pinned && r.RankedLabel.Length == 0), Is.True);
        view.SearchText = "Build";
        Assert.That(Shown().Single().Service!.Name, Is.EqualTo("agent"));
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 2;
        Assert.That(Shown(), Is.Empty);
        Assert.That(((TextBlock)view.FindName("Notice")).Text, Is.EqualTo(Strings.NoPinnedServicesMatch));
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 0;
        view.TogglePin(Shown().Single());
        Assert.That(Shown(), Is.Empty);
        Assert.That(changed, Is.EqualTo(2));
    }

    [Test]
    public void PinsFollowServiceNamesAcrossStopRestartAndHistoricalFrames()
    {
        var view = new ServicesView { PinnedOnly = true };
        view.RestorePins(["AGENT"]);
        var rows = (ListBox)view.FindName("Rows");
        foreach (var frame in new[]
                 {
                     SelectionFrame(1, 80), SelectionFrame(2, 0, 1),
                     SelectionFrame(3, 10, pid: 99, created: 999), SelectionFrame(1, 80)
                 })
        {
            view.Update(frame, [frame], true);
            var row = rows.Items.Cast<ServiceDisplayRow>().Single();
            Assert.That(row.Service!.Name, Is.EqualTo("agent"));
            Assert.That(row.Pinned, Is.True);
            Assert.That(row.PinIcon, Is.SameAs(ButtonIcon.PinFilled));
        }

        view.Update(null, [], false);
        Assert.That(rows.Items, Is.Empty);
        Assert.That(view.SavedPins, Is.EqualTo(new[] { "AGENT" }), "Missing data must not remove saved pins.");
    }

    [Test]
    public void SharedServicePinsPromoteOneHostAndWorkersKeepTheirProcessIcons()
    {
        var frame = SelectionFrame(1, 80);
        var group = frame.Groups[0] with
        {
            Services = [frame.Groups[0].Services[0], new("shared", "Shared service", 4, 10, 1)],
            Processes = [frame.Groups[0].Host!, ServiceRankingTests.P(99, 999, 1, 10, 10)]
        };
        frame = frame with { Groups = [group, .. frame.Groups.Skip(1)] };
        var view = new ServicesView();
        view.Update(frame, [frame], false);
        view.ExpandGroup(group.Key);
        var rows = (ListBox)view.FindName("Rows");
        var child = rows.Items.Cast<ServiceDisplayRow>().Single(r => r.Service?.Name == "shared");
        Assert.That(child.CanPin, Is.True);
        view.TogglePin(child);
        var header = rows.Items.Cast<ServiceDisplayRow>().First();
        Assert.That(header.Group, Is.SameAs(group));
        Assert.That(header.Pinned, Is.True);
        Assert.That(header.PinLabel, Is.EqualTo(Strings.UnpinServiceHost));
        Assert.That(rows.Items.Cast<ServiceDisplayRow>().Count(r => r.Key == group.Key), Is.EqualTo(1));
        view.TogglePin(header);
        Assert.That(view.SavedPins, Is.Empty);
        view.TogglePin(header);
        Assert.That(view.SavedPins, Is.EqualTo(new[] { "agent", "shared" }));
        var worker = rows.Items.Cast<ServiceDisplayRow>().First(r => !r.CanPin);
        Assert.That(worker.IconVisibility, Is.EqualTo(Visibility.Visible));
        Assert.That(worker.PinVisibility, Is.EqualTo(Visibility.Collapsed));
        view.TogglePin(worker);
        Assert.That(view.SavedPins, Has.Length.EqualTo(2));
    }

    [Test]
    public void AllShowsMoreThanFiftyGroupsAndKeepsFiltersAndCountEvents()
    {
        var groups = Enumerable.Range(1, 75).Select(i =>
        {
            var host = ServiceRankingTests.P(i, 100, i, i * 1_000_000, (ulong)i);
            return new ServiceGroup($"host:{i}:100", [new($"s{i}", $"Service {i}", 4, i, 1)], host, [host]);
        }).ToArray();
        var frame = ServiceRankingTests.Frame(1, groups[0].Host!) with { Groups = groups };
        var view = new ServicesView();
        view.Update(frame, [frame], false);
        var rows = (ListBox)view.FindName("Rows");
        Assert.That(rows.Items.Count, Is.EqualTo(20));
        view.TopServiceCount = 0;
        Assert.That(rows.Items.Count, Is.EqualTo(75));
        Assert.That(((ServiceDisplayRow)rows.Items[0]).Service?.Name, Is.EqualTo("s75"));
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 2;
        Assert.That(rows.Items.Count, Is.Zero);
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 0;
        Assert.That(rows.Items.Count, Is.EqualTo(75));
        view.TopServiceCount = 5;
        Assert.That(rows.Items.Count, Is.EqualTo(5));
    }

    [Test]
    public void HiddenActionBarReclaimsSpaceAndPreservesSelectionAcrossRefresh()
    {
        var view = new ServicesView();
        var bar = (Border)view.FindName("ActionBar");
        Assert.That(bar.Visibility, Is.EqualTo(Visibility.Visible));
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], false);
        var rows = (ListBox)view.FindName("Rows");
        rows.SelectedItem = rows.Items.Cast<ServiceDisplayRow>().Single(r => r.Service?.Name == "agent");
        bar.Measure(new Size(1000, double.PositiveInfinity));
        var originalHeight = bar.DesiredSize.Height;
        Assert.That(bar.Visibility, Is.EqualTo(Visibility.Visible));
        view.ActionsHidden = true;
        frame = SelectionFrame(2, 70);
        view.Update(frame, [frame], false);
        bar.Measure(new Size(1000, double.PositiveInfinity));
        Assert.Multiple(() =>
        {
            Assert.That(bar.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(bar.DesiredSize.Height, Is.Zero);
            Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo("Build Agent"));
        });
        view.ActionsHidden = false;
        bar.Measure(new Size(1000, double.PositiveInfinity));
        Assert.That(bar.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(bar.DesiredSize.Height, Is.EqualTo(originalHeight));
        string? copied = null;
        view.CopyRequested += text => copied = text;
        ((Button)view.FindName("CopyDetails")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(copied, Does.Contain("Build Agent (agent)"));
        rows.SelectedItem = null;
        Assert.That(bar.Visibility, Is.EqualTo(Visibility.Visible));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NoSelectionRespectsVisibilityPreferenceAndDisablesActions(bool hidden)
    {
        var view = new ServicesView { ActionsHidden = hidden };
        view.Update(null, [], false);
        var bar = (Border)view.FindName("ActionBar");
        bar.Measure(new Size(1000, double.PositiveInfinity));
        Assert.Multiple(() =>
        {
            Assert.That(bar.Visibility, Is.EqualTo(hidden ? Visibility.Collapsed : Visibility.Visible));
            Assert.That(bar.DesiredSize.Height, hidden ? Is.Zero : Is.GreaterThan(0));
            Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo(Strings.SelectService));
            foreach (var name in new[] { "Properties", "CopyDetails", "MoreActions" })
                Assert.That(((Button)view.FindName(name)).IsEnabled, Is.False, name);
            Assert.That(view.CreateMoreMenu(), Is.Null);
        });
        view.ActionsHidden = !hidden;
        Assert.That(bar.Visibility, Is.EqualTo(hidden ? Visibility.Visible : Visibility.Collapsed));
    }

    [Test]
    public void RankingHeaders_SwitchOrderAndKeepDropdownAndIndicatorInSync()
    {
        var groups = new[]
        {
            ServiceRankingTests.Frame(1, ServiceRankingTests.P(1, 100, 90, 1, 1)).Groups[0],
            ServiceRankingTests.Frame(1, ServiceRankingTests.P(2, 200, 1, 2, 900)).Groups[0],
            ServiceRankingTests.Frame(1, ServiceRankingTests.P(3, 300, 2, 900, 2)).Groups[0]
        };
        var frame = ServiceRankingTests.Frame(1, groups[0].Host!) with { Groups = groups };
        var view = new ServicesView();
        view.Update(frame, [frame], false);
        var rows = (ListBox)view.FindName("Rows");
        var sort = (ComboBox)view.FindName("Sort");
        var headers = new[] { "CpuHeader", "MemoryHeader", "IoHeader" }.Select(name => (TextBlock)view.FindName(name))
            .ToArray();
        foreach (var index in new[] { 1, 2, 0 })
        {
            headers[index].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0,
                MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Assert.That(sort.SelectedIndex, Is.EqualTo(index));
            Assert.That(((ServiceDisplayRow)rows.Items[0]).Group.Host!.ProcessId, Is.EqualTo(index + 1));
            Assert.That(headers.Select(h => h.Text.EndsWith('▾')),
                Is.EqualTo(Enumerable.Range(0, 3).Select(i => i == index)));
            Assert.That(headers[index].FontWeight, Is.EqualTo(FontWeights.SemiBold));
        }

        sort.SelectedIndex = 2;
        Assert.That(headers[2].Text.EndsWith('▾'), Is.True);
        Assert.That(headers.Take(2).Any(h => h.Text.EndsWith('▾')), Is.False);
        Assert.That(((ServiceDisplayRow)rows.Items[0]).Group.Host!.ProcessId, Is.EqualTo(3));
    }

    [Test]
    public void NameSort_IsAvailableForAllAndRestoresMetricSortForFiniteTop()
    {
        var groups = new[]
        {
            new ServiceGroup("service:z", [new("z", "Zulu", 4, 0, 1)], null, []),
            new ServiceGroup("service:a", [new("a", "Alpha", 4, 0, 1)], null, []),
            new ServiceGroup("service:b", [new("b", "Bravo", 4, 0, 1)], null, [])
        };
        var frame = ServiceRankingTests.Frame(1, ServiceRankingTests.P(1, 100, 1, 1, 1)) with { Groups = groups };
        var view = new ServicesView();
        view.Update(frame, [frame], false);
        var sort = (ComboBox)view.FindName("Sort");
        var rows = (ListBox)view.FindName("Rows");
        Assert.That(sort.Items.Count, Is.EqualTo(3));
        view.TopServiceCount = 0;
        Assert.That(sort.Items.Cast<string>().Last(), Is.EqualTo(Strings.ServiceName));
        sort.SelectedIndex = 3;
        Assert.That(rows.Items.Cast<ServiceDisplayRow>().Select(r => r.Service?.Name),
            Is.EqualTo(new[] { "a", "b", "z" }));
        view.TopServiceCount = 5;
        Assert.That(sort.Items.Count, Is.EqualTo(3));
        Assert.That(sort.SelectedIndex, Is.EqualTo(0));
    }

    [Test]
    public void ContextMenu_SelectsRowAndCapturesTargetsAcrossSelectionChanges()
    {
        var view = new ServicesView();
        string? captureTarget = null;
        view.CaptureRuleRequested += name => captureTarget = name;
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], false);
        var rows = (ListBox)view.FindName("Rows");
        var target = rows.Items.Cast<ServiceDisplayRow>().Single(r => r.Service?.Name == "agent");
        var menu = view.CreateServiceMenu(target)!;
        Assert.That(rows.SelectedItem, Is.SameAs(target));
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Assert.That(items.Select(i => i.Header), Is.EqualTo(new[]
        {
            Strings.ViewServiceProcess, Strings.Properties,
            Strings.CopyDetails, Strings.CopyHistory, Strings.CaptureAddRuleMenu, Strings.StartService,
            Strings.StopService, Strings.RestartService
        }));
        Assert.That(items.All(i => i.Icon is Path), Is.True);
        Assert.That(items.Select(i => i.IsEnabled), Is.EqualTo(new[] { true, true, true, true, true, false, true, true }));
        rows.SelectedIndex = 1;
        ProcessUsage? process = null;
        ServiceObservation? service = null;
        string? copy = null;
        (string? Name, string? Details) properties = default;
        view.ProcessRequested += p => process = p;
        view.ActionRequested += (s, _, _) => service = s;
        view.CopyRequested += text => copy = text;
        view.PropertiesRequested += (name, details) => properties = (name, details);
        items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        items[4].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        items[7].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(process, Is.SameAs(frame.Groups[0].Host));
        Assert.That(service?.Name, Is.EqualTo("agent"));
        Assert.That(captureTarget, Is.EqualTo("agent"));
        Assert.That(copy, Does.Contain("Build Agent (agent)"));
        Assert.That(properties, Is.EqualTo((target.Name, copy)));
    }

    [Test]
    public void CopyHistoryFollowsServiceAcrossHostChangesThroughTheSelectedMoment()
    {
        var view = new ServicesView();
        var running = SelectionFrame(1, 10);
        var stopped = SelectionFrame(2, 0, 1, 0);
        var restarted = SelectionFrame(3, 30, pid: 70, created: 200);
        view.Update(restarted, [running, stopped, restarted], true);
        var row = ((ListBox)view.FindName("Rows")).Items.Cast<ServiceDisplayRow>()
            .Single(r => r.Service?.Name == "agent");
        var copy = view.CreateServiceMenu(row)!.Items.OfType<MenuItem>()
            .Single(i => Equals(i.Header, Strings.CopyHistory));
        var later = SelectionFrame(4, 90, pid: 99, created: 300);
        view.Update(later, [running, stopped, restarted, later], true);
        string? text = null;
        view.CopyRequested += report => text = report;

        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.That(text, Does.Contain("Build Agent (agent)").And.Contain("PID 10").And.Contain("Stopped")
            .And.Contain("PID 70").And.Contain("3/3 samples available").And.Not.Contain("PID 99"));
    }

    [Test]
    public void ServiceHistoryOmitsIntermediateChangesAndResumesAfterMissingObservations()
    {
        var frames = Enumerable.Range(1, 8).Select(second => SelectionFrame(second, 10, pid: 100 + second)).ToArray();
        var unavailable = SelectionFrame(9, 10, pid: 109) with { Available = false };
        var returned = SelectionFrame(10, 10, pid: 108);
        var text = RowHistoryText.Service("Build Agent", "AGENT", returned.Groups[0].Key, null,
            [.. frames, unavailable, returned]);

        Assert.That(text, Does.Contain("9/10 samples available").And.Contain("PID 101").And.Contain("PID 105")
            .And.Contain(Strings.Format(Strings.RowHistoryOmitted, 3)).And.Contain("PID 108")
            .And.Not.Contain("PID 106").And.Not.Contain("PID 109").And.Contain(Strings.ServiceHostOnly));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void ContextMenu_DisablesServiceControlsForHistoryOrBusy(bool historical, bool busy)
    {
        var view = new ServicesView();
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], historical);
        view.SetBusy(busy);
        var row = ((ListBox)view.FindName("Rows")).Items.Cast<ServiceDisplayRow>().First();
        var items = view.CreateServiceMenu(row)!.Items.OfType<MenuItem>().ToArray();
        Assert.That(items.Take(4).All(i => i.IsEnabled), Is.True);
        Assert.That(items.Skip(4).All(i => !i.IsEnabled), Is.True);
    }

    [Test]
    public void ContextMenu_RejectsHostReplacementOrUnavailableDataAfterOpening()
    {
        var view = new ServicesView();
        var frame = SelectionFrame(1, 80);
        view.Update(frame, [frame], false);
        var row = ((ListBox)view.FindName("Rows")).Items.Cast<ServiceDisplayRow>().First();
        var restart = view.CreateServiceMenu(row)!.Items.OfType<MenuItem>().Last();
        var count = 0;
        view.ActionRequested += (_, _, _) => count++;
        var replacement = SelectionFrame(2, 80, created: 999);
        view.Update(replacement, [replacement], false);
        restart.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(count, Is.Zero);
        view.Update(null, [], false);
        restart.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(count, Is.Zero);
    }

    [Test]
    public void ContextMenu_WorkerAndSharedHostHaveNoServiceControls()
    {
        var view = new ServicesView();
        view.CaptureRuleRequested += _ => Assert.Fail("A shared host or worker cannot identify one service.");
        var frame = SelectionFrame(1, 80);
        var group = frame.Groups[0];
        group = group with { Services = [.. group.Services, new("second", "Second Service", 4, 10, 1)] };
        frame = frame with { Groups = [group] };
        view.Update(frame, [frame], false);
        view.ExpandAll();
        var rows = (ListBox)view.FindName("Rows");
        var host = rows.Items.Cast<ServiceDisplayRow>().First();
        Assert.That(view.CreateServiceMenu(host)!.Items.OfType<MenuItem>().Skip(4).Any(i => i.IsEnabled), Is.False);
        var service = rows.Items.Cast<ServiceDisplayRow>().Single(r => r.Service?.Name == "agent");
        Assert.That(view.CreateServiceMenu(service)!.Items.OfType<MenuItem>().Select(item => item.Header),
            Does.Contain(Strings.CaptureAddRuleMenu));
        Assert.That(view.CreateServiceMenu(service)!.Items.OfType<MenuItem>().Last().IsEnabled, Is.True);
        frame = SelectionFrame(2, 80);
        view.Update(frame, [frame], false);
        view.ExpandAll();
        var worker = rows.Items.Cast<ServiceDisplayRow>().Single(r => r.Key == "process:10:100");
        Assert.That(view.CreateServiceMenu(worker)!.Items.OfType<MenuItem>().Skip(4).Any(i => i.IsEnabled), Is.False);
    }

    [Test]
    public void ActionBar_KeepsOffRankService_AndUsesFreshStatusAndHostForActions()
    {
        var view = new ServicesView();
        view.TopServiceCount = 5;
        var first = SelectionFrame(1, 80);
        view.Update(first, [first], false);
        var rows = (ListBox)view.FindName("Rows");
        rows.SelectedIndex = 0;
        var history = new[] { first }.Concat(Enumerable.Range(2, 6).Select(i => SelectionFrame(i, 0))).ToArray();
        view.Update(history[^1], history, false);
        Assert.That(rows.Items.Cast<ServiceDisplayRow>().Any(r => r.Service?.Name == "agent"), Is.False);
        Assert.That(rows.SelectedItem, Is.Null);
        Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo("Build Agent"));
        string? copied = null;
        view.CopyRequested += text => copied = text;
        ((Button)view.FindName("CopyDetails")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(copied, Does.Contain("Build Agent (agent)").And.Contain("CPU: 0.0%"));
        Assert.That(copied, Does.Contain($"PID {history[^1].Groups[0].Host!.ProcessId}"));
        ServiceObservation? actedService = null;
        ProcessUsage? actedHost = null;
        view.ActionRequested += (service, host, _) =>
        {
            actedService = service;
            actedHost = host;
        };
        ServiceAction(view, Strings.RestartService)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(actedService?.Name, Is.EqualTo("agent"));
        Assert.That(actedHost, Is.SameAs(history[^1].Groups[0].Host));

        var stopped = SelectionFrame(8, 0, 1);
        view.Update(stopped, [stopped], false);
        Assert.That(((TextBlock)view.FindName("SelectionStatus")).Text, Is.EqualTo(Strings.ServiceStopped));
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.False);
        Assert.That(ServiceAction(view, Strings.StartService)!.IsEnabled, Is.True);
        ServiceAction(view, Strings.StartService)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(actedService?.State, Is.EqualTo(1));
        Assert.That(actedHost, Is.Null);
        ((Button)view.FindName("CopyDetails")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(copied, Does.Contain(Strings.ServiceStopped));

        var restarted = SelectionFrame(9, 0, pid: 99, created: 900);
        view.Update(restarted, [restarted], false);
        ServiceAction(view, Strings.RestartService)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(actedHost?.ProcessId, Is.EqualTo(99));
        Assert.That(actedHost?.CreationTicks, Is.EqualTo(900));
        string? propertyName = null, propertyDetails = null;
        view.PropertiesRequested += (name, details) => (propertyName, propertyDetails) = (name, details);
        ((Button)view.FindName("Properties")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(propertyName, Is.EqualTo("Build Agent"));
        Assert.That(propertyDetails, Does.Contain("Build Agent (agent)"));
    }

    [Test]
    public void OffRankSelection_DisablesDuringHistoryAndUnavailableData_AndRestoresVisibleSelection()
    {
        var view = new ServicesView();
        view.TopServiceCount = 5;
        var first = SelectionFrame(1, 80);
        view.Update(first, [first], false);
        var rows = (ListBox)view.FindName("Rows");
        rows.SelectedIndex = 0;
        var hidden = SelectionFrame(2, 0);
        view.Update(hidden, [hidden], true);
        Assert.That(rows.SelectedItem, Is.Null);
        var historicalStop = ServiceAction(view, Strings.StopService)!;
        Assert.That(historicalStop.IsEnabled, Is.False);
        var actions = 0;
        view.ActionRequested += (_, _, _) => actions++;
        historicalStop.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        view.Update(null, [], false);
        Assert.That(view.CreateMoreMenu(), Is.Null);
        Assert.That(actions, Is.Zero);
        view.Update(hidden, [hidden], false);
        var liveStop = ServiceAction(view, Strings.StopService)!;
        Assert.That(liveStop.IsEnabled, Is.True);
        view.SetBusy(true);
        liveStop.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(actions, Is.Zero);
        view.SetBusy(false);
        view.TopServiceCount = 20;
        Assert.That(((ServiceDisplayRow)rows.SelectedItem).Service?.Name, Is.EqualTo("agent"));
        rows.SelectedItem = rows.Items.Cast<ServiceDisplayRow>().First(r => r.Service?.Name == "other20");
        Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo("Other 20"));
        view.Update(hidden with { Groups = [] }, [], false);
        Assert.That(view.CreateMoreMenu(), Is.Null);
        Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo(Strings.SelectService));
    }

    [Test]
    public void SharedServiceSelection_SurvivesOffRankHost_AndTargetsOnlyTheSelectedService()
    {
        var view = new ServicesView();
        view.TopServiceCount = 5;
        var first = Shared(SelectionFrame(1, 80));
        view.Update(first, [first], false);
        view.ExpandGroup(first.Groups[0].Key);
        var rows = (ListBox)view.FindName("Rows");
        rows.SelectedItem = rows.Items.Cast<ServiceDisplayRow>().First(r => r.Service?.Name == "peer");
        var hidden = Shared(SelectionFrame(2, 0));
        view.Update(hidden, [hidden], false);
        Assert.That(rows.SelectedItem, Is.Null);
        Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo("Peer service"));
        ServiceObservation? target = null;
        view.ActionRequested += (service, _, _) => target = service;
        ServiceAction(view, Strings.StopService)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(target?.Name, Is.EqualTo("peer"));

        static ServiceFrame Shared(ServiceFrame frame)
        {
            return frame with
            {
                Groups =
                [
                    frame.Groups[0] with
                    {
                        Services = [frame.Groups[0].Services[0], new("peer", "Peer service", 4, 10, 1)]
                    },
                    .. frame.Groups.Skip(1)
                ]
            };
        }
    }

    [Test]
    public void ProcessSelection_DoesNotFollowAReusedPid()
    {
        var view = new ServicesView();
        var first = SelectionFrame(1, 80);
        view.Update(first, [first], false);
        view.ExpandGroup(first.Groups[0].Key);
        var rows = (ListBox)view.FindName("Rows");
        rows.SelectedItem = rows.Items.Cast<ServiceDisplayRow>().First(r => r.Key == "process:10:100");
        var replacement = SelectionFrame(2, 80, created: 900);
        view.Update(replacement, [replacement], false);
        Assert.That(((Button)view.FindName("Properties")).IsEnabled, Is.False);
        Assert.That(((TextBlock)view.FindName("Summary")).Text, Is.EqualTo(Strings.SelectService));
    }

    private static ServiceFrame SelectionFrame(int second, double cpu, uint state = 4, int pid = 10, long created = 100)
    {
        var host = state == 1 ? null : ServiceRankingTests.P(pid, created, cpu, cpu * 100, 100);
        var agent = new ServiceGroup(host is null ? "service:agent" : $"host:{pid}:{created}",
            [new("agent", "Build Agent", state, host?.ProcessId ?? 0, 1)], host, host is null ? [] : [host]);
        var others = Enumerable.Range(20, 5).Select(i =>
        {
            var process = ServiceRankingTests.P(i, 200, 10, 100, 100);
            return new ServiceGroup($"host:{i}:200", [new($"other{i}", $"Other {i}", 4, i, 1)], process, [process]);
        });
        return ServiceRankingTests.Frame(second, ServiceRankingTests.P(1, 100, 0, 0, 0)) with
        {
            Groups = [agent, .. others]
        };
    }

    [Test]
    public void TopLimit_CountsHostsOnly_AndFiltersBeforeTakingTheTopRows()
    {
        var groups = Enumerable.Range(1, 27).Select(i =>
        {
            var host = ServiceRankingTests.P(i, 100, i, i * 1_000_000, (ulong)i);
            var worker = ServiceRankingTests.P(100 + i, 200, i, i * 1_000_000, (ulong)i);
            return new ServiceGroup($"host:{i}:100", [new($"s{i}", $"Service {i}", i == 1 ? 1u : 4u, i, 1)], host,
                [host, worker]);
        }).ToArray();
        var frame = ServiceRankingTests.Frame(1, groups[0].Host!) with { Groups = groups };
        var view = new ServicesView();
        view.Update(frame, [frame], false);
        var rows = (ListBox)view.FindName("Rows");
        Assert.That(view.TopServiceCount, Is.EqualTo(20));
        Assert.That(rows.Items.Count, Is.EqualTo(20));
        Assert.That(rows.Items.Cast<ServiceDisplayRow>().Last().Group.Host!.ProcessId, Is.EqualTo(8));
        view.ExpandGroup("host:27:100");
        Assert.That(rows.Items.Count, Is.EqualTo(22), "Two child processes do not consume the host limit.");
        view.TopServiceCount = 5;
        Assert.That(rows.Items.Count, Is.EqualTo(7));
        view.SearchText = "s1";
        Assert.That(rows.Items.Cast<ServiceDisplayRow>().All(r => r.Group.Services[0].Name.StartsWith("s1")), Is.True);
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 2;
        Assert.That(rows.Items.Count, Is.EqualTo(1), "A stopped service below the original limit is still found.");
        Assert.That(((ServiceDisplayRow)rows.Items[0]).Group.Services[0].Name, Is.EqualTo("s1"));
        view.SearchText = string.Empty;
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 0;
        view.TopServiceCount = 50;
        Assert.That(rows.Items.Count, Is.EqualTo(29));
    }

    [Test]
    public void Rankings_UseFiveSecondCpuAndIoAveragesForOrderAndDisplayedValues()
    {
        var frames = Enumerable.Range(1, 5).Select(i =>
        {
            var first = ServiceRankingTests.Frame(i,
                ServiceRankingTests.P(1, 100, i == 5 ? 0 : 10, i == 5 ? 0 : 5_000_000, 100));
            var second = ServiceRankingTests.Frame(i,
                ServiceRankingTests.P(2, 200, i == 5 ? 20 : 0, i == 5 ? 10_000_000 : 0, 200));
            return first with { Groups = [first.Groups[0], second.Groups[0]] };
        }).ToArray();
        var view = new ServicesView();
        view.Update(frames[^1], frames, false);
        var list = (ListBox)view.FindName("Rows");
        Assert.That(((ServiceDisplayRow)list.Items[0]).Group.Host!.ProcessId, Is.EqualTo(1));
        Assert.That(((ServiceDisplayRow)list.Items[0]).Cpu, Is.EqualTo(Strings.Format(Strings.PercentOneDecimal, 8d)));
        Assert.That(((TextBlock)view.FindName("MemoryHeader")).Text, Is.EqualTo(Strings.Memory));
        Assert.That(((TextBlock)view.FindName("IoHeader")).Text, Is.EqualTo(Strings.IO));
        Assert.That(((ServiceDisplayRow)list.Items[0]).Memory,
            Is.EqualTo("100 B"));
        ((ComboBox)view.FindName("Sort")).SelectedIndex = 2;
        Assert.That(((ServiceDisplayRow)list.Items[0]).Group.Host!.ProcessId, Is.EqualTo(1));
        Assert.That(((ServiceDisplayRow)list.Items[0]).Io,
            Is.EqualTo("4.0 MB/s"));
    }

    private static ServiceFrame Frame()
    {
        var host = new ProcessUsage(10, 100, "host", 2, IoBytesPerSecond: 100) { PrivateBytes = 100 };
        var worker = new ProcessUsage(11, 200, "worker", 3, IoBytesPerSecond: 200)
            { PrivateBytes = 200, ParentProcessId = 10 };
        return new ServiceTree().Capture(new MonitorSample(DateTimeOffset.UtcNow, 5, [host, worker], 0),
            new ServiceCatalog(1000, [new("agent", "Build Agent", 4, 10, 1)]));
    }

    [Test]
    public void Tree_WorkerToggleChangesTotalsAndChildren_SelectionSurvivesRefresh()
    {
        var view = new ServicesView();
        var frame = Frame();
        view.Update(frame, [frame], false);
        view.ExpandAll();
        var list = (ListBox)view.FindName("Rows");
        Assert.That(list.Items.Count, Is.EqualTo(3));
        var group = (ServiceDisplayRow)list.Items[0];
        Assert.That(group.Cpu, Does.Contain("5"));
        list.SelectedItem = group;
        view.Update(frame, [frame], false);
        Assert.That(list.SelectedItem, Is.SameAs(group));
        ((CheckBox)view.FindName("Workers")).IsChecked = false;
        Assert.That(list.Items.Count, Is.EqualTo(2));
        Assert.That(group.Cpu, Does.Contain("2"));
    }

    [Test]
    public void ExitedWorkerRow_IsNotKeptForReuseWhileItsHostRuns()
    {
        var view = new ServicesView();
        var frame = Frame();
        view.Update(frame, [frame], false);
        view.ExpandAll();
        var host = new ProcessUsage(10, 100, "host", 2, IoBytesPerSecond: 100) { PrivateBytes = 100 };
        var exited = new ServiceTree().Capture(new MonitorSample(DateTimeOffset.UtcNow, 5, [host], 0),
            new ServiceCatalog(1000, [new("agent", "Build Agent", 4, 10, 1)]));

        view.Update(exited, [frame, exited], false);

        var spares = (Dictionary<string, ServiceDisplayRow>)typeof(ServicesView)
            .GetField("_spareRows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        Assert.Multiple(() =>
        {
            Assert.That(((ListBox)view.FindName("Rows")).Items.Cast<ServiceDisplayRow>().Select(r => r.Key),
                Has.None.EqualTo("process:11:200"));
            Assert.That(spares.Keys, Has.None.StartsWith("process:"));
        });
    }

    [Test]
    public void Selection_ServiceActionsAreDisabledForHistoryAndWhileBusy()
    {
        var view = new ServicesView();
        var frame = Frame();
        view.Update(frame, [frame], false);
        var list = (ListBox)view.FindName("Rows");
        list.SelectedIndex = 0;
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.True);
        view.Update(frame, [frame], true);
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.False);
        view.Update(frame, [frame], false);
        view.SetBusy(true);
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.False);
        view.SetBusy(false);
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.True);
        view.Update(null, [], false);
        Assert.That(view.CreateMoreMenu(), Is.Null);
    }

    private static MenuItem? ServiceAction(ServicesView view, string label) =>
        view.CreateMoreMenu()?.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));

    [Test]
    public void Filters_SearchWorkerPidKeepsGroupContext_StoppedFilterExcludesRunningServices()
    {
        var view = new ServicesView();
        var frame = Frame();
        view.Update(frame, [frame], false);
        var list = (ListBox)view.FindName("Rows");
        view.SearchText = "11";
        Assert.That(list.Items.Count, Is.EqualTo(1));
        ((ComboBox)view.FindName("StatusFilter")).SelectedIndex = 2;
        Assert.That(list.Items, Is.Empty);
    }

    [Test]
    public void SharedHost_ChildrenExposeServiceActionsButNoIndividualNumbersOrGraph()
    {
        var view = new ServicesView();
        var frame = Frame();
        var group = frame.Groups[0] with { Services = [new("one", "One", 4, 10, 1), new("two", "Two", 4, 10, 1)] };
        frame = frame with { Groups = [group] };
        view.Update(frame, [frame], false);
        view.ExpandAll();
        var list = (ListBox)view.FindName("Rows");
        list.SelectedIndex = 0;
        Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.False);
        var service = list.Items.Cast<ServiceDisplayRow>().First(r => r.Service?.Name == "one");
        list.SelectedItem = service;
        Assert.Multiple(() =>
        {
            Assert.That(ServiceAction(view, Strings.StopService)!.IsEnabled, Is.True);
            Assert.That(service.Cpu, Is.EqualTo(Strings.MissingReading));
            Assert.That(service.Graph.Visibility, Is.EqualTo(Visibility.Hidden));
        });
    }
}
