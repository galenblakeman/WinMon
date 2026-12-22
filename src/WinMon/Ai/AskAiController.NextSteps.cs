using MonCore.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal sealed partial class AskAiController
{
    private const int AiNextStepLimit = 2;
    // Crashes are logged between samples, and a sample can be up to five seconds long.
    private static readonly TimeSpan AiLeadTolerance = TimeSpan.FromSeconds(5);

    /// <summary>The buttons for a reply, without any whose target WinMon no longer has.</summary>
    private AiNextStep[] ReadAskAiNextSteps(AiLead lead)
    {
        var steps = new List<AiNextStep>();
        if (lead.Time is { } time && (LeadSample(time) is not null || HasLeadTrend(time)))
            steps.Add(new(AiNextStepKind.History,
                Strings.Format(Strings.AiNextStepHistory, lead.TimeLabel(DateTime.Now)), lead));
        if (LeadProcess(lead) is not null)
            steps.Add(new(AiNextStepKind.Process, Strings.Format(Strings.AiNextStepProcess, lead.Process), lead));
        if (AiPromptSuggestions.CaptureRule(lead.Metric, lead.Process) is { } rule)
            steps.Add(new(AiNextStepKind.CaptureRule, rule.Label, lead));
        return [.. steps.Take(AiNextStepLimit)];
    }

    private MonitorSample? LeadSample(DateTimeOffset time)
    {
        MonitorSample? nearest = null;
        var distance = AiLeadTolerance;
        foreach (var sample in window.Session.History.Samples)
        {
            var apart = (sample.Timestamp - time).Duration();
            if (sample.IsGap || apart > distance) continue;
            nearest = sample;
            distance = apart;
        }
        return nearest;
    }

    private bool HasLeadTrend(DateTimeOffset time) =>
        window._resourceTrends.FindBucket(time)?.Values.Values.Any(value => value.Average is not null) == true;

    /// <summary>The process while it runs, otherwise as it was at the recorded time.</summary>
    private (MonitorSample? Moment, ProcessUsage Process)? LeadProcess(AiLead lead)
    {
        if (lead.Process is not { } name) return null;
        if (Find(window.Session.LatestFull) is { } running) return (null, running);
        return lead.Time is { } time && LeadSample(time) is { } moment && Find(moment) is { } recorded
            ? (moment, recorded) : null;

        ProcessUsage? Find(MonitorSample? sample) => sample?.Processes
            .Where(process => string.Equals(process.Name, name, StringComparison.OrdinalIgnoreCase))
            .MaxBy(process => process.ObservedCpuPercent ?? 0);
    }

    /// <summary>Opens a view or fills in the prompt. It never changes a setting, sends a question or acts on a process.</summary>
    private void FollowAskAiNextStep(AiNextStep step)
    {
        if (window.IsClosing || window.CompactMode) return;
        switch (step.Kind)
        {
            case AiNextStepKind.History when step.Lead.Time is { } time:
                ShowInHistory(time, step.Lead.Metric);
                break;
            case AiNextStepKind.Process when LeadProcess(step.Lead) is { } target:
                window.SelectedSample = target.Moment;
                window.ProcessesTab.IsChecked = true;
                window.RefreshPresentation();
                // An AI navigation action promises to reveal this exact lifetime. A name search can leave the row
                // hidden by App Only or Pinned Only and can select a similarly named process instead.
                window.Processes.ShowProcess(target.Process);
                window.Processes.SelectProcess(target.Process, grouped: false);
                window.RefreshPresentation();
                break;
            case AiNextStepKind.CaptureRule when _aiRequest is null && _captureDraft is null &&
                AiPromptSuggestions.CaptureRule(step.Lead.Metric, step.Lead.Process) is { } rule:
                _askAiPanel?.PrefillPrompt(rule);
                break;
        }
        // The target can expire between the last reading and the click.
        _askAiPanel?.RefreshNextSteps();
    }

    private void ShowInHistory(DateTimeOffset time, CaptureMetric? metric)
    {
        var sample = LeadSample(time);
        if (sample is null && !HasLeadTrend(time)) return;
        var opened = window._flightRecorder is null;
        window.OpenFlightRecorder();
        if (window._flightRecorder is not { } recorder) return;
        if (!opened) window.UpdateFlightRecorder(recorder);
        recorder.ShowTime(sample?.Timestamp ?? time, metric, detailed: sample is not null);
    }
}
