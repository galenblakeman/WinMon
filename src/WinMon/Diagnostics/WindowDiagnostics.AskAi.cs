using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureAskAiAsync(string output, CancellationToken cancellationToken)
    {
        var original = window.Preferences;
        var width = window.Width;
        using var http = new HttpClient(new AskAiDemoHandler());
        var client = new AiClient(http, http);
        try
        {
            VerifyAskAiOpening(original);
            var (panel, lines) = await VerifyScriptedAskAiReplyAsync(client);
            await CaptureAskAiCopyAsync(panel, lines, output, cancellationToken);
            await CaptureAskAiThemesAsync(panel, lines, output, cancellationToken);
            await CaptureAskAiResizeAsync(panel, output, cancellationToken);
            window.Width = window.MinWidth;
            window.UpdateLayout();
            var promptRight = panel.Prompt.TranslatePoint(new Point(panel.Prompt.ActualWidth, 0), panel).X;
            var askRight = panel.Ask.TranslatePoint(new Point(panel.Ask.ActualWidth, 0), panel).X;
            if (Math.Abs(promptRight - askRight) > 1)
                throw new InvalidOperationException("The Ask AI button must align with the right edge of the prompt.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-minimum.png"), 1, cancellationToken);
            await CaptureAskAiSuggestionsAsync(panel, output, cancellationToken);
            await CaptureAskAiRowMenusAsync(panel, output, cancellationToken);
            await VerifyAskAiCompactCancellationAsync(panel, cancellationToken);
            await CaptureAskAiSettingsAsync(output, cancellationToken);
            await CaptureAskAiDataReviewAsync(output, cancellationToken);
            await CaptureAskAiHistoryAsync(panel, output, cancellationToken);
            await CaptureAskAiHistoryLayoutAsync(output, cancellationToken);
            await CaptureAskAiRuleDraftAsync(panel, output, cancellationToken);
            await CaptureAskAiRecordingConfirmationAsync(panel, client, output, cancellationToken);
            await CaptureAskAiRetryAsync(panel, output, cancellationToken);
            await CaptureAskAiNextStepsAsync(panel, output, cancellationToken);
            await CaptureAskAiChartsAsync(panel, output, cancellationToken);
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (panel.Transcript.HasItems)
                throw new InvalidOperationException("New chat did not clear the Ask AI transcript.");
            panel.CloseChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.AskAiDock.IsVisible)
                throw new InvalidOperationException("Close did not hide the Ask AI panel.");
        }
        finally
        {
            if (window.CompactMode) window.SetCompactView(false);
            if (window.AskAiDock.IsVisible) window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = original;
            window.Width = width;
            window.ApplyTheme();
        }
    }

    private async Task CaptureAskAiRecordingConfirmationAsync(AskAiPanel panel, AiClient client, string output,
        CancellationToken token)
    {
        var original = window.Preferences;
        window.Preferences = original.WithAiDataMode(AiDataMode.Review);
        var pending = window.AskAi.AskAiAsync("Record the next 60 seconds", client);
        try
        {
            if (!panel.ReadingPreview.IsVisible || !Equals(panel.ApproveReadings.Content, Strings.AiRecordingStart))
                throw new InvalidOperationException("Ask AI did not show the recording confirmation.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-recording-confirmation.png"), 1, token);
        }
        finally
        {
            panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pending.WaitAsync(token);
            window.Preferences = original;
        }
    }

    private async Task CaptureAskAiRetryAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var original = window.Preferences;
        using var emptyHttp = new HttpClient(new AskAiDataHandler("", toolChunk:
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"current","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"live_performance\"}"}}]}}]}"""));
        using var failingHttp = new HttpClient(new AskAiFailingHandler());
        try
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = (original with
            {
                Ai = new AiPreferences { Enabled = true, Provider = AiProvider.OpenAi, CloudModel = "demo", CredentialId = Guid.NewGuid() }
            }).WithAiDataMode(AiDataMode.AutoApprove);
            await window.AskAi.AskAiAsync("How does it look now?", new AiClient(emptyHttp, emptyHttp), _ => "demo-key",
                () => new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 53.7, [], 0) { IntervalSeconds = 1 }).WaitAsync(token);
            await window.AskAi.AskAiAsync("Tell me more about paging", new AiClient(failingHttp, failingHttp), _ => "demo-key").WaitAsync(token);
            window.UpdateLayout();
            if (panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1) is not ContentPresenter reply ||
                reply.ContentTemplate.FindName("RetryReply", reply) is not Button { IsVisible: true, IsEnabled: true } ||
                reply.ContentTemplate.FindName("MessageEvidence", reply) is not Expander evidence ||
                !panel.RetryQuestion.IsVisible)
                throw new InvalidOperationException("Ask AI did not offer Retry for readings without analysis and a failed question. " +
                    $"Failed question: {panel.RetryQuestion.IsVisible}, replies: {panel.Transcript.Items.Count}, status: {panel.Status.Text}");
            evidence.IsExpanded = true;
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-retry.png"), 1, token);
        }
        finally
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = original;
        }
    }

    private async Task CaptureAskAiNextStepsAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var original = window.Preferences;
        using var http = new HttpClient(new AskAiDataHandler("CPU use peaked once and then settled.", callTool: false));
        try
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = (original with
            {
                Ai = new AiPreferences { Enabled = true, Provider = AiProvider.OpenAi, CloudModel = "demo", CredentialId = Guid.NewGuid() }
            }).WithAiDataMode(AiDataMode.AutoApprove);
            await window.AskAi.AskAiAsync("Show CPU history for the last hour", new AiClient(http, http), _ => "demo-key").WaitAsync(token);
            window.UpdateLayout();
            if (panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1) is not ContentPresenter reply ||
                reply.ContentTemplate.FindName("NextSteps", reply) is not ItemsControl { Items.Count: 2 } steps ||
                steps.Items[0] is not AiNextStep { Kind: AiNextStepKind.History } history)
                throw new InvalidOperationException($"Ask AI did not offer next steps for a recorded peak. {panel.Status.Text}");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-next-steps.png"), 1, token);

            var button = (Button)VisualTreeHelper.GetChild(steps.ItemContainerGenerator.ContainerFromIndex(0), 0);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
            try
            {
                if (recorder.Selection?.Timestamp != history.Lead.Time)
                    throw new InvalidOperationException("The Ask AI button did not open its recorded time in History.");
            }
            finally
            {
                recorder.Close();
            }
        }
        finally
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = original;
        }
    }

    private async Task CaptureAskAiChartsAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var original = window.Preferences;
        var width = window.Width;
        var originalArchive = window.DailyUsageArchive;
        string? appliedTheme = null;
        var now = DateTimeOffset.UtcNow;
        var day = new DateTimeOffset(now.LocalDateTime.Date.AddDays(-2).AddHours(12));
        var trends = new ResourceTrendArchive();
        var start = day.AddMinutes(7);
        for (var minute = 0; minute < 48; minute++)
        {
            if (minute is >= 21 and <= 25) continue;
            var value = minute == 32 ? 91 : 22 + 14 * Math.Sin(minute * 0.6);
            trends.Add(new MonitorSample(start.AddMinutes(minute).AddSeconds(15), value, [], 0)
            {
                IntervalSeconds = 5,
                Resources = new ResourceSample
                {
                    CpuTemperature = new(Guid.Empty, "demo-cpu", "CPU", "demo-package", "Package", 42 + value / 3, "demo"),
                    GpuId = "demo-gpu", GpuName = "Demo GPU",
                    GpuPercent = value * 0.8,
                    PagingReadsPerSecond = value / 4,
                    CommittedBytes = (ulong)(30 + value / 2), CommitLimitBytes = 100,
                    GpuThermals = [new("demo-gpu", "Demo GPU", 48 + value / 3, null, null, null, null)],
                    DiskName = "C:", DiskResponseSeconds = value / 10_000,
                    SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = value / 4_000
                }
            });
        }
        var usage = new UsageArchive(TimeZoneInfo.Local);
        usage.Add(new MonitorSample(day, 82,
            [new(1, 1, "Build Worker", 50), new(2, 1, "Code Editor", 25), new(3, 1, "Browser", 7)], 0)
            { IntervalSeconds = 60, IntervalCpuTicks = 60 * TimeSpan.TicksPerSecond });

        try
        {
            window.DailyUsageArchive = usage;
            await CaptureAsync("cpu", $"Plot CPU usage from 12:00 to 13:00 on {day:yyyy-MM-dd}", "The highest recorded CPU reading was 91%.",
                AiChartMetric.CpuHistory);
            await CaptureAsync("cpu-temperature", $"Plot CPU temperature from 12:00 to 13:00 on {day:yyyy-MM-dd}",
                "The CPU package briefly reached 72.3 °C.", AiChartMetric.CpuTemperature);
            await CaptureAsync("gpu-temperature", $"Plot GPU temperature from 12:00 to 13:00 on {day:yyyy-MM-dd}",
                "The GPU briefly reached 78.3 °C.", AiChartMetric.GpuTemperature);
            await CaptureAsync("primary-disk-latency", $"Plot primary disk latency from 12:00 to 13:00 on {day:yyyy-MM-dd}",
                "The primary disk briefly reached 9.1 ms.", AiChartMetric.PrimaryDiskLatency);
            await CaptureAsync("secondary-disk-latency", $"Plot secondary disk latency from 12:00 to 13:00 on {day:yyyy-MM-dd}",
                "The secondary disk briefly reached 22.8 ms.", AiChartMetric.SecondaryDiskLatency);
            await CaptureAsync("paging-reads", "Plot paging reads over the last seven days",
                "The highest recorded paging rate was 22.8 reads/s.", AiChartMetric.PagingReads);
            await CaptureAsync("memory-commit", "Plot memory commit over the last seven days",
                "Recorded commit stayed below its limit.", AiChartMetric.CommitUtilization);
            await CaptureAsync("gpu-utilization", "Plot GPU utilization over the last seven days",
                "GPU utilization briefly reached 72.8%.", AiChartMetric.GpuUtilization);
            await CaptureAsync("usage", $"Plot the top apps by CPU time on {day:yyyy-MM-dd}",
                "Build Worker used the most CPU time.", AiChartMetric.AppCpuTime);
            await CaptureAsync("app-crashes", $"Plot app crash history on {day:yyyy-MM-dd}",
                "Editor had the most recorded crashes.", AiChartMetric.AppCrashCount,
                (first, _, _) => new CrashEventResult(
                    [.. Enumerable.Range(1, 6).Select(hour => Crash(first.AddHours(hour), "Editor.exe")),
                        Crash(first.AddHours(7), "Player.exe"), Crash(first.AddHours(8), "Player.exe"),
                        Crash(first.AddHours(9), "Browser.exe")],
                    new("Application", IncidentEventCoverageStatus.Complete), false, first.AddDays(-1)));
        }
        finally
        {
            window.DailyUsageArchive = originalArchive;
            window.Preferences = original;
            window.Width = width;
            window.ApplyTheme();
        }

        static IncidentEvent Crash(DateTimeOffset at, string app) =>
            new(at, "Application Error", 1000, IncidentEventLevel.Error, "", 1,
                CrashSignature: new(CrashKind.Crash, app, "1.0", "fault.dll", "1.0", 1, 1));

        async Task CaptureAsync(string filename, string prompt, string reply, AiChartMetric metric,
            Func<DateTimeOffset, DateTimeOffset, CancellationToken, CrashEventResult>? readCrashes = null)
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Preferences = (original with
            {
                Ai = new AiPreferences { Enabled = true, LocalModel = "demo" },
                Theme = window.Preferences.Theme,
                AskAiPanelWidth = window.Preferences.AskAiPanelWidth
            }).WithAiDataMode(AiDataMode.Review);
            using var http = new HttpClient(new AskAiDataHandler(reply, callTool: false));
            await window.AskAi.AskAiAsync(prompt, new AiClient(http, http), readBackgroundTrends: _ => Task.FromResult(trends),
                    readCrashes: readCrashes)
                .WaitAsync(token);
            var line = panel.Lines.LastOrDefault();
            if (line?.Charts is not [{ Chart.Metric: var actual }] || actual != metric)
                throw new InvalidOperationException($"Ask AI did not attach the {metric} chart.");

            // Start in the theme already applied: each switch relays out the whole window, so this halves them.
            foreach (var theme in appliedTheme == "Light" ? new[] { "Light", "Dark" } : new[] { "Dark", "Light" })
            {
                if (theme != appliedTheme)
                {
                    var dockWidth = theme == "Dark" ? MonitorPreferences.AskAiMinimumWidth : 440;
                    window.Preferences = window.Preferences with { Theme = theme, AskAiPanelWidth = dockWidth };
                    window.Width = window.MinWidth + dockWidth - MonitorPreferences.AskAiMinimumWidth;
                    window.ApplyTheme();
                    appliedTheme = theme;
                }
                panel.Scroll.ScrollToTop();
                window.UpdateLayout();
                var data = FindHistoryElement<Expander>(panel.Transcript, "ChartData");
                if (data is null || !data.IsVisible || !data.MoveFocus(new(FocusNavigationDirection.First)) || !data.IsKeyboardFocusWithin)
                    throw new InvalidOperationException("The Ask AI chart data disclosure must be reachable by keyboard.");
                await CaptureGalleryVisualAsync(window, Path.Combine(output, $"ask-ai-chart-{filename}-{theme.ToLowerInvariant()}.png"),
                    1, token);
            }
        }
    }

    private async Task CaptureAskAiSuggestionsAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        await VerifyAskAiFooterGapsAsync(panel, output, token);

        var submitted = false;
        panel.AskRequested += RecordSubmission;
        try
        {
            panel.ClearPrompt();
            OpenSuggestions();
            await CaptureGalleryVisualAsync(panel.SuggestionsMenu, Path.Combine(output, "ask-ai-suggestions.png"), 1, token);
            foreach (var mode in new[] { AiDataMode.Off, AiDataMode.Review })
            {
                panel.UpdateDataMode(window.Preferences.Ai, mode);
                panel.SuggestionsMenu.UpdateLayout();
                var notice = (TextBlock)panel.SuggestionsMenu.Template.FindName("DataNotice", panel.SuggestionsMenu);
                if (notice.IsVisible != (mode == AiDataMode.Off) ||
                    mode == AiDataMode.Off && notice.Text != Strings.AiSuggestionsNeedData)
                    throw new InvalidOperationException("Suggestions must say when WinMon data is off.");
                if (mode == AiDataMode.Off)
                    await CaptureGalleryVisualAsync(panel.SuggestionsMenu, Path.Combine(output, "ask-ai-suggestions-data-off.png"), 1, token);
            }
            panel.UpdateDataMode(window.Preferences.Ai, window.Preferences.DataMode);
            ChooseSuggestion(Strings.AiSuggestionSlowdown);
            if (panel.Prompt.Text != Strings.AiSuggestionSlowdownPrompt || panel.SuggestionsMenu.IsOpen || submitted)
                throw new InvalidOperationException("A suggestion must fill the prompt without submitting it.");

            const string draft = "Keep this draft";
            panel.Prompt.Text = draft;
            ChooseListener(replace: false);
            if (panel.Prompt.Text != draft)
                throw new InvalidOperationException("Canceling replacement must preserve the current draft.");

            ChooseListener(replace: true);
            if (panel.Prompt.Text != Strings.Format(Strings.AiSuggestionListenerPrompt, Strings.AiSuggestionPortField) ||
                panel.Prompt.SelectedText != Strings.AiSuggestionPortField || submitted)
                throw new InvalidOperationException("Confirmed replacement must fill the prompt and select the editable port.");

            var selected = window.Session.LatestFull?.Processes.FirstOrDefault(process => process.ProcessId == Environment.ProcessId)
                ?? window.Session.History.Latest?.Processes.FirstOrDefault()
                ?? throw new InvalidOperationException("No sampled process to select for the app suggestion.");
            window.ProcessesTab.IsChecked = true;
            window.Processes.SelectProcess(selected, window.Preferences.GroupProcesses);
            panel.ClearPrompt();
            ChooseRunningApp();
            var executable = Path.GetFileName(selected.ImagePath);
            var expected = string.IsNullOrWhiteSpace(executable) ? selected.Name : executable;
            if (panel.Prompt.Text != Strings.Format(Strings.AiSuggestionRunningAppPrompt, expected) ||
                panel.Prompt.SelectedText != expected || submitted)
                throw new InvalidOperationException("The app suggestion must select the executable chosen in Processes.");

            panel.Prompt.Select(0, 0);
            ChooseRunningApp();
            if (panel.Prompt.SelectedText != expected || submitted)
                throw new InvalidOperationException("Choosing the same suggestion must highlight the executable again.");

            panel.ClearPrompt();
            OpenSuggestions();
            ChooseSuggestion(Strings.AiSuggestionsHistory);
            await CaptureGalleryVisualAsync(panel.SuggestionsMenu, Path.Combine(output, "ask-ai-suggestions-history.png"), 1, token);
            ChooseSuggestion(Strings.AiSuggestionWeeklyCharts);
            if (panel.Prompt.Text != Strings.AiSuggestionWeeklyChartsPrompt || submitted)
                throw new InvalidOperationException("The weekly chart suggestion must fill the prompt without submitting it.");

            panel.ClearPrompt();
            OpenSuggestions();
            ChooseSuggestion(Strings.AiSuggestionsCapture);
            await CaptureGalleryVisualAsync(panel.SuggestionsMenu, Path.Combine(output, "ask-ai-suggestions-capture.png"), 1, token);
            ChooseSuggestion(Strings.AiSuggestionAppCpuRule);
            var target = AiProcessHistory.IsExecutable(expected) ? expected : Strings.AiSuggestionAppField;
            if (panel.Prompt.SelectedText != target ||
                AiCaptureDraft.ScopeFromPrompt(AiLocalizedPrompts.ForRouting(panel.Prompt.Text)) != (CaptureMetric.ApplicationCpu, target) || submitted)
                throw new InvalidOperationException("The app CPU rule suggestion must highlight the executable in a valid draft.");

            var previousCulture = Strings.Culture;
            try
            {
                Strings.SetCulture(CultureInfo.GetCultureInfo("ja"));
                panel.ClearPrompt();
                OpenSuggestions();
                ChooseSuggestion(Strings.AiSuggestionSlowdown);
                if (panel.Prompt.Text != "PC の動作が遅いのはなぜですか？" || submitted)
                    throw new InvalidOperationException("The suggestion must fill the prompt in the current display language.");
                await CaptureGalleryVisualAsync(panel.Prompt, Path.Combine(output, "ask-ai-suggestion-japanese.png"), 1, token);
            }
            finally
            {
                Strings.SetCulture(previousCulture);
            }
        }
        finally
        {
            panel.AskRequested -= RecordSubmission;
            panel.SuggestionsMenu.IsOpen = false;
            panel.ClearPrompt();
        }

        void RecordSubmission(string _) => submitted = true;

        void OpenSuggestions()
        {
            panel.Suggestions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.SuggestionsMenu.UpdateLayout();
        }

        void ChooseSuggestion(string label)
        {
            var suggestion = panel.SuggestionsMenu.Items.OfType<AiPromptSuggestion>().Single(item => item.Label == label);
            if (panel.SuggestionsMenu.ItemContainerGenerator.ContainerFromItem(suggestion) is not MenuItem item)
                throw new InvalidOperationException($"Ask AI suggestion '{label}' was not realized.");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        void ChooseRunningApp()
        {
            OpenSuggestions();
            ChooseSuggestion(Strings.AiInspectSelection);
        }

        void ChooseListener(bool replace)
        {
            OpenSuggestions();
            ChooseSuggestion(Strings.AiSuggestionsAll);
            var catalog = AiPromptSuggestions.Catalog().Single(item => item.Label == Strings.AiSuggestionsAll);
            if (panel.SuggestionsMenu.Items.Count != catalog.Children!.Length + 1)
                throw new InvalidOperationException("The All prompts view must list every prompt and a back action.");

            var confirmed = false;
            var answer = window.Dispatcher.InvokeAsync(() =>
            {
                if (window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault() is not { } dialog) return;
                confirmed = true;
                dialog.DialogResult = replace;
            }, System.Windows.Threading.DispatcherPriority.Background, token);
            ChooseSuggestion(Strings.AiSuggestionListener);
            if (answer.Status == System.Windows.Threading.DispatcherOperationStatus.Pending) answer.Abort();
            if (!confirmed) throw new InvalidOperationException("Choosing a suggestion over a draft must open confirmation.");
        }
    }

    private async Task CaptureAskAiRowMenusAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var preferences = window.Preferences;
        var processRow = window.Processes.Rows.First(row => row.Visibility == Visibility.Visible);
        var now = DateTimeOffset.UtcNow;
        var process = new ProcessUsage(8761, 1, "RowMenuApp", 3)
            { ImagePath = @"C:\internal\RowMenuApp.exe", HasAppWindow = true };
        var sample = new MonitorSample(now, 10, [process], 0) { IntervalSeconds = 1 };
        var service = new ServiceObservation("RowMenuService", "Fixture service", 4, process.ProcessId, 0);
        var serviceFrame = new ServiceFrame(sample, [new("row-menu", [service], process, [process])]);
        var endpoints = new NetworkConnectionsFrame(
            [new(process.ProcessId, process.CreationTicks, TransportProtocol.Tcp, new(IPAddress.Loopback, 8761))],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var app = new AppUsage("row-menu", "RowMenuApp", process.ImagePath, "", "", 100, 200, null, 1, 1, true, null);
        var usage = new UsageFrame([app], 100, 0, now.AddMinutes(-1), now, false);
        var startup = new StartupEntry("RowMenuStartup", WindowsStartupSource.UserRun, process.ImagePath, "");
        var startupRow = new StartupAppsView.DisplayEntry(startup, "", "", "");
        var submitted = false;
        panel.AskRequested += RecordSubmission;
        try
        {
            var menus = CreateMenus();
            var regularActions = menus.Select(menu => menu.Items.OfType<MenuItem>().Skip(1).Select(item => item.Header).ToArray())
                .ToArray();
            var processMenu = menus[0];
            processMenu.PlacementTarget = processRow;
            processMenu.IsOpen = true;
            try
            {
                await CaptureGalleryVisualAsync(processMenu, Path.Combine(output, "ask-ai-process-row-menu.png"), 1, token);
            }
            finally { processMenu.IsOpen = false; }

            panel.ClearPrompt();
            await ChooseAsync(processMenu);
            if (!processRow.Represents((row, _) =>
                panel.Prompt.SelectedText == (Path.GetFileName(row.ImagePath) is { Length: > 0 } file ? file : row.Name)) ||
                AiLiveProcessDetails.ParseApplication(panel.Prompt.Text) != panel.Prompt.SelectedText || submitted)
                throw new InvalidOperationException("Ask AI must prefill and select the clicked process's executable.");

            var expected = new (string Value, string Prompt)[]
            {
                (service.Name, Strings.Format(Strings.AiInspectServicePrompt, service.Name)),
                ("RowMenuApp.exe", Strings.Format(Strings.AiInspectTrafficPrompt, "RowMenuApp.exe")),
                ("RowMenuApp.exe", Strings.Format(Strings.AiInspectUsageSessionPrompt, "RowMenuApp.exe")),
                (startup.Name, Strings.Format(Strings.AiInspectStartupPrompt, startup.Name))
            };
            foreach (var (menu, target) in menus.Skip(1).Zip(expected))
            {
                panel.ClearPrompt();
                await ChooseAsync(menu);
                if (panel.Prompt.Text != target.Prompt || panel.Prompt.SelectedText != target.Value || submitted)
                    throw new InvalidOperationException($"Ask AI must prefill and select the clicked row's value: {target.Value}.");
            }

            var existing = panel.Prompt.Text;
            var dismissed = false;
            var cancel = window.Dispatcher.InvokeAsync(() =>
            {
                if (window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault() is not { } dialog) return;
                dismissed = true;
                dialog.DialogResult = false;
            }, System.Windows.Threading.DispatcherPriority.Background, token);
            await ChooseAsync(menus[1]);
            await cancel;
            if (!dismissed || panel.Prompt.Text != existing || submitted)
                throw new InvalidOperationException("Canceling the row action must preserve the current draft.");

            var accepted = window.Dispatcher.InvokeAsync(() =>
            {
                if (window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault() is { } dialog)
                    dialog.DialogResult = true;
            }, System.Windows.Threading.DispatcherPriority.Background, token);
            await ChooseAsync(menus[1]);
            await accepted;
            if (panel.Prompt.Text != expected[0].Prompt || panel.Prompt.SelectedText != service.Name || submitted)
                throw new InvalidOperationException("Confirming the row action must replace and highlight the draft.");

            window.Preferences = preferences with { Ai = preferences.Ai with { Enabled = false } };
            foreach (var (disabled, headers) in CreateMenus().Zip(regularActions))
            {
                if (!disabled.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(headers) ||
                    disabled.Items[0] is Separator)
                    throw new InvalidOperationException("Disabled Ask AI must omit the row action and its divider.");
            }
        }
        finally
        {
            panel.AskRequested -= RecordSubmission;
            panel.ClearPrompt();
            window.Preferences = preferences;
            if (!window.AskAiDock.IsVisible) window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void RecordSubmission(string _) => submitted = true;

        ContextMenu[] CreateMenus()
        {
            processRow.PrepareProcessMenu();
            window.ServiceView.Update(serviceFrame, [serviceFrame], false);
            window.ConnectionView.Update(endpoints, [process], false);
            return
            [
                processRow.ContextMenu!,
                window.ServiceView.CreateServiceMenu(window.ServiceView.Rows.Items.OfType<ServiceDisplayRow>().Single())!,
                window.ConnectionView.CreateConnectionMenu(window.ConnectionView.DisplayedRows.Single())!,
                window.UsageView.CreateMenu(app, usage),
                window.StartupAppsView.CreateEntryMenu(startupRow)
            ];
        }

        async Task ChooseAsync(ContextMenu menu)
        {
            var item = menu.Items[0] as MenuItem;
            if (item is null || !Equals(item.Header, Strings.AskAi) || menu.Items[1] is not Separator)
                throw new InvalidOperationException("Ask AI must be the first row menu item, followed by a divider.");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background, token);
        }
    }

    private async Task VerifyAskAiFooterGapsAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var preferences = window.Preferences;
        var cloud = preferences.Ai with { Provider = AiProvider.OpenAi };
        try
        {
            foreach (var mode in new[] { AiDataMode.Off, AiDataMode.Review, AiDataMode.AutoApprove })
            {
                panel.UpdateDataMode(cloud, mode);
                panel.UpdateLayout();
                var center = panel.Suggestions.TranslatePoint(new Point(panel.Suggestions.ActualWidth / 2, 0), panel.Prompt).X;
                var dataRight = panel.DataModeButton.TranslatePoint(new Point(panel.DataModeButton.ActualWidth, 0), panel).X;
                var suggestionsLeft = panel.Suggestions.TranslatePoint(new Point(), panel).X;
                var askLeft = panel.Ask.TranslatePoint(new Point(), panel).X;
                var leftGap = suggestionsLeft - dataRight;
                var rightGap = askLeft - suggestionsLeft - panel.Suggestions.ActualWidth;
                if (Math.Abs(center - panel.Prompt.ActualWidth / 2) > 4 || leftGap < 7 || rightGap < 7)
                    throw new InvalidOperationException(
                        $"Minimum-width Ask AI footer spacing for {mode}: center {center:F1}/{panel.Prompt.ActualWidth / 2:F1}, " +
                        $"left gap {leftGap:F1}, right gap {rightGap:F1}.");
            }

            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-minimum-auto.png"), 1, token);
        }
        finally
        {
            panel.UpdateDataMode(preferences.Ai, preferences.DataMode);
        }
    }

    private MonitorSample WithCurrentToolbarCounts(MonitorSample sample)
    {
        // Ask AI scenarios replace the sampled workload, while the feature gallery still uses the machine totals.
        var current = window.Session.History.Latest?.Resources;
        return sample with
        {
            Resources = sample.Resources with
            {
                ProcessCount = current?.ProcessCount,
                ThreadCount = current?.ThreadCount,
                HandleCount = current?.HandleCount
            }
        };
    }

    private void VerifyAskAiOpening(MonitorPreferences original)
    {
        window.Preferences = original with { Ai = original.Ai with { Enabled = false } };
        if (window.AskAiButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Ask AI was visible with the feature disabled.");
        window.Preferences = original with
        {
            Ai = new AiPreferences { Enabled = true, LocalModel = "demo", ShowTokenUsage = true },
            AskAiPanelWidth = MonitorPreferences.AskAiMinimumWidth
        };
        window.Width = window.MinWidth;
        window.UpdateLayout();
        if (!window.AskAiButton.IsVisible)
            throw new InvalidOperationException("Ask AI was hidden with the feature enabled.");
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        if (Math.Abs(window.ActualWidth - window.MinWidth) > 1)
            throw new InvalidOperationException("Opening Ask AI did not grow the minimum-width window to fit.");
    }

    private async Task<(AskAiPanel Panel, AiChatLine[] Lines)> VerifyScriptedAskAiReplyAsync(AiClient client)
    {
        await window.AskAi.AskAiAsync("What’s the difference between physical and committed memory?", client);
        if (window.AskAiContent.Content is not AskAiPanel panel ||
            panel.Lines is not AiChatLine[] lines || lines.Length != 2 ||
            !lines[1].Text.StartsWith("**Physical memory**", StringComparison.Ordinal) ||
            lines[1].Speaker != "Ollama · demo-resolved" || lines[1].SpeakerTooltip != lines[1].Speaker)
            throw new InvalidOperationException("Ask AI did not show the completed scripted reply.");
        if (!ReferenceEquals(panel.NewChat.Parent, panel.CloseChat.Parent))
            throw new InvalidOperationException("New chat and Close are not in the same Ask AI header.");
        var aiButtons = new[]
        {
            window.AskAiButton, panel.ChatHistory, panel.NewChat, panel.CloseChat, panel.ApproveReadings, panel.DeclineReadings,
            panel.Stop, panel.Ask
        };
        if (aiButtons.Any(button => ButtonIcon.GetData(button) is null))
            throw new InvalidOperationException("An Ask AI button is missing its icon.");
        return (panel, lines);
    }

    private async Task CaptureAskAiThemesAsync(AskAiPanel panel, AiChatLine[] lines, string output,
        CancellationToken cancellationToken)
    {
        foreach (var theme in new[] { "Dark", "Gunmetal", "Light" })
        {
            window.Preferences = window.Preferences with { Theme = theme };
            window.ApplyTheme();
            window.UpdateLayout();
            if (!window.AskAiDock.IsVisible)
                throw new InvalidOperationException("Ask AI did not open beside the full view.");
            for (var index = 0; index < lines.Length; index++)
                VerifyAskAiMessageHeader(panel, lines[index], index);
            if (!Equals(panel.Ask.Background, panel.FindResource("AccentTint")) ||
                !Equals(panel.Ask.BorderBrush, panel.FindResource("Accent")))
                throw new InvalidOperationException("The Ask AI send button did not use the current palette accent.");
            var close = panel.CloseChat;
            if (close.Template.FindName("ButtonIcon", close) is not FrameworkElement icon)
                throw new InvalidOperationException("The Ask AI close icon was not rendered.");
            var center = icon.TranslatePoint(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2), close);
            if (Math.Abs(center.X - close.ActualWidth / 2) > 0.5 ||
                Math.Abs(center.Y - close.ActualHeight / 2) > 0.5)
                throw new InvalidOperationException("The Ask AI close icon must be centered in its button.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, $"ask-ai-{theme.ToLowerInvariant()}.png"),
                1, cancellationToken);
            if (panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1) is not ContentPresenter reply ||
                reply.ContentTemplate.FindName("MessageUsage", reply) is not Expander
                    { IsVisible: true, IsExpanded: false, Header: TextBlock header } breakdown ||
                header.Text != Strings.Format(Strings.AiUsageTokens, 2318) ||
                panel.ChatTokenTotal.Text != Strings.Format(Strings.AiUsageChatTotal, 2318) ||
                panel.ChatTokenTotal.TranslatePoint(new Point(0, panel.ChatTokenTotal.ActualHeight), panel.Prompt).Y > 0)
                throw new InvalidOperationException("Ask AI did not show collapsed reply usage and a chat total above the prompt.");
            if (theme == "Dark")
            {
                breakdown.IsExpanded = true;
                await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-usage-expanded.png"), 1, cancellationToken);
                breakdown.IsExpanded = false;
                var preferences = window.Preferences;
                try
                {
                    window.Preferences = preferences with { Ai = preferences.Ai with { ShowTokenUsage = false } };
                    window.UpdateLayout();
                    if (panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1) is not ContentPresenter hiddenReply ||
                        hiddenReply.ContentTemplate.FindName("MessageUsage", hiddenReply) is not Expander
                            { Visibility: Visibility.Collapsed } ||
                        panel.ChatTokenTotal.Visibility != Visibility.Collapsed)
                        throw new InvalidOperationException("Ask AI still shows token usage with the display turned off.");
                    await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-usage-hidden.png"), 1, cancellationToken);
                }
                finally
                {
                    window.Preferences = preferences;
                }
            }
        }
    }

    private async Task VerifyAskAiCompactCancellationAsync(AskAiPanel panel, CancellationToken cancellationToken)
    {
        using var delayedHttp = new HttpClient(new AskAiDelayedHandler());
        var pending = window.AskAi.AskAiAsync("A reply to cancel", new AiClient(delayedHttp, delayedHttp));
        window.SetCompactView(true);
        await pending.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        if (window.AskAiDock.IsVisible || window.AskAiButton.IsVisible)
            throw new InvalidOperationException("Ask AI remained visible in Compact mode.");
        if (panel.Lines is not AiChatLine[] { Length: 2 } || panel.Status.Text != Strings.AiStopped)
            throw new InvalidOperationException("Entering Compact mode did not cancel the active reply.");
        window.SetCompactView(false);
        if (window.AskAiDock.IsVisible)
            throw new InvalidOperationException("Ask AI reopened automatically on return to the full view.");
        if (window.MinWidth != MainWindow.DashboardMinimumWidth)
            throw new InvalidOperationException("Closing Ask AI did not restore the dashboard window minimum.");
    }

    private async Task CaptureAskAiSettingsAsync(string output, CancellationToken cancellationToken)
    {
        var settings = new SettingsWindow(window.Preferences with
        {
            Ai = new AiPreferences { Enabled = true, LocalModel = "demo" }
        }) { Owner = window };
        try
        {
            settings.Show();
            settings.ShowSection(SettingsSection.Ai);
            settings.UpdateLayout();
            var aiNavigation = (ListBoxItem)settings.Navigation.SelectedItem;
            VerifyNavigationStatus(Strings.SettingsOn);
            var enable = settings.AiSettings.EnabledCheck;
            var tokens = settings.AiSettings.ShowTokenUsageCheck;
            var offset = tokens.TranslatePoint(new Point(), enable);
            var picker = settings.AiSettings.Provider;
            var right = tokens.TranslatePoint(new Point(tokens.ActualWidth, 0), picker).X;
            if (tokens.IsChecked != false || offset.X < enable.ActualWidth || Math.Abs(offset.Y) > 0.5 ||
                Math.Abs(right - picker.ActualWidth) > 0.5)
                throw new InvalidOperationException("Show token usage must start unchecked at the right edge of the Enable Ask AI row.");
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "ask-ai-preferences.png"), 1, cancellationToken);
            var menuPath = Path.Combine(output, "ask-ai-provider-menu.png");
            if (ShouldCaptureGalleryImage(menuPath))
            {
                picker.IsDropDownOpen = true;
                try
                {
                    await settings.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                    if (picker.Template.FindName("PART_Popup", picker) is not Popup { Child: FrameworkElement menu })
                        throw new InvalidOperationException("The Ask AI provider menu did not open.");
                    menu.UpdateLayout();
                    await CaptureVisualAsync(menu, menuPath, 1, cancellationToken);
                }
                finally { picker.IsDropDownOpen = false; }
            }

            settings.AiSettings.Provider.SelectedValue = AiProvider.LmStudio;
            settings.UpdateLayout();
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "ask-ai-lm-studio-preferences.png"), 1, cancellationToken);
            await settings.AiSettings.LoadModelsAsync((_, _, _) => Task.FromResult(new[] { "qwen2.5:1.5b" }));
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "ask-ai-local-model-loaded.png"), 1, cancellationToken);
            foreach (var (provider, name) in new[]
            {
                (AiProvider.Jan, "jan"), (AiProvider.UnslothDesktop, "unsloth"), (AiProvider.LlamaCpp, "llama-cpp")
            })
            {
                picker.SelectedValue = provider;
                settings.UpdateLayout();
                await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                    Path.Combine(output, $"ask-ai-{name}-preferences.png"), 1, cancellationToken);
            }

            settings.AiSettings.Provider.SelectedValue = AiProvider.OpenAi;
            settings.UpdateLayout();
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "ask-ai-openai-preferences.png"), 1, cancellationToken);
            await settings.AiSettings.LoadModelsAsync((_, _, _) =>
                Task.FromResult(new[] { "gpt-5.4-mini", "other-model" }));
            var modelPicker = settings.AiSettings.Models;
            var modelMenuPath = Path.Combine(output, "ask-ai-cloud-model-menu.png");
            if (ShouldCaptureGalleryImage(modelMenuPath))
            {
                modelPicker.IsDropDownOpen = true;
                try
                {
                    await settings.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                    if (modelPicker.Template.FindName("PART_Popup", modelPicker) is not Popup { Child: FrameworkElement menu })
                        throw new InvalidOperationException("The Ask AI model menu did not open.");
                    menu.UpdateLayout();
                    await CaptureVisualAsync(menu, modelMenuPath, 1, cancellationToken);
                }
                finally { modelPicker.IsDropDownOpen = false; }
            }
            settings.AiSettings.EnabledCheck.IsChecked = false;
            VerifyNavigationStatus(Strings.SettingsOff);
            settings.AiSettings.Provider.SelectedValue = AiProvider.Claude;
            settings.UpdateLayout();
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "ask-ai-claude-preferences.png"), 1, cancellationToken);

            void VerifyNavigationStatus(string expected)
            {
                if (AutomationProperties.GetName(aiNavigation) != $"{Strings.AskAi}, {expected}")
                    throw new InvalidOperationException("Ask AI preferences did not update the sidebar status.");
            }
        }
        finally { settings.Close(); }
    }

    private async Task CaptureAskAiRuleDraftAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var original = window.Preferences;
        var capture = new AutoCapturePreferences { CooldownMinutes = 11 };
        window.Preferences = original with
        {
            AutoCapture = capture, AllowWinMonData = false,
            Ai = new AiPreferences { Enabled = true, LocalModel = "fixture" }
        };
        using var handler = new AskAiDataHandler("Fixture", toolChunk:
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"draft","function":{"name":"draft_capture_rule","arguments":"{\"threshold\":92,\"duration_seconds\":120}"}}]}}]}""");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        try
        {
            await VerifyCpuDraftAsync();

            await VerifyAdditionalMetricAsync("Capture an incident when CPU temperature exceeds 85°C for 20 seconds",
                new(CaptureMetric.CpuTemperature, 85, 20), "°C", "cpu-temperature");
            await VerifyAdditionalMetricAsync("Capture an incident when primary disk latency exceeds 40 ms for 10 seconds",
                new(CaptureMetric.PrimaryDiskLatency, 40, 10), "ms", "disk-latency");
            await VerifyAdditionalMetricAsync("Capture when GPU temperature exceeds 85°C for 20 seconds",
                new(CaptureMetric.GpuTemperature, 85, 20), "°C", "gpu-temperature");
            await VerifyAdditionalMetricAsync("Capture when memory pressure goes above 92% for 20 seconds",
                new(CaptureMetric.CommitUtilizationPercent, 92, 20), "%", "memory-pressure");
            await VerifyAdditionalMetricAsync("Capture when editor.exe CPU exceeds 125% for 15 seconds",
                new(CaptureMetric.ApplicationCpu, 125, 15, "editor.exe"), Strings.AutoCapturePercentOfCore, "app-cpu");

            await VerifyDraftWithOtherEnabledRuleAsync("Capture an incident when CPU temperature exceeds 85°C for 20 seconds",
                new(CaptureMetric.CpuTemperature, 91, 20));
            Click(panel.DiscardDraft);
            await VerifyDraftWithOtherEnabledRuleAsync("Capture when editor.exe CPU exceeds 125% for 15 seconds",
                new(CaptureMetric.ApplicationCpu, 126, 15, "editor.exe"));
        }
        finally
        {
            window.Preferences = original;
            if (panel.CaptureDraftCard.IsVisible && panel.DiscardDraft.IsEnabled) Click(panel.DiscardDraft);
        }

        async Task VerifyCpuDraftAsync()
        {
            await VerifyModelDraftAsync();

            await window.AskAi.AskAiAsync("set auto capture rule for CPU > 95% for 30 sec", client).WaitAsync(token);
            if (!panel.CaptureDraftCard.IsVisible || panel.DraftThreshold.Text != "95" || panel.DraftDuration.Text != "30" ||
                handler.Payloads.Count != 1 || window.Preferences.AutoCapture.Enabled)
                throw new InvalidOperationException("An explicit rule was not drafted locally without changing settings.");
            panel.DraftThreshold.Text = "87";
            panel.DraftDuration.Text = "0";
            Click(panel.EnableDraft);
            if (panel.Status.Text != Strings.AutoCaptureInvalidSeconds || window.Preferences.AutoCapture.Enabled)
                throw new InvalidOperationException("The draft accepted an out-of-range duration.");

            panel.DraftDuration.Text = "3";
            window.Preferences = window.Preferences with { AutoCapture = capture with { CooldownMinutes = 13 } };
            Click(panel.EnableDraft);
            if (panel.Status.Text != Strings.AiCaptureReviewAgain || panel.DraftThreshold.Text != "87" ||
                window.Preferences.AutoCapture.Enabled)
                throw new InvalidOperationException("The draft did not require review after capture settings changed.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-capture-rule-draft.png"), 1, token);
            Click(panel.EnableDraft);
            await WaitForSaveAsync();
            await VerifySavedCpuDraftAsync();
        }

        async Task VerifySavedCpuDraftAsync()
        {
            var saved = (await window.Store.LoadAsync(token)).AutoCapture;
            var actual = window.Preferences.AutoCapture;
            var cpu = new AiCaptureDraft(CaptureMetric.Cpu, 87, 3);
            if (!actual.Enabled || !saved.Enabled || actual.CooldownMinutes != 13 || saved.CooldownMinutes != 13 ||
                cpu.Current(actual) != cpu.EnabledRule || cpu.Current(saved) != cpu.EnabledRule)
                throw new InvalidOperationException("The edited rule was not saved and applied with the current capture options.");
        }

        async Task VerifyModelDraftAsync()
        {
            await window.AskAi.AskAiAsync("Draft a CPU capture rule at 92 percent sustained for two minutes", client)
                .WaitAsync(token);
            if (!panel.CaptureDraftCard.IsVisible || panel.DraftDuration.Text != "120" ||
                !handler.Payloads.Single().Contains("draft_capture_rule", StringComparison.Ordinal) ||
                window.Preferences.AutoCapture.Enabled)
                throw new InvalidOperationException("The model's capture proposal was not staged as an editable draft.");
            Click(panel.DiscardDraft);
        }

        async Task VerifyDraftWithOtherEnabledRuleAsync(string prompt, AiCaptureDraft staged)
        {
            var withOtherRule = capture with
            {
                Rules = [.. capture.Rules, new(CaptureMetric.ApplicationCpu, true, 70, 10) { Target = "renderer.exe" }]
            };
            window.Preferences = window.Preferences with { AutoCapture = withOtherRule };
            await window.AskAi.AskAiAsync(prompt, client).WaitAsync(token);
            panel.DraftThreshold.Text = staged.Threshold.ToString(System.Globalization.CultureInfo.CurrentCulture);
            var openedSafely = false;
            _ = window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault();
                if (dialog is null) return;
                var preferences = dialog.AutoCapture.Read(out _, out _);
                openedSafely = dialog.Section == SettingsSection.AutomaticCaptures &&
                               preferences is { Enabled: false } && staged.Current(preferences) == staged.EnabledRule &&
                               preferences.Rules.Contains(withOtherRule.Rules[^1]);
                dialog.Close();
            });
            Click(panel.EnableDraft);
            if (!openedSafely || !panel.CaptureDraftCard.IsVisible || window.Preferences.AutoCapture.Enabled)
                throw new InvalidOperationException("The capture draft did not require Preferences review before enabling other rules.");
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        async Task WaitForSaveAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (panel.CaptureDraftCard.IsVisible) await Task.Delay(10, timeout.Token);
        }

        async Task VerifyAdditionalMetricAsync(string prompt, AiCaptureDraft draft, string unit, string screenshot)
        {
            var before = window.Preferences.AutoCapture;
            await window.AskAi.AskAiAsync(prompt, client).WaitAsync(token);
            if (!panel.CaptureDraftCard.IsVisible || !((string)panel.CaptureDraftThreshold.Content).Contains(unit, StringComparison.Ordinal) ||
                panel.DraftThreshold.Text != draft.Threshold.ToString(System.Globalization.CultureInfo.CurrentCulture) ||
                panel.DraftDuration.Text != draft.Seconds.ToString(System.Globalization.CultureInfo.CurrentCulture) ||
                !panel.CaptureDraftTitle.Text.Contains(draft.Target, StringComparison.Ordinal) ||
                handler.Payloads.Count != 1 || !AiCaptureDraft.SameSettings(window.Preferences.AutoCapture, before))
                throw new InvalidOperationException($"Ask AI did not review the {draft.Metric} draft with its own units.");

            draft = draft with { Threshold = draft.Threshold + 1 };
            panel.DraftThreshold.Text = draft.Threshold.ToString(System.Globalization.CultureInfo.CurrentCulture);
            await CaptureGalleryVisualAsync(window, Path.Combine(output, $"ask-ai-capture-draft-{screenshot}.png"), 1, token);
            Click(panel.EnableDraft);
            await WaitForSaveAsync();
            var saved = (await window.Store.LoadAsync(token)).AutoCapture;
            var expected = draft.Apply(before);
            if (!AiCaptureDraft.SameSettings(saved, expected) ||
                !AiCaptureDraft.SameSettings(window.Preferences.AutoCapture, expected))
                throw new InvalidOperationException($"Ask AI did not save only the edited {draft.Metric} rule.");
        }
    }

    private async Task CaptureAskAiCopyAsync(AskAiPanel panel, AiChatLine[] lines, string output,
        CancellationToken token)
    {
        var copied = new List<string>();
        var original = panel.WriteClipboard;
        panel.WriteClipboard = copied.Add;
        try
        {
            window.Activate();
            window.UpdateLayout();
            for (var index = 0; index < lines.Length; index++)
            {
                var copy = VerifyAskAiMessageHeader(panel, lines[index], index);

                Keyboard.Focus(copy);
                if (!copy.IsKeyboardFocused || copy.Opacity != 1 ||
                    AutomationProperties.GetName(copy) != lines[index].CopyLabel)
                    throw new InvalidOperationException("An Ask AI copy button was unavailable from keyboard focus.");
                if (index == lines.Length - 1)
                    await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-message-copy.png"), 1, token);
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (ButtonIcon.GetData(copy) != ButtonIcon.Check || copied.Count != index + 1 ||
                    copied[index] != lines[index].Text)
                    throw new InvalidOperationException("Ask AI did not copy the selected message text and show feedback.");
            }
        }
        finally
        {
            panel.WriteClipboard = original;
            panel.FocusPrompt();
        }
    }

    private static Button VerifyAskAiMessageHeader(AskAiPanel panel, AiChatLine line, int index)
    {
        if (panel.Transcript.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter presenter ||
            presenter.ContentTemplate?.FindName("CopyMessage", presenter) is not Button copy ||
            presenter.ContentTemplate?.FindName("MessageSpeaker", presenter) is not TextBlock speaker ||
            speaker.Text != line.Speaker || (string?)speaker.ToolTip != line.SpeakerTooltip)
            throw new InvalidOperationException("The Ask AI message header did not show its copy button or tooltip.");

        VerifyAskAiSpeakerIcon(presenter, speaker, index);
        if (index == 1) VerifyAskAiReplyFormatting(presenter);
        return copy;
    }

    private static void VerifyAskAiSpeakerIcon(ContentPresenter presenter, TextBlock speaker, int index)
    {
        var expectedIcon = index == 0 ? ButtonIcon.Person : ButtonIcon.Robot;
        var expectedStroke = index == 0 ? "Muted" : "Accent";
        if (presenter.ContentTemplate.FindName("SpeakerIcon", presenter) is not System.Windows.Shapes.Path icon ||
            !icon.IsVisible || icon.ActualWidth <= 0 || icon.Data != expectedIcon ||
            !Equals(icon.Stroke, presenter.FindResource(expectedStroke)) ||
            icon.TranslatePoint(new Point(icon.ActualWidth, 0), speaker).X >= 0)
            throw new InvalidOperationException("The Ask AI message header did not show the expected icon and color beside the speaker.");
    }

    private static void VerifyAskAiReplyFormatting(ContentPresenter presenter)
    {
        if (presenter.ContentTemplate.FindName("MessageBody", presenter) is not TextBlock { Inlines.FirstInline: Span reply } ||
            reply.Inlines.FirstInline is not Bold ||
            !reply.Inlines.OfType<Run>().Any(run => run.Text == "RAM" && run.FontFamily.Source == "Consolas") ||
            !reply.Inlines.OfType<Run>().Any(run => run.Text.StartsWith('•')))
            throw new InvalidOperationException("The Ask AI reply did not render Markdown emphasis, code and bullets.");
    }

    private async Task CaptureAskAiResizeAsync(AskAiPanel panel, string output, CancellationToken token)
    {
        var originalWidth = window.Width;
        var initial = window.AskAiDock.Width;
        window.Width = 1500;
        window.UpdateLayout();
        VerifyMeterLayout();
        for (var i = 0; i < 33; i++) ResizeWithKey(Key.Left);
        window.UpdateLayout();
        var widened = window.AskAiDock.Width;
        if (widened <= initial || Grid.GetColumnSpan(window.AskAiDock) != 1 ||
            window.Preferences.AskAiPanelWidth != widened)
            throw new InvalidOperationException("The Ask AI divider did not widen the dock beside the dashboard.");
        VerifyMeterLayout();
        var dataModeRight = panel.DataModeButton.TranslatePoint(new Point(panel.DataModeButton.ActualWidth, 0), panel).X;
        var askLeft = panel.Ask.TranslatePoint(new Point(), panel).X;
        if (askLeft - dataModeRight <= panel.DataModeButton.Margin.Right + 1)
            throw new InvalidOperationException("The Ask AI data dropdown stretched across the available footer space.");
        await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-resized.png"), 1, token);

        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.AskAiDock.Width != widened)
            throw new InvalidOperationException("Reopening Ask AI lost its width.");

        window.Width = MainWindow.DashboardMinimumWidth;
        window.UpdateLayout();
        ResizeWithKey(Key.Left);
        if (Math.Abs(window.ActualWidth - window.MinWidth) > 1 ||
            window.AskAiDock.Width != MonitorPreferences.AskAiMinimumWidth ||
            window.Preferences.AskAiPanelWidth != widened)
            throw new InvalidOperationException("The narrow window or divider crossed the combined minimum.");
        VerifyMeterLayout();
        await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-dashboard-minimum.png"), 1, token);
        window.Width = 1500;
        window.UpdateLayout();
        if (window.AskAiDock.Width != widened)
            throw new InvalidOperationException("Ask AI did not restore its width after widening the window.");
        for (var i = 0; i < 40; i++) ResizeWithKey(Key.Right);
        if (window.AskAiDock.Width != initial)
            throw new InvalidOperationException("The Ask AI divider did not respect the minimum width.");
        window.UpdateLayout();
        VerifyMeterLayout();
        window.Width = originalWidth;
        window.UpdateLayout();

        void VerifyMeterLayout()
        {
            var promptRight = panel.Prompt.TranslatePoint(new Point(panel.Prompt.ActualWidth, 0), panel).X;
            var closeRight = panel.CloseChat.TranslatePoint(new Point(panel.CloseChat.ActualWidth, 0), panel).X;
            if (Math.Abs(promptRight - closeRight) > 1)
                throw new InvalidOperationException("The Ask AI header buttons must stay at the right edge of the panel.");
            var divider = window.AskAiDock.TranslatePoint(new Point(), window.FullView).X;
            if (divider < MainWindow.DashboardMinimumWidth - 1)
                throw new InvalidOperationException("Ask AI crossed the dashboard minimum width.");
            var meters = new[] { window.CpuMetric, window.MemoryMetric, window.DiskMetric,
                window.SecondaryDiskMetric, window.NetworkMetric, window.GpuMetric };
            foreach (var meter in meters.Where(meter => meter.Visibility == Visibility.Visible))
            {
                var right = meter.TranslatePoint(new Point(meter.ActualWidth, 0), window.FullView).X;
                if (meter.Gauge.Kind != window.Preferences.GaugeStyle)
                    throw new InvalidOperationException($"Ask AI changed the selected style of the {meter.Label} meter.");
                if (!meter.IsVisible || meter.ActualWidth <= 0 || right > divider + 1)
                    throw new InvalidOperationException($"Ask AI did not fit the {meter.Label} meter beside the divider.");
            }
        }

        void ResizeWithKey(Key key) =>
            window.AskAiDivider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, Environment.TickCount, key)
                { RoutedEvent = Keyboard.KeyDownEvent });
    }

    private async Task CaptureAskAiDataReviewAsync(string output, CancellationToken token)
    {
        const string reply = "The WinMon data is ready.";
        var original = window.Preferences;
        var originalSearch = window.ActivitySearchBox.Text;
        var originalTab = original.SelectedActivityTab;
        window.Preferences = original with
        {
            AllowWinMonData = false,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.OpenAi,
                CloudModel = "demo", CredentialId = Guid.NewGuid(), ShowTokenUsage = true }
        };
        window.Width = 1160;
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var panel = (AskAiPanel)window.AskAiContent.Content;
        panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using var handler = new AskAiDataHandler(reply);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        const string question = "Can you assess the workload on this machine?";
        try
        {
            await VerifyDataOffAsync();
            await VerifyDeniedReviewsAsync();
            await VerifyDesktopReviewAsync();
            await VerifyUsageReviewAsync();
            await VerifyHardwareReviewAsync();
            await VerifyNetworkReviewAsync();
            await VerifyRetainedHistoryReviewAsync();
            await VerifyBackgroundHistoryReviewAsync();
            await VerifyCrashReviewAsync();
            await VerifyHealthReviewAsync();
            await VerifyRememberedAutoApproveAsync();
            await VerifyServiceUsageReviewAsync();
            await VerifyCombinedReviewAsync();
            await VerifyExplainSpikeReviewAsync();
        }
        finally
        {
            window.ActivitySearchBox.Text = originalSearch;
            window.Preferences = original with { SelectedActivityTab = originalTab, Ai = window.Preferences.Ai };
            window.RestoreActivityTab();
            window.RefreshPresentation();
        }

        async Task VerifyDataOffAsync()
        {
            if (!panel.DataModeReview.IsChecked)
                throw new InvalidOperationException("Review every time was not selected for the new cloud provider.");
            SetAccess(false);
            window.ServicesTab.IsChecked = true;
            window.ActivitySearchBox.Text = "__winmon_no_matching_process__";
            window.Session.Usage.Add(new MonitorSample(DateTimeOffset.UtcNow, 95,
                [new ProcessUsage(123456, 1, "AskAiUsageFixture", 90)], 0)
                { IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerHour });
            await window.AskAi.AskAiAsync("How busy is my PC right now?", client, _ => "demo-key",
                () => throw new InvalidOperationException("The disabled toggle allowed a direct read."))
                .WaitAsync(timeout.Token);
            if (handler.Payloads.Single().Contains("read_winmon_data", StringComparison.Ordinal) ||
                !panel.DataModeOff.IsChecked)
                throw new InvalidOperationException("Off exposed WinMon data capabilities.");

            SetAccess(true);
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.Preferences.DataMode != AiDataMode.Review || !panel.DataModeReview.IsChecked)
                throw new InvalidOperationException("New chat lost the remembered data choice.");
        }

        async Task VerifyDeniedReviewsAsync()
        {
            var canceled = AskForData(question);
            await WaitForReviewAsync(canceled);
            SetAccess(false);
            await canceled.WaitAsync(timeout.Token);
            if (handler.Payloads.Count != 2 || panel.ReadingPreview.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Revoking access while reviewing sent data or left the review open.");

            SetAccess(true);
            panel.Prompt.Text = question;
            var declined = AskForData(question);
            await WaitForReviewAsync(declined);
            panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await declined.WaitAsync(timeout.Token);
            if (handler.Payloads.Count != 3 || panel.Prompt.Text != question)
                throw new InvalidOperationException("Declining cloud review did not preserve the draft or skipped approval.");
        }

        async Task VerifyDesktopReviewAsync()
        {
            var approved = AskForData(question);
            await WaitForReviewAsync(approved);
            var snapshot = panel.ReadingValues.Text;
            VerifyDesktopReviewPreview(snapshot);

            window.ActivitySearchBox.Text = "__winmon_no_matching_process__";
            window.UsageTab.IsChecked = true;
            if (panel.ReadingValues.Text != snapshot)
                throw new InvalidOperationException("Changing search or tabs changed the reviewed data.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-data-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await approved.WaitAsync(timeout.Token);
            using var sent = JsonDocument.Parse(handler.Payloads[4]);
            var messages = sent.RootElement.GetProperty("messages");
            if (messages[messages.GetArrayLength() - 1].GetProperty("content").GetString() != snapshot ||
                panel.Lines is not AiChatLine[] lines || lines[^1].WinMonData != snapshot ||
                lines[^1].Text != reply)
                throw new InvalidOperationException("The cloud request or conversation did not use the exact reviewed data.");

            SetAccess(false);
            await window.AskAi.AskAiAsync("A general question", client, _ => "demo-key").WaitAsync(timeout.Token);
            if (handler.Payloads[5].Contains(snapshot, StringComparison.Ordinal) ||
                handler.Payloads[5].Contains(reply, StringComparison.Ordinal))
                throw new InvalidOperationException("The WinMon data or its answer was sent again without approval.");
        }

        void VerifyDesktopReviewPreview(string snapshot)
        {
            if (!snapshot.Contains("47.3%", StringComparison.Ordinal) ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewBoth, "OpenAI") ||
                !snapshot.Contains("AskAiLiveFixture", StringComparison.Ordinal) ||
                !snapshot.Contains("AskAiUsageFixture", StringComparison.Ordinal) ||
                snapshot.Contains("__winmon_no_matching_process__", StringComparison.Ordinal) ||
                handler.Payloads.Count != 4 ||
                handler.Payloads.Any(payload => payload.Contains("47.3%", StringComparison.Ordinal)))
                throw new InvalidOperationException("The review did not contain both desktop skills independently of the tab.");
        }

        async Task VerifyUsageReviewAsync()
        {
            window.ServicesTab.IsChecked = true;
            SetAccess(true);
            var direct = window.AskAi.AskAiAsync("What apps have used the most CPU this session?", client, _ => "demo-key",
                () => throw new InvalidOperationException("An app ranking question did not require live readings."));
            if (panel.ReadingPreview.Visibility != Visibility.Visible || handler.Payloads.Count != 6 ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewUsage, "OpenAI") ||
                !panel.ReadingValues.Text.StartsWith(Strings.AiAppUsage, StringComparison.Ordinal) ||
                !panel.ReadingValues.Text.Contains("AskAiUsageFixture", StringComparison.Ordinal))
                throw new InvalidOperationException("The app ranking question did not use the desktop usage ledger.");
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await direct.WaitAsync(timeout.Token);
        }

        async Task VerifyHardwareReviewAsync()
        {
            const string hardwareQuestion = "Show my computer hardware info";
            const string hardwareFixture = "AskAiHardwareFixture";
            var payloadCount = handler.Payloads.Count;
            SetAccess(false);
            await window.AskAi.AskAiAsync(hardwareQuestion, client, _ => "demo-key",
                readHardware: _ => throw new InvalidOperationException("The disabled toggle allowed a hardware read."))
                .WaitAsync(timeout.Token);
            if (handler.Payloads[payloadCount++].Contains("hardware_info", StringComparison.Ordinal))
                throw new InvalidOperationException("The disabled toggle offered the Hardware Info skill.");

            SetAccess(true);
            var now = DateTimeOffset.UtcNow;
            var hardware = new HardwareInventorySnapshot(1, now, now, "partial", false, false,
                new("ok", false, [], new([hardwareFixture], 8, 16, [])),
                Missing<HardwareMotherboards>(), Missing<HardwareMemory>(), Missing<HardwareGraphics>(),
                Missing<HardwareDisks>(), Missing<HardwareVolumes>(), Missing<HardwareNetwork>());
            var hardwareRequest = window.AskAi.AskAiAsync(hardwareQuestion, client, _ => "demo-key",
                readHardware: _ => Task.FromResult(hardware));
            await WaitForReviewAsync(hardwareRequest);
            var hardwarePreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount || !hardwarePreview.Contains(hardwareFixture, StringComparison.Ordinal) ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewHardware, "OpenAI"))
                throw new InvalidOperationException("The hardware request did not pause for review of the inventory.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-hardware-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await hardwareRequest.WaitAsync(timeout.Token);
            using var hardwareSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            var hardwareMessages = hardwareSent.RootElement.GetProperty("messages");
            if (hardwareMessages[hardwareMessages.GetArrayLength() - 1].GetProperty("content").GetString() is not { } content ||
                !content.EndsWith(hardwarePreview, StringComparison.Ordinal) ||
                panel.Lines is not AiChatLine[] hardwareLines || hardwareLines[^1].WinMonData != hardwarePreview)
                throw new InvalidOperationException("The cloud request or conversation did not use the reviewed hardware data.");
        }

        async Task VerifyNetworkReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            const string networkQuestion = "Which apps are sending or receiving the most data?";
            var payloadCount = handler.Payloads.Count;
            window.SetProcessNetworkForFixture(null);
            await window.AskAi.AskAiAsync(networkQuestion, client, _ => "demo-key").WaitAsync(timeout.Token);
            if (panel.Status.Text != Strings.NetworkProcessMonitoringDisabled || handler.Payloads.Count != payloadCount)
                throw new InvalidOperationException("Ask AI did not report that per-process network monitoring was off.");

            var process = new ProcessUsage(123458, 7, "AskAiTrafficFixture", 0) { ImagePath = @"C:\private\traffic.exe" };
            var sharedFrame = new NetworkConnectionsFrame(
                [new(process.ProcessId, process.CreationTicks, TransportProtocol.Tcp,
                    new(IPAddress.Loopback, 54321), new(IPAddress.Parse("203.0.113.42"), 443))],
                NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
            var network = new ProcessNetworkFrame(100, 10, ProcessNetworkQuality.Provisional,
                [new(process.ProcessId, process.CreationTicks, 12_000, 30_000, 1_000, 2_000)]);
            window.SetConnectionsForFixture(sharedFrame);
            window.SetProcessNetworkForFixture(network);
            try
            {
                var live = WithCurrentToolbarCounts(new MonitorSample(DateTimeOffset.UtcNow, 1, [process], 0));
                window.Session.Record(live, live, connections: sharedFrame, network: network);
                var trafficRequest = window.AskAi.AskAiAsync(networkQuestion, client, _ => "demo-key");
                await WaitForReviewAsync(trafficRequest);
                var trafficPreview = panel.ReadingValues.Text;
                if (handler.Payloads.Count != payloadCount ||
                    panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewNetworkTraffic, "OpenAI") ||
                    !trafficPreview.Contains("AskAiTrafficFixture", StringComparison.Ordinal) ||
                    trafficPreview.Contains("203.0.113.42", StringComparison.Ordinal) ||
                    trafficPreview.Contains(@"C:\private", StringComparison.Ordinal))
                    throw new InvalidOperationException("Ask AI did not review the app-only Connections snapshot.");
                await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-network-review.png"), 1, timeout.Token);
                panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await trafficRequest.WaitAsync(timeout.Token);
                using var trafficSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
                var trafficMessages = trafficSent.RootElement.GetProperty("messages");
                if (!trafficMessages[trafficMessages.GetArrayLength() - 1].GetProperty("content").GetString()!
                        .EndsWith(trafficPreview, StringComparison.Ordinal))
                    throw new InvalidOperationException("The cloud provider did not receive the reviewed network snapshot.");
            }
            finally
            {
                window.SetProcessNetworkForFixture(null);
                window.SetConnectionsForFixture(sharedFrame with { Connections = [] });
            }
        }

        async Task VerifyRetainedHistoryReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var noHistory = "Show performance history at 14:15 on 2001-01-01";
            var payloadCount = handler.Payloads.Count;
            await window.AskAi.AskAiAsync(noHistory, client, _ => "demo-key").WaitAsync(timeout.Token);
            if (panel.Status.Text != Strings.AiHistoryNoReadings || handler.Payloads.Count != payloadCount)
                throw new InvalidOperationException("A missing history window did not stay local.");

            var at = DateTimeOffset.Now;
            var historySample = WithCurrentToolbarCounts(new MonitorSample(at, 100,
                [new ProcessUsage(123459, 7, "AskAiRecordedFixture", 80) { ImagePath = @"C:\private\recorded.exe" }], 0));
            window.Session.Record(historySample, historySample);
            var clock = at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var historyRequest = window.AskAi.AskAiAsync($"Show performance history at {clock} today", client, _ => "demo-key");
            await WaitForReviewAsync(historyRequest);
            var historyPreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewHistory, "OpenAI") ||
                !historyPreview.Contains("AskAiRecordedFixture", StringComparison.Ordinal) ||
                historyPreview.Contains(@"C:\private", StringComparison.Ordinal))
                throw new InvalidOperationException("Ask AI did not review the retained history snapshot.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-recorded-history-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await historyRequest.WaitAsync(timeout.Token);
            using var historySent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            var historyMessages = historySent.RootElement.GetProperty("messages");
            if (!historyMessages[historyMessages.GetArrayLength() - 1].GetProperty("content").GetString()!
                    .EndsWith(historyPreview, StringComparison.Ordinal))
                throw new InvalidOperationException("The cloud provider did not receive the reviewed history snapshot.");
        }

        async Task VerifyBackgroundHistoryReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var wallTime = DateTime.Now.Date.AddDays(-1).AddHours(14).AddMinutes(15).AddSeconds(10);
            var backgroundTime = new DateTimeOffset(wallTime, TimeZoneInfo.Local.GetUtcOffset(wallTime));
            var background = new ResourceTrendArchive();
            background.Add(new MonitorSample(backgroundTime, 73.1, [], 0) { IntervalSeconds = 1 });
            var payloadCount = handler.Payloads.Count;
            var backgroundRequest = window.AskAi.AskAiAsync("Show performance history at 14:15 yesterday", client, _ => "demo-key",
                readBackgroundTrends: _ => Task.FromResult(background));
            await WaitForReviewAsync(backgroundRequest);
            var backgroundPreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewHistory, "OpenAI") ||
                !backgroundPreview.Contains(Strings.BackgroundCollectionTitle, StringComparison.Ordinal) ||
                !backgroundPreview.Contains(Strings.Format(Strings.PercentOneDecimal, 73.1), StringComparison.Ordinal))
                throw new InvalidOperationException("Ask AI did not request approval for the background readings.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-background-history-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await backgroundRequest.WaitAsync(timeout.Token);
            using var backgroundSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            var backgroundMessages = backgroundSent.RootElement.GetProperty("messages");
            if (!backgroundMessages[backgroundMessages.GetArrayLength() - 1].GetProperty("content").GetString()!
                    .EndsWith(backgroundPreview, StringComparison.Ordinal))
                throw new InvalidOperationException("The cloud provider did not receive the reviewed background snapshot.");
        }

        async Task VerifyCrashReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            const string crashesQuestion = "Show recent app crashes";
            SetAccess(false);
            var payloadCount = handler.Payloads.Count;
            await window.AskAi.AskAiAsync(crashesQuestion, client, _ => "demo-key", readCrashes: (_, _, _) =>
                throw new InvalidOperationException("Crash events were read with WinMon data access off.")).WaitAsync(timeout.Token);
            if (handler.Payloads[payloadCount].Contains("app_crashes", StringComparison.Ordinal))
                throw new InvalidOperationException("The disabled toggle offered the App Crashes skill.");

            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SetAccess(true);
            payloadCount = handler.Payloads.Count;
            var crashesRequest = window.AskAi.AskAiAsync(crashesQuestion, client, _ => "demo-key", readCrashes: (start, end, _) =>
                new CrashEventResult(
                    [new(end.AddMinutes(-3), "Application Error", 1000, IncidentEventLevel.Error, @"C:\private\message",
                        CrashSignature: new(CrashKind.Crash, "AskAiCrashedFixture.exe", "1.0", "fault.dll", "1.0", 1, 1))],
                    new("Application", IncidentEventCoverageStatus.Complete), false, start.AddDays(-1)));
            await WaitForReviewAsync(crashesRequest);
            var crashPreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewAppCrashes, "OpenAI") ||
                !crashPreview.Contains("AskAiCrashedFixture.exe", StringComparison.Ordinal) ||
                crashPreview.Contains(@"C:\private", StringComparison.Ordinal) ||
                crashPreview.Contains("fault.dll", StringComparison.Ordinal))
                throw new InvalidOperationException("Ask AI did not review the bounded, app-only crash snapshot.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-app-crashes-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await crashesRequest.WaitAsync(timeout.Token);
            using var crashesSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            var crashesMessages = crashesSent.RootElement.GetProperty("messages");
            if (!crashesMessages[crashesMessages.GetArrayLength() - 1].GetProperty("content").GetString()!
                    .EndsWith(crashPreview, StringComparison.Ordinal))
                throw new InvalidOperationException("The cloud provider did not receive the reviewed crash snapshot.");
        }

        async Task VerifyHealthReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var payloadCount = handler.Payloads.Count;
            var healthRequest = window.AskAi.AskAiAsync("Show disk latency and CPU temperature", client, _ => "demo-key", () =>
                new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 82, [], 0)
                {
                    Resources = new ResourceSample
                    {
                        DiskName = "C:", DiskResponseSeconds = 0.035, DiskQueueLength = 3,
                        CpuTemperature = new(Guid.NewGuid(), "private-hardware-id", "CPU", "private-sensor-id", "Package", 91, "fixture")
                    }
                });
            await WaitForReviewAsync(healthRequest);
            var healthPreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount ||
                panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewSystemHealth, "OpenAI") ||
                !healthPreview.Contains(CaptureReportText.Latency(35), StringComparison.Ordinal) ||
                !healthPreview.Contains(Strings.Format(Strings.TemperatureCelsiusValue, 91), StringComparison.Ordinal) ||
                healthPreview.Contains("private-sensor-id", StringComparison.Ordinal))
                throw new InvalidOperationException("Ask AI did not review the disk latency and CPU temperature snapshot.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-system-health-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await healthRequest.WaitAsync(timeout.Token);
            using var healthSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            var healthMessages = healthSent.RootElement.GetProperty("messages");
            if (!healthMessages[healthMessages.GetArrayLength() - 1].GetProperty("content").GetString()!
                    .EndsWith(healthPreview, StringComparison.Ordinal))
                throw new InvalidOperationException("The cloud provider did not receive the reviewed health snapshot.");
        }

        async Task VerifyRememberedAutoApproveAsync()
        {
            panel.DataModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!panel.DataModeMenu.IsOpen || !panel.DataModeReview.IsChecked)
                throw new InvalidOperationException("Ask AI did not open the footer data menu with Review selected.");
            await CaptureGalleryVisualAsync(panel.DataModeMenu, Path.Combine(output, "ask-ai-data-mode-menu.png"), 1, timeout.Token);
            panel.DataModeAuto.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            panel.DataModeMenu.IsOpen = false;
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var autoHandler = new AskAiDataHandler(reply, toolChunk:
                """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"current","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"live_performance\"}"}}]}}]}""");
            using var autoHttp = new HttpClient(autoHandler);
            await window.AskAi.AskAiAsync("How does it look now?", new AiClient(autoHttp, autoHttp), _ => "demo-key",
                () => new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 53.7,
                    [new ProcessUsage(123456, 1, "PrivateAutoSendFixture", 48)], 0) { IntervalSeconds = 1 })
                .WaitAsync(timeout.Token);
            if (autoHandler.Payloads.Count != 2 ||
                !autoHandler.Payloads[^1].Contains("53.7%", StringComparison.Ordinal) ||
                !autoHandler.Payloads[^1].Contains("PrivateAutoSendFixture", StringComparison.Ordinal) ||
                !panel.DataModeAuto.IsChecked || panel.ReadingPreview.IsVisible ||
                panel.DataModeLabel.Text != Strings.AiDataModeAutoShort ||
                AutomationProperties.GetName(panel.DataModeButton) != Strings.Format(Strings.AiDataModeAutoSendTo, "OpenAI"))
                throw new InvalidOperationException("Ask AI did not automatically approve detailed readings in the new chat.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-auto-approve.png"), 1, timeout.Token);
        }

        async Task VerifyServiceUsageReviewAsync()
        {
            SetAccess(true);
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var payloadCount = handler.Payloads.Count;
            var serviceHost = new ProcessUsage(123, 1, "svchost.exe", 14.5);
            var serviceSample = WithCurrentToolbarCounts(
                new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 18, [serviceHost], 0));
            ServiceObservation[] services = [new("Alpha", "Alpha service", 4, 123, 0), new("Beta", "Beta service", 4, 123, 0)];
            window.Session.Record(serviceSample, serviceSample,
                new ServiceFrame(serviceSample, [new("shared", services, serviceHost, [serviceHost])]));
            var serviceRequest = window.AskAi.AskAiAsync("Which services are using the most CPU?", client, _ => "demo-key");
            await WaitForReviewAsync(serviceRequest);
            var servicePreview = panel.ReadingValues.Text;
            if (handler.Payloads.Count != payloadCount ||
                !servicePreview.Contains(Strings.Format(Strings.SharedServiceHost, "svchost.exe", 123), StringComparison.Ordinal) ||
                !servicePreview.Contains("Alpha service, Beta service", StringComparison.Ordinal) ||
                !servicePreview.Contains(Strings.Format(Strings.PercentOneDecimal, 14.5), StringComparison.Ordinal))
                throw new InvalidOperationException("Ask AI did not review the shared service-host CPU ranking.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-service-usage-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await serviceRequest.WaitAsync(timeout.Token);
            using var serviceSent = JsonDocument.Parse(handler.Payloads[payloadCount]);
            if (!serviceSent.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!
                    .EndsWith(servicePreview, StringComparison.Ordinal))
                throw new InvalidOperationException("The cloud provider did not receive the reviewed service snapshot.");
        }

        async Task VerifyCombinedReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var combinedHandler = new AskAiDataHandler(reply, toolChunk:
                """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"crashes","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"app_crashes\"}"}},{"index":1,"id":"health","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"system_health\"}"}}]}}]}""",
                reportUsage: true);
            using var combinedHttp = new HttpClient(combinedHandler);
            var combinedClient = new AiClient(combinedHttp, combinedHttp);
            var combinedRequest = window.AskAi.AskAiAsync("Can you compare application failures and system responsiveness?",
                combinedClient, _ => "demo-key", () => new MonitorSample(DateTimeOffset.UtcNow, 80, [], 0)
                {
                    Resources = new ResourceSample
                    {
                        DiskName = "C:", DiskResponseSeconds = 0.035,
                        CpuTemperature = new(Guid.NewGuid(), "fixture-hardware", "CPU", "fixture-sensor", "Package", 91, "fixture")
                    }
                }, readCrashes: (start, end, _) => new CrashEventResult(
                    [new(end.AddMinutes(-1), "Application Error", 1000, IncidentEventLevel.Error, "",
                        CrashSignature: new(CrashKind.Crash, "CombinedCrashFixture.exe", "1.0", "fault.dll", "1.0", 1, 1))],
                    new("Application", IncidentEventCoverageStatus.Complete), false, start.AddDays(-1)));
            await WaitForReviewAsync(combinedRequest);
            var combinedPreview = panel.ReadingValues.Text;
            var firstPayload = combinedHandler.Payloads.Single();
            if (panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewData, "OpenAI") ||
                !combinedPreview.Contains("CombinedCrashFixture.exe", StringComparison.Ordinal) ||
                !combinedPreview.Contains(CaptureReportText.Latency(35), StringComparison.Ordinal) ||
                !combinedPreview.Contains(Strings.Format(Strings.TemperatureCelsiusValue, 91), StringComparison.Ordinal) ||
                firstPayload.Contains("CombinedCrashFixture.exe", StringComparison.Ordinal) ||
                firstPayload.Contains(CaptureReportText.Latency(35), StringComparison.Ordinal) ||
                firstPayload.Contains(Strings.Format(Strings.TemperatureCelsiusValue, 91), StringComparison.Ordinal))
                throw new InvalidOperationException("The combined cloud preview did not gate both skill results.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-combined-review.png"), 1, timeout.Token);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await combinedRequest.WaitAsync(timeout.Token);
            VerifyCombinedContinuation(combinedHandler, combinedPreview);
            if (panel.Lines is not AiChatLine[] lines ||
                lines[^1].UsageHeader != Strings.Format(Strings.AiUsageTokens, 24) ||
                lines[^1].UsageRequests != Strings.Format(Strings.AiUsageRequests, 2))
                throw new InvalidOperationException("Ask AI did not combine usage from both model requests.");
        }

        static void VerifyCombinedContinuation(AskAiDataHandler combinedHandler, string combinedPreview)
        {
            using var combinedSent = JsonDocument.Parse(combinedHandler.Payloads[1]);
            var toolResults = combinedSent.RootElement.GetProperty("messages").EnumerateArray()
                .Where(message => message.GetProperty("role").GetString() == "tool").ToArray();
            if (combinedHandler.Payloads.Count != 2 || toolResults.Length != 2 ||
                toolResults[0].GetProperty("tool_call_id").GetString() != "crashes" ||
                toolResults[1].GetProperty("tool_call_id").GetString() != "health" ||
                string.Join("\n\n", toolResults.Select(result => result.GetProperty("content").GetString())) != combinedPreview)
                throw new InvalidOperationException("The provider did not receive both reviewed results in one continuation.");
        }

        async Task VerifyExplainSpikeReviewAsync()
        {
            panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var spikeSample = WithCurrentToolbarCounts(new MonitorSample(DateTimeOffset.UtcNow, 96,
                [new ProcessUsage(123459, 1, "AskAiSpikeFixture", 85)], 0)
            {
                Resources = new() { CommittedBytes = 95, CommitLimitBytes = 100, PagingReadsPerSecond = 5 }
            });
            window.Session.Record(spikeSample, spikeSample);
            window.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var recorder = window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
            try
            {
                var selected = new IncidentObservation(spikeSample, null, [], null, null);
                var start = spikeSample.Timestamp;
                recorder.OpenRecording(new(IncidentRecording.CurrentVersion, System.Diagnostics.Stopwatch.Frequency,
                    [new(spikeSample with { Timestamp = start.AddSeconds(-10), TotalCpuPercent = 12 }, null, [], null, null),
                        selected, new(spikeSample with { Timestamp = start.AddSeconds(10), TotalCpuPercent = 20 }, null, [], null, null)],
                    CaptureMetric.Cpu, 1)
                {
                    WindowsEvents = new([new(start, "AskAiSavedEventFixture", 1000, IncidentEventLevel.Error,
                        "AskAiPrivateRawMessage")], [new("Application", IncidentEventCoverageStatus.Complete)], false),
                    DiskTrace = new("C:", IncidentDiskTraceStatus.Recorded, start, start.AddSeconds(4), 2, 4096, 0, 0,
                        false, [new(123459, 1, "AskAiSavedTraceFixture", 2, 1024, 3072)])
                }, "Ask AI saved incident fixture");
                if (!recorder.ExplainSpikeButton.IsVisible || !recorder.ExplainSpikeButton.IsEnabled)
                    throw new InvalidOperationException("The selected History reading did not offer Explain spike.");
                await CaptureGalleryWindowAsync(recorder, Path.Combine(output, "ask-ai-explain-spike-entry.png"), timeout.Token);
                recorder.ExplainSpikeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (panel.ReadingPreview.Visibility != Visibility.Visible && panel.Stop.Visibility == Visibility.Visible)
                    await Task.Delay(10, timeout.Token);
                if (panel.ReadingPreview.Visibility != Visibility.Visible)
                    throw new InvalidOperationException($"Explain spike did not offer a cloud preview. {panel.Status.Text}");
                var preview = panel.ReadingValues.Text;
                if (!preview.Contains(Strings.AiSlowdown, StringComparison.Ordinal) ||
                    !preview.Contains("AskAiSpikeFixture", StringComparison.Ordinal) ||
                    !preview.Contains(Strings.DetailPagingReads, StringComparison.Ordinal) ||
                    !preview.Contains(Strings.FlightRecorderBefore, StringComparison.Ordinal) ||
                    !preview.Contains("AskAiSavedEventFixture", StringComparison.Ordinal) ||
                    !preview.Contains("AskAiSavedTraceFixture", StringComparison.Ordinal) ||
                    preview.Contains("AskAiPrivateRawMessage", StringComparison.Ordinal))
                    throw new InvalidOperationException("Explain spike did not use the selected History evidence.");
                await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-explain-spike-review.png"), 1, timeout.Token);
                panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (panel.Stop.Visibility == Visibility.Visible)
                    await Task.Delay(10, timeout.Token);
            }
            finally
            {
                recorder.Close();
            }
        }

        static HardwareSection<T> Missing<T>() where T : class => new("unavailable", false, [], null);

        void SetAccess(bool allow)
        {
            (allow ? panel.DataModeReview : panel.DataModeOff).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        Task AskForData(string question) => window.AskAi.AskAiAsync(question, client, _ => "demo-key", () =>
            new MonitorSample(DateTimeOffset.UtcNow.AddSeconds(-1), 47.3,
                [new ProcessUsage(123457, 1, "AskAiLiveFixture", 32.1)], 0) { IntervalSeconds = 1 });

        async Task WaitForReviewAsync(Task request)
        {
            while (panel.ReadingPreview.Visibility != Visibility.Visible && !request.IsCompleted)
                await Task.Delay(10, timeout.Token);
            if (panel.ReadingPreview.Visibility != Visibility.Visible)
                throw new InvalidOperationException("WinMon did not pause for cloud approval.");
        }
    }

    private async Task CaptureAskAiHistoryLayoutAsync(string output, CancellationToken token)
    {
        var stored = new AiChatHistory(Path.Combine(output, "ask-ai-history-layout.json"));
        var today = new DateTimeOffset(DateTime.Today.AddHours(15));
        AiSavedChat[] chats =
        [
            Chat(today, "What happened in the last hour?", AiProvider.OpenAi),
            Chat(today.AddHours(-3), "Which apps were driving my CPU peaks during yesterday’s session, and when did those peaks start?", AiProvider.OpenAi),
            Chat(today.AddDays(-1), "Tell me about this computer’s specs", AiProvider.OpenAi),
            Chat(today.AddDays(-1).AddHours(-3), "Is my computer performing okay? Is there anything in the recent readings that I should check?", AiProvider.Ollama),
            .. Enumerable.Range(1, 12).Select(index => Chat(today.AddDays(-1).AddHours(-3).AddMinutes(-index),
                $"Earlier chat {index}", AiProvider.OpenAi))
        ];
        try
        {
            foreach (var chat in chats) await stored.SaveAsync(chat).WaitAsync(token);
            var history = new AiHistoryWindow(stored, () => { }, _ => { }) { Owner = window };
            var verify = history.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    while (history.Chats.Items.Count == 0 && history.IsVisible) await Task.Delay(10, token);
                    if (history.Chats.Items.Groups?.Count != 2 ||
                        history.Chats.Items[0] is not AiHistoryRow first || first.DayLabel != Strings.AiHistoryToday ||
                        history.Chats.Items[2] is not AiHistoryRow previous || previous.DayLabel != Strings.AiHistoryYesterday)
                        throw new InvalidOperationException("Chat history did not group the fixture by local date.");
                    history.Chats.ScrollIntoView(first);
                    history.UpdateLayout();
                    var row = (ListBoxItem)history.Chats.ItemContainerGenerator.ContainerFromItem(first);
                    if (FindHistoryElement<Button>(row, "DeleteChat") is not { } delete ||
                        ButtonIcon.GetData(delete) != ButtonIcon.Trash || AutomationProperties.GetName(delete) != first.DeleteLabel ||
                        new[] { 1, 3 }.Any(index =>
                            history.Chats.ItemContainerGenerator.ContainerFromItem(history.Chats.Items[index]) is not ListBoxItem longRow ||
                            FindHistoryElement<TextBlock>(longRow, "ChatQuestion") is not { ActualHeight: > 18 and <= 36.5 }))
                        throw new InvalidOperationException("Chat history did not render the trash action and wrapped titles.");
                    row.Focus();
                    await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history-grouped.png"), 1, token);
                    var original = window.Preferences;
                    try
                    {
                        window.Preferences = original with { Theme = "Gunmetal" };
                        window.ApplyTheme();
                        await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history-grouped-gunmetal.png"), 1, token);
                    }
                    finally
                    {
                        window.Preferences = original;
                        window.ApplyTheme();
                    }
                    if (FindHistoryElement<ScrollViewer>(history.Chats, "HistoryScroll") is not { } scroll ||
                        scroll.ScrollableHeight <= 0 || scroll.ComputedVerticalScrollBarVisibility != Visibility.Visible)
                        throw new InvalidOperationException("Overflowing chat history did not have a visible scrollbar.");
                    history.Chats.ScrollIntoView(history.Chats.Items[^1]);
                    history.UpdateLayout();
                    if (history.Chats.ItemContainerGenerator.ContainerFromItem(history.Chats.Items[^1]) is not ListBoxItem last ||
                        scroll.VerticalOffset < scroll.ScrollableHeight - last.Margin.Bottom - 1)
                        throw new InvalidOperationException("The oldest chat could not be scrolled into view.");
                    await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history-scrolled.png"), 1, token);
                    history.Chats.ScrollIntoView(first);
                    history.UpdateLayout();
                    var open = FindHistoryElement<Button>(row, "OpenChatRow")
                        ?? throw new InvalidOperationException("Chat history did not render an open action for the row.");
                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (history.SelectedChat is null && history.IsVisible) await Task.Delay(10, token);
                }
                finally
                {
                    if (history.IsVisible) history.Close();
                }
            }).Task.Unwrap();
            history.ShowDialog();
            await verify.WaitAsync(token);
            if (history.SelectedChat?.Id != chats[0].Id)
                throw new InvalidOperationException("Clicking a history row did not open the expected chat.");
        }
        finally
        {
            await stored.ClearAsync();
        }

        static AiSavedChat Chat(DateTimeOffset time, string question, AiProvider provider) =>
            new(Guid.NewGuid(), time, provider, [new("user", question, null, null), new("assistant", "Demo answer", null, null)]);
    }

    private async Task CaptureAskAiHistoryAsync(AskAiPanel panel, string output, CancellationToken cancellationToken)
    {
        const string hardwareQuestion = "Show my computer hardware info";
        const string savedQuestion = "Explain the difference between an SSD and a hard drive.";
        const string snapshotFixture = "AskAiSavedHardwareFixture";
        var original = window.Preferences;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var localHandler = new AskAiDataHandler("Local history response", callTool: false);
        using var localHttp = new HttpClient(localHandler);
        var local = new AiClient(localHttp, localHttp);
        using var cloudHandler = new AskAiDataHandler("Cloud history response", callTool: false);
        using var cloudHttp = new HttpClient(cloudHandler);
        var cloud = new AiClient(cloudHttp, cloudHttp);
        try
        {
            Click(panel.NewChat);
            window.Preferences = original with
            {
                Ai = new AiPreferences { Enabled = true, LocalModel = "demo" }, AllowWinMonData = true
            };
            var now = DateTimeOffset.UtcNow;
            var hardware = new HardwareInventorySnapshot(1, now, now, "partial", false, false,
                new("ok", false, [], new([snapshotFixture], 4, 8, [])),
                Missing<HardwareMotherboards>(), Missing<HardwareMemory>(), Missing<HardwareGraphics>(),
                Missing<HardwareDisks>(), Missing<HardwareVolumes>(), Missing<HardwareNetwork>());
            await window.AskAi.AskAiAsync(hardwareQuestion, local, readHardware: _ => Task.FromResult(hardware)).WaitAsync(token);
            await window.AskAi.AskAiAsync(savedQuestion, local).WaitAsync(token);
            if (!localHandler.Payloads[1].Contains(snapshotFixture, StringComparison.Ordinal))
                throw new InvalidOperationException("The local follow-up did not receive the earlier hardware snapshot.");
            Click(panel.NewChat);
            Guid restoredChatId = default;
            var restore = window.Dispatcher.InvokeAsync(async () =>
            {
                var history = Application.Current.Windows.OfType<AiHistoryWindow>().Single();
                try
                {
                    await WaitAsync(() => history.Chats.Items.Count > 0);
                    await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history.png"), 1, token);
                    var latest = (AiHistoryRow)history.Chats.Items[0];
                    restoredChatId = latest.Chat.Id;
                    history.Chats.SelectedItem = latest;
                    history.Chats.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(history)!, Environment.TickCount, Key.Enter)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    await WaitAsync(() => history.SelectedChat is not null || !history.IsVisible);
                }
                finally
                {
                    if (history.IsVisible) history.Close();
                }
            }).Task.Unwrap();
            Click(panel.ChatHistory);
            await restore.WaitAsync(token);
            if (panel.Lines is not AiChatLine[] { Length: 4 } saved ||
                saved[1].WinMonData?.Contains(snapshotFixture, StringComparison.Ordinal) != true)
                throw new InvalidOperationException("Chat History did not restore the saved transcript and hardware snapshot.");

            if (saved[3].EarlierSnapshots?.SingleOrDefault() is not { MessageIndex: 1 } link ||
                link.Text != Strings.Format(Strings.AiEarlierSnapshot, Strings.MenuHardwareInfo) ||
                link.Observation != AiSkillData.Timestamp(now))
                throw new InvalidOperationException("The restored follow-up did not identify the original hardware observation.");

            await VerifyEarlierSnapshotLinkAsync();
            await VerifyHistoryCloudReviewAsync(hardware);
            await VerifyHistoryDeletionAsync(restoredChatId);
        }
        finally
        {
            window.Preferences = original;
        }

        Task AskCloud() => window.AskAi.AskAiAsync(panel.Prompt.Text, cloud, _ => "demo-key");
        async Task VerifyEarlierSnapshotLinkAsync()
        {
            window.UpdateLayout();
            var first = (ContentPresenter)panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1);
            var last = (ContentPresenter)panel.Transcript.ItemContainerGenerator.ContainerFromIndex(3);
            var originalEvidence = (Expander)panel.Transcript.ItemTemplate.FindName("MessageEvidence", first);
            var followUpEvidence = (Expander)panel.Transcript.ItemTemplate.FindName("MessageEvidence", last);
            followUpEvidence.IsExpanded = true;
            window.UpdateLayout();
            followUpEvidence.BringIntoView();
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-follow-up-evidence.png"), 1, token);
            var links = (ItemsControl)panel.Transcript.ItemTemplate.FindName("EarlierSnapshots", last);
            var linkItem = (ContentPresenter)links.ItemContainerGenerator.ContainerFromIndex(0);
            var snapshotLink = (System.Windows.Documents.Hyperlink)links.ItemTemplate.FindName("SnapshotLink", linkItem);
            snapshotLink.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            if (!originalEvidence.IsExpanded)
                throw new InvalidOperationException("The follow-up evidence link did not open the earlier snapshot.");
        }

        async Task VerifyHistoryCloudReviewAsync(HardwareInventorySnapshot hardware)
        {
            window.Preferences = original with
            {
                Ai = new AiPreferences { Enabled = true, Provider = AiProvider.OpenAi,
                    CloudModel = "demo", CredentialId = Guid.NewGuid() },
                AllowWinMonData = true
            };
            panel.Prompt.Text = "Can you expand on that?";
            var declined = AskCloud();
            if (panel.ReviewTitle.Text != Strings.Format(Strings.AiReviewPriorChat, "OpenAI") ||
                !panel.ReadingValues.Text.Contains(savedQuestion, StringComparison.Ordinal) ||
                !panel.ReadingValues.Text.Contains(snapshotFixture, StringComparison.Ordinal) ||
                panel.ReviewNotice.Text != Strings.AiSnapshotReuseNotice ||
                cloudHandler.Payloads.Count != 0)
                throw new InvalidOperationException("Changing cloud providers did not preview the prior chat and hardware snapshot.");
            await CaptureGalleryVisualAsync(window, Path.Combine(output, "ask-ai-history-cloud-review.png"), 1, token);
            Click(panel.DeclineReadings);
            await declined.WaitAsync(token);
            if (cloudHandler.Payloads.Count != 0 || panel.Prompt.Text.Length == 0)
                throw new InvalidOperationException("Declining chat approval sent data or cleared the draft.");

            var approved = AskCloud();
            Click(panel.ApproveReadings);
            await approved.WaitAsync(token);
            var payload = cloudHandler.Payloads.Single();
            if (!payload.Contains(savedQuestion, StringComparison.Ordinal) ||
                !payload.Contains(snapshotFixture, StringComparison.Ordinal))
                throw new InvalidOperationException("Cloud request did not match the eligible history preview.");

            await window.AskAi.AskAiAsync("Thanks. What else?", cloud, _ => "demo-key").WaitAsync(token);
            if (cloudHandler.Payloads.Count != 2 || panel.ReadingPreview.IsVisible ||
                !cloudHandler.Payloads[1].Contains(snapshotFixture, StringComparison.Ordinal))
                throw new InvalidOperationException("Continuing with the same provider asked for history approval again.");

            await VerifyFreshCloudSnapshotAsync(hardware);
        }

        async Task VerifyFreshCloudSnapshotAsync(HardwareInventorySnapshot hardware)
        {
            const string freshFixture = "AskAiFreshHardwareFixture";
            var fresh = window.AskAi.AskAiAsync(hardwareQuestion, cloud, _ => "demo-key", readHardware: _ =>
                Task.FromResult(hardware with { Cpu = new("ok", false, [], new([freshFixture], 4, 8, [])) }));
            if (!panel.ReadingValues.Text.Contains(freshFixture, StringComparison.Ordinal) ||
                panel.ReviewNotice.Text != Strings.AiSnapshotReuseNotice || cloudHandler.Payloads.Count != 2)
                throw new InvalidOperationException("A fresh snapshot reached the same cloud provider without its own approval.");
            Click(panel.ApproveReadings);
            await fresh.WaitAsync(token);
            if (!cloudHandler.Payloads[2].Contains(freshFixture, StringComparison.Ordinal))
                throw new InvalidOperationException("The approved fresh snapshot was not included in the request.");

            panel.DataModeOff.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await window.AskAi.AskAiAsync("A question with data access off", cloud, _ => "demo-key").WaitAsync(token);
            if (cloudHandler.Payloads[3].Contains(snapshotFixture, StringComparison.Ordinal) ||
                cloudHandler.Payloads[3].Contains(freshFixture, StringComparison.Ordinal) ||
                cloudHandler.Payloads[3].Contains("Cloud history response", StringComparison.Ordinal))
                throw new InvalidOperationException("Disabling WinMon data allowed a snapshot or a dependent answer to be sent.");
        }

        async Task VerifyHistoryDeletionAsync(Guid restoredChatId)
        {
            const string preservedQuestion = "Preserved chat fixture";
            var storedHistory = new AiChatHistory(window.Store.AiHistoryPath);
            await storedHistory.SaveAsync(new(Guid.NewGuid(), DateTimeOffset.UtcNow, AiProvider.Ollama,
                [new("user", preservedQuestion, null, null), new("assistant", "Preserved reply", null, null)]));
            var clear = window.Dispatcher.InvokeAsync(async () =>
            {
                var history = Application.Current.Windows.OfType<AiHistoryWindow>().Single();
                try
                {
                    await WaitAsync(() => history.Chats.Items.Count > 0);
                    var rows = history.Chats.Items.OfType<AiHistoryRow>().ToArray();
                    if (!rows.Any(savedRow => savedRow.Question == preservedQuestion))
                        throw new InvalidOperationException("The second saved chat was unavailable in history.");
                    var active = rows.Single(savedRow => savedRow.Chat.Id == restoredChatId);
                    history.Chats.ScrollIntoView(active);
                    history.UpdateLayout();
                    await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history-delete.png"), 1, token);
                    var row = (ListBoxItem)history.Chats.ItemContainerGenerator.ContainerFromItem(active);
                    var delete = FindHistoryElement<Button>(row, "DeleteChat")
                        ?? throw new InvalidOperationException("The chat row has no delete button.");

                    var declinedDelete = Confirm(false);
                    Click(delete);
                    await declinedDelete.Task.WaitAsync(token);
                    if (history.Chats.Items.Count != rows.Length || !panel.Transcript.HasItems)
                        throw new InvalidOperationException("Declining chat deletion changed saved or open chats.");

                    var confirmedDelete = Confirm(true);
                    Click(delete);
                    await confirmedDelete.Task.WaitAsync(token);
                    await WaitAsync(() => history.Chats.Items.Count < rows.Length && history.Chats.IsEnabled);
                    var remaining = history.Chats.Items.OfType<AiHistoryRow>().Select(savedRow => savedRow.Chat.Id);
                    if (panel.Transcript.HasItems ||
                        !remaining.SequenceEqual(rows.Where(savedRow => savedRow.Chat.Id != restoredChatId).Select(savedRow => savedRow.Chat.Id)))
                        throw new InvalidOperationException("Chat deletion did not reset the open chat and preserve the other chats.");

                    var confirmClear = Confirm(true);
                    Click(history.ClearHistory);
                    await confirmClear.Task.WaitAsync(token);
                    await WaitAsync(() => history.Chats.Items.Count == 0 && history.Chats.IsEnabled);

                    System.Windows.Threading.DispatcherOperation Confirm(bool accepted) => window.Dispatcher.InvokeAsync(() =>
                    {
                        Application.Current.Windows.OfType<MessageDialog>().Single(dialog => dialog.Owner == history)
                            .DialogResult = accepted;
                    });
                }
                finally
                {
                    history.Close();
                }
            }).Task.Unwrap();
            Click(panel.ChatHistory);
            await clear.WaitAsync(token);
            if (panel.Transcript.HasItems || (await storedHistory.ReadSummariesAsync()).Chats.Length > 0)
                throw new InvalidOperationException("Clearing chat history did not remove the saved and open chats.");

            await File.WriteAllTextAsync(window.Store.AiHistoryPath, "{", token);
            using var locked = File.Open(window.Store.AiHistoryPath, FileMode.Open, FileAccess.Read, FileShare.None);
            var retry = window.Dispatcher.InvokeAsync(async () =>
            {
                var history = Application.Current.Windows.OfType<AiHistoryWindow>().Single();
                try
                {
                    await WaitAsync(() => history.RetryHistory.IsVisible && history.RetryHistory.IsEnabled);
                    await CaptureGalleryVisualAsync(history, Path.Combine(output, "ask-ai-history-retry.png"), 1, token);
                    locked.Dispose();
                    await File.WriteAllTextAsync(window.Store.AiHistoryPath, "[]", token);
                    Click(history.RetryHistory);
                    await WaitAsync(() => history.Status.Text == Strings.AiHistoryEmpty);
                    if (history.RetryHistory.IsVisible || history.ClearHistory.IsEnabled)
                        throw new InvalidOperationException("Retry did not restore the empty history state.");
                }
                finally
                {
                    history.Close();
                }
            }).Task.Unwrap();
            Click(panel.ChatHistory);
            await retry.WaitAsync(token);
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static HardwareSection<T> Missing<T>() where T : class => new("unavailable", false, [], null);

        async Task WaitAsync(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(10, token);
        }
    }

    private static T? FindHistoryElement<T>(DependencyObject element, string name) where T : FrameworkElement
    {
        if (element is T candidate && candidate.Name == name) return candidate;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindHistoryElement<T>(VisualTreeHelper.GetChild(element, index), name) is { } found)
                return found;
        return null;
    }

    private sealed class AskAiDataHandler(string reply, bool callTool = true, string? toolChunk = null,
        bool reportUsage = false) : HttpMessageHandler
    {
        internal List<string> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            Payloads.Add(payload);
            using var body = JsonDocument.Parse(payload);
            var messages = body.RootElement.GetProperty("messages");
            var hasResults = messages[messages.GetArrayLength() - 1].GetProperty("role").GetString() == "tool";
            var chunk = callTool && !hasResults && body.RootElement.TryGetProperty("tools", out _)
                ? toolChunk ?? """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"both\"}"}}]}}]}"""
                : JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = reply } } } });
            var usage = reportUsage
                ? """data: {"choices":[],"usage":{"prompt_tokens":9,"completion_tokens":3}}""" + "\n\n"
                : "";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"data: {chunk}\n\n{usage}data: [DONE]\n")
            };
        }
    }

    private sealed class AskAiDelayedHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The Ask AI smoke request should have been canceled.");
        }
    }

    private sealed class AskAiFailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("The scripted provider is unreachable."));
    }

    private sealed class AskAiDemoHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                data: {"model":"demo-resolved","choices":[{"delta":{"content":"**Physical memory** is installed `RAM` in use.\n\n- **Committed memory** is memory Windows has promised to back with RAM or the page file."}}]}

                data: {"choices":[],"usage":{"prompt_tokens":1940,"completion_tokens":378}}

                data: [DONE]
                """)
        });
    }
}
