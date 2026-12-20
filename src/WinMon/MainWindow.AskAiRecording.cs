using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon;

public partial class MainWindow
{
    private const int MaximumAskAiRecordingSeconds = 300;

    [GeneratedRegex(@"^\s*(?:(?:please|(?:can|could|would) you)\s+)?(?:record|capture)\s+(?:(?:an?\s+incident|(?:my\s+)?(?:activity|readings))\s+)?(?:for\s+)?(?:the\s+next\s+)?(?<count>[+-]?[0-9]+(?:\.[0-9]+)?|a|one|sixty)\s*(?<unit>seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)(?:\s+as\s+an?\s+incident)?(?:\s+please)?\s*[.!?]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AskAiIncidentRecordingPrompt();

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
        if (_preferences.DataMode == AiDataMode.Off)
        {
            _aiStatus = Strings.AiRecordingNeedsData;
            UpdateAskAi();
            return;
        }

        var seconds = number * secondsPerUnit;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        _aiRequest = request;
        var conversationVersion = _aiConversationVersion;
        AiMessage[] turn = [.. _aiConversation, new("user", prompt) { UsesWinMonContext = true }];
        try
        {
            await ApproveAiSendAsync(new(Strings.AiRecordingStart, Strings.Format(Strings.AiRecordingConfirm, seconds),
                Strings.AiRecordingStart, ActionIcon: ButtonIcon.Start), turn, request);

            var folder = _preferences.AutoCapture.Folder ?? _preferenceStore.DefaultCaptureFolder;
            var observations = new List<IncidentObservation>(seconds + 1);
            var start = clock.GetUtcNow();
            var duration = TimeSpan.FromSeconds(seconds);
            var end = start + duration;
            var startedAt = clock.GetTimestamp();
            void Observe(MonitorSample sample)
            {
                if (request.IsCancellationRequested || sample.Timestamp < start || sample.Timestamp >= end ||
                    clock.GetElapsedTime(startedAt) >= duration)
                    return;

                var capture = Session.Connections.Latest;
                var network = capture?.Network is { AllProcesses: false } traffic &&
                              SampleKey.Of(capture.Sample) == SampleKey.Of(sample)
                    ? WithoutIncidentEndpoints(traffic) : null;
                observations.Add(new(sample, network, network is null ? [] : capture!.Owners, null, null));
            }

            Session.LiveSampleRecorded += Observe;
            try
            {
                var wait = Task.Delay(duration, clock, request.Token);
                _aiStatus = Strings.Format(Strings.AiRecordingActive, seconds);
                UpdateAskAi(turn);
                await wait;
            }
            finally
            {
                Session.LiveSampleRecorded -= Observe;
            }

            request.Token.ThrowIfCancellationRequested();
            if (!observations.Any(row => !row.Sample.IsGap))
            {
                _aiStatus = Strings.AiRecordingNoReadings;
                return;
            }

            var write = Task.Run(() => SaveAskAiIncident(folder, start, observations, request.Token), request.Token);
            ExportWrites.Add(write);
            try
            {
                _aiStatus = Strings.AiRecordingSaving;
                UpdateAskAi(turn);
                var id = await write;
                if (conversationVersion == _aiConversationVersion && !IsClosing)
                    await SaveAskAiTurnAsync(turn, new("assistant", Strings.Format(Strings.AiRecordingSaved, id))
                        { UsesWinMonContext = true, RecordedIncidentId = id }, _aiLastProvider, conversationVersion);
            }
            finally
            {
                ExportWrites.Remove(write);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiStopped;
        }
        catch (Exception ex) when (IsIncidentWriteError(ex))
        {
            Trace.TraceWarning("Ask AI could not save a recording: {0}", ex.GetType().Name);
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiRecordingSaveFailed;
        }
        finally
        {
            _aiRequest = null;
            UpdateAskAi();
            if (AskAiDock.IsVisible && !IsClosing) _askAiPanel?.FocusPrompt();
        }
    }

    private static string SaveAskAiIncident(string folder, DateTimeOffset start, List<IncidentObservation> captured,
        CancellationToken token)
    {
        var samples = captured.Select(row => row.Sample).ToArray();
        var selected = IncidentTimeline.Peak(samples, CaptureMetric.Cpu) ?? samples.First(sample => !sample.IsGap);
        var observations = captured.Select((row, index) =>
        {
            var changes = IncidentTimeline.Changes(index > 0 ? samples[index - 1] : null, row.Sample);
            return row with { Started = changes?.Started, Stopped = changes?.Stopped };
        }).ToArray();
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
            CaptureMetric.Cpu, Array.IndexOf(samples, selected));
        var name = FormattableString.Invariant($"WinMon-recording_{start:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.wmincident");
        var path = Path.GetFullPath(Path.Combine(folder, name));
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        recording.Save(path, overwrite: false);
        return AiSavedIncidents.IdFor(new FlightRecorderWindow.SavedIncidentRow(path, File.GetLastWriteTimeUtc(path)));
    }
}
