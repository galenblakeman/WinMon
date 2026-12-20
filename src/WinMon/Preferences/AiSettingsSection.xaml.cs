using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Preferences;

public partial class AiSettingsSection : UserControl
{
    private static readonly Uri OllamaSetup = new("https://ollama.com/");
    private static readonly Uri LmStudioSetup = new("https://lmstudio.ai/");
    private static readonly Uri JanSetup = new("https://docs.jan.ai/desktop/api-server");
    private static readonly Uri UnslothSetup = new("https://unsloth.ai/docs/basics/api");
    private static readonly Uri LlamaCppSetup = new("https://github.com/ggml-org/llama.cpp#quick-start");
    private static readonly Uri OpenAiKeys = new("https://platform.openai.com/api-keys");
    private static readonly Uri ClaudeKeys = new("https://platform.claude.com/keys/api-keys");
    private readonly Dictionary<AiProvider, string?> _credentialChanges = [];
    private readonly Func<AiPreferences, bool> _hasSavedKey;
    private AiPreferences _draft;
    private CancellationTokenSource? _modelLoad;
    private string[]? _availableModels;

    internal event Action<bool>? EnabledChanged;
    internal bool IsOn => EnabledCheck.IsChecked == true;

    internal AiSettingsSection(AiPreferences preferences, Func<AiPreferences, bool>? hasSavedKey = null)
    {
        _draft = preferences;
        _hasSavedKey = hasSavedKey ?? AiCredentials.HasSavedKey;
        InitializeComponent();
        EnabledCheck.IsChecked = preferences.Enabled;
        ShowTokenUsageCheck.IsChecked = preferences.ShowTokenUsage;
        EnabledCheck.Checked += (_, _) => EnabledChanged?.Invoke(true);
        EnabledCheck.Unchecked += (_, _) => EnabledChanged?.Invoke(false);
        Provider.SelectedValue = preferences.Provider;
        Address.TextChanged += (_, _) =>
        {
            UpdateKeyRemoval(Read());
            ClearConnectionResult();
        };
        Key.PasswordChanged += (_, _) => ClearConnectionResult();
        RemoveKey.Checked += (_, _) => ClearConnectionResult();
        RemoveKey.Unchecked += (_, _) => ClearConnectionResult();
        Unloaded += (_, _) =>
        {
            if (_modelLoad is null) return;
            CancelModelLoad();
            UpdateLoadStatus(ModelLoadResult());
        };
    }

    private string? SelectedKeyChange()
    {
        if (RemoveKey.IsChecked == true) return "";
        var key = Key.Password.Trim();
        return key.Length == 0 ? null : key;
    }

    private string? DraftKeyChange(AiProvider provider) =>
        _draft.Provider == provider ? SelectedKeyChange() : _credentialChanges.GetValueOrDefault(provider);

    internal AiCredentialChanges ReadCredentialChanges()
    {
        var state = Read();
        return new(DraftKeyChange(AiProvider.OpenAi), DraftKeyChange(AiProvider.Claude))
        {
            Jan = LocalKeyChange(AiProvider.Jan),
            UnslothDesktop = LocalKeyChange(AiProvider.UnslothDesktop),
            LlamaCpp = LocalKeyChange(AiProvider.LlamaCpp)
        };

        string? LocalKeyChange(AiProvider provider)
        {
            var connection = state.SelectProvider(provider);
            return DraftKeyChange(provider) ??
                (connection.SavedCredentialId(provider) is not null && connection.ActiveCredentialId is null ? "" : null);
        }
    }

    internal AiPreferences Read()
    {
        var draft = _draft with { Enabled = IsOn, ShowTokenUsage = ShowTokenUsageCheck.IsChecked == true };
        var model = AiPreferences.CleanModel(Model.Text);
        return draft.Provider switch
        {
            AiProvider.OpenAi => draft with { CloudModel = model },
            AiProvider.Claude => draft with { ClaudeModel = model },
            _ => draft with { LocalAddress = Address.Text.Trim(), LocalModel = model }
        };
    }

    internal bool Validate(out Control? invalid, out string? error)
    {
        var state = Read();
        var keyChange = state.SupportsKey ? SelectedKeyChange() : null;
        foreach (var (provider, key) in ReadCredentialChanges().Entries)
        {
            var connection = state.SelectProvider(provider);
            if (connection.IsCloud || key.Length == 0 ||
                AiEndpoint.Local(connection.LocalAddress, provider) is not null) continue;
            Provider.SelectedValue = provider;
            invalid = Address;
            error = AddressError(provider);
            return false;
        }

        (Control? Field, string? Error) validation = state switch
        {
            { IsCloud: false } when (state.Enabled || state.LocalAddress.Length != 0) &&
                AiEndpoint.Local(state.LocalAddress, state.Provider) is null => (Address, AddressError(state.Provider)),
            { Enabled: true, RequiresKey: true } when keyChange == "" ||
                (state.ActiveCredentialId is null && keyChange is null) => (Key, Strings.AiKeyProblem),
            { Enabled: true, Model.Length: 0 } => (ModelInput(), Strings.AiModelProblem),
            _ => (null, null)
        };
        (invalid, error) = validation;
        return invalid is null;
    }

    private static string AddressError(AiProvider provider) =>
        provider == AiProvider.UnslothDesktop ? Strings.AiUnslothAddressInvalid : Strings.AiAddressInvalid;

    private void OnProviderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Provider.SelectedValue is not AiProvider selected) return;
        if (args.RemovedItems.Count != 0)
        {
            if (_draft.SupportsKey) _credentialChanges[_draft.Provider] = SelectedKeyChange();
            _draft = Read();
        }

        _draft = _draft.SelectProvider(selected);
        Address.Text = _draft.LocalAddress;
        LocalFields.Visibility = _draft.IsCloud ? Visibility.Collapsed : Visibility.Visible;
        CloudFields.Visibility = _draft.IsCloud ? Visibility.Visible : Visibility.Collapsed;
        CloudNote.Visibility = CloudFields.Visibility;
        KeyFields.Visibility = _draft.SupportsKey ? Visibility.Visible : Visibility.Collapsed;
        KeyLabel.Content = _draft.RequiresKey ? Strings.AiKey : Strings.AiOptionalKey;
        UpdateLocalSetup(selected);
        UpdateKeySetup(selected);
        Model.Text = _draft.Model;
        ClearConnectionResult();
        ShowManualModel(false);
    }

    private void UpdateLocalSetup(AiProvider selected)
    {
        var (setupPage, setupNote) = selected switch
        {
            AiProvider.Ollama => (OllamaSetup, Strings.AiOllamaSetupNote),
            AiProvider.LmStudio => (LmStudioSetup, Strings.AiLmStudioSetupNote),
            AiProvider.Jan => (JanSetup, Strings.AiJanSetupNote),
            AiProvider.UnslothDesktop => (UnslothSetup, Strings.AiUnslothSetupNote),
            AiProvider.LlamaCpp => (LlamaCppSetup, Strings.AiLlamaCppSetupNote),
            _ => (null, "")
        };
        LocalSetupLink.NavigateUri = setupPage;
        LocalSetupLabel.Text = setupPage is null ? "" : Strings.Format(Strings.AiLocalSetupLink, _draft.ProviderName);
        LocalSetupNote.Text = setupNote;
    }

    private void UpdateKeySetup(AiProvider selected)
    {
        var keyChange = _credentialChanges.GetValueOrDefault(selected);
        Key.Password = keyChange ?? "";
        UpdateKeyRemoval(_draft);
        RemoveKey.IsChecked = keyChange == "";
        var (site, keyPage) = selected switch
        {
            AiProvider.OpenAi => ("OpenAI Platform", OpenAiKeys),
            AiProvider.Claude => ("Claude Console", ClaudeKeys),
            _ => ("", null)
        };
        KeySetupLink.NavigateUri = keyPage;
        KeySetupLabel.Text = keyPage is null ? "" : Strings.Format(Strings.AiKeySetupLink, site);
        if (_draft.IsCloud) CloudNote.Text = Strings.Format(Strings.AiCloudNote, _draft.CloudProviderName);
    }

    private void UpdateKeyRemoval(AiPreferences state) =>
        RemoveKey.Visibility = state.SupportsKey && _hasSavedKey(state) ? Visibility.Visible : Visibility.Collapsed;

    private void OnSetupNavigate(object sender, RequestNavigateEventArgs args)
    {
        args.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Status.Text = Strings.Format(Strings.AiSetupOpenFailed, args.Uri.AbsoluteUri);
        }
    }

    private void ClearConnectionResult()
    {
        CancelModelLoad();
        _availableModels = null;
        UpdateLoadStatus("");
        UpdateModelPicker();
    }

    private void CancelModelLoad()
    {
        var pending = _modelLoad;
        _modelLoad = null;
        pending?.Cancel();
    }

    private void UpdateLoadStatus(string status)
    {
        LoadModelsButton.IsEnabled = _modelLoad is null;
        LoadModelsButton.Content = _availableModels is null ? Strings.AiLoadModels : Strings.AiRefreshModels;
        Status.Text = status;
        Status.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnLoadModels(object sender, RoutedEventArgs args) =>
        await LoadModelsAsync(AiClient.Shared.ListModelsAsync);

    internal async Task LoadModelsAsync(Func<AiPreferences, string?, CancellationToken, Task<string[]>> listModels)
    {
        if (_modelLoad is not null) return;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _modelLoad = operation;
        UpdateLoadStatus(Strings.AiLoadingModels);
        var state = Read();
        var keyChange = state.SupportsKey ? SelectedKeyChange() : null;
        var status = "";
        try
        {
            var key = state.SupportsKey ? keyChange ?? AiCredentials.Read(state) : null;
            var models = await listModels(state, key, operation.Token);
            if (_modelLoad != operation) return;
            operation.Token.ThrowIfCancellationRequested();
            _availableModels = models;
            if (!state.IsCloud && models.Length == 1 && Model.Visibility == Visibility.Collapsed &&
                AiPreferences.CleanModel(Model.Text).Length == 0)
                Model.Text = models[0];
            UpdateModelPicker();
            status = ModelLoadResult();
        }
        catch (Exception ex) when (AiText.IsRequestFailure(ex))
        {
            status = ex is AiException { Failure: AiFailure.Configuration }
                ? AddressError(state.Provider) : AiText.Error(ex);
        }
        finally
        {
            if (_modelLoad == operation)
            {
                _modelLoad = null;
                UpdateLoadStatus(status);
            }
        }
    }

    private string ModelLoadResult() => _availableModels switch
    {
        null => "",
        [] => Strings.AiNoModelsReturned,
        { } models => Strings.Format(Strings.AiAvailableModels, models.Length)
    };

    private void UpdateModelPicker()
    {
        var current = AiPreferences.CleanModel(Model.Text);
        var models = _availableModels ?? [];
        var recommended = RecommendedModel(models);
        var items = new List<ComboBoxItem>();
        if (current.Length == 0)
            items.Add(new ComboBoxItem
            {
                Tag = "",
                Content = models.Length == 0 ? Strings.AiLoadModelsPrompt : Strings.AiModelProblem,
                IsEnabled = false,
                Focusable = false
            });
        else if (!models.Contains(current, StringComparer.Ordinal))
            items.Add(new ComboBoxItem { Tag = current, Content = current });
        if (recommended is not null)
            items.Add(new ComboBoxItem { Tag = recommended, Content = Strings.Format(Strings.AiRecommendedModel, recommended) });
        items.AddRange(models.Where(model => model != recommended)
            .Select(model => new ComboBoxItem { Tag = model, Content = model }));
        Models.SelectedIndex = -1;
        Models.ItemsSource = items;
        Models.SelectedValue = current;
        Models.IsEnabled = models.Length > 0;
        UpdateModelStatus();
    }

    private string? RecommendedModel(string[] models)
    {
        string[] preferred = _draft.Provider switch
        {
            AiProvider.OpenAi => ["gpt-5.4-mini", "gpt-5.4-mini-2026-03-17"],
            AiProvider.Claude => ["claude-haiku-5-5", "claude-haiku-4-5", "claude-haiku-4-5-20251001"],
            _ => []
        };
        return preferred.FirstOrDefault(model => models.Contains(model, StringComparer.Ordinal));
    }

    private void UpdateModelStatus()
    {
        var model = AiPreferences.CleanModel(Model.Text);
        var missing = model.Length > 0 && _availableModels is { } models &&
            !models.Contains(model, StringComparer.Ordinal);
        ModelStatus.Text = missing ? Strings.AiModelMissingFromList : "";
        ModelStatus.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
    }

    private Control ModelInput() => Model.Visibility == Visibility.Visible ? Model :
        Models.IsEnabled ? Models : LoadModelsButton;

    private void ShowManualModel(bool manual)
    {
        Models.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        Model.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        ModelLabel.Target = manual ? Model : Models;
        ModelModeLabel.Text = manual ? Strings.AiChooseModelFromList : Strings.AiEnterModelManually;
    }

    private void OnModelModeChanged(object sender, RoutedEventArgs args)
    {
        var manual = Model.Visibility == Visibility.Collapsed;
        ShowManualModel(manual);
        if (!manual) UpdateModelPicker();
        ModelInput().Focus();
    }

    private void OnModelSelected(object sender, SelectionChangedEventArgs args)
    {
        if (Models.SelectedValue is string { Length: > 0 } model) Model.Text = model;
    }

    private void OnManualModelChanged(object sender, TextChangedEventArgs args) => UpdateModelStatus();
}
