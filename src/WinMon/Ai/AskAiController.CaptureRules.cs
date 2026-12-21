using System.Diagnostics;
using System.IO;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Ai;

internal sealed partial class AskAiController
{
    private AiCaptureDraft? _captureDraft;
    private AutoCapturePreferences? _captureDraftReviewed;
    private bool _captureDraftSaving;

    private AiCaptureReview? CaptureDraftReview()
    {
        if (_captureDraft is not { } draft || _captureDraftReviewed is not { } reviewed) return null;
        var currentRule = draft.Current(reviewed);
        var metric = draft.Metric switch
        {
            CaptureMetric.CpuTemperature => Strings.DetailCpuTemperature,
            CaptureMetric.ApplicationCpu => $"{Strings.CPU} · {draft.Target}",
            _ => CaptureReportText.MetricName(draft.Metric, new ResourceSample())
        };
        var rule = Strings.Format(Strings.AutoCaptureRuleText, metric,
            CaptureReportText.Value(draft.Metric, currentRule.Threshold), currentRule.Seconds);
        var current = Strings.Format(Strings.AiCaptureCurrent,
            currentRule.Enabled ? Strings.SettingsOn : Strings.SettingsOff, rule);
        var needsPreferences = draft.RequiresPreferences(reviewed);
        var notice = needsPreferences ? Strings.AiCaptureOtherRules :
            reviewed.Enabled ? "" : Strings.AiCaptureGlobalEnable;
        return new(draft, Strings.Format(Strings.AiCaptureDraftTitle, metric), current, notice, needsPreferences,
            _captureDraftSaving);
    }

    private async Task DraftCaptureRuleAsync(string prompt, string routingPrompt, AiClient? client, Func<AiPreferences, string?>? readKey)
    {
        if (AiCaptureDraft.ScopeFromPrompt(routingPrompt) is not { } scope)
        {
            _aiStatus = Strings.AiCaptureUnsupportedMetric;
            UpdateAskAi();
            return;
        }

        if (AiCaptureDraft.FromPrompt(routingPrompt, scope.Metric) is { } direct)
        {
            ShowCaptureDraft(direct);
            return;
        }
        await RequestCaptureDraftAsync(prompt, scope, client, readKey);
    }

    private async Task RequestCaptureDraftAsync(string prompt, (CaptureMetric Metric, string Target) scope, AiClient? client,
        Func<AiPreferences, string?>? readKey)
    {
        var preferences = window._preferences.Ai;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(window.Lifetime.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(request.Token, timeout.Token);
        var conversationVersion = _aiConversationVersion;
        _aiRequest = request;
        _aiStatus = Strings.AiWaiting;
        UpdateAskAi();
        try
        {
            var key = (readKey ?? AiCredentials.Read)(preferences);
            var draft = await ReadCaptureDraftAsync(client ?? AiClient.Shared, preferences, key, prompt, scope.Metric,
                operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (draft is not null) ShowCaptureDraft(draft with { Target = scope.Target });
            else _aiStatus = Strings.AiCaptureNeedsCondition;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiStopped;
        }
        catch (Exception error) when (AiText.IsRequestFailure(error))
        {
            if (conversationVersion == _aiConversationVersion)
            {
                _aiStatus = error is AiException { Failure: AiFailure.Response } ? Strings.AiCaptureNeedsCondition : AiText.Error(error);
                _aiRetry = new(prompt);
            }
        }
        finally
        {
            _aiRequest = null;
            UpdateAskAi();
        }
    }

    private static async Task<AiCaptureDraft?> ReadCaptureDraftAsync(AiClient client, AiPreferences preferences,
        string? key, string prompt, CaptureMetric metric, CancellationToken token)
    {
        AiCaptureDraft? draft = null;
        // Drafting requires only the current request. It does not read WinMon snapshots or conversation history.
        await foreach (var update in client.ChatAsync(preferences, key, [new("user", prompt)],
                           AiDataSources.None, null, token, draftMetric: metric))
            if (update.DataCall?.CaptureDraft is { } proposed) draft = proposed;
        return draft;
    }

    private void ShowCaptureDraft(AiCaptureDraft draft)
    {
        if (!draft.IsValid)
        {
            _aiStatus = Strings.AiCaptureNeedsCondition;
            UpdateAskAi();
            return;
        }
        _captureDraft = draft;
        _captureDraftReviewed = window._preferences.AutoCapture;
        _askAiPanel?.ClearPrompt();
        _aiStatus = "";
        UpdateAskAi();
    }

    private void DiscardCaptureDraft()
    {
        if (_captureDraftSaving) return;
        _captureDraft = null;
        _captureDraftReviewed = null;
        _aiStatus = "";
        UpdateAskAi();
        _askAiPanel?.FocusPrompt();
    }

    private async Task EnableCaptureDraftAsync(AiCaptureDraft draft)
    {
        if (ReviewedCapturePreferences(draft) is not { } reviewed) return;
        var current = window._preferences.AutoCapture;
        if (!AiCaptureDraft.SameSettings(current, reviewed))
        {
            _captureDraftReviewed = current;
            _aiStatus = Strings.AiCaptureReviewAgain;
            UpdateAskAi();
            return;
        }
        if (!draft.HasRoom(current))
        {
            _aiStatus = Strings.Format(Strings.CaptureScopedRuleLimit, AutoCapturePreferences.MaxTargetsPerMetric);
            UpdateAskAi();
            return;
        }

        _captureDraftSaving = true;
        _aiStatus = "";
        UpdateAskAi();
        try
        {
            if (draft.RequiresPreferences(current))
            {
                await window.ShowSettingsAsync(section: SettingsSection.AutomaticCaptures, captureDraft: draft.EnabledRule);
                if (window._preferences.AutoCapture.Enabled && draft.Current(window._preferences.AutoCapture).Enabled)
                    FinishCaptureDraft();
                return;
            }

            window.SettingsMenuItem.IsEnabled = false;
            window._settingsWriteTask = SaveCaptureDraftAsync(draft.Apply(current));
            await window._settingsWriteTask;
        }
        finally
        {
            _captureDraftSaving = false;
            if (!window.IsClosing) window.SettingsMenuItem.IsEnabled = true;
            UpdateAskAi();
            if (_captureDraft is null) _askAiPanel?.FocusPrompt();
        }
    }

    private AutoCapturePreferences? ReviewedCapturePreferences(AiCaptureDraft draft)
    {
        if (window.IsClosing || _captureDraftSaving || _captureDraft?.SameScope(draft) != true || _captureDraftReviewed is not { } reviewed ||
            !draft.IsValid || !window.SettingsMenuItem.IsEnabled || !window._settingsWriteTask.IsCompleted) return null;
        return reviewed;
    }

    private async Task SaveCaptureDraftAsync(AutoCapturePreferences settings)
    {
        try
        {
            if (settings.Folder is { } folder && !await Task.Run(() => AutoCaptureSection.CanWrite(folder), window.Lifetime.Token))
            {
                _aiStatus = Strings.AutoCaptureFolderNotWritable;
                return;
            }
            await window._preferenceStore.SaveAsync(window.WithoutTourPreview(window._preferences with { AutoCapture = settings }), window.Lifetime.Token);
            window._preferences = window._preferences with { AutoCapture = settings };
            FinishCaptureDraft();
        }
        catch (OperationCanceledException) when (window.Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Ask AI could not save the capture rule: {0}", error.GetType().Name);
            _aiStatus = Strings.SettingsCouldNotBeSavedCheckAccessToYourLocal;
        }
    }

    private void FinishCaptureDraft()
    {
        _captureDraft = null;
        _captureDraftReviewed = null;
        _aiStatus = Strings.AiCaptureRuleEnabled;
    }
}
