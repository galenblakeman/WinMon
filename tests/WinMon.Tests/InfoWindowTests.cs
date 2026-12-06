using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class InfoWindowTests
{
    [TestCase("#FFFFFF")]
    [TestCase("#102030")]
    public void SectionHeaders_UseThemeTextInBothExpansionStates(string color)
    {
        var window = new HardwareInfoWindow();
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            var section = new Expander
            {
                Header = "CPU", Tag = "CPU summary", Content = new TextBlock { Text = "Details" },
                Style = (Style)window.FindResource(typeof(Expander))
            };
            section.Resources["Text"] = brush;
            foreach (var expanded in new[] { false, true })
            {
                section.IsExpanded = expanded;
                section.Measure(new Size(550, 500));
                section.Arrange(new Rect(0, 0, 550, 500));
                section.UpdateLayout();
                var label = VisualDescendants(section).OfType<TextBlock>().Single(text => text.Text == "CPU");
                Assert.That(((SolidColorBrush)label.Foreground).Color, Is.EqualTo(brush.Color));
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    [Test]
    public void HardwareAndAboutDialogsExposeTheirOwnActions()
    {
        var hardware = new HardwareInfoWindow();
        var about = new AboutWindow();
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(hardware.Title, Is.EqualTo(Strings.MenuHardwareInfo));
                Assert.That(about.Title, Is.EqualTo(Strings.AboutWinMon));
                Assert.That(hardware.FindName("CopyButton"), Is.SameAs(hardware.CopyButton));
                Assert.That(hardware.FindName("CheckButton"), Is.Null);
                Assert.That(about.FindName("CopyButton"), Is.Null);
                Assert.That(about.VersionText.Text, Does.Contain(AppInfo.Version));
                Assert.That(about.OpenLogsButton.Content, Is.EqualTo(Strings.OpenLogsFolder));
                Assert.That(about.OpenLogsButton.ToolTip, Is.EqualTo(Strings.OpenLogsFolderHelp));
                Assert.That(about.LicenseText.Text, Does.Contain(AppInfo.Copyright).And.Contain(AppInfo.License));
                Assert.That(about.RepositoryLink.NavigateUri.AbsoluteUri, Is.EqualTo(AppInfo.RepositoryUrl));
                Assert.That(about.ThirdPartyLicensesLink.Inlines.OfType<Run>().Single().Text,
                    Is.EqualTo(Strings.ThirdPartyLicenses));
            });
        }
        finally
        {
            about.Close();
            hardware.Close();
        }
    }

    [Test]
    public void ThirdPartyLicenses_ShowResolvedComponentsForThisBuild()
    {
        var window = new ThirdPartyLicensesWindow();
        try
        {
            Assert.That(window.Title, Is.EqualTo(Strings.ThirdPartyLicenses));
            Assert.That(window.MicrosoftSection.IsExpanded, Is.False);
            Assert.That(window.MicrosoftSection.Header, Is.EqualTo(Strings.MicrosoftComponents));
            var desktop = window.DesktopItems.Items.OfType<ThirdPartyLicense>().ToArray();
            Assert.That(desktop.Select(item => item.Name), Does.Contain("System.Management"));
            Assert.That(desktop, Has.All.Matches<ThirdPartyLicense>(item =>
                !string.IsNullOrWhiteSpace(item.Version) && item.LicenseUri.Scheme == Uri.UriSchemeHttps));
#if WINMON_STORE
            Assert.That(window.SensorSection.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(desktop.Select(item => item.Name), Does.Not.Contain("Microsoft.Diagnostics.Tracing.TraceEvent"));
#else
            Assert.That(window.SensorSection.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(desktop.Single(item => item.Name == "Microsoft.Diagnostics.Tracing.TraceEvent").Version,
                Is.EqualTo("3.2.8"));
            var sensor = window.SensorItems.Items.OfType<ThirdPartyLicense>().ToArray();
            Assert.That(sensor.Single(item => item.Name == "LibreHardwareMonitorLib").License,
                Is.EqualTo("MPL-2.0"));
            Assert.That(sensor.Single(item => item.Name == "PawnIO.Modules").License,
                Is.EqualTo("LGPL-2.1"));
            Assert.That(sensor.Single(item => item.Name == "PawnIO installer").LinkText,
                Is.EqualTo(Strings.ViewTerms));
#endif
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Guide_OpensWithSpikeInvestigationAboveTheFeatureReference()
    {
        var window = new GuideWindow();
        try
        {
            var topics = window.GuideTopics.Items.OfType<ListBoxItem>().ToArray();
            Assert.That(topics.Select(item => item.Content is TextBlock label ? label.Text : (string)item.Content),
                Is.EqualTo(new[]
                {
                    Strings.GuideCommonTasks, Strings.GuideHistoryTaskTitle, Strings.GuideAppTaskTitle,
                    Strings.GuideIncidentTaskTitle, Strings.GuideFeatureReference, Strings.GuideChartsTitle,
                    Strings.GuideProcessesTitle, Strings.GuideServicesTitle, Strings.GuideUsageTitle,
                    Strings.GuideConnectionsTitle, Strings.GuideExportTitle, Strings.GuideAutomaticTitle,
                    Strings.GuideCompactTitle, Strings.GuideWalkthroughTitle
                }));
            Assert.That(window.GuideTopics.SelectedItem, Is.SameAs(topics[1]));
            Assert.That(topics.Where(topic => topic.Tag is null).All(topic => !topic.IsEnabled), Is.True);
            foreach (var article in topics.Select(topic => topic.Tag).OfType<StackPanel>())
            {
                Assert.That(((TextBlock)article.Children[0]).Text, Is.Not.Empty.And.Not.Contains("\n"));
                var steps = article.Children.OfType<HeaderedContentControl>().ToArray();
                Assert.That(steps.Select(step => step.Header), Is.EqualTo(new[] { "1", "2" }));
                Assert.That(steps.Select(step => (string)step.Content), Has.All.Not.Empty.And.All.Not.Contains("\n"));
                Assert.That(Descendants(article).OfType<Button>().Select(button => (string)button.Content),
                    Has.All.Not.Empty);
            }

            Assert.That(Descendants((StackPanel)topics[5].Tag), Does.Contain(window.ChartsDiagram));
            Assert.That(Descendants((StackPanel)topics[10].Tag).OfType<Button>()
                    .Select(button => (button.Tag, button.Content)),
                Is.EqualTo(new[]
                    { ((object)"Capture", (object)Strings.GuideShowCapture), ("Export", Strings.GuideShowExport) }));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void GuideAction_ClosesWindowAndReportsDestination()
    {
        var window = new GuideWindow();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var article = (StackPanel)((ListBoxItem)window.GuideTopics.SelectedItem).Tag;
        Descendants(article).OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(closed, Is.True);
        Assert.That(window.SelectedAction, Is.EqualTo("History"));
    }


    [Test]
    public void About_OffersUpdatesOnlyInOrdinaryBuildsAndKeepsBusyActionsDisabled()
    {
        var window = new AboutWindow();
        try
        {
            window.SetUpdateState("new release", true, true);
            Assert.That(window.CheckButton.IsEnabled, Is.False);
            Assert.That(window.UpdateButton.IsEnabled, Is.False);
            window.SetUpdateState("new release", true);
            Assert.That(window.CheckButton.Visibility == Visibility.Visible,
                Is.EqualTo(UpdatePolicy.GitHubUpdatesEnabled));
            Assert.That(window.UpdateButton.Visibility == Visibility.Visible,
                Is.EqualTo(UpdatePolicy.GitHubUpdatesEnabled));
            Assert.That(window.UpdateStatusText.Text,
                Is.EqualTo(UpdatePolicy.GitHubUpdatesEnabled ? "new release" : Strings.InfoStoreUpdates));
            window.SetUpdateState(Strings.UpToDate, false);
            Assert.That(window.UpdateButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Check_UsesExistingCallbackAndRestoresActionsAfterFailure()
    {
        var window = new AboutWindow();
        var checks = 0;
        window.CheckForUpdatesRequested += () =>
        {
            checks++;
            Assert.That(window.CheckButton.IsEnabled, Is.False);
            Assert.That(window.UpdateButton.IsEnabled, Is.False);
            window.SetUpdateState("available", true);
            return Task.CompletedTask;
        };
        try
        {
            window.CheckButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.That(checks, Is.EqualTo(UpdatePolicy.GitHubUpdatesEnabled ? 1 : 0));
            Assert.That(window.CheckButton.IsEnabled, Is.True);
            if (!UpdatePolicy.GitHubUpdatesEnabled) return;
            window.CheckForUpdatesRequested += () => throw new IOException("offline");
            window.CheckButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.That(window.UpdateStatusText.Text, Is.EqualTo(Strings.UpdateFailed));
            Assert.That(window.CheckButton.IsEnabled, Is.True);
            Assert.That(window.UpdateButton.IsEnabled, Is.True);
            Assert.That(window.UpdateButton.Visibility, Is.EqualTo(Visibility.Visible),
                "A known offer survives a failed recheck");
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Update_ClosesDialogBeforeRequestingExistingHandoff()
    {
        var window = new AboutWindow();
        var closed = false;
        var updates = 0;
        window.Closed += (_, _) => closed = true;
        window.UpdateRequested += () =>
        {
            Assert.That(closed, Is.True);
            updates++;
        };
        window.SetUpdateState("available", true);
        try
        {
            window.UpdateButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.That(updates, Is.EqualTo(UpdatePolicy.GitHubUpdatesEnabled ? 1 : 0));
        }
        finally
        {
            if (!closed) window.Close();
        }
    }

    [Test]
    public void ClosedDialog_IgnoresLateUpdateResult()
    {
        var window = new AboutWindow();
        var status = window.UpdateStatusText.Text;
        window.Close();
        window.SetUpdateState("late result", true);
        Assert.That(window.UpdateStatusText.Text, Is.EqualTo(status));
        Assert.That(window.UpdateButton.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingCheck_PreventsDuplicatesAndIgnoresResultsAfterClosing(bool closeEarly)
    {
        if (!UpdatePolicy.GitHubUpdatesEnabled) return;
        var window = new AboutWindow();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        window.CheckForUpdatesRequested += async () =>
        {
            calls++;
            await release.Task;
            window.SetUpdateState("new version", true);
        };
        var previous = SynchronizationContext.Current;
        Task check;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            check = window.CheckForUpdatesAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        try
        {
            Assert.That(check.IsCompleted, Is.False);
            Assert.That(window.CheckForUpdatesAsync().IsCompletedSuccessfully, Is.True);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(window.CheckButton.IsEnabled, Is.False);
            if (closeEarly) window.Close();
            release.SetResult();
            var frame = new DispatcherFrame();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                if (check.IsCompleted || DateTime.UtcNow > deadline) frame.Continue = false;
            };
            timer.Start();
            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
            }

            Assert.That(check.IsCompletedSuccessfully, Is.True);
            Assert.That(window.UpdateStatusText.Text, Is.EqualTo(closeEarly ? Strings.UpdateChecking : "new version"));
            Assert.That(window.UpdateButton.Visibility,
                Is.EqualTo(closeEarly ? Visibility.Collapsed : Visibility.Visible));
        }
        finally
        {
            release.TrySetResult();
            if (!closeEarly) window.Close();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
