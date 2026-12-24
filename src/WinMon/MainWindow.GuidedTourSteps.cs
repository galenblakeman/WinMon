using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    private (string Title, TourStep[] Steps) BuildGuidedTour(TourTopic topic)
    {
        TourStep gauge = new(Strings.TourReadGauge, () => _preferences.GaugeStyle.HasPeakLabel()
                ? Strings.TourReadGaugeBody : Strings.TourGaugeDetailBody, () => CpuMetricHost);
        TourStep range = new(Strings.TourChartRange, () => Strings.TourChartRangeBody, () => RangeSelector,
            () => SetChartPanelCollapsed(false));
        TourStep ranking = new(Strings.TourRank, () => Strings.TourRankBody, () => Processes.ProcessSortSelector,
            () => ShowTourActivity(ProcessesTab));
        TourStep peak = new(Strings.FlightRecorderPeak, () =>
            _tour?.Recorder?.PeakButton.IsEnabled == true ? Strings.TourPeakBody : Strings.TourNoHistory,
            () => (FrameworkElement?)_tour?.Recorder?.PeakButton ?? FlightRecorderButton,
            () => ShowTourHistory(0));
        TourStep saved = new(Strings.SavedIncidents, () => Strings.TourSavedBody,
            () => (FrameworkElement?)_tour?.Recorder?.SavedIncidentList ?? FlightRecorderButton,
            () => ShowTourHistory(2));

        return topic switch
        {
            TourTopic.Basics => (Strings.TourBasics, [gauge, range, ranking, peak]),
            TourTopic.Gauges => (Strings.TourGauges,
            [
                gauge,
                new(Strings.SettingsGaugeStyle, () => Strings.TourGaugeStyleBody, () => CpuMetricHost,
                    Editor: TourGaugeStyles),
                new(Strings.GaugePeakWindow, () => Strings.GaugePeakWindowExplanation, () => CpuMetricHost,
                    Editor: TourGaugePeakWindows)
            ]),
            TourTopic.Charts => (Strings.TourCharts, BuildChartTour(range)),
            TourTopic.History => (Strings.FlightRecorderShort,
            [
                peak,
                new(Strings.FlightRecorderLongerTrends, () => Strings.TourTrendsBody,
                    () => (FrameworkElement?)_tour?.Recorder?.TrendRange ?? FlightRecorderButton,
                    () => ShowTourHistory(1)),
                saved
            ]),
            TourTopic.Captures => (Strings.AutoCaptureHeading, BuildCaptureTour(saved)),
            _ => (Strings.TourActivity, BuildActivityTour(ranking))
        };
    }

    private TourStep[] BuildChartTour(TourStep range) =>
    [
        ChartTypeStep(Strings.ChartOverlay, Strings.TourChartOverlayBody, ResourceChartType.Overlay),
        ChartTypeStep(Strings.ChartHeatmap, Strings.TourChartHeatmapBody, ResourceChartType.Heatmap),
        ChartTypeStep(Strings.Format(Strings.ChartFocusResourceChoice, CpuMetric.Label),
            Strings.TourChartFocusCpuBody, ResourceChartType.Focus),
        range,
        new(Strings.TourPause, () => Strings.TourPauseBody, () => ChartViewButton, () => SetChartPanelCollapsed(false))
    ];

    private TourStep[] BuildActivityTour(TourStep ranking) =>
    [
        ranking,
        new(Strings.TourFilter, () => Strings.TourFilterBody, () => ActivitySearchBorder,
            () => ShowTourActivity(ProcessesTab)),
        new(Strings.TourActions, () => Strings.TourActionsBody,
            () => Processes.ProcessActions.IsVisible ? Processes.ProcessActions : Processes,
            () => ShowTourActivity(ProcessesTab)),
        new(Strings.TourActivity, () => Strings.TourTablesBody, () => ActivityHeader,
            () => SetActivityPanelCollapsed(false)),
        new(Strings.Services, () => Strings.ServicesTabHelp, () => ServiceView.Sort,
            () => ShowTourActivity(ServicesTab)),
        new(Strings.ConnectionsTab, () => Strings.ConnectionsTabHelp, () => ActivitySearchBorder,
            () => ShowTourActivity(ConnectionsTab)),
        new(Strings.UsageTab, () => Strings.UsageTabHelp, () => UsageView.Sort,
            () => ShowTourActivity(UsageTab)),
        new(Strings.StartupTab, () => Strings.StartupAppsHelp, () => StartupAppsView.StatusFilter,
            () => ShowTourActivity(StartupAppsTab))
    ];

    private TourStep ChartTypeStep(string title, string explanation, ResourceChartType preview) =>
        new(title, () => _tour?.Playback == TourPlayback.Playing
                ? explanation : Strings.Format(Strings.TourChooseChart, title) + " " + explanation,
            () => ChartTypeSelector, () => SetChartPanelCollapsed(false), ChartPreview: preview);

    private void ShowTourActivity(RadioButton tab)
    {
        SetActivityPanelCollapsed(false);
        tab.IsChecked = true;
    }

    private FrameworkElement TourGaugeStyles()
    {
        (GaugeStyle Value, string Label)[] choices =
        [
            (GaugeStyle.Bowl, Strings.GaugeBowl), (GaugeStyle.Needle, Strings.GaugeNeedle),
            (GaugeStyle.SegmentedArc, Strings.GaugeSegmentedArc), (GaugeStyle.LeftBar, Strings.GaugeLeftBar),
            (GaugeStyle.BottomBar, Strings.GaugeBottomBar), (GaugeStyle.SegmentedBar, Strings.GaugeSegmentedBar),
            (GaugeStyle.HistoryLine, Strings.GaugeHistoryLine), (GaugeStyle.HistoryBars, Strings.GaugeHistoryBars),
            (GaugeStyle.HistoryBackdrop, Strings.GaugeHistoryBackdrop),
            (GaugeStyle.None, Strings.None)
        ];
        return TourChoice(choices, _preferences.GaugeStyle, Strings.SettingsGaugeStyle, style =>
        {
            _preferences = _preferences with { GaugeStyle = style };
            ApplyGaugeStyle();
            RefreshPresentation();
        });
    }

    private FrameworkElement TourGaugePeakWindows() =>
        TourChoice(new[] { 60, 120, 300, 600 }.Select(seconds =>
                (seconds, Strings.Format(Strings.GaugePeakWindowMinutes, seconds / 60))),
            _preferences.GaugePeakWindowSeconds, Strings.GaugePeakWindow, seconds =>
            {
                _preferences = _preferences with { GaugePeakWindowSeconds = seconds };
                RefreshPresentation();
            });

    private static ComboBox TourChoice<T>(IEnumerable<(T Value, string Label)> choices, T selected,
        string label, Action<T> update)
    {
        var box = new ComboBox
        {
            ItemsSource = choices.Select(choice => new ComboBoxItem { Tag = choice.Value, Content = choice.Label }).ToArray(),
            SelectedValuePath = nameof(ComboBoxItem.Tag),
            SelectedValue = selected
        };
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) => { if (box.SelectedValue is T value) update(value); };
        return box;
    }

    private TourStep[] BuildCaptureTour(TourStep saved)
    {
        var draft = _preferences.AutoCapture.Rules.FirstOrDefault(rule => rule.Metric == CaptureMetric.Cpu)
                    ?? CaptureRuleSetting.Defaults.First(rule => rule.Metric == CaptureMetric.Cpu);
        var threshold = new TextBox { Text = draft.Threshold.ToString(CultureInfo.CurrentCulture), MaxLength = 12 };
        var duration = new TextBox { Text = draft.Seconds.ToString(CultureInfo.CurrentCulture), MaxLength = 3 };
        var fields = new StackPanel();
        AddField(Strings.Format(Strings.AutoCaptureThresholdFor, Strings.CPU) + " (%)", threshold);
        AddField(Strings.Format(Strings.AutoCaptureSecondsFor, Strings.CPU), duration);

        void AddField(string name, TextBox field)
        {
            var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLabeledBy(field, label);
            fields.Children.Add(label);
            fields.Children.Add(field);
        }

        bool ReadDraft()
        {
            if (AutoCaptureSection.TryReadCondition(draft, threshold, duration,
                    out var level, out var seconds, out var error, out var invalid))
            {
                draft = draft with { Threshold = level, Seconds = seconds };
                return true;
            }

            _tour?.Card?.SetNotice(error ?? "");
            invalid?.Focus();
            return false;
        }

        FrameworkElement DraftEditor()
        {
            // The fields retain typed values when navigating back; the previous card releases the panel.
            if (fields.Parent is ContentControl previous) previous.Content = null;
            return fields;
        }

        return
        [
            saved,
            new(Strings.DiskTraceTab, () => Strings.TourTraceBody,
                () => _tour?.Recorder is { } recorder && recorder.DiskTraceTab.IsVisible
                    ? recorder.DiskTraceTab : (FrameworkElement?)_tour?.Recorder?.SavedIncidentList ?? FlightRecorderButton,
                () => ShowTourHistory(-1)),
            new(Strings.TourDraft, () => Strings.TourDraftBody,
                () => FileMenu, Editor: DraftEditor,
                Validate: ReadDraft, HandsOn: true),
            new(Strings.TourReview, () =>
                    Strings.Format(Strings.AutoCaptureRuleText, Strings.CPU,
                        CaptureReportText.Value(draft.Metric, draft.Threshold), draft.Seconds) + "\n" + Strings.TourReviewBody,
                () => FileMenu)
        ];
    }
}
