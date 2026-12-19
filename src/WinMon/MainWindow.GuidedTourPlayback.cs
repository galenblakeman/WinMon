using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    private enum TourPlayback { Stopped, Playing, Paused }

    private bool _previewingTourChart;

    private void ConfigureTourPlayback(TourRun tour, TourStep step, TourCallout card)
    {
        card.ReadToggle.IsChecked = tour.ReadAloud;
        card.PlayButton.Visibility = tour.CanPlay ? Visibility.Visible : Visibility.Collapsed;
        UpdateTourPlayButton(tour);
        if (card.Editor.Content is not null)
        {
            card.Editor.PreviewMouseDown += OnTourInput;
            card.Editor.PreviewMouseWheel += OnTourInput;
            card.Editor.PreviewKeyDown += OnTourInput;
            card.Editor.PreviewTouchDown += OnTourInput;
        }
        card.PlayButton.Click += (_, _) =>
        {
            if (tour.Playback == TourPlayback.Playing)
            {
                PauseTourPlayback();
                return;
            }

            tour.Playback = TourPlayback.Playing;
            PreviewTourChart(step);
            UpdateTourPlayButton(tour);
            UpdateTourPlaybackInstruction(tour);
            ScheduleTourAdvance(tour, ReadTourStep(tour, card));
        };
        card.ReadToggle.Checked += (_, _) =>
        {
            tour.ReadAloud = true;
            ScheduleTourAdvance(tour, ReadTourStep(tour, card));
        };
        card.ReadToggle.Unchecked += (_, _) =>
        {
            tour.ReadAloud = false;
            tour.Voice.Stop();
            if (card.Notice.Text == Strings.TourSpeechUnavailable)
                card.SetNotice(tour.Index == 0 ? Strings.TourTemporary : "");
            ScheduleTourAdvance(tour, speaking: false);
        };
        ScheduleTourAdvance(tour, ReadTourStep(tour, card));
    }

    private static bool ReadTourStep(TourRun tour, TourCallout card)
    {
        if (!tour.ReadAloud) return false;
        if (tour.Voice.Read($"{card.Heading.Text}. {card.Instruction.Text}")) return true;
        card.SetNotice(Strings.TourSpeechUnavailable);
        return false;
    }

    private void PreviewTourChart(TourStep step)
    {
        if (step.ChartPreview is not { } type) return;
        var item = ChartTypeSelector.Items.OfType<ComboBoxItem>().FirstOrDefault(choice =>
            choice.Tag is ResourceChartChoice chart && chart.Type == type &&
            (type != ResourceChartType.Focus || chart.Metric == 0));
        if (item is null || item == ChartTypeSelector.SelectedItem) return;

        _previewingTourChart = true;
        try { ChartTypeSelector.SelectedItem = item; }
        finally { _previewingTourChart = false; }
    }

    private void ScheduleTourAdvance(TourRun tour, bool speaking)
    {
        StopPlaybackTimer(tour);
        if (tour.Playback != TourPlayback.Playing) return;

        // A zero-timeout SAPI completion check keeps the dispatcher responsive during speech.
        tour.PlaybackTimer = new DispatcherTimer(speaking ? TimeSpan.FromMilliseconds(100) : tour.ReadingTime,
            DispatcherPriority.Background, (sender, _) =>
            {
                if (_tour != tour || tour.Ending || tour.Playback != TourPlayback.Playing ||
                    !ReferenceEquals(sender, tour.PlaybackTimer)) return;
                if (speaking && tour.Voice.IsSpeaking) return;
                StopPlaybackTimer(tour);
                tour.Index++;
                ShowGuidedStep();
            }, Dispatcher);
    }

    private static void StopPlaybackTimer(TourRun tour)
    {
        tour.PlaybackTimer?.Stop();
        tour.PlaybackTimer = null;
    }

    private void PauseTourPlayback()
    {
        if (_tour is not { Playback: TourPlayback.Playing } tour) return;
        tour.Playback = TourPlayback.Paused;
        StopPlaybackTimer(tour);
        tour.Voice.Stop();
        UpdateTourPlayButton(tour);
        UpdateTourPlaybackInstruction(tour);
    }

    private void SetTourPlaybackSurface(TourRun tour, FrameworkElement? surface)
    {
        if (tour.PlaybackSurface == surface) return;
        if (tour.PlaybackSurface is { } previous)
        {
            previous.PreviewMouseDown -= OnTourInput;
            previous.PreviewMouseWheel -= OnTourInput;
            previous.PreviewKeyDown -= OnTourInput;
            previous.PreviewTouchDown -= OnTourInput;
        }

        tour.PlaybackSurface = surface;
        if (surface is null) return;
        surface.PreviewMouseDown += OnTourInput;
        surface.PreviewMouseWheel += OnTourInput;
        surface.PreviewKeyDown += OnTourInput;
        surface.PreviewTouchDown += OnTourInput;
    }

    private void OnTourInput(object? sender, InputEventArgs e) => PauseTourPlayback();

    private static void UpdateTourPlaybackInstruction(TourRun tour)
    {
        if (tour.Card is not { } card) return;
        card.Instruction.Text = tour.Steps[tour.Index].Text();
        AutomationProperties.SetHelpText(card.NextButton,
            $"{card.Progress.Text}. {card.Heading.Text}. {card.Instruction.Text}");
    }

    private static void UpdateTourPlayButton(TourRun tour)
    {
        if (tour.Card is not { } card) return;
        card.PlayButton.Content = tour.Playback switch
        {
            TourPlayback.Playing => Strings.TourPausePlayback,
            TourPlayback.Paused => Strings.TourResumePlayback,
            _ => Strings.TourStartPlayback
        };
        ButtonIcon.SetData(card.PlayButton,
            tour.Playback == TourPlayback.Playing ? ButtonIcon.Pause : ButtonIcon.Start);
    }
}
