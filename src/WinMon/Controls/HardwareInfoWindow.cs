using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WinMon.Monitoring;

namespace WinMon.Controls;

/// <summary>Hardware inventory and snapshot actions.</summary>
internal sealed partial class HardwareInfoWindow : Window
{
    private readonly Action<string> _copyToClipboard;
    private readonly Func<IReadOnlyList<WindowsHardwareInfo.Section>> _readHardware;
    private string _snapshotText = "";
    private bool _closed;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => _ready.Task;

    internal HardwareInfoWindow(Action<string>? copyToClipboard = null,
        Func<IReadOnlyList<WindowsHardwareInfo.Section>>? readHardware = null)
    {
        InitializeComponent();
        _copyToClipboard = copyToClipboard ??
                           (text => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true));
        _readHardware = readHardware ?? WindowsHardwareInfo.Read;
        WindowTheme.Attach(this);
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _closed = true;
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        CopyInformation();
    }

    private async Task RefreshAsync()
    {
        if (!RefreshButton.IsEnabled) return;
        RefreshButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        CopyButton.Content = Strings.Copy;
        _snapshotText = "";
        SnapshotNote.Text = Strings.ReadingHardwareInformation;
        Sections.Children.Clear();
        Sections.Children.Add(new TextBlock { Text = Strings.ReadingHardwareInformation });
        try
        {
            var sections = await Task.Run(_readHardware);
            var capturedAt = DateTimeOffset.Now;
            if (_closed) return;
            Sections.Children.Clear();
            foreach (var section in sections)
            {
                var details = new TextBox
                {
                    Text = section.Details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 20)
                };
                details.SetResourceReference(BackgroundProperty, "Surface");
                details.SetResourceReference(ForegroundProperty, "Text");
                AutomationProperties.SetName(details, section.Name);
                var content = new StackPanel();
                content.Children.Add(details);
                var expander = new Expander
                {
                    Header = section.Name, Tag = section.Summary, Content = content,
                    IsExpanded = section == sections[0]
                };
                AutomationProperties.SetHelpText(expander, section.Summary);
                Sections.Children.Add(expander);
                if (section.Items is not { Count: > 0 }) continue;
                details.Margin = new Thickness(0, 0, 0, 8);
                var items = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
                foreach (var item in section.Items)
                {
                    var title = new TextBlock
                        { Text = item.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                    var text = new TextBox
                    {
                        Text = item.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                        BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Margin = new Thickness(0, 4, 0, 8)
                    };
                    text.SetResourceReference(BackgroundProperty, "Surface");
                    text.SetResourceReference(ForegroundProperty, "Text");
                    AutomationProperties.SetName(text, item.Name);
                    items.Children.Add(title);
                    items.Children.Add(text);
                }

                content.Children.Add(items);
            }

            _snapshotText = HardwareInfoText.Format(sections, capturedAt);
            SnapshotNote.Text = Strings.Format(Strings.HardwareSnapshotTime, capturedAt);
            CopyButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Trace.TraceError("Hardware information failed: {0}", ex);
            if (!_closed)
            {
                Sections.Children.Clear();
                SnapshotNote.Text = Strings.SnapshotUnavailableTryRefresh;
                Sections.Children.Add(new TextBlock
                    { Text = Strings.HardwareInformationCouldNotBeReadTryRefresh, TextWrapping = TextWrapping.Wrap });
            }
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            _ready.TrySetResult();
        }
    }

    private void CopyInformation()
    {
        if (!CopyButton.IsEnabled || _snapshotText.Length == 0) return;
        try
        {
            _copyToClipboard(_snapshotText);
            CopyButton.Content = Strings.Copied;
        }
        catch (ExternalException ex)
        {
            Trace.TraceWarning("Could not copy hardware information: {0}", ex.Message);
            CopyButton.Content = Strings.Copy;
            MessageDialog.ShowNotice(this, Strings.TheClipboardIsUnavailableTryCopyAgain, Strings.CopyInformation);
        }
    }
}