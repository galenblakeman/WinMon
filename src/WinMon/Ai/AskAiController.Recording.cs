using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Ai;

internal sealed partial class AskAiController
{
    private const int MaximumAskAiRecordingSeconds = 300;

    [GeneratedRegex(@"^\s*(?:(?:please|(?:can|could|would) you)\s+)?(?:record|capture)\s+(?:(?:an?\s+incident|(?:my\s+)?(?:activity|readings))\s+)?(?:for\s+)?(?:the\s+next\s+)?(?<count>[+-]?[0-9]+(?:\.[0-9]+)?|a|one|sixty)\s*(?<unit>seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)(?:\s+as\s+an?\s+incident)?(?:\s+please)?\s*[.!?]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AskAiIncidentRecordingPrompt();

    [GeneratedRegex(@"^\s*(?:record|capture)\s+(?:an?\s+incident\s+)?if\s+(?<metric>cpu|gpu|memory|commit)\s+(?:exceeds|is above|reaches)\s+(?<threshold>[0-9]+(?:\.[0-9]+)?)\s*%\s+for\s+(?<hold>[0-9]+)\s+seconds?\s+within\s+(?<window>[0-9]+)\s+seconds?[.!?]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AskAiConditionalRecordingPrompt();

    private async Task RecordConditionalAskAiIncidentAsync(string prompt, Match match, TimeProvider clock)
    {
        var metric = match.Groups["metric"].Value.ToLowerInvariant() switch
        {
            "gpu" => CaptureMetric.Gpu,
            "memory" => CaptureMetric.Memory,
            "commit" => CaptureMetric.CommitUtilizationPercent,
            _ => CaptureMetric.Cpu
        };
        if (!int.TryParse(match.Groups["window"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            !int.TryParse(match.Groups["hold"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hold) ||
            !double.TryParse(match.Groups["threshold"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var threshold) ||
            seconds is < 1 or > MaximumAskAiRecordingSeconds || hold < 1 || hold > seconds ||
            threshold is < 1 or > 100)
        {
            _aiStatus = Strings.AiConditionalRecordingRange;
            UpdateAskAi();
            return;
        }
        await RecordAskAiIncidentAsync(prompt, seconds, clock, new(metric, true, threshold, hold));
    }

    private async Task RecordAskAiIncidentAsync(string prompt, Match recording, TimeProvider clock)
    {
        var count = recording.Groups["count"].Value.ToLowerInvariant();
        var unit = char.ToLowerInvariant(recording.Groups["unit"].Value[0]);
        var number = count switch
        {
            "a" or "one" => 1,
            "sixty" => 60,
            _ => int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0
        };
        var secondsPerUnit = unit == 'm' ? 60 : 1;
        if (unit == 'h' || number < 1 || number > MaximumAskAiRecordingSeconds / secondsPerUnit)
        {
            _aiStatus = Strings.Format(Strings.AiRecordingRange, MaximumAskAiRecordingSeconds);
            UpdateAskAi();
            return;
        }
        await RecordAskAiIncidentAsync(prompt, number * secondsPerUnit, clock);
    }

    private async Task RecordAskAiIncidentAsync(string prompt, int seconds, TimeProvider clock, CaptureRuleSetting? rule = null)
    {
        if (window._preferences.DataMode == AiDataMode.Off)
        {
            _aiStatus = Strings.AiRecordingNeedsData;
            UpdateAskAi();
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(window.Lifetime.Token);
        _aiRequest = request;
        var conversationVersion = _aiConversationVersion;
        AiMessage[] turn = [.. _aiConversation, new("user", prompt) { UsesWinMonContext = true }];
        try
        {
            var confirmation = rule is null ? Strings.Format(Strings.AiRecordingConfirm, seconds) :
                Strings.Format(Strings.AiConditionalRecordingConfirm, seconds, CaptureReportText.Rule(rule, new ResourceSample()));
            await ApproveAiSendAsync(new(Strings.AiRecordingStart, confirmation,
                Strings.AiRecordingStart, ActionIcon: ButtonIcon.Start), turn, request);

            var folder = window._preferences.AutoCapture.Folder ?? window._preferenceStore.DefaultCaptureFolder;
            var observations = new List<IncidentObservation>(seconds + 1);
            var start = clock.GetUtcNow();
            var duration = TimeSpan.FromSeconds(seconds);
            var end = start + duration;
            var startedAt = clock.GetTimestamp();
            var trigger = rule is null ? null : new CaptureRules([rule], TimeSpan.Zero, Environment.ProcessorCount);
            CaptureFired? fired = null;
            void Observe(MonitorSample sample)
            {
                if (request.IsCancellationRequested || sample.Timestamp < start || sample.Timestamp >= end ||
                    clock.GetElapsedTime(startedAt) >= duration)
                    return;

                var capture = window.Session.Connections.Latest;
                var network = capture?.Network is { AllProcesses: false } traffic &&
                              SampleKey.Of(capture.Sample) == SampleKey.Of(sample)
                    ? MainWindow.WithoutIncidentEndpoints(traffic) : null;
                observations.Add(new(sample, network, network is null ? [] : capture!.Owners, null, null));
                if (fired is null && trigger is not null)
                    fired = trigger.Observe(sample).FirstOrDefault();
            }

            window.Session.LiveSampleRecorded += Observe;
            try
            {
                var wait = Task.Delay(duration, clock, request.Token);
                _aiStatus = Strings.Format(Strings.AiRecordingActive, seconds);
                UpdateAskAi(turn);
                await wait;
            }
            finally
            {
                window.Session.LiveSampleRecorded -= Observe;
            }

            request.Token.ThrowIfCancellationRequested();
            if (!observations.Any(row => !row.Sample.IsGap))
            {
                _aiStatus = Strings.AiRecordingNoReadings;
                return;
            }
            if (rule is not null && fired is null)
            {
                _aiStatus = Strings.AiConditionalRecordingNoTrigger;
                return;
            }

            var write = Task.Run(() => SaveAskAiIncident(folder, start, observations, fired, request.Token), request.Token);
            MainWindow.ExportWrites.Add(write);
            try
            {
                _aiStatus = Strings.AiRecordingSaving;
                UpdateAskAi(turn);
                var id = await write;
                if (conversationVersion == _aiConversationVersion && !window.IsClosing)
                    await SaveAskAiTurnAsync(turn, new("assistant", Strings.Format(Strings.AiRecordingSaved, id))
                        { UsesWinMonContext = true, RecordedIncidentId = id }, _aiLastProvider, conversationVersion);
            }
            finally
            {
                MainWindow.ExportWrites.Remove(write);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiStopped;
        }
        catch (Exception ex) when (MainWindow.IsIncidentWriteError(ex))
        {
            Trace.TraceWarning("Ask AI could not save a recording: {0}", ex.GetType().Name);
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiRecordingSaveFailed;
        }
        finally
        {
            _aiRequest = null;
            UpdateAskAi();
            if (window.AskAiDock.IsVisible && !window.IsClosing) _askAiPanel?.FocusPrompt();
        }
    }

    private static string SaveAskAiIncident(string folder, DateTimeOffset start, List<IncidentObservation> captured,
        CaptureFired? fired, CancellationToken token)
    {
        var samples = captured.Select(row => row.Sample).ToArray();
        var metric = fired?.Rule.Metric ?? CaptureMetric.Cpu;
        var selected = fired?.Fired ?? IncidentTimeline.Peak(samples, metric) ?? samples.First(sample => !sample.IsGap);
        var observations = captured.Select((row, index) =>
        {
            var changes = IncidentTimeline.Changes(index > 0 ? samples[index - 1] : null, row.Sample);
            return row with { Started = changes?.Started, Stopped = changes?.Stopped };
        }).ToArray();
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
            metric, Array.IndexOf(samples, selected))
        {
            Trigger = fired is null ? null : new IncidentTrigger(metric, fired.Rule.Threshold, fired.Rule.Seconds,
                fired.Run[^1], fired.Rule.Target, fired.Process?.Identity, fired.Process?.Name)
        };
        var name = FormattableString.Invariant($"WinMon-recording_{start:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.wmincident");
        var path = Path.GetFullPath(Path.Combine(folder, name));
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        recording.Save(path, overwrite: false);
        return AiSavedIncidents.IdFor(new FlightRecorderWindow.SavedIncidentRow(path, File.GetLastWriteTimeUtc(path)));
    }
}
