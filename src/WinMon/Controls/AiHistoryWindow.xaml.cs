using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Controls;

public partial class AiHistoryWindow : Window
{
    private readonly AiChatHistory _history;
    private readonly Action _onCleared;
    private readonly Action<Guid> _onDeleted;
    private bool _changing;
    internal AiSavedChat? SelectedChat { get; private set; }

    internal AiHistoryWindow(AiChatHistory history, Action onCleared, Action<Guid> onDeleted)
    {
        InitializeComponent();
        WindowTheme.Attach(this);
        _history = history;
        _onCleared = onCleared;
        _onDeleted = onDeleted;
        Retention.Text = Strings.Format(Strings.AiChatRetention, AiChatHistory.MaxSavedChats);
        Loaded += async (_, _) => await LoadAsync();
        Closing += (_, args) => args.Cancel = _changing;
    }

    private async Task LoadAsync()
    {
        RetryHistory.IsEnabled = ClearHistory.IsEnabled = false;
        try
        {
            ShowChats(await _history.ReadAsync());
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            Status.Text = Strings.AiHistoryReadFailed;
            ClearHistory.IsEnabled = true;
            RetryHistory.Visibility = Visibility.Visible;
        }
        finally
        {
            RetryHistory.IsEnabled = true;
            if (RetryHistory.IsVisible) RetryHistory.Focus();
        }
    }

    private async void OnRetry(object sender, RoutedEventArgs args) => await LoadAsync();

    private void ShowChats(AiSavedChat[] chats)
    {
        RetryHistory.Visibility = Visibility.Collapsed;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var view = new ListCollectionView(chats.Select(chat => new AiHistoryRow(chat, today)).ToArray());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AiHistoryRow.Day)));
        Chats.ItemsSource = view;
        Status.Text = chats.Length == 0 ? Strings.AiHistoryEmpty : "";
        ClearHistory.IsEnabled = chats.Length > 0;
        if (chats.Length == 0) CloseHistory.Focus();
        else
        {
            Chats.SelectedIndex = 0;
            Chats.Focus();
        }
    }

    private void OnChatClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: AiHistoryRow row }) OpenChat(row);
    }

    private async void OnChatKeyDown(object sender, KeyEventArgs args)
    {
        if (args.OriginalSource is Button || Chats.SelectedItem is not AiHistoryRow row) return;
        switch (args.Key)
        {
            case Key.Enter:
                args.Handled = true;
                OpenChat(row);
                break;
            case Key.Delete:
                args.Handled = true;
                await ConfirmDeleteAsync(row);
                break;
        }
    }

    private async void OnDeleteChat(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AiHistoryRow row }) await ConfirmDeleteAsync(row);
    }

    private Task ConfirmDeleteAsync(AiHistoryRow row)
    {
        if (_changing) return Task.CompletedTask;
        Chats.SelectedItem = row;
        if (!MessageDialog.Confirm(this, Strings.AiDeleteChatConfirm, Title, Strings.AiDeleteChat))
            return Task.CompletedTask;
        var index = Chats.SelectedIndex;
        return ChangeHistoryAsync(() => _history.DeleteAsync(row.Chat.Id), () => _onDeleted(row.Chat.Id), index);
    }

    internal void OpenChat(AiHistoryRow row)
    {
        SelectedChat = row.Chat;
        DialogResult = true;
    }

    private async void OnClear(object sender, RoutedEventArgs args)
    {
        if (!MessageDialog.Confirm(this, Strings.AiClearHistoryConfirm, Title, Strings.AiClearHistory)) return;
        await ChangeHistoryAsync(async () =>
        {
            await _history.ClearAsync();
            return [];
        }, _onCleared);
    }

    private async Task ChangeHistoryAsync(Func<Task<AiSavedChat[]>> change, Action completed, int? selection = null)
    {
        _changing = true;
        var canClear = ClearHistory.IsEnabled;
        RetryHistory.IsEnabled = false;
        Chats.IsEnabled = ClearHistory.IsEnabled = CloseHistory.IsEnabled = false;
        try
        {
            var chats = await change();
            completed();
            ShowChats(chats);
            if (selection is { } index && chats.Length > 0)
            {
                Chats.SelectedIndex = Math.Clamp(index, 0, chats.Length - 1);
                Chats.ScrollIntoView(Chats.SelectedItem);
            }
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            MessageDialog.ShowNotice(this, Strings.AiHistoryWriteFailed, Title);
            ClearHistory.IsEnabled = canClear;
        }
        finally
        {
            _changing = false;
            Chats.IsEnabled = CloseHistory.IsEnabled = true;
            RetryHistory.IsEnabled = true;
            if (Chats.Items.Count == 0) CloseHistory.Focus();
            else Chats.Focus();
        }
    }
}

internal sealed record AiHistoryRow(AiSavedChat Chat, DateOnly Today)
{
    private DateTime LocalUpdated { get; } = Chat.Updated.LocalDateTime;

    public DateOnly Day => DateOnly.FromDateTime(LocalUpdated);
    public string DayLabel => Day == Today ? Strings.AiHistoryToday
        : Day == Today.AddDays(-1) ? Strings.AiHistoryYesterday
        : Day.ToString("D", CultureInfo.CurrentCulture);
    public string Question => Chat.Messages[0].Content.ReplaceLineEndings(" ").Trim();
    private string Provider => Chat.Messages[^1].Origin?.Provider ?? ((AiProvider?)Chat.Provider is { } provider
        ? AiPreferences.DisplayName(provider)
        : Strings.AiDataModeOnDevice);
    public string Details => $"{Provider} · {LocalUpdated:t}";
    public string DeleteLabel => Strings.Format(Strings.AiDeleteChatNamed, Question);
}
