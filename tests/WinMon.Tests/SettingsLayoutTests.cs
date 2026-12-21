using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class SettingsLayoutTests
{
    [TestCase(AiProvider.Ollama, "Ollama", "https://ollama.com/")]
    [TestCase(AiProvider.LmStudio, "LM Studio", "https://lmstudio.ai/")]
    [TestCase(AiProvider.Jan, "Jan", "https://docs.jan.ai/desktop/api-server")]
    [TestCase(AiProvider.UnslothDesktop, "Unsloth Desktop", "https://unsloth.ai/docs/basics/api")]
    [TestCase(AiProvider.LlamaCpp, "llama.cpp", "https://github.com/ggml-org/llama.cpp#quick-start")]
    public void AiShowsSetupForTheSelectedLocalProvider(AiProvider provider, string runner, string setupUrl)
    {
        var section = new AiSettingsSection(new AiPreferences { Provider = AiProvider.OpenAi });
        Assert.That(section.LocalFields.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(section.LocalSetupLink.NavigateUri, Is.Null);

        section.Provider.SelectedValue = provider;
        Assert.Multiple(() =>
        {
            Assert.That(section.LocalFields.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(section.LocalSetupLink.NavigateUri.AbsoluteUri, Is.EqualTo(setupUrl));
            Assert.That(section.LocalSetupLabel.Text, Is.EqualTo(Strings.Format(Strings.AiLocalSetupLink, runner)));
            Assert.That(section.LocalSetupNote.Text, Is.Not.Empty);
        });

        section.Provider.SelectedValue = AiProvider.Claude;
        Assert.That(section.LocalFields.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(section.LocalSetupLink.NavigateUri, Is.Null);
    }

    [Test]
    public void AskAiTranscriptKeepsEarlierLinesAsTheChatGrows()
    {
        var preferences = new AiPreferences { Enabled = true, LocalModel = "demo" };
        var panel = new AskAiPanel();
        AiMessage question = new("user", "Question"), answer = new("assistant", "Answer") { Incomplete = true };
        panel.Update(new AiPanelState(preferences, [question, answer], "", "", false, AiDataMode.Off, null));
        var first = panel.Lines;
        AiMessage next = new("user", "Next");
        panel.Update(new AiPanelState(preferences, [question, answer, next], "", "", true, AiDataMode.Off, null));
        var grown = panel.Lines;
        panel.Update(new AiPanelState(preferences, [new("user", "Other")], "", "", false, AiDataMode.Off, null));

        Assert.Multiple(() =>
        {
            Assert.That(grown[0], Is.SameAs(first[0]));
            // The earlier last line is rebuilt: it is no longer the reply that Retry applies to.
            Assert.That(first[1].CanRetry, Is.True);
            Assert.That(grown[1].CanRetry, Is.False);
            Assert.That(grown[2].Text, Is.EqualTo("Next"));
            Assert.That(panel.Lines.Select(line => line.Text), Is.EqualTo(new[] { "Other" }));
        });
    }

    [Test]
    public void AiTokenUsageSettingHidesAndRestoresExistingReplyCounts()
    {
        var section = new AiSettingsSection(new AiPreferences { Enabled = true, LocalModel = "demo" });
        Assert.That(section.ShowTokenUsageCheck.IsChecked, Is.False);
        section.ShowTokenUsageCheck.IsChecked = true;

        var panel = new AskAiPanel();
        AiMessage[] messages =
        [
            new("user", "Question"),
            new("assistant", "Answer") { Usage = new AiTokenUsage(24, 6, 1, 1) },
            new("assistant", "Local answer") { Usage = default(AiTokenUsage) }
        ];
        var state = new AiPanelState(section.Read(), messages, "Streaming…", "", true, AiDataMode.Off, null);
        panel.Update(state);
        Assert.That(panel.ChatTokenTotal.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(panel.Lines[1].UsageHeader, Is.Not.Empty);

        section.ShowTokenUsageCheck.IsChecked = false;
        section.Provider.SelectedValue = AiProvider.Claude;
        Assert.That(section.Read().ShowTokenUsage, Is.False);
        panel.SetTokenUsageVisible(section.Read().ShowTokenUsage);
        var hidden = panel.Lines;
        Assert.Multiple(() =>
        {
            Assert.That(panel.ChatTokenTotal.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(hidden[1].UsageHeader, Is.Null);
            Assert.That(hidden[2].UsageStatus, Is.Null);
            Assert.That(new TextRange(panel.PendingReply.ContentStart, panel.PendingReply.ContentEnd).Text,
                Is.EqualTo("Streaming…"));
        });

        section.ShowTokenUsageCheck.IsChecked = true;
        panel.Update(state with { Preferences = section.Read() });
        var restored = panel.Lines;
        Assert.Multiple(() =>
        {
            Assert.That(panel.ChatTokenTotal.Text, Is.EqualTo(Strings.Format(Strings.AiUsageChatTotal, 30)));
            Assert.That(panel.ChatTokenTotal.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(restored[1].UsageHeader, Is.EqualTo(Strings.Format(Strings.AiUsageTokens, 30)));
            Assert.That(restored[2].UsageStatus, Is.EqualTo(Strings.AiUsageNoModel));
        });
    }

    [Test]
    public void AiPickerShowsCloudFirstWithoutChangingTheDefaultProvider()
    {
        var section = new AiSettingsSection(new AiPreferences());
        var items = section.Provider.Items.Cast<ComboBoxItem>().ToArray();
        Assert.That(items.Select(item => item.Tag),
            Is.EqualTo(new object?[] { null, AiProvider.OpenAi, AiProvider.Claude, null, AiProvider.Ollama,
                AiProvider.LmStudio, AiProvider.Jan, AiProvider.UnslothDesktop, AiProvider.LlamaCpp }));
        var headings = items.Where(item => !item.IsEnabled).ToArray();
        Assert.That(headings.Select(item => ((StackPanel)item.Content).Children.Cast<TextBlock>().Select(text => text.Text)),
            Is.EqualTo(new[]
            {
                new[] { Strings.AiCloudProviders, Strings.AiCloudProviderDescription },
                new[] { Strings.AiLocalProviders, Strings.AiLocalProviderDescription }
            }));
        Assert.That(headings.Select(AutomationProperties.GetHelpText),
            Is.EqualTo(new[] { Strings.AiCloudProviderDescription, Strings.AiLocalProviderDescription }));
        Assert.That(items.Where(item => item.IsEnabled).Select(item => item.Margin.Left), Is.All.GreaterThan(0));
        Assert.That(section.Provider.SelectedValue, Is.EqualTo(AiProvider.Ollama));
    }

    [Test]
    public async Task AiKeepsLocalEndpointModelAndKeyDraftsAcrossProviderChanges()
    {
        var section = new AiSettingsSection(new AiPreferences());
        section.Provider.SelectedValue = AiProvider.UnslothDesktop;
        section.EnabledCheck.IsChecked = true;
        section.Address.Text = "http://localhost:8888";
        ToggleManualModel(section);
        section.Model.Text = "unsloth-model";
        Assert.That(section.Validate(out var invalid, out _), Is.False);
        Assert.That(invalid, Is.SameAs(section.Key));
        section.Key.Password = "unsloth-test-key";
        section.Provider.SelectedValue = AiProvider.Jan;
        Assert.That(section.Address.Text, Is.EqualTo(AiEndpoint.Jan));
        Assert.That(section.Key.Password, Is.Empty);
        ToggleManualModel(section);
        section.Model.Text = "jan-model";
        section.Provider.SelectedValue = AiProvider.UnslothDesktop;

        Assert.That(section.Model.Text, Is.EqualTo("unsloth-model"));
        Assert.That(section.Validate(out _, out _), Is.True);
        await section.LoadModelsAsync((preferences, key, _) =>
        {
            Assert.That(preferences.LocalAddress, Is.EqualTo("http://localhost:8888"));
            Assert.That(key, Is.EqualTo("unsloth-test-key"));
            return Task.FromResult(new[] { "unsloth-model" });
        });
        Assert.That(section.Status.Text, Is.EqualTo(Strings.Format(Strings.AiAvailableModels, 1)));
        Assert.That(section.Read().SelectProvider(AiProvider.Jan).Model, Is.EqualTo("jan-model"));
        Assert.That(section.ReadCredentialChanges().UnslothDesktop, Is.EqualTo("unsloth-test-key"));
    }

    [Test]
    public async Task AiIgnoresModelLoadResultsAfterAddressEditsEvenIfTheAddressReturns()
    {
        var section = new AiSettingsSection(new AiPreferences { LocalAddress = AiEndpoint.Ollama });
        var response = new TaskCompletionSource<string[]>();
        var load = section.LoadModelsAsync((preferences, _, _) =>
        {
            Assert.That(preferences.LocalAddress, Is.EqualTo(AiEndpoint.Ollama));
            return response.Task;
        });
        section.Address.Text = AiEndpoint.LmStudio;
        section.Address.Text = AiEndpoint.Ollama;
        response.SetResult(["old-endpoint-model"]);
        await load;

        Assert.That(section.Status.Text, Is.Empty);
        Assert.That(section.Models.IsEnabled, Is.False);
        Assert.That(section.Read().Model, Is.Empty);

        await section.LoadModelsAsync((_, _, _) => Task.FromResult(new[] { "new-endpoint-model" }));
        Assert.That(section.Status.Text, Is.EqualTo(Strings.Format(Strings.AiAvailableModels, 1)));
        Assert.That(section.Models.SelectedValue, Is.EqualTo("new-endpoint-model"));
        Assert.That(section.Read().Model, Is.EqualTo("new-endpoint-model"));
        section.Address.Text = AiEndpoint.LmStudio;
        Assert.That(section.Status.Text, Is.Empty);
        Assert.That(section.Models.IsEnabled, Is.False);
        Assert.That(section.Models.SelectedValue, Is.EqualTo("new-endpoint-model"));
    }

    [TestCase(AiProvider.OpenAi, "gpt-5.4-mini")]
    [TestCase(AiProvider.Claude, "claude-haiku-5-5")]
    public async Task AiOffersAvailableCloudRecommendationsWithoutChangingTheConfiguredModel(AiProvider provider,
        string recommendation)
    {
        var section = new AiSettingsSection(new AiPreferences { Provider = provider });
        Assert.That(section.Models.IsEnabled, Is.False);
        Assert.That(section.LoadModelsButton.Content, Is.EqualTo(Strings.AiLoadModels));

        await section.LoadModelsAsync((_, _, _) => Task.FromResult(new[] { "other", recommendation }));

        Assert.That(section.LoadModelsButton.Content, Is.EqualTo(Strings.AiRefreshModels));
        Assert.That(section.Read().Model, Is.Empty);
        var choices = section.Models.Items.Cast<ComboBoxItem>().Where(item => item.IsEnabled).ToArray();
        Assert.That(choices[0].Content, Is.EqualTo(Strings.Format(Strings.AiRecommendedModel, recommendation)));
        section.Models.SelectedValue = recommendation;
        Assert.That(section.Read().Model, Is.EqualTo(recommendation));

        await section.LoadModelsAsync((_, _, _) => Task.FromResult(new[] { "other" }));

        Assert.That(section.Models.SelectedValue, Is.EqualTo(recommendation));
        Assert.That(section.Read().Model, Is.EqualTo(recommendation));
        Assert.That(section.ModelStatus.Text, Is.EqualTo(Strings.AiModelMissingFromList));
        section.Models.SelectedValue = "other";
        Assert.That(section.ModelStatus.Text, Is.Empty);
    }

    [Test]
    public async Task AiManualEntryRemainsAvailableAfterEmptyAndFailedLoads()
    {
        var section = new AiSettingsSection(new AiPreferences());
        await section.LoadModelsAsync((_, _, _) => Task.FromResult(Array.Empty<string>()));
        Assert.That(section.Status.Text, Is.EqualTo(Strings.AiNoModelsReturned));
        ToggleManualModel(section);
        Assert.That(section.Models.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(section.Model.Visibility, Is.EqualTo(Visibility.Visible));
        section.Model.Text = "manual-model";

        await section.LoadModelsAsync((_, _, _) => throw new AiException(AiFailure.Authentication));
        Assert.That(section.Status.Text, Is.EqualTo(Strings.AiKeyProblem));
        Assert.That(section.Read().Model, Is.EqualTo("manual-model"));
        ToggleManualModel(section);
        Assert.That(section.Models.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(section.Model.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(section.Models.SelectedValue, Is.EqualTo("manual-model"));
    }

    private static void ToggleManualModel(AiSettingsSection section) =>
        section.ModelModeLink.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));

    [Test]
    public void AiShowsTheRemovalCheckboxOnlyForTheSelectedProvidersSavedKey()
    {
        var section = new AiSettingsSection(new AiPreferences
        {
            Provider = AiProvider.OpenAi, CredentialId = Guid.NewGuid(), ClaudeCredentialId = Guid.NewGuid()
        }, preferences => preferences.Provider == AiProvider.OpenAi);

        Assert.That(section.RemoveKey.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(section.RemoveKey.Margin, Is.EqualTo(section.EnabledCheck.Margin));
        section.RemoveKey.IsChecked = true;
        section.Provider.SelectedValue = AiProvider.Claude;
        Assert.That(section.RemoveKey.Visibility, Is.EqualTo(Visibility.Collapsed));
        section.Key.Password = "unsaved-key";
        Assert.That(section.RemoveKey.Visibility, Is.EqualTo(Visibility.Collapsed));
        section.Provider.SelectedValue = AiProvider.OpenAi;
        Assert.That(section.RemoveKey.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(section.RemoveKey.IsChecked, Is.True);
        Assert.That(section.ReadCredentialChanges().OpenAi, Is.Empty);
    }

    [Test]
    public void AiKeepsTheTwoCloudModelsAndDraftKeysSeparateAcrossProviderChanges()
    {
        var openAiId = Guid.NewGuid();
        var claudeId = Guid.NewGuid();
        var window = Settings(new MonitorPreferences
        {
            Ai = new AiPreferences
            {
                CloudModel = "openai-existing", CredentialId = openAiId,
                ClaudeModel = "claude-existing", ClaudeCredentialId = claudeId
            }
        });
        try
        {
            window.ShowSection(SettingsSection.Ai);
            var section = window.AiSettings;
            section.Provider.SelectedValue = AiProvider.OpenAi;
            Assert.That(section.Read().ActiveCredentialId, Is.EqualTo(openAiId));
            Assert.That(section.KeySetupLink.NavigateUri.AbsoluteUri, Is.EqualTo("https://platform.openai.com/api-keys"));
            section.Key.Password = "openai-draft";
            ToggleManualModel(section);
            section.Model.Text = "openai-updated";
            section.Provider.SelectedValue = AiProvider.Claude;
            Assert.Multiple(() =>
            {
                Assert.That(section.Read().ActiveCredentialId, Is.EqualTo(claudeId));
                Assert.That(section.Model.Text, Is.EqualTo("claude-existing"));
                Assert.That(section.Key.Password, Is.Empty);
                Assert.That(section.KeySetupLink.NavigateUri.AbsoluteUri, Is.EqualTo("https://platform.claude.com/keys/api-keys"));
            });
            ToggleManualModel(section);
            section.Model.Text = "claude-updated";
            section.Key.Password = "claude-draft";
            section.Provider.SelectedValue = AiProvider.Ollama;
            var changes = section.ReadCredentialChanges();
            Assert.Multiple(() =>
            {
                Assert.That(section.Read().CloudModel, Is.EqualTo("openai-updated"));
                Assert.That(section.Read().ClaudeModel, Is.EqualTo("claude-updated"));
                Assert.That(section.Read().ActiveCredentialId, Is.Null);
                Assert.That(changes.OpenAi, Is.EqualTo("openai-draft"));
                Assert.That(changes.Claude, Is.EqualTo("claude-draft"));
                Assert.That(section.KeySetupLink.NavigateUri, Is.Null);
                Assert.That(section.CloudFields.Visibility, Is.EqualTo(Visibility.Collapsed));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void General_PerformanceRecordingStagesToggleAndShowsLiveStatus()
    {
        var status = new PerformanceRecordingStatus(PerformanceRecordingState.Recording, TimeSpan.FromSeconds(12),
            3, null, "C:\\logs");
        var window = new SettingsWindow(new MonitorPreferences(), () => [],
            getPerformanceRecordingStatus: () => status);
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(window.PerformanceRecordingCheckBox.IsChecked, Is.True);
                Assert.That(window.PerformanceRecordingRequested, Is.Null);
                Assert.That(window.PerformanceRecordingStatus.Text, Does.Contain("12"));
                Assert.That(window.PerformanceRecordingStatus.Text, Does.Contain("3"));
            });

            window.PerformanceRecordingCheckBox.IsChecked = false;

            Assert.That(window.PerformanceRecordingRequested, Is.False);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void General_SavedPerformanceRecordingStaysCheckedAfterTheRecordingEnds()
    {
        var status = new PerformanceRecordingStatus(PerformanceRecordingState.Complete, TimeSpan.FromMinutes(30),
            0, PerformanceStopReason.Deadline, null);
        var window = new SettingsWindow(new MonitorPreferences { RecordPerformanceLog = true }, () => [],
            getPerformanceRecordingStatus: () => status);
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(window.PerformanceRecordingCheckBox.IsChecked, Is.True);
                Assert.That(window.PerformanceRecordingRequested, Is.Null);
            });

            window.PerformanceRecordingCheckBox.IsChecked = false;

            Assert.That(window.PerformanceRecordingRequested, Is.False);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task Devices_GpuDefaultsToAutomaticAndKeepsManualIdentityAcrossDiscoveryAndApply()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => [], loadGpuDevices: () =>
        [
            new("device-a", "Example GPU", "boot-a"),
            new("device-b", "Example GPU", "boot-b")
        ]);
        try
        {
            window.GetGpuSample = () => new ResourceSample { GpuName = "Current GPU" };
            await window.LoadGpuDevicesAsync();
            Assert.That(((SettingsWindow.GpuChoice)window.GpuSelector.SelectedItem).Id, Is.Null);
            Assert.That(window.GpuStatus.Text, Does.Contain("Current GPU"));
            var choices = window.GpuSelector.Items.Cast<SettingsWindow.GpuChoice>().ToArray();
            Assert.That(choices[1].Label, Is.Not.EqualTo(choices[2].Label),
                "Identical model names must be distinguishable.");
            window.GpuSelector.SelectedIndex = 2;
            var original = new MonitorPreferences { GpuDeviceId = "device-a" };
            var applied = SettingsWindow.ApplySettings(original, new MonitorPreferences
            {
                GpuDeviceId = ((SettingsWindow.GpuChoice)window.GpuSelector.SelectedItem).Id
            });
            Assert.That(applied.GpuDeviceId, Is.EqualTo("device-b"));
            window.GpuSelector.SelectedIndex = 0;
            Assert.That(((SettingsWindow.GpuChoice)window.GpuSelector.SelectedItem).Id, Is.Null);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task Devices_MissingGpuRemainsSelectedWithRecoveryMessage()
    {
        var window = new SettingsWindow(new MonitorPreferences { GpuDeviceId = "unplugged" }, () => [],
            loadGpuDevices: () => [new("other", "Other GPU", "boot-id")]);
        try
        {
            await window.LoadGpuDevicesAsync();
            Assert.Multiple(() =>
            {
                Assert.That(((SettingsWindow.GpuChoice)window.GpuSelector.SelectedItem).Id, Is.EqualTo("unplugged"));
                Assert.That(window.GpuStatus.Text, Is.EqualTo(Strings.GpuDeviceUnavailableNote));
                Assert.That(window.GpuSelector.Items.Count, Is.EqualTo(3));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ChartReset_IsDeferredUntilSave_AndOrdinarySettingsKeepChartChanges()
    {
        var original = PreferenceStore.Validate(new MonitorPreferences { ChartRangeSeconds = 600 });
        var window = Settings(original);
        try
        {
            window.ResetChartPreferencesButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var customizedFocus = original.SelectChart(ResourceChartType.Focus, 4) with
            {
                VisibleMetrics = 1, ChartRangeSeconds = 600
            };
            var live = customizedFocus.SelectChart(ResourceChartType.Heatmap) with
            {
                VisibleMetrics = 2, ShowGpu = false, ChartRangeSeconds = 1800, ChartResourcesCollapsed = false
            };
            var normal = SettingsWindow.ApplySettings(live, original);
            var reset = SettingsWindow.ApplySettings(live, original, window.ResetChartPreferencesRequested);
            Assert.Multiple(() =>
            {
                Assert.That(original.ChartRangeSeconds, Is.EqualTo(600),
                    "Requesting reset cannot change live preferences.");
                Assert.That(window.ResetChartPreferencesRequested, Is.True);
                Assert.That(window.ResetChartPreferencesButton.IsEnabled, Is.False);
                Assert.That(normal.ResourceChartType, Is.EqualTo(ResourceChartType.Heatmap));
                Assert.That(normal.VisibleMetrics, Is.EqualTo(2));
                Assert.That(normal.ChartRangeSeconds, Is.EqualTo(1800));
                Assert.That(normal.ChartResourcesCollapsed, Is.False);
                Assert.That(normal.SelectChart(ResourceChartType.Focus, 4).SeriesMask, Is.EqualTo(17));
                Assert.That(reset.ResourceChartType, Is.EqualTo(ResourceChartType.Overlay));
                Assert.That(reset.ChartConfigurations.All(chart => chart.VisibleMetrics == 63 &&
                                                                   chart.RangeSeconds == 120 &&
                                                                   chart.ControlsCollapsed), Is.True);
                Assert.That(reset.FocusChartConfigurations.Select(chart =>
                        (chart.FocusMetric, chart.VisibleMetrics, chart.RangeSeconds)),
                    Is.EqualTo(Enumerable.Range(0, 6).Select(metric => (metric, 0, 120))));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Sections_OpenOnGeneralAndFollowTheSidebar()
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            var opened = window.Section;
            var expected = new List<SettingsSection>
            {
                SettingsSection.General, SettingsSection.Appearance, SettingsSection.Devices,
                SettingsSection.Monitoring, SettingsSection.HardwareSensors, SettingsSection.ProcessTraffic,
                SettingsSection.BackgroundCollection, SettingsSection.AutomaticCaptures, SettingsSection.Ai
            };
            if (UpdatePolicy.GitHubUpdatesEnabled) expected.Add(SettingsSection.Updates);
            var shown = Enumerable.Range(0, window.Navigation.Items.Count).Select(index =>
            {
                window.Navigation.SelectedIndex = index;
                return window.Section;
            }).ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(opened, Is.EqualTo(SettingsSection.General));
                Assert.That(shown, Is.EqualTo(expected));
                Assert.That(window.Height, Is.LessThanOrEqualTo(SettingsWindow.DesignedHeight));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Sections_SeparateAppearanceHistoryAndMonitoringControls()
    {
        var window = Settings(new MonitorPreferences
        {
            Theme = "Porcelain", ChartPalette = "Ocean", GaugeStyle = GaugeStyle.Needle,
            StartupView = StartupViewMode.Compact
        });
        try
        {
            var general = Descendants(window).ToArray();
            window.ShowSection(SettingsSection.Appearance);
            var appearanceTab = (TabItem)window.AppearanceTabs.Items[0];
            var appearance = Descendants(appearanceTab).ToArray();
            var gauges = Descendants((TabItem)window.AppearanceTabs.Items[1]).ToArray();
            var palette = Descendants((TabItem)window.AppearanceTabs.Items[2]).ToArray();
            window.ShowSection(SettingsSection.Monitoring);
            window.GaugePeakWindowSelector.SelectedIndex = 2;
            var pendingPeakWindow = window.GaugePeakWindowSelector.SelectedItem;
            var monitoring = Descendants(window).ToArray();
            window.ShowSection(SettingsSection.Devices);
            var devices = Descendants(window).ToArray();
            window.ShowSection(SettingsSection.HardwareSensors);
            var sensors = Descendants(window).ToArray();
            window.ShowSection(SettingsSection.ProcessTraffic);
            var network = Descendants(window).ToArray();
            window.ShowSection(SettingsSection.Monitoring);
            var sensorControls = sensors.OfType<ContentPresenter>().Select(presenter => presenter.Content).ToArray();
            var trafficControls = network.OfType<ContentPresenter>().Select(presenter => presenter.Content).ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(general, Does.Contain(window.LanguageSelector));
                Assert.That(general, Does.Contain(window.StartupViewSelector));
                Assert.That(window.StartupViewSelector.SelectedValue, Is.EqualTo(StartupViewMode.Compact));
                Assert.That(window.StartupViewSelector.Items.Count, Is.EqualTo(3));
                Assert.That(general, Does.Not.Contain(window.ThemeSelector));
                Assert.That(general, Does.Not.Contain(window.PaletteSelector));
                Assert.That(general, Does.Not.Contain(window.GaugeSelector));
                Assert.That(general, Does.Not.Contain(window.GaugePeakWindowSelector));
                Assert.That(appearance, Does.Not.Contain(window.LanguageSelector));
                Assert.That(appearance, Does.Not.Contain(window.StartupViewSelector));
                Assert.That(appearance, Does.Contain(window.ThemeSelector));
                Assert.That(appearance, Does.Contain(window.PaletteSelector));
                Assert.That(Grid.GetRow(window.PaletteSelector),
                    Is.EqualTo(Grid.GetRow(AutomationProperties.GetLabeledBy(window.PaletteSelector))));
                Assert.That(appearance, Does.Contain(window.PaletteFocusPreview));
                Assert.That(appearance, Does.Not.Contain(window.PaletteLibrary));
                Assert.That(palette, Does.Not.Contain(window.PaletteSelector));
                Assert.That(palette, Does.Not.Contain(window.PaletteFocusPreview));
                Assert.That(palette, Does.Contain(window.PaletteLibrary));
                Assert.That(palette, Does.Not.Contain(window.ThemeSelector));
                Assert.That(appearance, Does.Not.Contain(window.GaugeSelector));
                Assert.That(appearance, Does.Not.Contain(window.GaugePeakWindowSelector));
                Assert.That(gauges, Does.Contain(window.GaugeSelector));
                Assert.That(gauges, Does.Contain(window.GaugePeakWindowSelector));
                Assert.That(gauges, Does.Not.Contain(window.TemperatureUnitSelector));
                Assert.That(gauges, Does.Not.Contain(window.PaletteSelector));
                Assert.That(appearance, Does.Contain(window.TemperatureUnitSelector));
                Assert.That(((StackPanel)appearanceTab.Content).Children.Cast<UIElement>().Last(),
                    Is.SameAs(window.ResetChartPreferencesButton));
                Assert.That(monitoring, Does.Not.Contain(window.GaugePeakWindowSelector));
                Assert.That(monitoring, Does.Not.Contain(window.TemperatureUnitSelector));
                Assert.That(monitoring, Does.Not.Contain(window.ResetChartPreferencesButton));
                Assert.That(monitoring.OfType<TextBlock>()
                        .Where(text => AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level2)
                        .Select(text => text.Text),
                    Is.EqualTo(new[] { Strings.SettingsRecentHistory, Strings.FlightRecorderLongerTrends }));
                Assert.That(monitoring, Does.Not.Contain(window.PrimaryDriveSelector));
                Assert.That(devices, Does.Contain(window.PrimaryDriveSelector));
                Assert.That(devices, Does.Contain(window.SecondaryDriveSelector));
                Assert.That(devices, Does.Contain(window.NetworkInterfaceSelector));
                Assert.That(devices, Does.Contain(window.GpuSelector));
                Assert.That(monitoring, Does.Not.Contain(window.SecondaryDriveSelector));
                Assert.That(monitoring, Does.Not.Contain(window.NetworkInterfaceSelector));
                Assert.That(monitoring.OfType<ServicesSettings>(), Is.Empty);
                Assert.That(network, Does.Not.Contain(window.NetworkInterfaceSelector));
                Assert.That(network.OfType<ServicesSettings>(), Is.Not.Empty);
                Assert.That(sensorControls, Does.Contain(window.CpuTemperatureMonitoringCheckBox));
                Assert.That(sensorControls, Does.Not.Contain(window.ProcessNetworkMonitoringCheckBox));
                Assert.That(trafficControls, Does.Contain(window.ProcessNetworkMonitoringCheckBox));
                Assert.That(trafficControls, Does.Not.Contain(window.CpuTemperatureMonitoringCheckBox));
                Assert.That(network, Does.Not.Contain(window.GaugePeakWindowSelector));
                Assert.That(network, Does.Not.Contain(window.PrimaryDriveSelector));
                Assert.That(network, Does.Not.Contain(window.SecondaryDriveSelector));
                Assert.That(window.GaugePeakWindowSelector.SelectedItem, Is.EqualTo(pendingPeakWindow),
                    "Switching pages preserves pending settings.");
                Assert.That(window.ProcessNetworkMonitoringCheckBox.Content,
                    Is.EqualTo(Strings.NetworkProcessMonitoringEnabled));
                Assert.That(AutomationProperties.GetLiveSetting(window.ProcessNetworkMonitoringStatus),
                    Is.EqualTo(AutomationLiveSetting.Polite));
                Assert.That(window.ThemeSelector.SelectedValue, Is.EqualTo("Porcelain"));
                Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Ocean"));
                Assert.That(window.GaugeSelector.SelectedValue, Is.EqualTo(GaugeStyle.Needle));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ServiceSidebarIndicatorsReflectActualStateIndependentlyOfPendingEdits()
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            window.ShowSection(SettingsSection.HardwareSensors);
            var sensors = (ListBoxItem)window.Navigation.SelectedItem;
            window.ShowSection(SettingsSection.ProcessTraffic);
            var traffic = (ListBoxItem)window.Navigation.SelectedItem;
            AssertStatus(sensors, Strings.ServicesHardwareHeading,
                SensorSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);
            AssertStatus(traffic, Strings.SettingsProcessTraffic,
                NetworkSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);

            window.CpuTemperatureMonitoringCheckBox.IsChecked = true;
            window.ProcessNetworkMonitoringCheckBox.IsChecked = true;
            AssertStatus(sensors, Strings.ServicesHardwareHeading,
                SensorSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);
            AssertStatus(traffic, Strings.SettingsProcessTraffic,
                NetworkSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);

            window.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.Active);
            AssertStatus(sensors, Strings.ServicesHardwareHeading,
                SensorSetupBroker.Supported ? Strings.SettingsOn : Strings.Unavailable);
            AssertStatus(traffic, Strings.SettingsProcessTraffic,
                NetworkSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);

            window.RefreshNetworkMonitoringState(NetworkMonitoringState.WarmingUp);
            window.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.RestartRequired);
            AssertStatus(sensors, Strings.ServicesHardwareHeading, Strings.Unavailable);
            AssertStatus(traffic, Strings.SettingsProcessTraffic,
                NetworkSetupBroker.Supported ? Strings.SettingsOn : Strings.Unavailable);

            window.RefreshNetworkMonitoringState(NetworkMonitoringState.Disabled);
            AssertStatus(traffic, Strings.SettingsProcessTraffic,
                NetworkSetupBroker.Supported ? Strings.SettingsOff : Strings.Unavailable);
        }
        finally
        {
            window.Close();
        }

        static void AssertStatus(ListBoxItem item, string label, string status)
        {
            Assert.That(((DockPanel)item.Content).Children.OfType<TextBlock>().First().Text, Is.EqualTo(status));
            Assert.That(AutomationProperties.GetName(item), Is.EqualTo($"{label}, {status}"));
        }
    }

    [TestCase(780)]
    [TestCase(640)]
    public void Dropdowns_StayWithinHalfOfTheirField(int width)
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            var content = (FrameworkElement)window.Content;
            foreach (var section in new[]
                     {
                         SettingsSection.General, SettingsSection.Appearance, SettingsSection.Monitoring,
                         SettingsSection.Devices
                     })
            {
                window.ShowSection(section);
                content.Measure(new Size(width, 640));
                content.Arrange(new Rect(0, 0, width, 640));
                var selectors = Descendants(window).OfType<ComboBox>().ToArray();
                Assert.That(selectors, Is.Not.Empty, section.ToString());
                foreach (var selector in selectors)
                {
                    var field = (Grid)LogicalTreeHelper.GetParent(selector);
                    if (selector == window.GpuSelector || selector == window.NetworkInterfaceSelector)
                    {
                        Assert.That(selector.ActualWidth, Is.EqualTo(field.ActualWidth).Within(0.5),
                            "Device names use the full field width.");
                        continue;
                    }

                    Assert.That(selector.ActualWidth, Is.LessThanOrEqualTo(field.ActualWidth / 2 + 0.5),
                        section.ToString());
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ThemeSelector_ListsBuiltInModesBeforeAlphabeticalLocalizedFinishes()
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            var choices = window.ThemeSelector.Items.Cast<object>().Select(choice =>
            {
                var type = choice.GetType();
                return (Name: (string)type.GetProperty("Name")!.GetValue(choice)!,
                    Label: (string)type.GetProperty("Label")!.GetValue(choice)!);
            }).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(choices.Take(3).Select(choice => choice.Name),
                    Is.EqualTo(new[] { "System", "Light", "Dark" }));
                Assert.That(choices.Skip(3).Select(choice => choice.Name),
                    Is.EquivalentTo(ThemeFinishes.Names));
                Assert.That(choices.Skip(3).Select(choice => choice.Label),
                    Is.EqualTo(choices.Skip(3).Select(choice => choice.Label)
                        .OrderBy(label => label, StringComparer.CurrentCultureIgnoreCase)));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void GaugeSelector_OpensOnTheSavedStyleAndPreviewsEachChoice()
    {
        var window = Settings(new MonitorPreferences { GaugeStyle = GaugeStyle.SegmentedArc });
        try
        {
            var opened = (window.GaugeSelector.SelectedValue, window.GaugePreview.GaugeStyle);
            var choices = window.GaugeSelector.Items.Count;
            window.GaugeSelector.SelectedValue = GaugeStyle.None;

            Assert.Multiple(() =>
            {
                Assert.That(opened, Is.EqualTo(((object)GaugeStyle.SegmentedArc, GaugeStyle.SegmentedArc)));
                Assert.That(window.GaugeSelector.Items[0].ToString(), Is.EqualTo(Strings.GaugeBowl),
                    "The default comes first.");
                Assert.That(choices, Is.EqualTo(Enum.GetValues<GaugeStyle>().Length));
                Assert.That(window.GaugePreview.GaugeStyle, Is.EqualTo(GaugeStyle.None));
                Assert.That(window.GaugePreview.IsHitTestVisible, Is.False);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void AppearancePreview_UsesDraftChoicesOnBothTabs()
    {
        var window = Settings(new MonitorPreferences
            { Theme = "Porcelain", ChartPalette = "Ocean", GaugeStyle = GaugeStyle.Needle });
        try
        {
            var preview = window.CombinedPreview;
            window.ShowSection(SettingsSection.Appearance);
            Assert.That(preview.ChartPreview.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(preview.GaugeGrid.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(preview.ChartRow.Height.Value, Is.EqualTo(300));
            var appMemoryBrush = Application.Current?.Resources["MemoryAccent"];
            Assert.That(preview.GaugePreview.GaugeStyle, Is.EqualTo(GaugeStyle.Needle));
            Assert.That(preview.ChartPreview.ShowGrid, Is.True);
            Assert.That(preview.MetricPreviews.Select(readout => readout.Label), Is.EqualTo(new[]
            {
                Strings.CPU, Strings.Memory, Strings.Format(Strings.DiskLabel, "C:"), Strings.Network,
                Strings.GPU, Strings.Format(Strings.DiskLabel, "D:")
            }));
            if (!SystemParameters.HighContrast)
            {
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("PlotSurface")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString("#FFFEFA")));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("MemoryAccent")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString("#6745A5")));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("MemoryChartAccent")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString(
                        ChartPalettes.ChartColorsForTheme("Ocean", true, ThemeFinishes.For("Porcelain"))[1])));
            }

            window.ThemeSelector.SelectedValue = "Gunmetal";
            window.PaletteSelector.SelectedValue = "Classic";
            window.AppearanceTabs.SelectedIndex = 1;
            window.GaugeSelector.SelectedValue = GaugeStyle.BottomBar;
            Assert.That(preview.ChartPreview.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(preview.GaugeGrid.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(preview.GaugePreview.GaugeStyle, Is.EqualTo(GaugeStyle.BottomBar));
            window.AppearanceTabs.SelectedIndex = 0;

            Assert.Multiple(() =>
            {
                Assert.That(preview.GaugePreview.GaugeStyle, Is.EqualTo(GaugeStyle.BottomBar));
                Assert.That(preview.ChartPreview.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(preview.GaugeGrid.Visibility, Is.EqualTo(Visibility.Collapsed));
                if (Application.Current is not null)
                    Assert.That(Application.Current.Resources["MemoryAccent"], Is.SameAs(appMemoryBrush),
                        "The unsaved preview must not recolor the main window.");
                if (!SystemParameters.HighContrast)
                {
                    Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("PlotSurface")!).Color,
                        Is.EqualTo((Color)ColorConverter.ConvertFromString("#151D26")));
                    Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("MemoryAccent")!).Color,
                        Is.EqualTo((Color)ColorConverter.ConvertFromString(
                            ChartPalettes.ColorsForTheme("Classic", false, ThemeFinishes.For("Gunmetal"))[1])));
                }
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void CustomPaletteDialogKeepsLastValidColorAndUpdatesThePendingChartPreview()
    {
        var window = Settings(new MonitorPreferences { Theme = "Dark", ChartPalette = "Ocean" });
        window.Resources["Surface"] = Brushes.Black;
        window.Resources["Text"] = Brushes.White;
        try
        {
            window.Show();
            window.ShowCustomPaletteSettings();
            var dialog = window.CreatePaletteDialog(null);
            dialog.Resources["Surface"] = Brushes.Black;
            dialog.Resources["Text"] = Brushes.White;
            dialog.NameField.Text = "Midnight";
            dialog.Show();
            var editor = dialog.Editor;
            var field = editor.ColorField(6)!;
            var original = ChartPalettes.Copy("Ocean", false);
            Assert.That(editor.Palette, Is.EqualTo(original));
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Ocean"));
            Assert.That(window.PaletteSelector.Items.Cast<PaletteChoice>().Select(choice => choice.Name),
                Does.Not.Contain("Custom"));

            field.SetCurrentValue(TextBox.TextProperty, "#12");
            Assert.That(dialog.TryAccept(), Is.False);
            Assert.That(dialog.Result, Is.Null);
            Assert.That(window.PaletteLibrary.Entries, Is.Empty);
            Assert.That(editor.Palette, Is.EqualTo(original));
            Assert.That(AutomationProperties.GetHelpText(field), Is.EqualTo(Strings.PaletteHexError));

            var firstDisk = editor.ColorField(2)!;
            var secondDisk = editor.ColorField(3)!;
            Assert.That((AutomationProperties.GetLabeledBy(firstDisk) as TextBlock)?.Text,
                Is.EqualTo(Strings.Format(Strings.PaletteDiskNumber, 1)));
            Assert.That((AutomationProperties.GetLabeledBy(secondDisk) as TextBlock)?.Text,
                Is.EqualTo(Strings.Format(Strings.PaletteDiskNumber, 2)));
            secondDisk.SetCurrentValue(TextBox.TextProperty, "#7853AB");
            field.SetCurrentValue(TextBox.TextProperty, "#123abc");
            var edited = original with { SecondDisk = "#7853AB", Temperature = "#123ABC" };
            Assert.That(editor.Palette, Is.EqualTo(edited));
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Ocean"));
            Assert.That(dialog.TryAccept(), Is.True);
            var palette = dialog.Result!;
            dialog.Close();
            window.ApplyPaletteEdit(palette);
            var cancelled = window.CreatePaletteDialog(palette);
            cancelled.Resources["Surface"] = Brushes.Black;
            cancelled.Resources["Text"] = Brushes.White;
            cancelled.NameField.Text = "Discarded";
            cancelled.Show();
            cancelled.Close();
            Assert.That(window.PaletteLibrary.Entries.Single().Entry.Name, Is.EqualTo("Midnight"));

            window.AppearanceTabs.SelectedIndex = 0;
            window.PaletteSelector.SelectedValue = palette.Selection;
            window.PaletteFocusPreview.IsChecked = true;
            Assert.That(window.CombinedPreview.ChartPreview.ChartType, Is.EqualTo(ResourceChartType.Focus));
            Assert.That(window.CombinedPreview.ChartPreview.TemperatureAxis, Is.Not.EqualTo((0, 150)));
            window.ThemeSelector.SelectedValue = "Porcelain";
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo(palette.Selection));
            if (!SystemParameters.HighContrast)
            {
                var brush = (SolidColorBrush)window.CombinedPreview.Resources["TemperatureOverlayAccent"];
                var expected = ChartPalettes.TemperatureOverlayColor("Custom", true, ThemeFinishes.For("Porcelain"),
                    edited);
                Assert.That(brush.Color, Is.EqualTo((Color)ColorConverter.ConvertFromString(expected)));
            }

            window.PaletteSelector.SelectedValue = "Classic";
            Assert.That(window.PaletteFocusPreview.IsChecked, Is.True);
            Assert.That(window.CombinedPreview.ChartPreview.ChartType, Is.EqualTo(ResourceChartType.Focus));
            Assert.That(window.CombinedPreview.ChartPreview.TemperatureAxis, Is.Not.EqualTo((0, 150)));
            window.PaletteFocusPreview.IsChecked = false;
            Assert.That(window.CombinedPreview.ChartPreview.ChartType, Is.EqualTo(ResourceChartType.Overlay));
            var saved = SettingsWindow.ApplySettings(new MonitorPreferences(), new MonitorPreferences
            {
                ChartPalette = "Classic", CustomPalettes = [palette]
            }, true);
            Assert.That(saved.ChartPalette, Is.EqualTo("Classic"));
            Assert.That(saved.CustomPalettes!.Single().Colors, Is.EqualTo(edited));
            Assert.That(window.Result, Is.Null);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ChoosingTheme_FollowsItsPaletteUntilTheUserPicksAnother()
    {
        var window = Settings(new MonitorPreferences { Theme = "Dark", ChartPalette = "Classic" });
        try
        {
            foreach (var (theme, palette) in new[]
                     {
                         ("Candy", "Candy"), ("Copper", "Copper"), ("Crystal", "Cool Tech"),
                         ("EvergreenInstrument", "Warm Earth Tones"), ("FrostedPorcelain", "High-Contrast & Inclusive"),
                         ("Gunmetal", "Gunmetal"), ("MidnightInk", "Neon"), ("Porcelain", "Warm Earth Tones"),
                         ("Prism", "Arcade"), ("SmokedSapphire", "Tropical"), ("Slate", "Ocean"),
                         ("Wildberry", "Wildberry"), ("Light", "Classic")
                     })
            {
                window.ThemeSelector.SelectedValue = theme;
                Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo(palette), theme);
            }

            window.PaletteSelector.SelectedValue = "Signal";
            window.ThemeSelector.SelectedValue = "Candy";
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Signal"),
                "A palette the user picked survives a theme change.");
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void OpeningSettings_KeepsAChosenPaletteThroughThemeChanges()
    {
        var window = Settings(new MonitorPreferences { Theme = "Candy", ChartPalette = "Colorblind" });
        try
        {
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Colorblind"));
            window.ThemeSelector.SelectedValue = "Slate";
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Colorblind"));
        }
        finally
        {
            window.Close();
        }

        window = Settings(new MonitorPreferences { Theme = "Candy", ChartPalette = "Candy" });
        try
        {
            window.ThemeSelector.SelectedValue = "Slate";
            Assert.That(window.PaletteSelector.SelectedValue, Is.EqualTo("Ocean"),
                "A saved theme pair still follows the next theme.");
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase("Porcelain", "#FFFEFA", "#365F85")]
    [TestCase("MidnightInk", "#0D1724", "#477DAE")]
    [TestCase("EvergreenInstrument", "#111E1B", "#87B782")]
    [TestCase("FrostedPorcelain", "#FFFFFF", "#38698E")]
    [TestCase("SmokedSapphire", "#0B1930", "#5C9BE0")]
    [TestCase("Crystal", "#121B27", "#A5D0F2")]
    [TestCase("Slate", "#111A23", "#B6CAD7")]
    [TestCase("Prism", "#101624", "#8DCAFF")]
    [TestCase("Candy", "#FFFCF9", "#BF155D")]
    [TestCase("Wildberry", "#1D1424", "#E36B9D")]
    public void NewThemePreview_UsesFlatSurfaceAndIndependentUiAccent(string theme, string plot, string accent)
    {
        var window = Settings(new MonitorPreferences { Theme = theme, ChartPalette = "Ocean" });
        try
        {
            var preview = window.CombinedPreview;
            Assert.That(window.ThemeSelector.SelectedValue, Is.EqualTo(theme));
            if (SystemParameters.HighContrast) return;
            Assert.Multiple(() =>
            {
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("PlotSurface")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString(plot)));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("Accent")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString(accent)));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("MemoryAccent")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString(
                        theme is "Porcelain" or "FrostedPorcelain" or "Candy"
                            ? "#6745A5"
                            : "#B0A0FF")));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase("FrostedPorcelain", 226)]
    [TestCase("SmokedSapphire", 228)]
    [TestCase("Crystal", 240)]
    [TestCase("Slate", 210)]
    [TestCase("Prism", 238)]
    public void TranslucentThemePreview_KeepsThePlotOpaque(string theme, byte panelOpacity)
    {
        var window = Settings(new MonitorPreferences { Theme = theme });
        try
        {
            if (SystemParameters.HighContrast) return;
            var preview = window.CombinedPreview;
            Assert.Multiple(() =>
            {
                Assert.That(((SolidColorBrush)preview.TryFindResource("PanelSurface")!).Color.A,
                    Is.EqualTo(panelOpacity));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("PlotSurface")!).Color.A,
                    Is.EqualTo(byte.MaxValue));
                Assert.That(((SolidColorBrush)preview.ChartPreview.TryFindResource("MemoryAccent")!).Color,
                    Is.EqualTo((Color)ColorConverter.ConvertFromString(
                        ChartPalettes.ColorsForTheme("Classic", ThemeFinishes.For(theme).Light,
                            ThemeFinishes.For(theme))[1])));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase("Crystal")]
    [TestCase("Slate")]
    [TestCase("Prism")]
    public void GaugesPreview_UsesPageBackgroundAndRestoresChartSurfaceWhenSwitchingTabs(string theme)
    {
        var window = Settings(new MonitorPreferences { Theme = theme });
        try
        {
            var preview = window.CombinedPreview;
            Assert.That(preview.PreviewSurface.Background, Is.SameAs(preview.Resources["PanelSurface"]));

            window.AppearanceTabs.SelectedIndex = 1;
            Assert.That(preview.PreviewSurface.Background, Is.Null);
            Assert.That(preview.GaugeGrid.Background, Is.Null);

            window.AppearanceTabs.SelectedIndex = 0;
            Assert.That(preview.PreviewSurface.Background, Is.SameAs(preview.Resources["PanelSurface"]));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void BuiltInCaptureTriggers_UsePageBackground()
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            var frame = (Border)window.AutoCapture.BuiltInHost.Content;
            Assert.That(frame.Background, Is.Null);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void CaptureEnableCheckBox_FollowsIntroAndControlsSavedPreference()
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            var section = window.AutoCapture;
            var page = (StackPanel)section.Content;
            var off = section.Read(out _, out _)!.Enabled;
            section.EnabledCheckBox.IsChecked = true;
            var on = section.Read(out _, out _)!.Enabled;

            Assert.Multiple(() =>
            {
                Assert.That(((TextBlock)page.Children[0]).Text, Is.EqualTo(Strings.CaptureSettingsIntro));
                Assert.That(page.Children[1], Is.SameAs(section.EnabledCheckBox));
                Assert.That(page.Children[2], Is.SameAs(section.CaptureTabs));
                Assert.That(section.EnabledCheckBox.Content, Is.EqualTo(Strings.AutoCaptureEnable));
                Assert.That(off, Is.False);
                Assert.That(on, Is.True);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(0.1)]
    [TestCase(50)]
    [TestCase(100_000)]
    public void NetworkCaptureThreshold_DisplaysBytesAndPreservesStoredMegabits(double stored)
    {
        var preferences = new MonitorPreferences();
        var window = Settings(preferences with
        {
            AutoCapture = preferences.AutoCapture with
            {
                Rules = CaptureRuleSetting.Defaults.Select(rule => rule.Metric == CaptureMetric.Network
                    ? rule with { Threshold = stored }
                    : rule).ToArray()
            }
        });
        try
        {
            var box = Descendants(window.AutoCapture).OfType<TextBox>().Single(control =>
                AutomationProperties.GetName(control) ==
                Strings.Format(Strings.AutoCaptureThresholdFor, Strings.Network));
            Assert.That(double.Parse(box.Text, CultureInfo.CurrentCulture), Is.EqualTo(stored / 8));
            Assert.That(
                window.AutoCapture.Read(out _, out _)!.Rules.Single(rule => rule.Metric == CaptureMetric.Network)
                    .Threshold,
                Is.EqualTo(stored));
            box.Text = 1d.ToString(CultureInfo.CurrentCulture);
            Assert.That(
                window.AutoCapture.Read(out _, out _)!.Rules.Single(rule => rule.Metric == CaptureMetric.Network)
                    .Threshold,
                Is.EqualTo(8));
            box.Text = 12501d.ToString(CultureInfo.CurrentCulture);
            Assert.That(window.AutoCapture.Read(out _, out _), Is.Null);
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase("250")]
    [TestCase("NaN")]
    public void CaptureRead_NamesTheFieldToFix(string threshold)
    {
        var window = Settings(new MonitorPreferences());
        try
        {
            window.ShowSection(SettingsSection.AutomaticCaptures);
            var box = Descendants(window.AutoCapture).OfType<TextBox>().First(b => b.Text == "90");
            // NaN fails every range comparison, so only an explicit finiteness check rejects it.
            box.Text = threshold == "NaN" ? CultureInfo.CurrentCulture.NumberFormat.NaNSymbol : threshold;

            var result = window.AutoCapture.Read(out var error, out var invalid);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Null);
                Assert.That(error, Is.Not.Null);
                Assert.That(invalid, Is.SameAs(box));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void SecondDiskRule_IsUnavailableWithoutASecondDrive()
    {
        var window = Settings(new MonitorPreferences { PrimaryDrive = "C:", SecondaryDrive = null });
        try
        {
            var rows = Descendants(window.AutoCapture).OfType<CheckBox>()
                .Where(box => box.Content is StackPanel).ToArray();
            var second =
                rows[CaptureRuleSetting.Defaults.ToList().FindIndex(r => r.Metric == CaptureMetric.SecondaryDisk)];
            var disabled = second.IsEnabled;
            window.SecondaryDriveSelector.ItemsSource = new[] { new SettingsWindow.DriveChoice("D:", "D:") };
            window.SecondaryDriveSelector.SelectedIndex = 0;

            Assert.Multiple(() =>
            {
                Assert.That(disabled, Is.False);
                Assert.That(second.IsEnabled, Is.True, "Choosing a second drive enables its rule.");
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task NetworkInterfaceSelector_ShowsAutomaticAndKeepsAnUnavailableManualChoice()
    {
        var window = new SettingsWindow(new MonitorPreferences { NetworkInterfaceId = "missing" }, () => [],
            loadNetworkInterfaces: () =>
            [
                new SettingsWindow.NetworkChoice("ethernet", "Ethernet"),
                new SettingsWindow.NetworkChoice("wifi", $"Wi-Fi — {Strings.Unavailable}")
            ], currentNetworkName: "Ethernet");
        try
        {
            window.ShowSection(SettingsSection.Devices);
            Assert.That(Descendants(window), Does.Contain(window.NetworkInterfaceSelector));
            await window.LoadNetworkInterfacesAsync();
            Assert.Multiple(() =>
            {
                Assert.That(window.NetworkInterfaceSelector.Items.Count, Is.EqualTo(4));
                Assert.That(((SettingsWindow.NetworkChoice)window.NetworkInterfaceSelector.Items[0]).Label,
                    Is.EqualTo(Strings.NetworkAutomatic));
                Assert.That(((SettingsWindow.NetworkChoice)window.NetworkInterfaceSelector.SelectedItem).Id,
                    Is.EqualTo("missing"));
            });

            window.NetworkInterfaceSelector.SelectedIndex = 0;
            Assert.That(((SettingsWindow.NetworkChoice)window.NetworkInterfaceSelector.SelectedItem).Id, Is.Null);
            Assert.That(window.NetworkInterfaceSelector.ToolTip, Is.EqualTo(Strings.NetworkAutomatic));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void NetworkInterfaceSelector_AutomaticShowsTheCurrentlyMeasuredAdapter()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => [], currentNetworkName: "Ethernet");
        try
        {
            Assert.That(((SettingsWindow.NetworkChoice)window.NetworkInterfaceSelector.SelectedItem).Label,
                Is.EqualTo(Strings.Format(Strings.NetworkAutomaticCurrent, "Ethernet")));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task ProcessNetworkMonitoring_EnableFailureDoesNotAcceptOrPersistThePreference()
    {
        var calls = 0;
        var window = new SettingsWindow(new MonitorPreferences(), () => [],
            changeNetworkMonitoring: (enabled, _) =>
            {
                calls++;
                return Task.FromResult(new NetworkMonitoringChangeResult(false,
                    NetworkMonitoringState.SetupUnavailable));
            });
        try
        {
            window.ProcessNetworkMonitoringCheckBox.IsChecked = true;

            await window.SaveAsync();

            Assert.That(window.Section, Is.EqualTo(SettingsSection.ProcessTraffic));
            if (!NetworkSetupBroker.Supported)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(calls, Is.Zero);
                    Assert.That(window.Result, Is.Null);
                    Assert.That(window.ProcessNetworkMonitoringCheckBox.IsEnabled, Is.False);
                    Assert.That(window.ProcessNetworkMonitoringStatus.Text,
                        Is.EqualTo(Strings.NetworkProcessMonitoringStoreUnavailable));
                });
                return;
            }

            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(window.Result, Is.Null);
                Assert.That(window.ProcessNetworkMonitoringCheckBox.IsChecked, Is.False);
                Assert.That(window.ProcessNetworkMonitoringStatus.Text,
                    Is.EqualTo(Strings.NetworkProcessMonitoringSetupUnavailable));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ProcessNetworkMonitoring_TogglingThenCancellingDoesNotInvokeSetup()
    {
        var calls = 0;
        var window = new SettingsWindow(new MonitorPreferences(), () => [],
            changeNetworkMonitoring: (_, _) =>
            {
                calls++;
                return Task.FromResult(new NetworkMonitoringChangeResult(true, NetworkMonitoringState.Active));
            });
        try
        {
            window.ProcessNetworkMonitoringCheckBox.IsChecked = true;
            window.Close();

            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.Zero);
                Assert.That(window.Result, Is.Null);
            });
        }
        finally
        {
            if (window.IsLoaded) window.Close();
        }
    }

    [Test]
    public void ProcessNetworkMonitoring_EnabledPreferenceShowsSuppliedActiveState()
    {
        var window = new SettingsWindow(new MonitorPreferences { ProcessNetworkMonitoringEnabled = true }, () => [],
            networkMonitoringState: NetworkMonitoringState.Active);
        try
        {
            var expectedState = NetworkSetupBroker.Supported
                ? Strings.NetworkProcessMonitoringActive
                : Strings.NetworkProcessMonitoringStoreUnavailable;
            Assert.Multiple(() =>
            {
                Assert.That(window.ProcessNetworkMonitoringCheckBox.IsChecked, Is.True);
                Assert.That(window.ProcessNetworkMonitoringStatus.Text,
                    Is.EqualTo(expectedState));
                Assert.That(window.RepairNetworkMonitoringButton.Visibility, Is.EqualTo(Visibility.Collapsed));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ProcessNetworkMonitoring_UpdateRequiredShowsRepairOnlyWhenSupported()
    {
        var window = new SettingsWindow(new MonitorPreferences { ProcessNetworkMonitoringEnabled = true }, () => []);
        try
        {
            window.RefreshNetworkMonitoringState(NetworkMonitoringState.UpdateRequired);
            var supported = NetworkSetupBroker.Supported;
            Assert.Multiple(() =>
            {
                Assert.That(window.ProcessNetworkMonitoringStatus.Text,
                    Is.EqualTo(supported
                        ? Strings.NetworkProcessMonitoringUpdateRequired
                        : Strings.NetworkProcessMonitoringStoreUnavailable));
                Assert.That(window.RepairNetworkMonitoringButton.Visibility,
                    Is.EqualTo(supported ? Visibility.Visible : Visibility.Collapsed));
            });
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task ProcessNetworkMonitoring_BusySaveDisablesAndRestoresNavigation()
    {
        var change = new TaskCompletionSource<NetworkMonitoringChangeResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new SettingsWindow(new MonitorPreferences(), () => [],
            changeNetworkMonitoring: (_, _) => change.Task);
        try
        {
            if (!NetworkSetupBroker.Supported)
            {
                Assert.That(window.Navigation.IsEnabled, Is.True);
                Assert.That(window.ProcessNetworkMonitoringCheckBox.IsEnabled, Is.False);
                return;
            }

            window.ProcessNetworkMonitoringCheckBox.IsChecked = true;
            var saving = window.SaveAsync();
            await Task.Yield();

            Assert.Multiple(() => { Assert.That(window.Navigation.IsEnabled, Is.False); });

            change.SetResult(new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Failed));
            await saving;

            Assert.That(window.Navigation.IsEnabled, Is.True);
        }
        finally
        {
            if (!change.Task.IsCompleted)
                change.TrySetCanceled();
            window.Close();
        }
    }

    [Test]
    public async Task CpuTemperatureMonitoring_UsesDedicatedStatusAndInvokesSaveAndRepairCallbacks()
    {
        var changes = new List<bool>();
        var window = new SettingsWindow(new MonitorPreferences(), () => [],
            changeCpuTemperatureMonitoring: (enabled, _) =>
            {
                changes.Add(enabled);
                return Task.FromResult(new SensorMonitoringChangeResult(true,
                    enabled ? SensorMonitoringState.Active : SensorMonitoringState.Disabled));
            });
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var addedResources = new List<string>();
        foreach (var (key, brush) in new[] { ("Surface", Brushes.Black), ("Text", Brushes.White) })
            if (!app.Resources.Contains(key))
            {
                app.Resources[key] = brush;
                addedResources.Add(key);
            }

        try
        {
            if (!SensorSetupBroker.Supported)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(window.CpuTemperatureMonitoringCheckBox.IsEnabled, Is.False);
                    Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                        Is.EqualTo(Strings.CpuTemperatureMonitoringStoreUnavailable));
                });
                return;
            }

            Exception? failure = null;
            window.ContentRendered += async (_, _) =>
            {
                try
                {
                    await ExerciseAsync();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                finally
                {
                    window.Close();
                }
            };
            window.ShowDialog();
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();

            async Task ExerciseAsync()
            {
                window.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.UpdateRequired);
                Assert.Multiple(() =>
                {
                    Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                        Is.EqualTo(Strings.CpuTemperatureMonitoringUpdateRequired));
                    Assert.That(window.RepairCpuTemperatureMonitoringButton.Visibility,
                        Is.EqualTo(Visibility.Collapsed));
                });

                window.CpuTemperatureMonitoringCheckBox.IsChecked = true;
                await window.SaveAsync();
                Assert.That(window.Section, Is.EqualTo(SettingsSection.HardwareSensors));
                Assert.Multiple(() =>
                {
                    Assert.That(changes, Is.EqualTo([true]));
                    Assert.That(window.Result!.CpuTemperatureMonitoringEnabled, Is.True);
                    Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                        Is.EqualTo(Strings.CpuTemperatureMonitoringActive));
                });

                window.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.PawnIoSetupPending);
                Assert.Multiple(() =>
                {
                    Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                        Is.EqualTo(Strings.SensorPawnIoSetupPending));
                    Assert.That(window.RepairCpuTemperatureMonitoringButton.Visibility, Is.EqualTo(Visibility.Visible));
                });

                window.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.ServiceRestartRequired);
                Assert.Multiple(() =>
                {
                    Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                        Is.EqualTo(Strings.SensorServiceRestartRequired));
                    Assert.That(window.RepairCpuTemperatureMonitoringButton.Visibility, Is.EqualTo(Visibility.Visible));
                });
                window.RepairCpuTemperatureMonitoringButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.That(changes, Is.EqualTo([true, true]));
            }
        }
        finally
        {
            window.Close();
            foreach (var key in addedResources) app.Resources.Remove(key);
        }
    }

    [Test]
    public void CpuTemperatureMonitoring_ShowsDistinctStartupAndFailureMessages()
    {
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        try
        {
            if (!SensorSetupBroker.Supported)
            {
                Assert.That(window.CpuTemperatureMonitoringStatus.Text,
                    Is.EqualTo(Strings.CpuTemperatureMonitoringStoreUnavailable));
                return;
            }

            foreach (var (state, message) in new[]
                     {
                         (SensorMonitoringState.Starting, Strings.CpuTemperatureMonitoringStarting),
                         (SensorMonitoringState.Unavailable, Strings.CpuTemperatureMonitoringUnavailable),
                         (SensorMonitoringState.SetupUnavailable, Strings.CpuTemperatureMonitoringSetupUnavailable),
                         (SensorMonitoringState.PawnIoSetupFailed, Strings.SensorPawnIoSetupFailed),
                         (SensorMonitoringState.Failed, Strings.CpuTemperatureMonitoringFailed)
                     })
            {
                window.RefreshCpuTemperatureMonitoringState(state);
                Assert.That(window.CpuTemperatureMonitoringStatus.Text, Is.EqualTo(message), state.ToString());
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static SettingsWindow Settings(MonitorPreferences preferences)
    {
        return new SettingsWindow(preferences, () => [], checkForUpdates: () => Task.FromResult("checked"),
            captureFolder: Path.Combine(Path.GetTempPath(), "WinMon.SettingsLayoutTests"));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent)
                     .OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
