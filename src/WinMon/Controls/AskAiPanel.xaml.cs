using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinMon.Ai;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Controls;

internal sealed record AiChatLine(string Speaker, string Text, string? WinMonData, string CopyLabel,
    string? SpeakerTooltip = null, AiSnapshotLink[]? EarlierSnapshots = null, string? AutoApproval = null,
    bool IsReply = false)
{
    public bool HasEvidence => WinMonData is not null || EarlierSnapshots is { Length: > 0 };
    public AiChartView[]? Charts { get; init; }
    public string? RecordedIncidentId { get; init; }
    public bool CanRetry { get; init; }
    public string? ReadingsCollected { get; init; }
    public ObservableCollection<AiNextStep>? NextSteps { get; init; }
    public string? UsageHeader { get; init; }
    public string? UsageBreakdown { get; init; }
    public string? UsageRequests { get; init; }
    public string? UsageStatus { get; init; }
}
internal sealed record AiSendReview(string Title, string Text, string Action, string? Notice = null,
    bool IsSnapshot = false, Geometry? ActionIcon = null);
internal sealed record AiCaptureReview(AiCaptureDraft Draft, string Title, string Current, string Notice,
    bool NeedsPreferences, bool Saving);
internal sealed record AiPanelState(AiPreferences Preferences, IReadOnlyList<AiMessage> Messages,
    string PendingReply, string Status, bool Busy, AiDataMode DataMode, AiSendReview? Review, AiCaptureReview? Draft = null,
    bool CanRetry = false);

public partial class AskAiPanel : UserControl
{
    private IReadOnlyList<AiMessage>? _messages;
    private bool _showTokenUsage;
    private readonly ObservableCollection<AiChatLine> _lines = [];
    private CultureInfo? _linesCulture;
    private readonly DispatcherTimer _copyFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private Button? _copiedButton;
    private AiCaptureDraft? _shownDraft;
    private string _shownPendingReply = "";
    internal Action<string> WriteClipboard { get; set; } =
        text => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true);
    internal event Action? CloseRequested;
    internal event Action? NewChatRequested;
    internal event Action? HistoryRequested;
    internal event Action? StopRequested;
    internal event Action<string>? AskRequested;
    /// <summary>Raised with true for the latest reply, or false for a question that failed without one.</summary>
    internal event Action<bool>? RetryRequested;
    internal Func<AiSuggestionContext>? ReadSuggestionContext { get; set; }
    internal Func<AiLead, AiNextStep[]>? ReadNextSteps { get; set; }
    internal event Action<AiNextStep>? NextStepRequested;
    internal event Action<AiDataMode>? DataModeChanged;
    internal event Action<bool>? SendApprovalRequested;
    internal event Action<AiCaptureDraft>? EnableDraftRequested;
    internal event Action? DiscardDraftRequested;
    internal event Action<string>? DraftValidationFailed;

    public AskAiPanel()
    {
        InitializeComponent();
        Transcript.ItemsSource = _lines;
        // With Auto, every layout first measures the whole chat without the scrollbar and then again with it.
        // Showing the bar outright while the chat overflows looks the same and measures only what changed.
        Scroll.ScrollChanged += (_, args) =>
        {
            if (args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0)
                Scroll.VerticalScrollBarVisibility = Scroll.ExtentHeight > Scroll.ViewportHeight
                    ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
        };
        _copyFeedbackTimer.Tick += (_, _) => ClearCopyFeedback();
        Unloaded += (_, _) => ClearCopyFeedback();
    }

    /// <summary>A copy of the transcript lines as shown.</summary>
    internal AiChatLine[] Lines => [.. _lines];

    internal void Update(AiPanelState state)
    {
        var preferences = state.Preferences;
        var follow = FollowsLatest(state);
        if (!ReferenceEquals(_messages, state.Messages) || _showTokenUsage != preferences.ShowTokenUsage)
            UpdateTranscript(state.Messages, preferences.ShowTokenUsage);

        if (!string.Equals(_shownPendingReply, state.PendingReply, StringComparison.Ordinal))
        {
            _shownPendingReply = state.PendingReply;
            AiReplyText.Render(PendingReply, state.PendingReply);
            PendingReply.Visibility = state.PendingReply.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateStatus(state);
        UpdateComposer(state);
        UpdateDataMode(preferences, state.DataMode);
        UpdateDataReview(state);
        UpdateCaptureDraft(state.Draft);
        if (follow && (state.Busy || state.Messages.Count > 0)) Scroll.ScrollToEnd();
    }

    // Keep the reader's place if they scrolled up, until they send a question or open another chat.
    private bool FollowsLatest(AiPanelState state) =>
        Scroll.VerticalOffset >= Scroll.ScrollableHeight - 1 ||
        _messages is not { Count: > 0 } shown || state.Messages.Count == 0 || !ReferenceEquals(shown[0], state.Messages[0]) ||
        state.Busy && state.Messages.Count > shown.Count;

    internal void SetTokenUsageVisible(bool show)
    {
        if (_messages is not null && _showTokenUsage != show) UpdateTranscript(_messages, show);
        UpdateTokenTotalVisibility();
    }

    private void UpdateTranscript(IReadOnlyList<AiMessage> messages, bool showTokenUsage)
    {
        var previous = _messages;
        var reused = previous is null || _showTokenUsage != showTokenUsage || !Equals(_linesCulture, Strings.Culture)
            ? 0
            : ReusableLines(previous, messages);
        _messages = messages;
        _showTokenUsage = showTokenUsage;
        _linesCulture = Strings.Culture;
        var chatUsage = default(AiTokenUsage);
        for (var index = 0; index < messages.Count; index++)
        {
            if (showTokenUsage && messages[index].Role != "user")
                chatUsage += messages[index].Usage ?? AiTokenUsage.Unavailable;
            if (index < reused) continue;
            var line = CreateLine(messages, index, showTokenUsage);
            if (index < _lines.Count) _lines[index] = line;
            else _lines.Add(line);
        }

        while (_lines.Count > messages.Count) _lines.RemoveAt(_lines.Count - 1);
        ChatTokenTotal.Text = chatUsage.ReportedRequests == 0 ? "" :
            Strings.Format(chatUsage.IsPartial ? Strings.AiUsageReportedChatTotal : Strings.AiUsageChatTotal, chatUsage.Total);
    }

    /// <summary>
    /// Lines before the last depend only on their message and the messages before it. Keeping those lets WPF keep
    /// their rendered text, instead of laying out the whole chat again each time a question, readings or a reply arrive.
    /// </summary>
    private static int ReusableLines(IReadOnlyList<AiMessage> previous, IReadOnlyList<AiMessage> messages)
    {
        var shared = 0;
        var limit = Math.Min(previous.Count, messages.Count) - 1;
        while (shared < limit && ReferenceEquals(previous[shared], messages[shared])) shared++;
        return shared;
    }

    private AiChatLine CreateLine(IReadOnlyList<AiMessage> messages, int index, bool showTokenUsage)
    {
        var message = messages[index];
        if (message.Role == "user")
            return new AiChatLine(Strings.AiYou, message.Content, message.WinMonData, Strings.AiCopyQuestion);

        var label = message.Origin is { } origin ? $"{origin.Provider} · {origin.Model}" : null;
        var autoApproval = message.SnapshotAutoApproval is { } provider
            ? Strings.Format(Strings.AiAutoSendEvidence, AiPreferences.CloudName(provider))
            : null;
        var line = new AiChatLine(label ?? Strings.AskAi, message.Content, message.WinMonData,
            Strings.AiCopyResponse, label, AiConversationContext.SnapshotLinks(messages, index), autoApproval,
            IsReply: true)
        {
            Charts = message.Charts?.Select(chart => new AiChartView(chart)).ToArray(),
            RecordedIncidentId = message.RecordedIncidentId,
            NextSteps = message.Lead is { } lead ? new(ReadNextSteps?.Invoke(lead) ?? []) : null,
            CanRetry = message.Incomplete && index == messages.Count - 1 && index > 0 && messages[index - 1].Role == "user",
            ReadingsCollected = message.WinMonData is not null && message.ReadingsAt is { } readAt
                ? Strings.Format(Strings.AiReadingsCollected, readAt.LocalDateTime) : null
        };
        if (!showTokenUsage) return line;

        return message.Usage switch
        {
            null => line,
            { Requests: 0 } => line with { UsageStatus = Strings.AiUsageNoModel },
            { ReportedRequests: 0 } => line with { UsageStatus = Strings.AiTokenUsageUnavailable },
            { } usage => line with
            {
                UsageHeader = Strings.Format(usage.IsPartial ? Strings.AiUsageReportedTokens : Strings.AiUsageTokens, usage.Total),
                UsageBreakdown = Strings.Format(Strings.AiUsageBreakdown, usage.Input, usage.Output),
                UsageRequests = usage.Requests == 1 ? Strings.AiUsageOneRequest :
                    Strings.Format(Strings.AiUsageRequests, usage.Requests)
            }
        };
    }

    /// <summary>Drops buttons whose target has gone. Buttons that still apply stay in place and keep keyboard focus.</summary>
    internal void RefreshNextSteps()
    {
        if (_messages is null || ReadNextSteps is null) return;
        for (var index = 0; index < _lines.Count; index++)
        {
            if (_lines[index].NextSteps is not { } shown || _messages[index].Lead is not { } lead) continue;
            var current = ReadNextSteps(lead);
            foreach (var gone in shown.Except(current).ToArray()) shown.Remove(gone);
            for (var position = 0; position < current.Length; position++)
                if (!shown.Contains(current[position])) shown.Insert(position, current[position]);
        }
    }

    private void OnNextStep(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AiNextStep step }) NextStepRequested?.Invoke(step);
    }

    private void UpdateStatus(AiPanelState state)
    {
        Status.Text = (state.Status, state.Preferences) switch
        {
            ("", { Enabled: true, Model.Length: 0 }) => Strings.AiModelProblem,
            ("", { Enabled: true, IsCloud: true, ActiveCredentialId: null }) => Strings.AiKeyProblem,
            _ => state.Status
        };
        Status.Visibility = Status.Text.Length == 0 || state.Review is not null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateComposer(AiPanelState state)
    {
        var preferences = state.Preferences;
        Stop.Visibility = state.Busy ? Visibility.Visible : Visibility.Collapsed;
        Ask.Visibility = state.Busy ? Visibility.Collapsed : Visibility.Visible;
        Ask.IsEnabled = preferences.Enabled && preferences.Model.Length > 0 && !state.Busy &&
                        (!preferences.RequiresKey || preferences.ActiveCredentialId.HasValue) && state.Draft is null;
        Prompt.IsEnabled = Ask.IsEnabled;
        RetryQuestion.Visibility = state.CanRetry && !state.Busy && state.Draft is null ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.IsEnabled = Prompt.IsEnabled;
        Composer.Visibility = state.Draft is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTokenTotalVisibility();
        NewChat.IsEnabled = preferences.Enabled && state.Draft?.Saving != true;
        ChatHistory.IsEnabled = preferences.Enabled && !state.Busy && state.Draft?.Saving != true;
    }

    private void UpdateTokenTotalVisibility() =>
        ChatTokenTotal.Visibility = Composer.Visibility == Visibility.Visible && ChatTokenTotal.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;

    private void OnSnapshotLink(object sender, RoutedEventArgs args)
    {
        if (sender is not Hyperlink { CommandParameter: int index } ||
            Transcript.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter target)
            return;

        target.ApplyTemplate();
        if (Transcript.ItemTemplate.FindName("MessageEvidence", target) is not Expander evidence) return;
        evidence.IsExpanded = true;
        evidence.Focus();
        evidence.BringIntoView(new Rect(0, 0, 1, 1));
        args.Handled = true;
    }

    private void UpdateCaptureDraft(AiCaptureReview? review)
    {
        CaptureDraftCard.Visibility = review is null ? Visibility.Collapsed : Visibility.Visible;
        if (review is null)
        {
            _shownDraft = null;
            return;
        }
        var firstReview = !ReferenceEquals(_shownDraft, review.Draft);
        if (firstReview)
        {
            _shownDraft = review.Draft;
            DraftThreshold.Text = review.Draft.Threshold.ToString(CultureInfo.CurrentCulture);
            DraftDuration.Text = review.Draft.Seconds.ToString(CultureInfo.CurrentCulture);
        }
        CaptureDraftTitle.Text = review.Title;
        CaptureDraftThreshold.Content = Strings.Format(Strings.AiCaptureThreshold,
            AutoCaptureSection.ThresholdSuffix(review.Draft.EnabledRule));
        CurrentCaptureRule.Text = review.Current;
        CaptureDraftNotice.Text = review.Notice;
        EnableDraft.Content = review.NeedsPreferences ? Strings.AiCaptureOpenPreferences : Strings.AiCaptureEnableRule;
        EnableDraft.IsEnabled = DiscardDraft.IsEnabled = DraftThreshold.IsEnabled = DraftDuration.IsEnabled = !review.Saving;
        if (firstReview) DraftThreshold.Focus();
    }

    private void OnEnableDraft(object sender, RoutedEventArgs args)
    {
        if (_shownDraft is not { } draft) return;
        if (!AutoCaptureSection.TryReadCondition(draft.EnabledRule, DraftThreshold, DraftDuration,
                out var threshold, out var seconds, out var error, out var invalid))
        {
            DraftValidationFailed?.Invoke(error!);
            invalid?.Focus();
            return;
        }
        EnableDraftRequested?.Invoke(draft with { Threshold = threshold, Seconds = seconds });
    }

    private void OnDiscardDraft(object sender, RoutedEventArgs args) => DiscardDraftRequested?.Invoke();

    private void UpdateDataReview(AiPanelState state)
    {
        var reviewing = state.Review is not null;
        ReadingPreview.Visibility = reviewing ? Visibility.Visible : Visibility.Collapsed;
        ReadingValues.Text = state.Review?.Text ?? "";
        ReviewTitle.Text = state.Review?.Title ?? "";
        ReviewNotice.Text = state.Review?.Notice ?? "";
        ReviewNotice.Visibility = state.Review?.Notice is null ? Visibility.Collapsed : Visibility.Visible;
        ApproveReadings.Content = state.Review?.Action ?? Strings.AiSendData;
        ButtonIcon.SetData(ApproveReadings, state.Review?.ActionIcon ?? ButtonIcon.Send);
    }

    internal void UpdateDataMode(AiPreferences preferences, AiDataMode mode)
    {
        DataModeButton.IsEnabled = preferences.Enabled;
        var review = preferences.IsCloud ? Strings.AiDataModeReview : Strings.AiDataModeOnDevice;
        var label = mode switch
        {
            AiDataMode.AutoApprove => Strings.AiDataModeAuto,
            AiDataMode.Review => review,
            _ => Strings.SettingsOff
        };
        DataModeLabel.Text = mode switch
        {
            AiDataMode.AutoApprove => Strings.AiDataModeAutoShort,
            AiDataMode.Review => preferences.IsCloud ? Strings.AiDataModeReviewShort : Strings.SettingsOn,
            _ => Strings.SettingsOff
        };
        var provider = Strings.Format(Strings.AiDataModeLabel, preferences.ProviderName);
        var autoSend = mode == AiDataMode.AutoApprove && preferences.IsCloud
            ? Strings.Format(Strings.AiDataModeAutoSendTo, preferences.CloudProviderName)
            : null;
        var details = autoSend ?? $"{provider} · {label}";
        DataModeButton.ToolTip = details;
        AutomationProperties.SetName(DataModeButton, details);
        DataModeProvider.Header = autoSend ?? provider;
        SuggestionsMenu.Tag = mode == AiDataMode.Off ? Strings.AiSuggestionsNeedData : null;
        DataModeReview.Header = review;
        DataModeAuto.Visibility = preferences.IsCloud ? Visibility.Visible : Visibility.Collapsed;
        DataModeAuto.ToolTip = preferences.IsCloud ? Strings.Format(Strings.AiDataModeAutoHelp, preferences.CloudProviderName) : null;
        DataModeOff.IsChecked = mode == AiDataMode.Off;
        DataModeReview.IsChecked = mode == AiDataMode.Review;
        DataModeAuto.IsChecked = mode == AiDataMode.AutoApprove;
    }

    private void OnOpenDataMode(object sender, RoutedEventArgs args)
    {
        DataModeMenu.PlacementTarget = DataModeButton;
        DataModeMenu.IsOpen = true;
    }

    private void OnDataModeSelected(object sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: AiDataMode mode }) DataModeChanged?.Invoke(mode);
    }

    private void OnOpenSuggestions(object sender, RoutedEventArgs args)
    {
        if (!Prompt.IsEnabled) return;
        SuggestionsMenu.ItemsSource = ReadSuggestions();
        SuggestionsMenu.PlacementTarget = Suggestions;
        SuggestionsMenu.IsOpen = true;
    }

    private void OnSuggestionSelected(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is not MenuItem { DataContext: AiPromptSuggestion suggestion })
            return;

        args.Handled = true;
        if (suggestion.Template is null)
        {
            SuggestionsMenu.ItemsSource = suggestion.Children is { } children
                ? children.Prepend(new AiPromptSuggestion(Strings.AiSuggestionsBack))
                : ReadSuggestions();
            SuggestionsMenu.UpdateLayout();
            (SuggestionsMenu.ItemContainerGenerator.ContainerFromIndex(0) as MenuItem)?.Focus();
            return;
        }

        SuggestionsMenu.IsOpen = false;
        if (Prompt.IsEnabled) PrefillPrompt(suggestion);
    }

    internal void PrefillPrompt(AiPromptSuggestion suggestion)
    {
        var (text, start, length) = suggestion.CreatePrompt(DateTime.Now);
        if (!ConfirmReplacePrompt(text, Strings.AiSuggestions))
        {
            FocusPrompt();
            return;
        }

        if (Prompt.Text != text) Prompt.Text = text;
        FocusPrompt();
        Prompt.Select(start, length);
    }

    private bool ConfirmReplacePrompt(string text, string title) =>
        Prompt.Text.Length == 0 || Prompt.Text == text || Window.GetWindow(this) is { } owner &&
        MessageDialog.Confirm(owner, Strings.AiSuggestionReplaceQuestion, title, Strings.AiSuggestionReplace);

    private void OnAnalyzeIncident(object sender, RoutedEventArgs args)
    {
        if (!Ask.IsEnabled || sender is not Button { DataContext: AiChatLine { RecordedIncidentId: { } id } } ||
            !AiSavedIncidents.IsIncidentId(id)) return;

        var prompt = $"Analyze incident #{id}";
        if (ConfirmReplacePrompt(prompt, Strings.AiAnalyzeIncident))
            AskRequested?.Invoke(prompt);
        else
            FocusPrompt();
    }

    private AiPromptSuggestion[] ReadSuggestions() => AiPromptSuggestions.Catalog(ReadSuggestionContext?.Invoke() ?? default);

    private void OnRetryReply(object sender, RoutedEventArgs args)
    {
        if (Ask.IsEnabled) RetryRequested?.Invoke(true);
    }

    private void OnRetryQuestion(object sender, RoutedEventArgs args)
    {
        if (Ask.IsEnabled) RetryRequested?.Invoke(false);
    }

    /// <summary>Clears the prompt. After a retry, only the question that was sent again is cleared, not a new draft.</summary>
    internal void ClearPrompt(string? onlyIf = null)
    {
        if (onlyIf is null || Prompt.Text.Trim() == onlyIf) Prompt.Clear();
    }
    internal void FocusPrompt() { if (Prompt.IsEnabled) Prompt.Focus(); }
    private void OnClose(object sender, RoutedEventArgs args) => CloseRequested?.Invoke();
    private void OnNewChat(object sender, RoutedEventArgs args) => NewChatRequested?.Invoke();
    private void OnChatHistory(object sender, RoutedEventArgs args) => HistoryRequested?.Invoke();
    private void OnStop(object sender, RoutedEventArgs args) => StopRequested?.Invoke();
    private void OnAsk(object sender, RoutedEventArgs args) => Submit();
    private void OnApproveReadings(object sender, RoutedEventArgs args) => SendApprovalRequested?.Invoke(true);
    private void OnDeclineReadings(object sender, RoutedEventArgs args) => SendApprovalRequested?.Invoke(false);

    private void OnCopyMessage(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: AiChatLine line } button) return;
        try
        {
            WriteClipboard(line.Text);
        }
        catch (ExternalException)
        {
            MessageDialog.ShowNotice(Window.GetWindow(this), Strings.TheClipboardIsUnavailableTryCopyAgain, line.CopyLabel);
            return;
        }

        ClearCopyFeedback();
        _copiedButton = button;
        ButtonIcon.SetData(button, ButtonIcon.Check);
        AutomationProperties.SetHelpText(button, Strings.Copied);
        _copyFeedbackTimer.Start();
    }

    private void ClearCopyFeedback()
    {
        _copyFeedbackTimer.Stop();
        if (_copiedButton is not { } button) return;
        ButtonIcon.SetData(button, ButtonIcon.Copy);
        AutomationProperties.SetHelpText(button, "");
        _copiedButton = null;
    }

    private void OnPromptKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !Ask.IsEnabled) return;
        args.Handled = true;
        Submit();
    }

    private void Submit()
    {
        if (Prompt.Text.Trim() is { Length: > 0 } prompt)
        {
            AskRequested?.Invoke(prompt);
            return;
        }
        Prompt.Clear();
        FocusPrompt();
    }
}
