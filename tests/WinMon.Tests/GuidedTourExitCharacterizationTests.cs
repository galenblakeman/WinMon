using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(true)]
    [TestCase(false)]
    [Category("Integration")]
    public void GuidedTourExitRestoresNavigationAndAppliesTheAdjustmentChoice(bool keep)
    {
        using var fixture = new UpdateUi(_directory, diagnostic: true);
        var window = fixture.Window;
        fixture.Field("_preferencesLoaded").SetValue(window, true);
        window.Preferences = window.Preferences with { GaugeStyle = GaugeStyle.Bowl, ActivityPanelRatio = 0.8 };
        window.ActivitySearchBox.Text = "original search";
        window.ApplyTheme();
        window.Show();
        window.StartGuidedTour(MainWindow.TourTopic.Gauges, playImmediately: false);
        var callout = window.ActiveTourCallout;
        Assert.That(callout, Is.Not.Null);

        window.Preferences = window.Preferences with
            { GaugeStyle = GaugeStyle.Needle, ActivityPanelRatio = 1.2, ChartPanelCollapsed = true };
        window.ActivitySearchBox.Text = "preview search";
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            window.OwnedWindows.OfType<MessageDialog>().Single().DialogResult = keep;
        });
        callout!.ExitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Multiple(() =>
        {
            Assert.That(window.ActiveTourCallout, Is.Null);
            Assert.That(window.Preferences.GaugeStyle, Is.EqualTo(keep ? GaugeStyle.Needle : GaugeStyle.Bowl));
            Assert.That(window.Preferences.ActivityPanelRatio, Is.EqualTo(0.8));
            Assert.That(window.Preferences.ChartPanelCollapsed, Is.False);
            Assert.That(window.ActivitySearchBox.Text, Is.EqualTo("original search"));
        });
    }

    [Test]
    [Category("Integration")]
    public void ClosingTheTourRecorderRestoresTheMainWindow()
    {
        using var fixture = new UpdateUi(_directory, diagnostic: true);
        var window = fixture.Window;
        fixture.Field("_preferencesLoaded").SetValue(window, true);
        window.ActivitySearchBox.Text = "original search";
        window.ApplyTheme();
        window.Show();
        window.StartGuidedTour(MainWindow.TourTopic.History, playImmediately: false);
        var callout = window.ActiveTourCallout;
        Assert.That(callout, Is.Not.Null);
        callout!.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();

        window.ActivitySearchBox.Text = "preview search";
        recorder.Close();

        Assert.That(window.ActiveTourCallout, Is.Null);
        Assert.That(window.ActivitySearchBox.Text, Is.EqualTo("original search"));
        Assert.That(window.OwnedWindows.OfType<FlightRecorderWindow>(), Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    [Category("Integration")]
    public void ExitingHistoryTourRestoresAnExistingRecorderAndClosesAnOwnedOne(bool existing)
    {
        using var fixture = new UpdateUi(_directory, diagnostic: true);
        var window = fixture.Window;
        fixture.Field("_preferencesLoaded").SetValue(window, true);
        window.ApplyTheme();
        window.Show();
        FlightRecorderWindow? original = null;
        if (existing)
        {
            window.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            original = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
            original.HistoryMode.SelectedIndex = 2;
        }

        window.StartGuidedTour(MainWindow.TourTopic.History, playImmediately: false);
        window.ActiveTourCallout!.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        Assert.That(recorder.HistoryMode.SelectedIndex, Is.EqualTo(1));
        window.ActiveTourCallout!.ExitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.That(window.ActiveTourCallout, Is.Null);
        if (original is not null)
        {
            Assert.That(recorder, Is.SameAs(original));
            Assert.That(recorder.IsVisible, Is.True);
            Assert.That(recorder.HistoryMode.SelectedIndex, Is.EqualTo(2));
            recorder.Close();
        }
        else
        {
            Assert.That(window.OwnedWindows.OfType<FlightRecorderWindow>(), Is.Empty);
        }
    }

    [Test]
    [Category("Integration")]
    public void GuidedTourMenuLaunchesAndEscapeClosesTheFocusedCallout()
    {
        using var fixture = new UpdateUi(_directory, diagnostic: true);
        var window = fixture.Window;
        fixture.Field("_preferencesLoaded").SetValue(window, true);
        window.ApplyTheme();
        window.Show();
        var topic = window.GuidedTourMenu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Tag, nameof(MainWindow.TourTopic.Gauges)));
        topic.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        FinishWindowCheck(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task);
        var card = window.ActiveTourCallout!;
        card.NextButton.Focus();
        Assert.That(card.IsKeyboardFocusWithin, Is.True);
        var source = PresentationSource.FromVisual(window)!;
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        card.NextButton.RaiseEvent(escape);

        Assert.That(escape.Handled, Is.True);
        Assert.That(window.ActiveTourCallout, Is.Null);
    }
}
