using System.Diagnostics;
using System.IO;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon;

public partial class MainWindow
{
    private AiCaptureDraft? _captureDraft;
    private AutoCapturePreferences? _captureDraftReviewed;
    private bool _captureDraftSaving;

    private AiCaptureReview? CaptureDraftReview()
    {
        if (_captureDraft is not { } draft || _captureDraftReviewed is not { } reviewed) return null;
        var cpu = AiCaptureDraft.Current(reviewed);
        var rule = Strings.Format(Strings.AutoCaptureRuleText, Strings.CPU,
            Strings.Format(Strings.PercentOneDecimal, cpu.Threshold), cpu.Seconds);
        var current = Strings.Format(Strings.AiCaptureCurrent, cpu.Enabled ? Strings.SettingsOn : Strings.SettingsOff, rule);
        var needsPreferences = AiCaptureDraft.RequiresPreferences(reviewed);
        var notice = needsPreferences ? Strings.AiCaptureOtherRules :
            reviewed.Enabled ? "" : Strings.AiCaptureGlobalEnable;
        return new(draft, current, notice, needsPreferences, _captureDraftSaving);
    }

    private async Task DraftCaptureRuleAsync(string prompt, AiClient? client, Func<AiPreferences, string?>? readKey)
    {
        if (!AiCaptureDraft.Supports(prompt))
        {
            _aiStatus = Strings.AiCaptureCpuOnly;
            UpdateAskAi();
            return;
        }

        if (AiCaptureDraft.FromPrompt(prompt) is { } direct)
        {
            ShowCaptureDraft(direct);
            return;
        }

        var preferences = _preferences.Ai;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(request.Token, timeout.Token);
        var conversationVersion = _aiConversationVersion;
        _aiRequest = request;
        _aiStatus = Strings.AiWaiting;
        UpdateAskAi();
        try
        {
            var key = (readKey ?? AiCredentials.Read)(preferences);
            var transport = client ?? AiClient.Shared;
            AiCaptureDraft? draft = null;
            // Drafting requires only the current request. It does not read WinMon snapshots or conversation history.
            await foreach (var update in transport.ChatAsync(preferences, key, [new("user", prompt)],
                               AiDataSources.None, null, operation.Token, draftCaptureRule: true))
                if (update.DataCall?.CaptureDraft is { } proposed) draft = proposed;
            operation.Token.ThrowIfCancellationRequested();
            if (draft is not null) ShowCaptureDraft(draft);
            else _aiStatus = Strings.AiCaptureNeedsCondition;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (conversationVersion == _aiConversationVersion) _aiStatus = Strings.AiStopped;
        }
        catch (Exception error) when (AiText.IsRequestFailure(error))
        {
            if (conversationVersion == _aiConversationVersion)
                _aiStatus = error is AiException { Failure: AiFailure.Response } ? Strings.AiCaptureNeedsCondition : AiText.Error(error);
        }
        finally
        {
            _aiRequest = null;
            UpdateAskAi();
        }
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
        _captureDraftReviewed = _preferences.AutoCapture;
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
        if (IsClosing || _captureDraftSaving || _captureDraft is null || _captureDraftReviewed is not { } reviewed ||
            !draft.IsValid || !SettingsMenuItem.IsEnabled || !_settingsWriteTask.IsCompleted) return;
        var current = _preferences.AutoCapture;
        if (!AiCaptureDraft.SameSettings(current, reviewed))
        {
            _captureDraftReviewed = current;
            _aiStatus = Strings.AiCaptureReviewAgain;
            UpdateAskAi();
            return;
        }

        _captureDraftSaving = true;
        _aiStatus = "";
        UpdateAskAi();
        try
        {
            if (AiCaptureDraft.RequiresPreferences(current))
            {
                await ShowSettingsAsync(section: SettingsSection.AutomaticCaptures, cpuDraft: draft.EnabledRule);
                if (_preferences.AutoCapture.Enabled && AiCaptureDraft.Current(_preferences.AutoCapture).Enabled)
                    FinishCaptureDraft();
                return;
            }

            SettingsMenuItem.IsEnabled = false;
            _settingsWriteTask = SaveCaptureDraftAsync(draft.Apply(current));
            await _settingsWriteTask;
        }
        finally
        {
            _captureDraftSaving = false;
            if (!IsClosing) SettingsMenuItem.IsEnabled = true;
            UpdateAskAi();
            if (_captureDraft is null) _askAiPanel?.FocusPrompt();
        }
    }

    private async Task SaveCaptureDraftAsync(AutoCapturePreferences settings)
    {
        try
        {
            if (settings.Folder is { } folder && !await Task.Run(() => AutoCaptureSection.CanWrite(folder), Lifetime.Token))
            {
                _aiStatus = Strings.AutoCaptureFolderNotWritable;
                return;
            }
            await _preferenceStore.SaveAsync(_preferences with { AutoCapture = settings }, Lifetime.Token);
            _preferences = _preferences with { AutoCapture = settings };
            FinishCaptureDraft();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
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
