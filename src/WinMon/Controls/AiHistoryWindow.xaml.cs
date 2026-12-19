using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Controls;

public partial class AiHistoryWindow : Window
{
    private readonly AiChatHistory _history;
    private readonly Action _onCleared;
    private bool _clearing;
    internal AiSavedChat? SelectedChat { get; private set; }

    internal AiHistoryWindow(AiChatHistory history, Action onCleared)
    {
        InitializeComponent();
        WindowTheme.Attach(this);
        _history = history;
        _onCleared = onCleared;
        Loaded += async (_, _) => await LoadAsync();
        Closing += (_, args) => args.Cancel = _clearing;
    }

    private async Task LoadAsync()
    {
        try
        {
            ShowChats(await _history.ReadAsync());
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            Status.Text = Strings.AiHistoryReadFailed;
            ClearHistory.IsEnabled = true;
        }
    }

    private void ShowChats(AiSavedChat[] chats)
    {
        Chats.ItemsSource = chats.Select(chat => new AiHistoryRow(chat)).ToArray();
        Status.Text = chats.Length == 0 ? Strings.AiHistoryEmpty : "";
        ClearHistory.IsEnabled = chats.Length > 0;
        if (chats.Length == 0) CloseHistory.Focus();
        else Chats.Focus();
    }

    private void OnChatClick(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(Chats, element) is ListBoxItem { DataContext: AiHistoryRow row })
            OpenChat(row);
    }

    private void OnChatKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Chats.SelectedItem is not AiHistoryRow row) return;
        args.Handled = true;
        OpenChat(row);
    }

    internal void OpenChat(AiHistoryRow row)
    {
        SelectedChat = row.Chat;
        DialogResult = true;
    }

    private async void OnClear(object sender, RoutedEventArgs args)
    {
        if (!MessageDialog.Confirm(this, Strings.AiClearHistoryConfirm, Title, Strings.AiClearHistory)) return;
        await ClearAsync();
    }

    internal async Task ClearAsync()
    {
        _clearing = true;
        Chats.IsEnabled = ClearHistory.IsEnabled = CloseHistory.IsEnabled = false;
        try
        {
            await _history.ClearAsync();
            _onCleared();
            ShowChats([]);
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            MessageDialog.ShowNotice(this, Strings.AiHistoryWriteFailed, Title);
            ClearHistory.IsEnabled = true;
        }
        finally
        {
            _clearing = false;
            Chats.IsEnabled = CloseHistory.IsEnabled = true;
            if (Chats.Items.Count == 0) CloseHistory.Focus();
        }
    }
}

internal sealed record AiHistoryRow(AiSavedChat Chat)
{
    public string Question => Chat.Messages[0].Content.Split('\n', 2)[0].TrimEnd('\r');
    public string Details => Chat.Messages[^1].Origin is { } origin
        ? $"{Chat.Updated.ToLocalTime():g} · {origin.Provider} · {origin.Model}"
        : $"{Chat.Updated.ToLocalTime():g}";
}
