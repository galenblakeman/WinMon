using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureGuidedTourAsync(string output, CancellationToken token)
    {
        var basics = await CaptureTourMenuAsync(output, token);
        await CaptureGuidedTourWorkflowsAsync(basics, output, token);
    }

    internal async Task CaptureGuidedTourWorkflowsAsync(MenuItem basics, string output, CancellationToken token)
    {
        var baseline = window.Preferences;
        var changedRange = await CaptureBasicsTourAsync(basics, baseline, output, token);
        VerifyChartTourChoices(baseline, changedRange);
        await VerifyChartTourPlaybackAsync(output, token);
        await VerifyTopicPlaybackAsync(token);
        VerifyGaugeTourRestoration(baseline);
        VerifyHistoryTourRetention(baseline);
        window.StartGuidedTour(MainWindow.TourTopic.Activity, playImmediately: false);
        for (var step = 0; step < 8; step++) NextTourStep();
        await CaptureTourPracticeRuleAsync(baseline, output, token);
    }

    private async Task<MenuItem> CaptureTourMenuAsync(string output, CancellationToken token)
    {
        var help = window.HelpMenu;
        var menu = window.GuidedTourMenu;
        var topics = menu.Items.OfType<MenuItem>().ToArray();
        if (!Equals(menu.Header, Strings.TourMenu) || topics.Length != 6)
            throw new InvalidOperationException("The Guided tour submenu must have six entries.");
        try
        {
            help.IsSubmenuOpen = true;
            menu.IsSubmenuOpen = true;
            await RenderTourAsync(token);
            if (menu.Template.FindName("PART_Popup", menu) is not System.Windows.Controls.Primitives.Popup
                { IsOpen: true, Child: FrameworkElement submenu })
                throw new InvalidOperationException("The guided tour submenu did not open.");
            await CaptureGalleryVisualAsync(submenu, Path.Combine(output, "tour-submenu.png"), 1, token);
        }
        finally
        {
            menu.IsSubmenuOpen = help.IsSubmenuOpen = false;
        }

        return topics[0];
    }

    private async Task<int> CaptureBasicsTourAsync(MenuItem basics, MonitorPreferences baseline, string output, CancellationToken token)
    {
        basics.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await RenderTourAsync(token);
        if (CurrentTourCallout().Heading.Text != Strings.TourReadGauge || !CurrentTourCallout().IsVisible ||
            !Equals(CurrentTourCallout().PlayButton.Content, Strings.TourPausePlayback))
            throw new InvalidOperationException("The first tour callout did not start playing from Help.");
        await CaptureGalleryVisualAsync(window, Path.Combine(output, "tour-basics.png"), 1, token);
        NextTourStep();
        var chip = window.RangeSelector.Children.OfType<RadioButton>().First(item => item.IsChecked != true);
        var changedRange = (int)chip.Tag;
        chip.IsChecked = true;
        if (window.Preferences.EffectiveChartRange != changedRange)
            throw new InvalidOperationException("The tour prevented the timeline range from changing.");
        DismissTourAfterChoosing(false);
        if (window.Preferences.EffectiveChartRange != baseline.EffectiveChartRange)
            throw new InvalidOperationException("The tour did not restore the original chart range.");
        return changedRange;
    }

    private void VerifyChartTourChoices(MonitorPreferences baseline, int changedRange)
    {
        window.StartGuidedTour(MainWindow.TourTopic.Charts, playImmediately: false);
        TryTourChart(Strings.ChartOverlay, ResourceChartType.Overlay);
        NextTourStep();
        TryTourChart(Strings.ChartHeatmap, ResourceChartType.Heatmap);
        NextTourStep();
        TryTourChart(Strings.Format(Strings.ChartFocusResourceChoice, window.CpuMetric.Label), ResourceChartType.Focus);
        ClickTourButton(CurrentTourCallout().BackButton);
        if (CurrentTourCallout().Heading.Text != Strings.ChartHeatmap)
            throw new InvalidOperationException("The Charts tour did not return to the Heatmap explanation.");
        NextTourStep();
        if (window.Preferences.FocusMetric != 0)
            throw new InvalidOperationException("The CPU Focus chart did not select the CPU metric.");
        NextTourStep();
        DismissTourAfterChoosing(false);
        if (window.Preferences.ResourceChartType != baseline.ResourceChartType ||
            window.Preferences.FocusMetric != baseline.FocusMetric)
            throw new InvalidOperationException("The Charts tour did not restore the initial chart layout.");

        window.StartGuidedTour(MainWindow.TourTopic.Charts, playImmediately: false);
        NextTourStep();
        NextTourStep();
        NextTourStep();
        window.RangeSelector.Children.OfType<RadioButton>().First(item => Equals(item.Tag, changedRange)).IsChecked = true;
        DismissTourAfterChoosing(true);
        if (window.Preferences.EffectiveChartRange != changedRange)
            throw new InvalidOperationException("Keep changes reverted an adjustment.");
        window.RangeSelector.Children.OfType<RadioButton>()
            .First(item => Equals(item.Tag, baseline.EffectiveChartRange)).IsChecked = true;
        window.Preferences = window.Preferences with { ChartRangeSeconds = baseline.ChartRangeSeconds };
    }

    private void VerifyGaugeTourRestoration(MonitorPreferences baseline)
    {
        window.StartGuidedTour(MainWindow.TourTopic.Gauges, playImmediately: false);
        NextTourStep();
        if (CurrentTourCallout().Editor.Content is not ComboBox styles || styles.SelectedValue is not GaugeStyle)
            throw new InvalidOperationException("The gauge style preview is missing.");
        styles.SelectedValue = window.Preferences.GaugeStyle == GaugeStyle.Needle ? GaugeStyle.Bowl : GaugeStyle.Needle;
        DismissTourAfterChoosing(false);
        if (window.Preferences.GaugeStyle != baseline.GaugeStyle)
            throw new InvalidOperationException("The tour did not restore the original gauge style.");
    }

    private void VerifyHistoryTourRetention(MonitorPreferences baseline)
    {
        window.StartGuidedTour(MainWindow.TourTopic.History, playImmediately: false);
        NextTourStep();
        var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        recorder.TrendRange.SelectedIndex = baseline.HistoryTrendSevenDays ? 0 : 1;
        NextTourStep();
        DismissTourAfterChoosing(true);
        if (window.Preferences.HistoryTrendSevenDays == baseline.HistoryTrendSevenDays)
            throw new InvalidOperationException("Keep changes did not retain the History trend range.");
        window.StartGuidedTour(MainWindow.TourTopic.History, playImmediately: false);
        NextTourStep();
        recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        if (recorder.TrendRange.SelectedIndex != (baseline.HistoryTrendSevenDays ? 0 : 1))
            throw new InvalidOperationException("History did not open with the retained trend range.");
        recorder.TrendRange.SelectedIndex = baseline.HistoryTrendSevenDays ? 1 : 0;
        DismissTourAfterChoosing(true);
    }

    private async Task CaptureTourPracticeRuleAsync(MonitorPreferences baseline, string output, CancellationToken token)
    {
        window.StartGuidedTour(MainWindow.TourTopic.Captures, playImmediately: false);
        NextTourStep();
        NextTourStep();
        if (CurrentTourCallout().Editor.Content is not Panel fields)
            throw new InvalidOperationException("The practice capture rule editor is missing.");
        var threshold = fields.Children.OfType<TextBox>().First();
        threshold.Text = "0";
        NextTourStep();
        if (CurrentTourCallout().Heading.Text != Strings.TourDraft)
            throw new InvalidOperationException("An invalid capture rule advanced to review.");
        threshold.Text = "85";
        NextTourStep();
        if (CurrentTourCallout().Heading.Text != Strings.TourReview ||
            !CurrentTourCallout().Instruction.Text.Contains(Strings.TourReviewBody, StringComparison.Ordinal))
            throw new InvalidOperationException("The capture tour did not stop at review.");
        await RenderTourAsync(token);
        await CaptureGalleryVisualAsync(window, Path.Combine(output, "tour-capture-review.png"), 1, token);
        NextTourStep();
        if (window.ActiveTourCallout is not null || window.Preferences.AutoCapture != baseline.AutoCapture)
            throw new InvalidOperationException("The capture practice rule changed the operating settings.");
    }

    private TourCallout CurrentTourCallout() => window.ActiveTourCallout ??
        throw new InvalidOperationException("The guided tour disappeared unexpectedly.");

    private void NextTourStep() => ClickTourButton(CurrentTourCallout().NextButton);

    private static void ClickTourButton(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private async Task RenderTourAsync(CancellationToken token) =>
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, token);

    private void TryTourChart(string label, ResourceChartType type)
    {
        if (CurrentTourCallout().Heading.Text != label ||
            !CurrentTourCallout().Instruction.Text.Contains(label, StringComparison.Ordinal))
            throw new InvalidOperationException($"The Charts tour did not explain {label}.");
        window.ChartTypeSelector.SelectedItem = window.ChartTypeSelector.Items.OfType<ComboBoxItem>()
            .Single(item => Equals(item.Content, label));
        if (window.Preferences.ResourceChartType != type)
            throw new InvalidOperationException($"The chart selector did not switch to {label} during the tour.");
    }

    private void DismissTourAfterChoosing(bool keep)
    {
        var buttonText = keep ? Strings.TourKeep : Strings.TourRestore;
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = Application.Current.Windows.OfType<MessageDialog>().Single(owned => owned.Title == Strings.TourMenu);
            var border = (Border)dialog.Content;
            var layout = (DockPanel)border.Child;
            var buttons = layout.Children.OfType<WrapPanel>().Single();
            ClickTourButton(buttons.Children.OfType<Button>().Single(button => Equals(button.Content, buttonText)));
        });
        ClickTourButton(CurrentTourCallout().ExitButton);
    }

    private async Task VerifyChartTourPlaybackAsync(string output, CancellationToken token)
    {
        var voice = new PlaybackTestNarration();
        var baseline = window.Preferences;
        window.StartGuidedTour(MainWindow.TourTopic.Charts, voice, TimeSpan.FromMilliseconds(80), playImmediately: false);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, token);
        await VerifyChartTourOverlayPlaybackAsync(voice, token);

        ClickTourButton(ChartPlaybackCallout().PlayButton);
        if (!voice.IsSpeaking) throw new InvalidOperationException("Resuming did not restart the callout narration.");
        voice.Finish();
        await WaitForStepAsync(Strings.ChartHeatmap);
        VerifyChartPlaybackStep(Strings.ChartHeatmap, ResourceChartType.Heatmap);
        ClickTourButton(ChartPlaybackCallout().PlayButton);
        if (ChartPlaybackCallout().PlayButton.Content as string != Strings.TourResumePlayback || voice.IsSpeaking)
            throw new InvalidOperationException("The Pause tour button did not pause playback.");
        await Task.Delay(160, token);
        VerifyChartPlaybackStep(Strings.ChartHeatmap, ResourceChartType.Heatmap);

        ClickTourButton(ChartPlaybackCallout().PlayButton);
        voice.Finish();
        await WaitForStepAsync(Strings.Format(Strings.ChartFocusResourceChoice, window.CpuMetric.Label));
        if (window.Preferences.ResourceChartType != ResourceChartType.Focus || window.Preferences.FocusMetric != 0)
            throw new InvalidOperationException("Playback selected a Focus chart other than CPU.");
        await CaptureGalleryVisualAsync(window, Path.Combine(output, "tour-chart-playback.png"), 1, token);

        ChartPlaybackCallout().ReadToggle.IsChecked = false;
        await WaitForStepAsync(Strings.TourChartRange);
        await WaitForStepAsync(Strings.TourPause);
        await Task.Delay(160, token);
        if (ChartPlaybackCallout().Heading.Text != Strings.TourPause || ChartPlaybackCallout().PlayButton.IsVisible || voice.IsSpeaking)
            throw new InvalidOperationException("Playback did not stop at the hands-on Pause view exercise.");

        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = Application.Current.Windows.OfType<MessageDialog>().Single(owned => owned.Title == Strings.TourMenu);
            var panel = (DockPanel)((Border)dialog.Content).Child;
            ClickTourButton(panel.Children.OfType<WrapPanel>().Single().Children.OfType<Button>()
                .Single(button => Equals(button.Content, Strings.TourRestore)));
        });
        ClickTourButton(ChartPlaybackCallout().NextButton);
        if (window.ActiveTourCallout is not null || !voice.Disposed ||
            window.Preferences.ResourceChartType != baseline.ResourceChartType)
            throw new InvalidOperationException("Finishing Charts playback did not release narration and restore the chart.");

        async Task WaitForStepAsync(string heading)
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (ChartPlaybackCallout().Heading.Text == heading) return;
                await Task.Delay(25, token);
            }
            throw new InvalidOperationException($"Charts playback did not reach {heading}.");
        }
    }

    private async Task VerifyChartTourOverlayPlaybackAsync(PlaybackTestNarration voice, CancellationToken token)
    {
        var first = ChartPlaybackCallout();
        if (Math.Abs(first.PlayButton.TranslatePoint(new Point(), first).X -
                     first.Heading.TranslatePoint(new Point(), first).X) > 1)
            throw new InvalidOperationException("The play button did not align with the left edge of the callout.");
        ChartPlaybackCallout().ReadToggle.IsChecked = true;
        ClickTourButton(ChartPlaybackCallout().PlayButton);
        await Task.Delay(250, token);
        VerifyChartPlaybackStep(Strings.ChartOverlay, ResourceChartType.Overlay);
        if (ChartPlaybackCallout().PlayButton.Content as string != Strings.TourPausePlayback || !voice.IsSpeaking)
            throw new InvalidOperationException("The Charts tour advanced before the current narration finished.");

        window.ChartTypeSelector.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        if (ChartPlaybackCallout().PlayButton.Content as string != Strings.TourResumePlayback || voice.IsSpeaking)
            throw new InvalidOperationException("Touching the chart selector did not pause playback and narration.");
        await Task.Delay(160, token);
        VerifyChartPlaybackStep(Strings.ChartOverlay, ResourceChartType.Overlay);
    }

    private TourCallout ChartPlaybackCallout() => window.ActiveTourCallout ??
        throw new InvalidOperationException("Charts playback disappeared unexpectedly.");

    private void VerifyChartPlaybackStep(string label, ResourceChartType type)
    {
        if (ChartPlaybackCallout().Heading.Text != label || window.Preferences.ResourceChartType != type)
            throw new InvalidOperationException($"Charts playback did not show {label}.");
    }

    private async Task VerifyTopicPlaybackAsync(CancellationToken token)
    {
        (MainWindow.TourTopic Topic, string StopAt)[] topics =
        [
            (MainWindow.TourTopic.Basics, Strings.FlightRecorderPeak),
            (MainWindow.TourTopic.Gauges, Strings.GaugePeakWindow),
            (MainWindow.TourTopic.History, Strings.SavedIncidents),
            (MainWindow.TourTopic.Captures, Strings.TourDraft),
            (MainWindow.TourTopic.Activity, Strings.StartupTab)
        ];

        foreach (var (topic, stopAt) in topics)
        {
            var originalCapture = window.Preferences.AutoCapture;
            // Only the stop step is checked, so steps can advance as fast as the dispatcher shows them.
            window.StartGuidedTour(topic, readingTime: TimeSpan.FromMilliseconds(10));
            var first = Current();
            if (first.PlayButton.Visibility != Visibility.Visible ||
                !Equals(first.PlayButton.Content, Strings.TourPausePlayback))
                throw new InvalidOperationException($"The {topic} tour did not start playing by default.");
            if (topic == MainWindow.TourTopic.History)
            {
                var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
                recorder.HistoryMode.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                    Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                if (!Equals(Current().PlayButton.Content, Strings.TourResumePlayback))
                    throw new InvalidOperationException("Interacting with History did not pause its playback.");
                Click(Current().PlayButton);
            }

            for (var attempt = 0; attempt < 80 && Current().Heading.Text != stopAt; attempt++)
                await Task.Delay(25, token);
            var stop = Current();
            if (stop.Heading.Text != stopAt || stop.PlayButton.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException($"The {topic} tour did not stop at {stopAt}.");
            if (topic == MainWindow.TourTopic.Captures && stop.Editor.Content is not Panel)
                throw new InvalidOperationException("Capture playback bypassed the practice-rule editor.");
            Click(stop.ExitButton);
            if (window.ActiveTourCallout is not null || window.Preferences.AutoCapture != originalCapture)
                throw new InvalidOperationException($"Exiting {topic} playback left a tour or capture change active.");
        }

        TourCallout Current() => window.ActiveTourCallout ??
            throw new InvalidOperationException("The tour closed while playback was running.");
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class PlaybackTestNarration : ITourNarration
    {
        public bool IsSpeaking { get; private set; }
        public bool Disposed { get; private set; }
        public bool Read(string text) => IsSpeaking = text.Length > 0;
        public void Finish() => IsSpeaking = false;
        public void Stop() => Finish();
        public void Dispose()
        {
            Stop();
            Disposed = true;
        }
    }
}
