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
        if (_changing) return;
        _changing = true;
        Chats.IsEnabled = CloseHistory.IsEnabled = RetryHistory.IsEnabled = ClearHistory.IsEnabled = false;
        try
        {
            ShowChats(await _history.ReadSummariesAsync());
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            ShowReadFailure();
            ClearHistory.IsEnabled = true;
        }
        finally
        {
            _changing = false;
            Chats.IsEnabled = CloseHistory.IsEnabled = RetryHistory.IsEnabled = true;
            if (RetryHistory.IsVisible) RetryHistory.Focus();
            else if (Chats.Items.Count > 0) Chats.Focus();
            else CloseHistory.Focus();
        }
    }

    private async void OnRetry(object sender, RoutedEventArgs args) => await LoadAsync();

    private void ShowChats(AiChatListing listing)
    {
        var chats = listing.Chats;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var view = new ListCollectionView(chats.Select(chat => new AiHistoryRow(chat, today)).ToArray());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AiHistoryRow.Day)));
        Chats.ItemsSource = view;
        if (listing.HasUnreadable) ShowReadFailure();
        else
        {
            RetryHistory.Visibility = Visibility.Collapsed;
            Status.Text = chats.Length == 0 ? Strings.AiHistoryEmpty : "";
            HistoryStatus.Visibility = chats.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        ClearHistory.IsEnabled = listing.CanClear;
        if (chats.Length == 0) CloseHistory.Focus();
        else
        {
            Chats.SelectedIndex = 0;
            Chats.Focus();
        }
    }

    private void ShowReadFailure()
    {
        Status.Text = Strings.AiHistoryReadFailed;
        HistoryStatus.Visibility = RetryHistory.Visibility = Visibility.Visible;
    }

    private async void OnChatClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: AiHistoryRow row }) await OpenChatAsync(row);
    }

    private async void OnChatKeyDown(object sender, KeyEventArgs args)
    {
        if (args.OriginalSource is Button || Chats.SelectedItem is not AiHistoryRow row) return;
        switch (args.Key)
        {
            case Key.Enter:
                args.Handled = true;
                await OpenChatAsync(row);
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

    internal async Task OpenChatAsync(AiHistoryRow row)
    {
        if (_changing) return;
        _changing = true;
        var canClear = ClearHistory.IsEnabled;
        Chats.IsEnabled = ClearHistory.IsEnabled = CloseHistory.IsEnabled = RetryHistory.IsEnabled = false;
        AiSavedChat? chat = null;
        try
        {
            chat = await _history.ReadChatAsync(row.Chat.Id);
            if (chat is null) ShowReadFailure();
        }
        catch (Exception error) when (AiChatHistory.IsStorageError(error))
        {
            ShowReadFailure();
        }
        finally
        {
            _changing = false;
            Chats.IsEnabled = CloseHistory.IsEnabled = RetryHistory.IsEnabled = true;
            ClearHistory.IsEnabled = canClear;
        }
        if (chat is null)
        {
            RetryHistory.Focus();
            return;
        }
        SelectedChat = chat;
        DialogResult = true;
    }

    private async void OnClear(object sender, RoutedEventArgs args)
    {
        if (!MessageDialog.Confirm(this, Strings.AiClearHistoryConfirm, Title, Strings.AiClearHistory)) return;
        await ChangeHistoryAsync(async () =>
        {
            await _history.ClearAsync();
            return new([], false, false);
        }, _onCleared);
    }

    private async Task ChangeHistoryAsync(Func<Task<AiChatListing>> change, Action completed, int? selection = null)
    {
        _changing = true;
        var canClear = ClearHistory.IsEnabled;
        RetryHistory.IsEnabled = false;
        Chats.IsEnabled = ClearHistory.IsEnabled = CloseHistory.IsEnabled = false;
        try
        {
            var listing = await change();
            completed();
            ShowChats(listing);
            if (selection is { } index && listing.Chats.Length > 0)
            {
                Chats.SelectedIndex = Math.Clamp(index, 0, listing.Chats.Length - 1);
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

internal sealed record AiHistoryRow(AiSavedChatSummary Chat, DateOnly Today)
{
    private DateTime LocalUpdated { get; } = Chat.Updated.LocalDateTime;

    public DateOnly Day => DateOnly.FromDateTime(LocalUpdated);
    public string DayLabel => Day == Today ? Strings.AiHistoryToday
        : Day == Today.AddDays(-1) ? Strings.AiHistoryYesterday
        : Day.ToString("D", CultureInfo.CurrentCulture);
    public string Question => Chat.Question.ReplaceLineEndings(" ").Trim();
    private string Provider => Chat.OriginProvider ?? (Chat.Provider is { } provider
        ? AiPreferences.DisplayName(provider)
        : Strings.AiDataModeOnDevice);
    public string Details => $"{Provider} · {LocalUpdated:t}";
    public string DeleteLabel => Strings.Format(Strings.AiDeleteChatNamed, Question);
}
