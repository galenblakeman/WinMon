using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class PopOutEntryPointTests
{
    [Test]
    public void StartupMenuUsesTheRegistrationExecutableInBothMenus()
    {
        var view = new StartupAppsView();
        view.Update([new StartupEntry("Example", WindowsStartupSource.UserRun,
            @"""C:\Apps\example.exe"" --minimized", "Run")], true);
        var row = (StartupAppsView.DisplayEntry)view.Rows.SelectedItem;
        PopOutTarget? requested = null;
        view.PopOutRequested = target => requested = target;

        foreach (var menu in new[] { view.CreateEntryMenu(row), view.CreateMoreMenu() })
        {
            requested = null;
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.PopOutMonitor))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.That(requested, Is.EqualTo(PopOutTarget.ForApp(@"C:\Apps\example.exe", "Example", "example.exe")));
        }
        Assert.That(view.SelectedPopOutTarget, Is.EqualTo(requested));

        view.Update([new StartupEntry("Unresolved", WindowsStartupSource.UserRun, "example.exe", "Run")], true);
        Assert.That(view.SelectedPopOutTarget, Is.Null);
        Assert.That(view.CreateMoreMenu().Items.OfType<MenuItem>()
            .Any(item => Equals(item.Header, Strings.PopOutMonitor)), Is.False);
    }

    [Test]
    public void PropertiesPutPopOutAtLowerLeftAndUseTheCapturedTarget()
    {
        var serviceCalls = 0;
        var service = new ServicePropertiesWindow("Example", "details", _ => { }, () => serviceCalls++);
        var serviceFooter = (Grid)((DockPanel)service.Content).Children[1];
        var serviceButton = serviceFooter.Children.OfType<Button>().Single();
        Assert.That(serviceButton.Content, Is.EqualTo(Strings.PopOutMonitor));
        Assert.That(Grid.GetColumn(serviceButton), Is.Zero);
        serviceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(serviceCalls, Is.EqualTo(1));

        var process = new ProcessUsage(42, 100, "example.exe", 0);
        var snapshot = new ProcessDetailsSnapshot(process, false, null, true, true, "");
        ProcessDetailsSnapshot? requested = null;
        var properties = new ProcessPropertiesWindow(snapshot, _ => { }, popOut: target => requested = target);
        var processFooter = (Grid)((DockPanel)properties.Content).Children[1];
        var processButton = processFooter.Children.OfType<Button>().Single();
        Assert.That(processButton.Content, Is.EqualTo(Strings.PopOutMonitor));
        Assert.That(Grid.GetColumn(processButton), Is.Zero);
        processButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(requested, Is.SameAs(snapshot));
    }
}
