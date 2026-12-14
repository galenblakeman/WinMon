using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon.Preferences;

public sealed partial class SettingsWindow
{
    private readonly DispatcherTimer _collectionTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private CheckBox _backgroundCollectionCheckBox = null!;
    private TextBlock _backgroundCollectionStatus = null!;
    private TextBlock _backgroundCollectionLastReading = null!;
    private Button _backgroundCollectionRepair = null!;
    private Button _backgroundCollectionClear = null!;
    private Button _backgroundCollectionRemove = null!;
    private bool _backgroundCollectionAvailable;
    private bool _backgroundCollectionBusy;
    private bool _collectionReading;
    private bool _collectionClosed;
    private bool _collectionInitialRead;
    private bool _collectionEnabled;
    private bool _collectionDraftChanged;
    private bool _collectionUpdatingCheckBox;

    private StackPanel CreateBackgroundCollectionPage()
    {
        var page = Page(Strings.BackgroundCollectionTitle);
        Closed += (_, _) =>
        {
            _collectionClosed = true;
            _collectionTimer.Stop();
        };
        _backgroundCollectionCheckBox = CreateCheckBox(Strings.BackgroundCollectionEnable, false);
        _backgroundCollectionCheckBox.IsEnabled = false;
        _backgroundCollectionCheckBox.Checked += CollectionChoiceChanged;
        _backgroundCollectionCheckBox.Unchecked += CollectionChoiceChanged;
        _backgroundCollectionStatus = Note(Strings.BackgroundCollectionUnavailable);
        _backgroundCollectionLastReading = Note("");
        _backgroundCollectionRepair = new Button { Content = Strings.ServicesRepair, IsEnabled = false,
            Margin = new Thickness(0, 0, 8, 0) };
        _backgroundCollectionClear = new Button { Content = Strings.BackgroundCollectionClear, IsEnabled = false,
            Margin = new Thickness(0, 0, 8, 0) };
        _backgroundCollectionRemove = new Button { Content = Strings.ServicesRemove, IsEnabled = false };
        _backgroundCollectionRepair.Click += async (_, _) => await RunCollectionOperationAsync("install");
        _backgroundCollectionClear.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, Strings.BackgroundCollectionConfirmClear, Strings.BackgroundCollectionTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                await RunCollectionOperationAsync("clear");
        };
        _backgroundCollectionRemove.Click += async (_, _) => await ConfirmCollectionRemovalAsync(
            MessageBox.Show(this, Strings.BackgroundCollectionConfirmRemove, Strings.BackgroundCollectionTitle,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel),
            RunCollectionOperationAsync);
        var actions = new WrapPanel();
        actions.Children.Add(_backgroundCollectionRepair);
        actions.Children.Add(_backgroundCollectionClear);
        actions.Children.Add(_backgroundCollectionRemove);
        page.Children.Add(_backgroundCollectionCheckBox);
        page.Children.Add(Note(Strings.BackgroundCollectionHelp));
        page.Children.Add(_backgroundCollectionStatus);
        page.Children.Add(_backgroundCollectionLastReading);
        page.Children.Add(actions);
        return page;
    }

    internal static Task ConfirmCollectionRemovalAsync(MessageBoxResult choice, Func<string, Task<bool>> run) =>
        choice switch
        {
            MessageBoxResult.Yes => run("remove-and-clear"),
            MessageBoxResult.No => run("remove"),
            _ => Task.CompletedTask
        };

    internal void ConfigureBackgroundCollection(bool allowOperations)
    {
        _backgroundCollectionAvailable = allowOperations && NetworkSetupBroker.CollectionAvailable;
        SetNavigationStatus(SettingsSection.BackgroundCollection, Strings.Unavailable);
        if (!_backgroundCollectionAvailable) return;

        _collectionTimer.Tick += async (_, _) => await ReadBackgroundCollectionAsync();
        Loaded += async (_, _) =>
        {
            await ReadBackgroundCollectionAsync();
            if (!_collectionClosed) _collectionTimer.Start();
        };
    }

    private Task ReadBackgroundCollectionAsync(bool resetCheckBox = false) =>
        RefreshCollectionStatusAsync(_backgroundCollectionAvailable, ReadCollectionStatusAsync, resetCheckBox);

    internal async Task RefreshCollectionStatusAsync(bool available,
        Func<Task<BackgroundCollectionStatus>> read, bool resetCheckBox = false)
    {
        if (!available || _collectionReading || _collectionClosed) return;
        _collectionReading = true;
        try
        {
            var status = await read();
            if (!_collectionClosed && !_backgroundCollectionBusy) ApplyCollectionStatus(status, resetCheckBox);
        }
        finally { _collectionReading = false; }
    }

    private static Task<BackgroundCollectionStatus> ReadCollectionStatusAsync() =>
        BackgroundCollectionStatus.ReadAsync(static () => Task.Run(BackgroundCollectionController.ReadState),
            static () => BackgroundCollection.ReadHealthAsync(CancellationToken.None), TimeProvider.System);

    internal CheckBox BackgroundCollectionCheckBox => _backgroundCollectionCheckBox;
    internal string BackgroundCollectionStatusText => _backgroundCollectionStatus.Text;

    private void CollectionChoiceChanged(object sender, RoutedEventArgs args)
    {
        if (!_collectionUpdatingCheckBox) _collectionDraftChanged = true;
    }

    internal void ApplyCollectionStatus(BackgroundCollectionStatus status, bool resetCheckBox)
    {
        var service = status.Service;
        if (!_collectionDraftChanged || resetCheckBox)
        {
            _collectionUpdatingCheckBox = true;
            try { _backgroundCollectionCheckBox.IsChecked = service.Enabled; }
            finally { _collectionUpdatingCheckBox = false; }
            _collectionDraftChanged = false;
        }
        _collectionInitialRead = true;
        if (!service.Inaccessible) _collectionEnabled = service.Enabled;
        SetNavigationStatus(SettingsSection.BackgroundCollection, status.Indicator);
        _backgroundCollectionStatus.Text = status.Description;
        _backgroundCollectionLastReading.Text = status.Reading;
        _backgroundCollectionCheckBox.IsEnabled = !service.Inaccessible && !_backgroundCollectionBusy;
        _backgroundCollectionRemove.IsEnabled = service.Exists && !_backgroundCollectionBusy;
        _backgroundCollectionClear.IsEnabled = _backgroundCollectionRemove.IsEnabled &&
                                                File.Exists(BackgroundCollection.ArchivePath);
        _backgroundCollectionRepair.IsEnabled = status.CanRepair(_backgroundCollectionBusy,
            static () => BackgroundCollectionController.RepairNeeded);
    }

    private Task<bool> SaveBackgroundCollectionAsync() =>
        SaveBackgroundCollectionAsync(_backgroundCollectionAvailable, BackgroundCollectionController.ApplyAsync,
            ShowCollectionFailure);

    internal async Task<bool> SaveBackgroundCollectionAsync(bool available, Func<string, CancellationToken, Task> apply,
        Action<Exception> reportFailure)
    {
        if (!available || !_collectionInitialRead ||
            _backgroundCollectionCheckBox.IsChecked == _collectionEnabled) return true;
        return await RunCollectionOperationAsync(_backgroundCollectionCheckBox.IsChecked == true
            ? "enable" : "disable", apply, reportFailure);
    }

    private Task<bool> RunCollectionOperationAsync(string operation) =>
        RunCollectionOperationAsync(operation, BackgroundCollectionController.ApplyAsync,
            ShowCollectionFailure);

    private void ShowCollectionFailure(Exception error) => MessageDialog.ShowNotice(this,
        BackgroundCollectionError.Describe(error), Strings.BackgroundCollectionTitle);

    internal async Task<bool> RunCollectionOperationAsync(string operation,
        Func<string, CancellationToken, Task> apply, Action<Exception> reportFailure)
    {
        if (_backgroundCollectionBusy) return false;
        BeginCollectionOperation(operation);
        using var cancellation = new CancellationTokenSource();
        void CancelOnClose(object? sender, EventArgs args) => cancellation.Cancel();
        Closed += CancelOnClose;
        var applied = false;
        try
        {
            applied = await ApplyCollectionOperationAsync(operation, cancellation.Token, apply, reportFailure);
            return applied;
        }
        finally
        {
            Closed -= CancelOnClose;
            await FinishCollectionOperationAsync(applied);
        }
    }

    private void BeginCollectionOperation(string operation)
    {
        _backgroundCollectionBusy = true;
        _collectionTimer.Stop();
        ShowSection(SettingsSection.BackgroundCollection);
        _backgroundCollectionStatus.Text = operation is "install" or "enable"
            ? Strings.BackgroundCollectionStarting : Strings.BackgroundCollectionApplying;
        _saveButton!.Content = Strings.Saving;
        _saveButton!.IsEnabled = _page.IsEnabled = _navigation.IsEnabled = false;
    }

    private async Task<bool> ApplyCollectionOperationAsync(string operation, CancellationToken token,
        Func<string, CancellationToken, Task> apply, Action<Exception> reportFailure)
    {
        try
        {
            await apply(operation, token);
            if (operation is "clear" or "remove" or "remove-and-clear") BackgroundCollectionCleared?.Invoke();
            return !_collectionClosed;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Background collection operation failed: {0}", ex);
            if (!_collectionClosed) reportFailure(ex);
            return false;
        }
    }

    private async Task FinishCollectionOperationAsync(bool applied)
    {
        _backgroundCollectionBusy = false;
        if (_collectionClosed) return;
        _saveButton!.Content = Strings.Save;
        _saveButton!.IsEnabled = _page.IsEnabled = _navigation.IsEnabled = true;
        await ReadBackgroundCollectionAsync(resetCheckBox: applied);
        if (_backgroundCollectionAvailable && !_collectionClosed) _collectionTimer.Start();
    }

    internal event Action? BackgroundCollectionCleared;
}
