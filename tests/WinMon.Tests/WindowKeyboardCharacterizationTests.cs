using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class WindowKeyboardCharacterizationTests
{
    private const string SetupMode = "KeyboardSetup";
    private const string RoutingOnly = "RoutingOnly";
    private readonly Dictionary<object, object?> _resources = [];
    private MainWindow _window = null!;
    private static readonly MonitorSample Historical = new(DateTimeOffset.UnixEpoch, 20, [], 0);

    [SetUp]
    public void SetUp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (DictionaryEntry entry in app.Resources) _resources.Add(entry.Key, entry.Value);
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            if (!app.Resources.Contains(key))
                app.Resources[key] = new Style();
        if (!app.Resources.Contains("TitleBarButtonText")) app.Resources["TitleBarButtonText"] = new DataTemplate();
        if (!app.Resources.Contains(typeof(Button))) app.Resources[typeof(Button)] = new Style(typeof(Button));
        _window = new MainWindow(true) { ShowInTaskbar = false, Width = 1000, Height = 840 };
        _window.Loaded -= _window.OnLoaded;
        // Routing-only cases use the real XAML bindings and window handlers without showing the window.
        if (!Equals(TestContext.CurrentContext.Test.Properties.Get(SetupMode), RoutingOnly)) _window.ApplyTheme();
    }

    [TearDown]
    public void TearDown()
    {
        if (_window is not null)
        {
            foreach (var view in new FrameworkElement[]
                         { _window.UsageView, _window.Processes, _window.ServiceView, _window.ConnectionView })
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            _window.CloseForFixture();
        }

        var resources = Application.Current.Resources;
        foreach (var key in resources.Keys.Cast<object>().Where(key => !_resources.ContainsKey(key)).ToArray())
            resources.Remove(key);
        foreach (var (key, value) in _resources) resources[key] = value;
        _resources.Clear();
    }

    private static KeyEventArgs Input(Key key, bool handled = false)
    {
        return new KeyEventArgs(Keyboard.PrimaryDevice, new WindowlessInputSource(), 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Handled = handled };
    }

    private TextBox Search => _window.ActivitySearchBox;

    private void SelectTab(string tab)
    {
        var control = tab switch
        {
            "Services" => _window.ServicesTab,
            "Usage" => _window.UsageTab,
            "Connections" => _window.ConnectionsTab,
            "Startup" => _window.StartupAppsTab,
            _ => _window.ProcessesTab
        };
        control.IsChecked = true;
    }

    private const string SharedQuery = "owned shared query";

    private void FillSearch()
    {
        Search.Text = SharedQuery;
    }

    private void AssertSearch(bool cleared = false)
    {
        Assert.That(Search.Text, Is.EqualTo(cleared ? "" : SharedQuery));
    }

    private void ShowAndFocus(TextBox search)
    {
        _window.Show();
        _window.Activate();
        _window.UpdateLayout();
        Assert.That(Keyboard.Focus(search), Is.SameAs(search),
            "The characterization requires actual owned search focus");
        Assert.That(search.IsKeyboardFocusWithin, Is.True);
    }

    private void ClearSearchFocusScope()
    {
        // WPF can set logical focus on an inactive window when its focus scope has no remembered element.
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(Search), null);
    }

    private void ShowWithoutActivation()
    {
        _window.ShowActivated = false;
        _window.Show();
        _window.UpdateLayout();
    }

    [TestCase(Key.E, ModifierKeys.Control, typeof(CsvExportDialog), "Ctrl+E", false)]
    [TestCase(Key.E, ModifierKeys.Control, typeof(CsvExportDialog), "Ctrl+E", true)]
    [TestCase(Key.P, ModifierKeys.Control, typeof(SettingsWindow), "Ctrl+P", false)]
    [TestCase(Key.P, ModifierKeys.Control, typeof(SettingsWindow), "Ctrl+P", true)]
    [TestCase(Key.I, ModifierKeys.Control | ModifierKeys.Shift, typeof(HardwareInfoWindow), "Ctrl+Shift+I", false)]
    [TestCase(Key.I, ModifierKeys.Control | ModifierKeys.Shift, typeof(HardwareInfoWindow), "Ctrl+Shift+I", true)]
    public void DesktopMenuShortcutOpensTheSameOwnedDialogInEitherView(
        Key key, ModifierKeys modifiers, Type dialogType, string accelerator, bool compact)
    {
        _window.Show();
        _window.SetCompactView(compact);
        var menu = key switch
        {
            Key.E => _window.ExportMenuItem,
            Key.P => _window.SettingsMenuItem,
            _ => _window.HardwareInfoMenuItem
        };
        Assert.That(menu.InputGestureText, Is.EqualTo(accelerator));
        Assert.That(AutomationProperties.GetAcceleratorKey(menu), Is.EqualTo(accelerator));

        var extraModifier = Input(key);
        _window.DispatchWindowKeyForFixture(extraModifier, modifiers | ModifierKeys.Alt);
        Assert.That(extraModifier.Handled, Is.False);
        Assert.That(_window.OwnedWindows, Is.Empty);

        var visit = _window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = _window.OwnedWindows.Cast<Window>().Single();
            try
            {
                Assert.That(dialog, Is.TypeOf(dialogType));
                Assert.That(dialog.IsVisible, Is.True);
            }
            finally
            {
                dialog.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        try
        {
            var input = Input(key);
            _window.DispatchWindowKeyForFixture(input, modifiers);
            Assert.That(input.Handled, Is.True);
            Assert.That(visit.Task.IsCompleted, Is.True);
            visit.Task.GetAwaiter().GetResult();
        }
        finally
        {
            visit.Abort();
        }

        Assert.That(_window.CompactMode, Is.EqualTo(compact));
    }

    [TestCase(ModifierKeys.Control, "Usage", "Startup")]
    [TestCase(ModifierKeys.Control, "Startup", "Processes")]
    [TestCase(ModifierKeys.Control | ModifierKeys.Shift, "Processes", "Startup")]
    [TestCase(ModifierKeys.Control, "Services", "Connections")]
    [Property(SetupMode, RoutingOnly)]
    public void ControlTabCyclesActivityInVisualOrder(ModifierKeys modifiers, string from, string to)
    {
        SelectTab(from);
        FillSearch();
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);

        var input = Input(Key.Tab);
        _window.DispatchWindowKeyForFixture(input, modifiers);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(((RadioButton)_window.GuideTarget(to)!).IsChecked, Is.True);
            Assert.That(_window.CompactMode, Is.False);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.False);
            AssertSearch();
        });
    }

    [Test]
    public void ControlTabKeepsSearchFocusAndCaret()
    {
        SelectTab("Processes");
        FillSearch();
        ShowAndFocus(Search);
        Search.Select(4, 0);

        _window.DispatchWindowKeyForFixture(Input(Key.Tab), ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            Assert.That(Search.IsKeyboardFocused, Is.True);
            Assert.That(Search.CaretIndex, Is.EqualTo(4));
            Assert.That(_window.ServicesTab.IsChecked, Is.True);
            Assert.That(_window.ServiceView.SearchText, Is.EqualTo(SharedQuery));
        });
    }

    [Test]
    public void F7OpensAndRestoresTheSameHistoryWindowFromCompactView()
    {
        _window.SetCompactView(true);
        _window.Show();
        var modified = Input(Key.F7);
        _window.DispatchWindowKeyForFixture(modified, ModifierKeys.Shift);
        Assert.That(modified.Handled, Is.False);
        Assert.That(_window.OwnedWindows.OfType<FlightRecorderWindow>(), Is.Empty);

        var input = Input(Key.F7);
        _window.RaiseEvent(input);
        var history = _window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        history.WindowState = WindowState.Minimized;
        _window.RaiseEvent(Input(Key.F7));

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.CompactMode, Is.True);
            Assert.That(_window.OwnedWindows.OfType<FlightRecorderWindow>().Single(), Is.SameAs(history));
            Assert.That(history.WindowState, Is.EqualTo(WindowState.Normal));
        });
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void IncidentShortcutsFollowWindowAndButtonAvailability()
    {
        var history = new FlightRecorderWindow([]);
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(ApplicationCommands.Open.InputGestures.OfType<KeyGesture>(),
                    Has.Some.Matches<KeyGesture>(gesture =>
                        gesture.Key == Key.O && gesture.Modifiers == ModifierKeys.Control));
                Assert.That(ApplicationCommands.Save.InputGestures.OfType<KeyGesture>(),
                    Has.Some.Matches<KeyGesture>(gesture =>
                        gesture.Key == Key.S && gesture.Modifiers == ModifierKeys.Control));
                Assert.That(ApplicationCommands.Open.CanExecute(null, _window), Is.True);
                Assert.That(ApplicationCommands.Save.CanExecute(null, _window), Is.False);
                Assert.That(ApplicationCommands.Open.CanExecute(null, history), Is.True);
                Assert.That(ApplicationCommands.Save.CanExecute(null, history), Is.False, "No sample is selected");
            });

            history.Update([Historical]);
            Assert.That(ApplicationCommands.Save.CanExecute(null, history), Is.True);
            history.HistoryMode.SelectedIndex = 1;
            Assert.That(ApplicationCommands.Open.CanExecute(null, history), Is.False);
            Assert.That(ApplicationCommands.Save.CanExecute(null, history), Is.False);
        }
        finally
        {
            history.Close();
        }
    }

    [Test]
    public void ActivityTabsApplyAndClearTheSameSearchQuery()
    {
        (string Tab, Func<string> Query)[] tabs =
        [
            ("Processes", () => _window.Processes.SearchText),
            ("Services", () => _window.ServiceView.SearchText),
            ("Connections", () => _window.ConnectionView.SearchText),
            ("Usage", () => _window.UsageView.SearchText)
        ];

        FillSearch();
        foreach (var (tab, query) in tabs)
        {
            SelectTab(tab);
            Assert.That(query(), Is.EqualTo(SharedQuery), tab);
        }

        _window.ClearSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var (tab, query) in tabs)
        {
            SelectTab(tab);
            Assert.That(query(), Is.Empty, tab);
        }
    }

    [Test]
    public void ActivityTopSelectionIsSharedAcrossAllTabsAndSurvivesCapture()
    {
        _window.Show();
        SelectTab("Services");
        _window.ActivityTopSelector.SelectedValue = 20;
        foreach (var tab in new[] { "Processes", "Services", "Connections", "Usage" })
        {
            SelectTab(tab);
            Assert.That(_window.ActivityTopSelector.SelectedValue, Is.EqualTo(20), tab);
        }

        Assert.Multiple(() =>
        {
            Assert.That(_window.Preferences.TopProcessCount, Is.EqualTo(20));
            Assert.That(_window.ServiceView.TopServiceCount, Is.EqualTo(20));
            Assert.That(_window.ConnectionView.Settings.TopCount, Is.EqualTo(20));
            Assert.That(_window.UsageView.Settings.TopCount, Is.EqualTo(20));
        });

        _window.SelectedSample = Historical;
        SelectTab("Connections");
        Assert.That(_window.ActivityTopSelector.IsEnabled, Is.False);
        Assert.That(_window.ActivityTopSelector.SelectedValue, Is.EqualTo(20));

        SelectTab("Usage");
        Assert.That(_window.ActivityTopSelector.IsEnabled, Is.True);
        SelectTab("Processes");
        Assert.That(_window.ActivityTopSelector.IsEnabled, Is.False);
        _window.SelectedSample = null;
        _window.RefreshVisiblePresentation();
        Assert.That(_window.ActivityTopSelector.IsEnabled, Is.True);
        Assert.That(_window.ActivityTopSelector.SelectedValue, Is.EqualTo(20));
    }

    [TestCase(836)]
    [TestCase(1200)]
    [Category("Integration")]
    public void ActivityTabsKeepTopAndSearchAboveRightAlignedStats(double width)
    {
        _window.Width = width;
        _window.Show();
        (string Tab, FrameworkElement First, FrameworkElement Stats)[] tabs =
        [
            ("Processes", _window.Processes.ProcessRankingControls, _window.Processes.SystemCounts),
            ("Services", _window.ServiceView.RankingControls, _window.ServiceView.ServiceCounts),
            ("Connections", _window.ConnectionView.Rank, _window.ConnectionView.ConnectionCounts),
            ("Usage", _window.UsageView.RankingControls, _window.UsageView.UsageCounts)
        ];

        foreach (var (tab, first, stats) in tabs)
        {
            SelectTab(tab);
            _window.UpdateLayout();
            var header = Bounds(_window.ActivityHeader);
            var top = Bounds(_window.ActivityTopSelector);
            var narrow = width < MainWindow.NarrowDashboardWidth;
            var search = Bounds(narrow ? _window.ActivitySearchButton : _window.ActivitySearchBorder);
            var firstControl = Bounds(first);
            var summary = Bounds(stats);
            var ranking = first as StackPanel ?? (StackPanel)first.Parent;
            Assert.Multiple(() =>
            {
                Assert.That(ranking.Children.OfType<TextBlock>().First().Text, Is.EqualTo("Sort by"), tab);
                Assert.That(stats.IsVisible, Is.EqualTo(!narrow || tab != "Processes"), tab);
                Assert.That(top.Left, Is.GreaterThanOrEqualTo(Bounds(_window.UsageTab).Right), tab);
                Assert.That(search.Left - top.Right, Is.InRange(0, 10), tab);
                Assert.That(Bounds(_window.ActivityPanelToggle).Left - search.Right, Is.InRange(0, 10), tab);
                Assert.That(firstControl.Top, Is.GreaterThanOrEqualTo(header.Bottom), tab);
                if (stats.IsVisible)
                {
                    Assert.That(summary.Top, Is.GreaterThanOrEqualTo(firstControl.Top), tab);
                    Assert.That(summary.Top, Is.LessThan(firstControl.Bottom), tab);
                    Assert.That(summary.Left, Is.GreaterThan(firstControl.Right), tab);
                    Assert.That(header.Right - summary.Right, Is.InRange(0, 10), tab);
                }
            });
        }

        Rect Bounds(FrameworkElement control)
        {
            return control.TransformToAncestor(_window).TransformBounds(new Rect(control.RenderSize));
        }
    }

    [Test]
    public void HelpMenuAndCompactF1SharePositionAndRevealTheSelectedFeature()
    {
        _window.Show();
        const int servicesIndex = 7;

        var firstVisit = _window.Dispatcher.InvokeAsync(() =>
        {
            var guide = _window.OwnedWindows.OfType<GuideWindow>().Single();
            try
            {
                guide.GuideTopics.SelectedIndex = servicesIndex;
            }
            finally
            {
                guide.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }, DispatcherPriority.ApplicationIdle);
        _window.GuideMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(firstVisit.Task.IsCompleted, Is.True);
        firstVisit.Task.GetAwaiter().GetResult();

        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        Assert.That(_window.MainMenu.Visibility, Is.EqualTo(Visibility.Collapsed));
        var secondVisit = _window.Dispatcher.InvokeAsync(() =>
        {
            var guide = _window.OwnedWindows.OfType<GuideWindow>().Single();
            try
            {
                Assert.That(guide.GuideTopics.SelectedIndex, Is.EqualTo(servicesIndex));
                var article = (StackPanel)((ListBoxItem)guide.GuideTopics.SelectedItem).Tag;
                article.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                if (guide.IsVisible) guide.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        var input = Input(Key.F1);
        _window.DispatchWindowKeyForFixture(input, ModifierKeys.None);
        Assert.That(secondVisit.Task.IsCompleted, Is.True);
        secondVisit.Task.GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.CompactMode, Is.False);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.False);
            Assert.That(_window.ServicesTab.IsChecked, Is.True);
        });
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void ChartViewButtonUsesThePauseAutomationNameWhenContentIsNull()
    {
        _window.ChartViewButton.Content = null;

        Assert.That(AutomationProperties.GetName(_window.ChartViewButton), Is.EqualTo(Strings.PauseChartView));
    }

    [Test]
    public void F8PausesAndResumesTheChartFromTheDashboard()
    {
        _window.Show();
        var sample = new MonitorSample(DateTimeOffset.Now, 20, [], 0);
        _window.Session.Record(sample);
        _window.RefreshVisiblePresentation();
        _window.SetChartPanelCollapsed(true);

        var pause = Input(Key.F8);
        _window.DispatchWindowKeyForFixture(pause, ModifierKeys.None);
        Assert.Multiple(() =>
        {
            Assert.That(pause.Handled, Is.True);
            Assert.That(_window.Preferences.ChartPanelCollapsed, Is.False);
            Assert.That(_window.SelectedSample, Is.SameAs(sample));
            Assert.That(_window.ChartViewButton.ToolTip, Is.EqualTo("Resume live (F8)"));
            Assert.That(AutomationProperties.GetName(_window.ChartViewButton), Is.EqualTo(Strings.ReturnToLive));
        });

        var resume = Input(Key.F8);
        _window.DispatchWindowKeyForFixture(resume, ModifierKeys.None);
        Assert.Multiple(() =>
        {
            Assert.That(resume.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.Null);
            Assert.That(_window.ChartViewButton.ToolTip, Is.EqualTo("Pause view (F8)"));
            Assert.That(AutomationProperties.GetName(_window.ChartViewButton), Is.EqualTo(Strings.PauseChartView));
        });
    }

    [TestCase(false, false, ModifierKeys.None)]
    [TestCase(true, true, ModifierKeys.None)]
    [TestCase(true, false, ModifierKeys.Control)]
    [Property(SetupMode, RoutingOnly)]
    public void F8LeavesTheViewAloneWhenPausingIsUnavailable(bool hasSamples, bool compact, ModifierKeys modifiers)
    {
        if (hasSamples) _window.Session.Record(new MonitorSample(DateTimeOffset.Now, 20, [], 0));
        _window.RefreshVisiblePresentation();
        _window.SetChartPanelCollapsed(true);
        if (compact) _window.SetCompactView(true);

        var input = Input(Key.F8);
        _window.DispatchWindowKeyForFixture(input, modifiers);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.SelectedSample, Is.Null);
            Assert.That(_window.Preferences.ChartPanelCollapsed, Is.True);
            Assert.That(_window.CompactMode, Is.EqualTo(compact));
        });
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void UnrelatedKeysPreserveSearchSelectionCollapsedPanelsAndHandledState(
        [Values(Key.None, Key.A, Key.Enter, Key.Tab, Key.Space, Key.Left)]
        Key key,
        [Values(false, true)] bool selected, [Values(false, true)] bool handled)
    {
        FillSearch();
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = selected ? Historical : null;
        var preferences = _window.Preferences;
        var input = Input(key, handled);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.EqualTo(handled));
            Assert.That(_window.SelectedSample, Is.SameAs(selected ? Historical : null));
            Assert.That(_window.Preferences, Is.SameAs(preferences));
            Assert.That(_window.CompactMode, Is.True);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.True);
            AssertSearch();
        });
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void EscapeWithoutSearchFocusReturnsOnlyHistoricalSelectionsToLive(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab,
        [Values(false, true)] bool selected)
    {
        SelectTab(tab);
        FillSearch();
        _window.SelectedSample = selected ? Historical : null;
        var input = Input(Key.Escape);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.EqualTo(selected));
            Assert.That(_window.SelectedSample, Is.Null);
            AssertSearch();
        });
    }

    [Test]
    public void EscapeClearsTheFocusedSharedSearchBeforeReturningToLive(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab,
        [Values(false, true)] bool selected, [Values(false, true)] bool nonempty)
    {
        SelectTab(tab);
        FillSearch();
        var search = Search;
        if (!nonempty) search.Clear();
        ShowAndFocus(search);
        _window.SelectedSample = selected ? Historical : null;
        var input = Input(Key.Escape);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.EqualTo(nonempty || selected));
            Assert.That(_window.SelectedSample, Is.SameAs(nonempty && selected ? Historical : null));
            AssertSearch(true);
        });
    }

    [Test]
    public void EscapeTreatsWhitespaceAsNonemptySearchAndRetainsHistory(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        FillSearch();
        var search = Search;
        search.Text = " ";
        ShowAndFocus(search);
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
            AssertSearch(true);
        });
    }

    [Test]
    public void AlreadyHandledPreviewEscapeDoesNotRunTheWindowBinding(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab,
        [Values(false, true)] bool selected)
    {
        SelectTab(tab);
        FillSearch();
        ShowAndFocus(Search);
        _window.SelectedSample = selected ? Historical : null;
        var input = Input(Key.Escape, true);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.SameAs(selected ? Historical : null));
            AssertSearch();
        });
    }

    [Test]
    public void ProcessSortDropdownPreventsEscapeFromLeavingHistoryOnEveryTab(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        _window.Show();
        _window.UpdateLayout();
        // Realize the selector before switching tabs; WPF defers opening an unloaded selector.
        SelectTab(tab);
        var dropdown = _window.Processes.ProcessSortSelector;
        dropdown.IsDropDownOpen = true;
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);
        try
        {
            Assert.That(dropdown.IsDropDownOpen, Is.True);
            _window.RaiseEvent(input);
            Assert.Multiple(() =>
            {
                Assert.That(input.Handled, Is.False);
                Assert.That(_window.SelectedSample, Is.SameAs(Historical));
                Assert.That(dropdown.IsDropDownOpen, Is.True);
            });
        }
        finally
        {
            dropdown.IsDropDownOpen = false;
        }
    }

    [TestCase("Services")]
    [TestCase("Usage")]
    public void SharedTopDropdownHandlesEscapeBeforeLeavingCapture(string tab)
    {
        SelectTab(tab);
        _window.Show();
        _window.UpdateLayout();
        _window.SelectedSample = Historical;
        var dropdown = _window.ActivityTopSelector;
        dropdown.IsDropDownOpen = true;
        try
        {
            Assert.That(dropdown.IsDropDownOpen, Is.True);
            var input = Input(Key.Escape);
            _window.RaiseEvent(input);
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
        }
        finally
        {
            dropdown.IsDropDownOpen = false;
        }
    }

    [Test]
    public void ConnectionsDropdownsPreventEscapeFromLeavingConnectionsHistory(
        [Values("Rank", "TrafficPeriod")] string selector)
    {
        SelectTab("Connections");
        _window.Show();
        _window.UpdateLayout();
        var dropdown = (ComboBox)_window.ConnectionView.FindName(selector);
        dropdown.IsDropDownOpen = true;
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);
        try
        {
            Assert.That(_window.ConnectionView.HasOpenDropDown, Is.True);
            _window.RaiseEvent(input);
            Assert.Multiple(() =>
            {
                Assert.That(input.Handled, Is.False);
                Assert.That(_window.SelectedSample, Is.SameAs(Historical));
                Assert.That(dropdown.IsDropDownOpen, Is.True);
            });
        }
        finally
        {
            dropdown.IsDropDownOpen = false;
        }
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void ReturningToLiveWithEscapeDoesNotExpandCompactOrCollapsedActivity()
    {
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.Null);
            Assert.That(_window.CompactMode, Is.True);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.True);
        });
    }

    [Test]
    public void ClearingSearchNotifiesBeforeHandlingAndRetainsReentrantHistoryChanges(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        var search = Search;
        search.Text = "owned search";
        ShowAndFocus(search);
        _window.SelectedSample = Historical;
        var replacement = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 30, [], 0);
        var input = Input(Key.Escape);
        var notifications = 0;
        search.TextChanged += (_, _) =>
        {
            Assert.That(input.Handled, Is.False);
            notifications++;
            _window.SelectedSample = replacement;
        };

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(search.Text, Is.Empty);
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.SameAs(replacement));
        });
    }

    [Test]
    public void SearchNotificationExceptionsPropagateBeforeTheKeyIsMarkedHandled(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        var search = Search;
        search.Text = "owned search";
        ShowAndFocus(search);
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);
        var failure = new InvalidOperationException("owned observer failure");
        search.TextChanged += (_, _) => throw failure;

        Assert.That(Assert.Throws<InvalidOperationException>(() => _window.RaiseEvent(input)), Is.SameAs(failure));

        Assert.Multiple(() =>
        {
            Assert.That(search.Text, Is.Empty);
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
        });
    }

    [Test]
    public void ReturningToLiveImmediatelyRefreshesTheVisibleHistoryStatus(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        _window.Session.Record(Historical, Historical);
        var latest = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 30, [], 0);
        _window.Session.Record(latest, latest);
        SelectTab(tab);
        _window.Show();
        _window.UpdateLayout();
        _window.SelectedSample = Historical;
        _window.RefreshPresentation();
        Assert.That(_window.ChartTooltipStatus.Text, Is.EqualTo(Strings.SystemResourcesInspectingSnapshot));
        var input = Input(Key.Escape);

        _window.RaiseEvent(input);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.Null);
            Assert.That(_window.ChartTooltipStatus.Text, Is.EqualTo(Strings.ChartTypes));
        });
    }

    [Test]
    public void ControlFFocusesAndSelectsTheActiveSearchAfterExpandingPanelsWithoutChangingHistory(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab,
        [Values(false, true)] bool compact, [Values(false, true)] bool collapsed,
        [Values(false, true)] bool selected)
    {
        SelectTab(tab);
        FillSearch();
        ShowWithoutActivation();
        _window.SetActivityPanelCollapsed(collapsed);
        _window.SetCompactView(compact);
        _window.SelectedSample = selected ? Historical : null;
        ClearSearchFocusScope();
        var input = Input(Key.F);

        _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            var search = Search;
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.CompactMode, Is.False);
            Assert.That(_window.Preferences.CompactMode, Is.False);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.False);
            Assert.That(_window.SelectedSample, Is.SameAs(selected ? Historical : null));
            Assert.That(search.IsFocused, Is.True);
            Assert.That(search.SelectionStart, Is.Zero);
            Assert.That(search.SelectionLength, Is.EqualTo(search.Text.Length));
            AssertSearch();
        });
    }

    [TestCase(ModifierKeys.None)]
    [TestCase(ModifierKeys.Shift)]
    [TestCase(ModifierKeys.Alt)]
    [TestCase(ModifierKeys.Windows)]
    [TestCase(ModifierKeys.Control | ModifierKeys.Shift)]
    [TestCase(ModifierKeys.Control | ModifierKeys.Alt)]
    [TestCase(ModifierKeys.Control | ModifierKeys.Windows)]
    [TestCase(ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt | ModifierKeys.Windows)]
    [TestCase((ModifierKeys)16)]
    public void FindRequiresExactlyControlAndLeavesOtherModifierCombinationsUntouched(ModifierKeys modifiers)
    {
        SelectTab("Services");
        FillSearch();
        _window.Show();
        _window.UpdateLayout();
        var search = Search;
        search.Select(2, 3);
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = Historical;
        var preferences = _window.Preferences;
        var input = Input(Key.F);

        _window.DispatchWindowKeyForFixture(input, modifiers);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.Preferences, Is.SameAs(preferences));
            Assert.That(_window.CompactMode, Is.True);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.True);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
            Assert.That(search.SelectionStart, Is.EqualTo(2));
            Assert.That(search.SelectionLength, Is.EqualTo(3));
            AssertSearch();
        });
    }

    [Test]
    [Property(SetupMode, RoutingOnly)]
    public void ControlDoesNotTurnOtherKeysIntoFind(
        [Values(Key.None, Key.A, Key.Enter, Key.Insert, Key.System)]
        Key key)
    {
        FillSearch();
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = Historical;
        var preferences = _window.Preferences;
        var input = Input(key);

        _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.Preferences, Is.SameAs(preferences));
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
            AssertSearch();
        });
    }

    [TestCase(ModifierKeys.Control)]
    [TestCase(ModifierKeys.Shift)]
    [TestCase(ModifierKeys.Alt)]
    [TestCase(ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt | ModifierKeys.Windows)]
    [Property(SetupMode, RoutingOnly)]
    public void EscapeReturnsToLiveRegardlessOfObservedModifiers(ModifierKeys modifiers)
    {
        _window.SelectedSample = Historical;
        var input = Input(Key.Escape);

        _window.DispatchWindowKeyForFixture(input, modifiers);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.Null);
        });
    }

    [Test]
    public void ControlFFocusesAnEmptySearchAndStillRetainsTheHistoricalSelection(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        FillSearch();
        Search.Clear();
        ShowWithoutActivation();
        _window.SelectedSample = Historical;
        ClearSearchFocusScope();
        var input = Input(Key.F);

        _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(Search.IsFocused, Is.True);
            Assert.That(Search.SelectionLength, Is.Zero);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
            AssertSearch(true);
        });
    }

    [Test]
    public void FocusNotificationsSeeExpandedPanelsBeforeHandlingAndMayChangeLaterState(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        FillSearch();
        _window.Show();
        _window.UpdateLayout();
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = Historical;
        var replacement = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 30, [], 0);
        var input = Input(Key.F);
        var notifications = 0;
        var search = Search;
        search.GotKeyboardFocus += (_, _) =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(input.Handled, Is.False);
                Assert.That(_window.CompactMode, Is.False);
                Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.False);
            });
            notifications++;
            _window.SelectedSample = replacement;
            _window.SetActivityPanelCollapsed(true);
        };

        _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(input.Handled, Is.True);
            Assert.That(_window.SelectedSample, Is.SameAs(replacement));
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.True);
            Assert.That(search.SelectionLength, Is.EqualTo(search.Text.Length));
        });
    }

    [Test]
    public void FocusNotificationExceptionsPropagateAfterExpansionBeforeHandling(
        [Values("Processes", "Services", "Usage", "Connections")]
        string tab)
    {
        SelectTab(tab);
        _window.Show();
        _window.UpdateLayout();
        _window.SetActivityPanelCollapsed(true);
        _window.SetCompactView(true);
        _window.SelectedSample = Historical;
        var input = Input(Key.F);
        var failure = new InvalidOperationException("owned focus observer failure");
        Search.GotKeyboardFocus += (_, _) => throw failure;

        Assert.That(Assert.Throws<InvalidOperationException>(() =>
            _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control)), Is.SameAs(failure));

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.False);
            Assert.That(_window.CompactMode, Is.False);
            Assert.That(_window.Preferences.ActivityPanelCollapsed, Is.False);
            Assert.That(_window.SelectedSample, Is.SameAs(Historical));
        });
    }

    [Test]
    public void FindFallsBackToProcessSearchWhenNoActivityTabIsChecked()
    {
        FillSearch();
        ShowWithoutActivation();
        _window.ProcessesTab.IsChecked = false;
        ClearSearchFocusScope();
        var input = Input(Key.F);

        _window.DispatchWindowKeyForFixture(input, ModifierKeys.Control);

        Assert.Multiple(() =>
        {
            Assert.That(input.Handled, Is.True);
            Assert.That(Search.IsFocused, Is.True);
            Assert.That(Search.SelectionLength, Is.EqualTo(Search.Text.Length));
            Assert.That(new[] { _window.ProcessesTab, _window.ServicesTab, _window.UsageTab, _window.ConnectionsTab }
                .Any(tab => tab.IsChecked == true), Is.False);
            AssertSearch();
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void ControlFGivesSearchKeyboardFocusOnTheActiveDesktop(bool compactConnections)
    {
        FillSearch();
        if (compactConnections) SelectTab("Connections");
        else _window.ProcessesTab.IsChecked = false;
        _window.Show();
        _window.UpdateLayout();
        _window.SetActivityPanelCollapsed(compactConnections);
        _window.SetCompactView(compactConnections);
        _window.Activate();
        Assert.That(_window.IsActive, Is.True, "The desktop test requires an active WinMon window.");

        _window.DispatchWindowKeyForFixture(Input(Key.F), ModifierKeys.Control);

        Assert.That(Search.IsKeyboardFocusWithin, Is.True);
        Assert.That(Search.SelectionLength, Is.EqualTo(Search.Text.Length));
    }

    private sealed class WindowlessInputSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;

        protected override CompositionTarget GetCompositionTargetCore()
        {
            return null!;
        }
    }
}
