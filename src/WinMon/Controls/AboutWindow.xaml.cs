using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Navigation;
using MonCore.Windows.Diagnostics;
using WinMon.Updates;

namespace WinMon.Controls;

internal sealed partial class AboutWindow : Window
{
    private bool _closed;
    private bool _checking;
    private bool _updateBusy;
    internal event Func<Task>? CheckForUpdatesRequested;
    internal event Action? UpdateRequested;
    internal Func<string?> ReadLogFolder { get; set; } = static () => DiagnosticLog.AppFolder;

    internal AboutWindow()
    {
        InitializeComponent();
        WindowTheme.Attach(this);
        VersionText.Text = Strings.Format(Strings.ProductVersion, AppInfo.Version);
        DescriptionText.Text = AppInfo.Description;
        LicenseText.Text = Strings.Format(Strings.License, AppInfo.Copyright, AppInfo.License);
        if (Uri.TryCreate(AppInfo.RepositoryUrl, UriKind.Absolute, out var repository))
        {
            RepositoryLink.NavigateUri = repository;
            RepositoryLink.Inlines.Add(new Run(repository.ToString()));
        }

        if (!UpdatePolicy.GitHubUpdatesEnabled) CheckButton.Visibility = Visibility.Collapsed;
        SetUpdateState(Strings.SettingsNotChecked, false);
        Closed += (_, _) => _closed = true;
    }

    internal void SetUpdateState(string status, bool available, bool busy = false)
    {
        if (_closed) return;
        UpdateStatusText.Text = UpdatePolicy.GitHubUpdatesEnabled ? status : Strings.InfoStoreUpdates;
        UpdateButton.Visibility = available && UpdatePolicy.GitHubUpdatesEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        _updateBusy = busy;
        CheckButton.IsEnabled = !_checking && !busy;
        UpdateButton.IsEnabled = !_checking && !busy;
    }

    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync();
    }

    internal async Task CheckForUpdatesAsync()
    {
        if (!CheckButton.IsEnabled || !UpdatePolicy.GitHubUpdatesEnabled) return;
        _checking = true;
        CheckButton.IsEnabled = false;
        UpdateButton.IsEnabled = false;
        UpdateStatusText.Text = Strings.UpdateChecking;
        try
        {
            if (CheckForUpdatesRequested is { } check) await check();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("WinMon About update check: {0}", ex.Message);
            if (!_closed) UpdateStatusText.Text = Strings.UpdateFailed;
        }
        finally
        {
            _checking = false;
            CheckButton.IsEnabled = !_updateBusy;
            UpdateButton.IsEnabled = !_updateBusy;
        }
    }

    private void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (!UpdateButton.IsEnabled || !UpdatePolicy.GitHubUpdatesEnabled) return;
        Close();
        UpdateRequested?.Invoke();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnThirdPartyLicenses(object sender, RoutedEventArgs e)
    {
        new ThirdPartyLicensesWindow { Owner = this }.ShowDialog();
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = ReadLogFolder();
            if (folder is null) throw new InvalidOperationException("Logging is unavailable.");
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
                                       or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Logging.OpenFolderFailed: {0}", ex);
            MessageDialog.ShowNotice(this, Strings.OpenLogsFolderFailed, Strings.OpenLogsFolder);
        }
    }

    private void OnRepositoryNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("Could not open {0}: {1}", e.Uri, ex.Message);
        }

        e.Handled = true;
    }
}
