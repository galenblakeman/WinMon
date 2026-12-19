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
        EnabledCheck.Checked += (_, _) => EnabledChanged?.Invoke(true);
        EnabledCheck.Unchecked += (_, _) => EnabledChanged?.Invoke(false);
        Address.Text = preferences.LocalAddress;
        Provider.SelectedValue = preferences.Provider;
        Address.TextChanged += (_, _) => ClearConnectionResult();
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

    private string? KeyChangeFor(AiProvider provider) =>
        _draft.Provider == provider ? SelectedKeyChange() : _credentialChanges.GetValueOrDefault(provider);

    internal AiCredentialChanges ReadCredentialChanges() =>
        new(KeyChangeFor(AiProvider.OpenAi), KeyChangeFor(AiProvider.Claude));

    internal AiPreferences Read()
    {
        var draft = _draft with { Enabled = IsOn, LocalAddress = Address.Text };
        var model = AiPreferences.CleanModel(Model.Text);
        return draft.Provider switch
        {
            AiProvider.OpenAi => draft with { CloudModel = model },
            AiProvider.Claude => draft with { ClaudeModel = model },
            _ => draft with { LocalModel = model }
        };
    }

    internal bool Validate(out Control? invalid, out string? error)
    {
        var state = Read();
        var keyChange = state.IsCloud ? SelectedKeyChange() : null;
        (Control? Field, string? Error) validation = state switch
        {
            { IsCloud: false } when AiEndpoint.Local(state.LocalAddress) is null =>
                (Address, Strings.AiAddressInvalid),
            { Enabled: true, Model.Length: 0 } => (Model, Strings.AiModelProblem),
            { Enabled: true, IsCloud: true } when keyChange == "" ||
                (state.ActiveCredentialId is null && keyChange is null) => (Key, Strings.AiKeyProblem),
            _ => (null, null)
        };
        (invalid, error) = validation;
        return invalid is null;
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Provider.SelectedValue is not AiProvider selected) return;
        _test?.Cancel();
        if (args.RemovedItems.Count != 0)
        {
            if (_draft.IsCloud) _credentialChanges[_draft.Provider] = SelectedKeyChange();
            _draft = Read();
        }

        _draft = _draft with { Provider = selected };
        if (!_draft.IsCloud && selected != _draft.LocalRunner)
        {
            _draft = _draft with { LocalRunner = selected, LocalModel = "", LocalAddress = AiEndpoint.Default(selected) };
            Address.Text = _draft.LocalAddress;
        }

        LocalFields.Visibility = _draft.IsCloud ? Visibility.Collapsed : Visibility.Visible;
        CloudFields.Visibility = _draft.IsCloud ? Visibility.Visible : Visibility.Collapsed;
        UpdateLocalSetup(selected);
        UpdateCloudSetup(selected);
        Model.Text = _draft.Model;
        ClearConnectionResult();
    }

    private void UpdateLocalSetup(AiProvider selected)
    {
        var (runner, setupPage, setupNote) = selected switch
        {
            AiProvider.Ollama => ("Ollama", OllamaSetup, Strings.AiOllamaSetupNote),
            AiProvider.LmStudio => ("LM Studio", LmStudioSetup, Strings.AiLmStudioSetupNote),
            _ => ("", null, "")
        };
        LocalSetupLink.NavigateUri = setupPage;
        LocalSetupLabel.Text = setupPage is null ? "" : Strings.Format(Strings.AiLocalSetupLink, runner);
        LocalSetupNote.Text = setupNote;
    }

    private void UpdateCloudSetup(AiProvider selected)
    {
        var keyChange = _credentialChanges.GetValueOrDefault(selected);
        Key.Password = keyChange ?? "";
        RemoveKey.Visibility = _draft.IsCloud && _hasSavedKey(_draft) ? Visibility.Visible : Visibility.Collapsed;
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
        var keyChange = state.IsCloud ? SelectedKeyChange() : null;
        try
        {
            var key = state.IsCloud ? keyChange ?? AiCredentials.Read(state) : null;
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
            (state.IsCloud ? keyChange == SelectedKeyChange() : state.LocalAddress == Address.Text);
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
