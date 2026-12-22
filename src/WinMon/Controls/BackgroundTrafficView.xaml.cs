using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

internal sealed record BackgroundTrafficOptions(ConnectionSort Sort, int TopCount, string Search);

/// <summary>Per-app traffic that background collection recorded, shown in Connections for its Background periods.</summary>
public partial class BackgroundTrafficView
{
    private BackgroundTrafficFrame? _frame;
    private BackgroundTrafficOptions? _options;
    private CultureInfo? _culture;
    private BackgroundTrafficRow[] _all = [];
    private BackgroundTrafficRow? _contextRow;
    private string? _selectedKey;
    private bool _refreshing;

    internal event Action? SelectionChanged;
    internal event Action<BackgroundTrafficRow>? PropertiesRequested;
    internal event Action<BackgroundTrafficRow>? CopyRequested;
    internal event Action<ProcessUsage>? UsageRequested;
    internal event Action<SettingsSection>? SettingsRequested;
    internal Func<ProcessUsage, bool>? CanShowInUsage { get; set; }

    public BackgroundTrafficView()
    {
        InitializeComponent();
        Rows.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || SelectedRow is not { } row) return;
            PropertiesRequested?.Invoke(row);
            e.Handled = true;
        };
        Rows.ContextMenu = new ContextMenu();
        Rows.PreviewMouseRightButtonDown += (_, e) =>
            _contextRow = ActionBarMenu.SelectClickedRow<BackgroundTrafficRow>(Rows, e);
        Rows.ContextMenuOpening += (_, e) =>
        {
            if (ActionBarMenu.MenuRow(Rows, e, _contextRow) is { } row) Rows.ContextMenu = CreateMenu(row, false);
            else e.Handled = true;
        };
    }

    internal BackgroundTrafficRow? SelectedRow => Rows.SelectedItem as BackgroundTrafficRow;
    internal IReadOnlyList<BackgroundTrafficRow> DisplayedRows { get; private set; } = [];

    internal void Update(BackgroundTrafficFrame frame, BackgroundTrafficOptions options)
    {
        var rebuild = !ReferenceEquals(_frame, frame) || !Equals(_culture, Strings.Culture);
        if (!rebuild && _options == options) return;
        (_frame, _options, _culture) = (frame, options, Strings.Culture);
        if (rebuild) _all = BackgroundTrafficRow.Build(frame);
        ShowRows(options);
        SetupPrompt.Visibility = frame.Issue is null ? Visibility.Collapsed : Visibility.Visible;
        SetupMessage.Text = frame.Issue switch
        {
            "networkServiceNotInstalled" => Strings.BackgroundTrafficNoNetwork,
            "networkServiceUpdateRequired" => Strings.BackgroundTrafficNetworkUpdate,
            _ => Strings.BackgroundTrafficNoCollection
        };
        CoverageText.Text = Coverage;
        CoverageText.Visibility = CoverageText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Headers.Visibility = _all.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        Notice.Text = DisplayedRows.Count > 0 ? "" :
            frame.Failed || frame.Result is { FilesRead: 0, FilesDamaged: > 0 } ? Strings.BackgroundTrafficReadFailed :
            frame.Result is null ? Strings.BackgroundTrafficLoading :
            _all.Length > 0 ? Strings.BackgroundTrafficNoMatches : Strings.AiBackgroundTrafficNone;
        Notice.Visibility = Notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionChanged?.Invoke();
    }

    /// <summary>How much of the period was recorded and whose apps it covers; empty when nothing was recorded.</summary>
    internal string Coverage => _frame is { Result: { Period.Hours: > 0 } result } frame
        ? string.Join(" ", new[]
        {
            Strings.Format(Strings.BackgroundTrafficCoverage, 100 * frame.Coverage),
            result.Period.IncompleteHours > 0 ? Strings.BackgroundTrafficIncomplete : "",
            result.FilesUnreadable > 0 ? Strings.AiBackgroundTrafficOtherAccounts : ""
        }.Where(text => text.Length > 0))
        : "";

    private void ShowRows(BackgroundTrafficOptions options)
    {
        var matches = _all.Where(row => options.Search.Length == 0 ||
                                        row.Name.Contains(options.Search, StringComparison.CurrentCultureIgnoreCase) ||
                                        row.App.Name.Contains(options.Search, StringComparison.OrdinalIgnoreCase) ||
                                        row.Path.Contains(options.Search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.IsOther)
            .ThenByDescending(row => options.Sort == ConnectionSort.Sent ? row.App.SentBytes : row.App.ReceivedBytes)
            .ThenByDescending(row => BackgroundTrafficRow.Bytes(row.App))
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase);
        DisplayedRows = (options.TopCount == 0 ? matches : matches.Take(options.TopCount)).ToArray();
        foreach (var row in DisplayedRows)
            if (row.Icon is null && !row.IsOther) row.LoadIcon();
        _refreshing = true;
        try
        {
            Rows.ItemsSource = DisplayedRows;
            Rows.SelectedItem = DisplayedRows.FirstOrDefault(row => row.App.Key == _selectedKey);
        }
        finally
        {
            _refreshing = false;
        }
    }

    internal ContextMenu CreateMenu(BackgroundTrafficRow row, bool moreOnly)
    {
        var menu = ActionBarMenu.Create();
        if (!moreOnly)
        {
            Add(Strings.Properties, ButtonIcon.Info, true, () => PropertiesRequested?.Invoke(row));
            Add(Strings.CopyDetails, ButtonIcon.Copy, true, () => CopyRequested?.Invoke(row));
        }

        var process = new ProcessUsage(0, 0, row.App.Name, 0) { ImagePath = row.Path };
        Add(Strings.ShowInUsage, ButtonIcon.History, row.Path.Length > 0 && CanShowInUsage?.Invoke(process) == true,
            () => UsageRequested?.Invoke(process));
        return menu;

        void Add(string header, System.Windows.Media.Geometry icon, bool enabled, Action action)
        {
            var item = ProcessRow.ActionItem(header, icon);
            item.IsEnabled = enabled;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _selectedKey = SelectedRow?.App.Key;
        SelectionChanged?.Invoke();
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Rows, source) is not null && SelectedRow is { } row)
            PropertiesRequested?.Invoke(row);
    }

    private void OnSetup(object sender, RoutedEventArgs e)
    {
        SettingsRequested?.Invoke(_frame?.Issue is "networkServiceNotInstalled" or "networkServiceUpdateRequired"
            ? SettingsSection.ProcessTraffic
            : SettingsSection.BackgroundCollection);
    }

    private void OnRowsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        ActionBarMenu.MatchHeaders(e, HeaderScroller, Headers);
        HeaderScroller.ScrollToHorizontalOffset(e.HorizontalOffset);
    }
}
