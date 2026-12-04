using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace WinMon.Preferences;

internal sealed partial class CustomPaletteLibrary : UserControl
{
    internal CustomPaletteLibrary()
    {
        InitializeComponent();
    }

    internal event Action? NewRequested;
    internal event Action? ImportRequested;
    internal event Action? ExportAllRequested;
    internal event Action<NamedChartPalette>? EditRequested;
    internal event Action<NamedChartPalette, Button>? MenuRequested;

    internal IReadOnlyList<Row> Entries { get; private set; } = [];

    internal void Update(IReadOnlyList<NamedChartPalette> entries, string applied, string selected)
    {
        Entries = entries.Select(entry => new Row(entry,
            entry.Selection == selected && selected != applied ? Strings.PaletteSelectedForCharts :
            entry.Selection == applied ? Strings.PaletteInUse : "")).ToArray();
        Rows.ItemsSource = Entries;
        PaletteTable.Visibility = Entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyMessage.Visibility = Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ExportAllButton.IsEnabled = Entries.Count != 0;
    }

    internal void FocusPalette(Guid id)
    {
        UpdateLayout();
        var row = Entries.FirstOrDefault(entry => entry.Entry.Id == id);
        if (row is not null && Rows.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter container &&
            container.ContentTemplate.FindName("EditButton", container) is Button button)
        {
            button.BringIntoView();
            button.Focus();
        }
        else
        {
            NewButton.Focus();
        }
    }

    internal void ShowStatus(string message)
    {
        StatusMessage.Text = message;
        StatusMessage.Visibility = Visibility.Visible;
        UIElementAutomationPeer.FromElement(StatusMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        NewRequested?.Invoke();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        ImportRequested?.Invoke();
    }

    private void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        ExportAllRequested?.Invoke();
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row }) EditRequested?.Invoke(row.Entry);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row } button) MenuRequested?.Invoke(row.Entry, button);
    }

    internal sealed record Row(NamedChartPalette Entry, string Status)
    {
        public string EditLabel => Strings.Format(Strings.PaletteEditNamed, Entry.Name);
        public string MoreLabel => Strings.Format(Strings.PaletteMoreNamed, Entry.Name);

        public string[] Swatches { get; } =
            ChartPalettes.InDisplayOrder<string>([.. Entry.Colors.ResourceColors(), Entry.Colors.Temperature]);
    }
}