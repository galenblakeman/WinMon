using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    internal enum TourTopic { Basics, Gauges, Charts, History, Captures, Activity }

    private sealed record TourStep(string Title, Func<string> Text, Func<FrameworkElement> Anchor,
        Action? Prepare = null, Func<FrameworkElement>? Editor = null, Func<bool>? Validate = null,
        ResourceChartType? ChartPreview = null, bool HandsOn = false);

    private sealed record HistoryTourView(int Mode, int Range);

    private sealed class TourRun(MonitorPreferences baseline, string search, MonitorSample? selection,
        bool paused, DateTimeOffset? pausedAt, MonitorSample? heldEnd)
    {
        internal MonitorPreferences Baseline { get; } = baseline;
        internal string Search { get; } = search;
        internal MonitorSample? Selection { get; } = selection;
        internal bool Paused { get; } = paused;
        internal DateTimeOffset? PausedAt { get; } = pausedAt;
        internal MonitorSample? HeldEnd { get; } = heldEnd;
        internal required ITourNarration Voice { get; init; }
        internal required TimeSpan ReadingTime { get; init; }
        internal required string Topic { get; init; }
        internal required TourStep[] Steps { get; init; }
        internal int Index { get; set; }
        internal TourCallout? Card { get; set; }
        internal TourAdorner? Anchor { get; set; }
        internal FlightRecorderWindow? Recorder { get; set; }
        internal HistoryTourView? PreviousHistory { get; set; }
        internal int InitialHistoryRange { get; set; }
        internal int? AdjustedHistoryRange { get; set; }
        internal bool Ending { get; set; }
        internal TourPlayback Playback { get; set; }
        internal FrameworkElement? PlaybackSurface { get; set; }
        internal bool ReadAloud { get; set; }
        internal DispatcherTimer? PlaybackTimer { get; set; }
        internal bool CanPlay => Index < Steps.Length - 1 && !Steps[Index].HandsOn;
    }

    private TourRun? _tour;
    internal TourCallout? ActiveTourCallout => _tour?.Card;

    private void OnGuidedTour(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name } && Enum.TryParse<TourTopic>(name, out var topic))
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => StartGuidedTour(topic));
    }

    internal void StartGuidedTour(TourTopic topic, ITourNarration? narration = null, TimeSpan? readingTime = null,
        bool playImmediately = true)
    {
        if (!_preferencesLoaded || IsClosing || !_settingsWriteTask.IsCompleted) return;
        FinishGuidedTour();
        var (title, steps) = BuildGuidedTour(topic);
        _tour = new TourRun(_preferences, ActivitySearchBox.Text,
            SelectedSample, _viewPaused, _pausedAt, _heldChartEnd)
        {
            Topic = title, Steps = steps, Voice = narration ?? new TourNarration(),
            ReadingTime = readingTime ?? TimeSpan.FromSeconds(8),
            Playback = playImmediately ? TourPlayback.Playing : TourPlayback.Stopped
        };
        if (CompactMode) SetCompactView(false);
        ShowGuidedStep();
    }

    private void ShowGuidedStep()
    {
        if (_tour is not { } tour) return;
        StopPlaybackTimer(tour);
        tour.Voice.Stop();
        tour.Anchor?.Dispose();
        tour.Anchor = null;
        tour.Card = null;
        var step = tour.Steps[tour.Index];
        step.Prepare?.Invoke();
        if (!tour.CanPlay) tour.Playback = TourPlayback.Stopped;
        if (tour.Playback == TourPlayback.Playing) PreviewTourChart(step);
        var target = step.Anchor();
        var host = GetWindow(target) ?? this;
        if (host == this && tour.Recorder?.IsActive == true)
        {
            if (tour.PreviousHistory is null) tour.Recorder.Hide();
            Activate();
        }

        var card = CreateTourCallout(tour, step);
        AttachTourCallout(tour, host, target, card);
    }

    private TourCallout CreateTourCallout(TourRun tour, TourStep step)
    {
        var card = new TourCallout();
        tour.Card = card;
        card.Progress.Text = Strings.Format(Strings.TourProgress, tour.Topic, tour.Index + 1, tour.Steps.Length);
        card.Heading.Text = step.Title;
        card.Instruction.Text = step.Text();
        card.Editor.Content = step.Editor?.Invoke();
        card.Editor.Visibility = card.Editor.Content is null ? Visibility.Collapsed : Visibility.Visible;
        card.SetNotice(tour.Index == 0 ? Strings.TourTemporary : "");
        card.BackButton.Visibility = tour.Index > 0 ? Visibility.Visible : Visibility.Collapsed;
        card.NextButton.Content = tour.Index == tour.Steps.Length - 1 ? Strings.TourFinish : Strings.FlightRecorderNext;
        card.BackButton.Click += (_, _) => { PauseTourPlayback(); tour.Index--; ShowGuidedStep(); };
        card.NextButton.Click += (_, _) =>
        {
            if (step.Validate?.Invoke() == false) return;
            PauseTourPlayback();
            if (tour.Index == tour.Steps.Length - 1) FinishGuidedTour();
            else { tour.Index++; ShowGuidedStep(); }
        };
        card.ExitButton.Click += (_, _) => FinishGuidedTour();
        ConfigureTourPlayback(tour, step, card);
        AutomationProperties.SetHelpText(card.NextButton, $"{card.Progress.Text}. {step.Title}. {card.Instruction.Text}");
        return card;
    }

    private void AttachTourCallout(TourRun tour, Window host, FrameworkElement target, TourCallout card)
    {
        host.UpdateLayout();
        if (host.Content is FrameworkElement root && AdornerLayer.GetAdornerLayer(root) is { } layer)
        {
            SetTourPlaybackSurface(tour, root);
            var fallback = host is FlightRecorderWindow recorder ? (FrameworkElement)recorder.HistoryMode : ResourceHeader;
            tour.Anchor = new TourAdorner(root, target, fallback, card, layer);
            card.Loaded += (_, _) =>
            {
                if (!ReferenceEquals(_tour?.Card, card)) return;
                if (tour.Playback == TourPlayback.Playing) card.PlayButton.Focus();
                else card.NextButton.Focus();
            };
        }
        else
        {
            FinishGuidedTour(offerKeep: false);
        }
    }

    private void FinishGuidedTour(bool offerKeep = true, bool closing = false)
    {
        if (_tour is not { Ending: false } tour) return;
        tour.Ending = true;
        StopPlaybackTimer(tour);
        SetTourPlaybackSurface(tour, null);
        tour.Voice.Dispose();
        tour.Anchor?.Dispose();
        if (tour.Recorder is { } showing) RememberTourHistoryRange(tour, showing);
        var keep = offerKeep && ConfirmTourAdjustments(tour);
        _tour = null;
        RestoreTourHistory(tour, keep, closing);

        // Navigation is restored independently of the preference adjustments the user chose to keep.
        _preferences = keep ? GuidedTourPreferences.RestoreLayout(_preferences, tour.Baseline) :
            GuidedTourPreferences.Restore(_preferences, tour.Baseline);
        if (keep && tour.AdjustedHistoryRange is { } range)
            _preferences = _preferences with { HistoryTrendSevenDays = range == 1 };
        if (!closing) RestoreTourWindow(tour, keep);
    }

    private bool ConfirmTourAdjustments(TourRun tour)
    {
        if (tour.AdjustedHistoryRange is null && GuidedTourPreferences.SameAdjustments(tour.Baseline, _preferences))
            return false;
        var host = tour.Recorder is { IsActive: true } active ? (Window)active : this;
        return new MessageDialog(Strings.TourMenu, Strings.TourKeepPrompt, Strings.TourKeep,
            Strings.TourRestore) { Owner = host }.ShowDialog() == true;
    }

    private void RestoreTourHistory(TourRun tour, bool keep, bool closing)
    {
        if (tour.Recorder is not { } history) return;
        history.Closed -= OnTourHistoryClosed;
        history.PreviewKeyDown -= OnTourHistoryKeyDown;
        if (tour.PreviousHistory is { } previous)
        {
            if (!keep) history.TrendRange.SelectedIndex = previous.Range;
            history.HistoryMode.SelectedIndex = previous.Mode;
        }
        else if (history.IsLoaded && !closing) history.Close();
    }

    private void RestoreTourWindow(TourRun tour, bool keep)
    {
        _selectedSample = tour.Selection;
        _viewPaused = tour.Paused;
        _pausedAt = tour.PausedAt;
        _heldChartEnd = tour.HeldEnd;
        if (CompactMode != tour.Baseline.CompactMode)
        {
            // SetCompactView owns the native window transition and its saved geometry.
            _preferences = _preferences with { CompactMode = CompactMode };
            SetCompactView(tour.Baseline.CompactMode);
        }

        if (!keep) RestoreTourControls();

        RestoreActivityTab();
        ActivitySearchBox.Text = tour.Search;
        ApplyActivityPanel();
        UpdateActivityTopAvailability();
        RefreshPresentation();
        if (!IsClosing) HelpMenu.Focus();
    }

    private void RestoreTourControls()
    {
        ApplyGaugeStyle();
        BuildChartSelectors();
        RestoreChartControls();
        BuildRangeChips();
        ApplyActivityTopCount(_preferences.TopProcessCount);
        Processes.Load(ProcessListSettings.From(_preferences), _preferences.PinnedProcesses);
        ServiceView.RestoreFilters(_preferences.ServiceSortColumn, _preferences.ServiceStatusFilter,
            _preferences.ServiceIncludeWorkers);
        ServiceView.RestorePins(_preferences.PinnedServices);
        ServiceView.PinnedOnly = _preferences.ServicePinnedOnly;
        StartupAppsView.RestoreStatusFilter(_preferences.StartupStatusFilter);
        UsageView.Load(UsageSettings(_preferences));
        ConnectionView.RestorePins(_preferences.PinnedConnections);
        ConnectionView.Load(ConnectionSettings(_preferences));
        ApplyActionsHidden();
    }

    internal MonitorPreferences WithoutTourPreview(MonitorPreferences preferences) =>
        _tour is { } tour ? GuidedTourPreferences.Restore(preferences, tour.Baseline) : preferences;

    private bool OnTourEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _tour?.Card is not { IsKeyboardFocusWithin: true } card ||
            card.Editor.Content is ComboBox { IsDropDownOpen: true }) return false;
        FinishGuidedTour();
        e.Handled = true;
        return true;
    }

    private void OnTourHistoryKeyDown(object sender, KeyEventArgs e) => OnTourEscape(e);

    private FlightRecorderWindow? ShowTourHistory(int mode)
    {
        if (_tour is not { } tour) return null;
        if (tour.Recorder is null)
        {
            var existing = _flightRecorder;
            if (existing is not null)
                tour.PreviousHistory = new HistoryTourView(existing.HistoryMode.SelectedIndex, existing.TrendRange.SelectedIndex);
            OpenFlightRecorder();
            tour.Recorder = _flightRecorder;
            if (tour.Recorder is { } opened)
            {
                tour.InitialHistoryRange = opened.TrendRange.SelectedIndex;
                opened.PreviewKeyDown += OnTourHistoryKeyDown;
                opened.Closed += OnTourHistoryClosed;
            }
        }

        if (tour.Recorder is not { } history) return null;
        if (!history.IsVisible) history.Show();
        if (history.WindowState == WindowState.Minimized) history.WindowState = WindowState.Normal;
        history.Activate();
        if (mode >= 0) history.HistoryMode.SelectedIndex = mode;
        return history;
    }

    private void OnTourHistoryClosed(object? sender, EventArgs e)
    {
        if (_tour is not { } tour || sender is not FlightRecorderWindow history || history != tour.Recorder) return;
        RememberTourHistoryRange(tour, history);
        tour.Recorder = null;
        tour.PreviousHistory = null;
        if (!IsClosing) FinishGuidedTour();
    }

    private static void RememberTourHistoryRange(TourRun tour, FlightRecorderWindow history)
    {
        var range = history.TrendRange.SelectedIndex;
        tour.AdjustedHistoryRange = range >= 0 && range != tour.InitialHistoryRange ? range : null;
    }
}
