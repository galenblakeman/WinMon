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
    private CancellationTokenSource? _test;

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
            _test?.Cancel();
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
            { Enabled: true, Model.Length: 0 } => (Model, Strings.AiModelProblem),
            { Enabled: true, RequiresKey: true } when keyChange == "" ||
                (state.ActiveCredentialId is null && keyChange is null) => (Key, Strings.AiKeyProblem),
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
        _test?.Cancel();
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
        Models.ItemsSource = null;
        Models.Visibility = Visibility.Collapsed;
        Status.Text = "";
    }

    private async void OnTest(object sender, RoutedEventArgs args) =>
        await TestConnectionAsync(AiClient.Shared.ListModelsAsync);

    internal async Task TestConnectionAsync(Func<AiPreferences, string?, CancellationToken, Task<string[]>> listModels)
    {
        if (_test is not null) return;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _test = operation;
        TestButton.IsEnabled = false;
        ClearConnectionResult();
        var state = Read();
        var keyChange = state.SupportsKey ? SelectedKeyChange() : null;
        try
        {
            var key = state.SupportsKey ? keyChange ?? AiCredentials.Read(state) : null;
            var models = await listModels(state, key, operation.Token);
            if (operation.IsCancellationRequested || !MatchesCurrentConnection()) return;
            ApplyConnectionModels(models);
        }
        catch (Exception ex) when (AiText.IsRequestFailure(ex))
        {
            if (IsLoaded && MatchesCurrentConnection()) Status.Text = AiText.Error(ex);
        }
        finally
        {
            _test = null;
            TestButton.IsEnabled = true;
        }

        bool MatchesCurrentConnection() => state.Provider == _draft.Provider &&
            (!state.SupportsKey || keyChange == SelectedKeyChange()) &&
            (state.IsCloud || state.LocalAddress == Address.Text.Trim());
    }

    private void ApplyConnectionModels(string[] models)
    {
        var currentModel = AiPreferences.CleanModel(Model.Text);
        Models.ItemsSource = models;
        Models.Visibility = models.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (models.Contains(currentModel)) Models.SelectedItem = currentModel;
        else if (currentModel.Length == 0 && models.Length == 1) Models.SelectedIndex = 0;
        Status.Text = models.Length == 0 || currentModel.Length != 0 && !models.Contains(currentModel)
            ? Strings.AiModelProblem
            : Strings.AiConnectionOk;
    }

    private void OnModelSelected(object sender, SelectionChangedEventArgs args)
    {
        if (Models.SelectedItem is string model) Model.Text = model;
    }
}
