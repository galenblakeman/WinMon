using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Controls;

public partial class StartupAppsView : UserControl
{
    private IReadOnlyList<StartupEntry> _entries = [];
    private string _search = "";
    private bool _inventoryComplete = true;
    private StartupLoad? _load;
    private DisplayEntry? _contextRow;
    private bool _restoringFilter;

    internal event Action? RefreshRequested;
    internal event Action<string>? CopyRequested;
    internal event Action<string, string>? PropertiesRequested;
    internal event Action? ManageRequested;
    internal event Action<int>? StatusFilterChanged;

    public StartupAppsView()
    {
        InitializeComponent();
        RefreshFilterLabels();
        Rows.ContextMenu = new ContextMenu();
        Loaded += (_, _) => Strings.Text.PropertyChanged += OnLanguageChanged;
        Unloaded += (_, _) => Strings.Text.PropertyChanged -= OnLanguageChanged;
        Render();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshFilterLabels();
        Render();
    }

    internal void RestoreStatusFilter(int index)
    {
        _restoringFilter = true;
        try
        {
            StatusFilter.SelectedIndex = index is >= 0 and <= 3 ? index : 0;
        }
        finally
        {
            _restoringFilter = false;
        }
        RenderRows();
    }

    private void RefreshFilterLabels()
    {
        var selected = StatusFilter.SelectedIndex;
        _restoringFilter = true;
        try
        {
            StatusFilter.ItemsSource = new[] { Strings.AllServiceStatuses, Strings.StartupEnabled,
                Strings.Disabled, Strings.Unknown };
            StatusFilter.SelectedIndex = selected is >= 0 and <= 3 ? selected : 0;
        }
        finally
        {
            _restoringFilter = false;
        }
    }

    private void OnStatusFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringFilter || StatusFilter.SelectedIndex < 0) return;
        RenderRows(selectFirst: false);
        StatusFilterChanged?.Invoke(StatusFilter.SelectedIndex);
    }

    internal void Update(IReadOnlyList<StartupEntry> entries, bool inventoryComplete)
    {
        _entries = entries;
        _inventoryComplete = inventoryComplete;
        Render();
    }

    internal string SearchText
    {
        set
        {
            if (_search == value) return;
            _search = value;
            RenderRows();
        }
    }

    internal void UpdateLoad(StartupLoad load)
    {
        _load = load;
        Render();
    }

    private void Render()
    {
        RenderRows();
    }

    internal StartupEntry? SelectedEntry => (Rows.SelectedItem as DisplayEntry)?.Entry;
    internal Action<ContextMenu, StartupEntry>? AddAskAiMenuItems { get; set; }

    private void RenderRows(bool selectFirst = true)
    {
        var selected = (Rows.SelectedItem as DisplayEntry)?.Entry;
        var entries = _entries.Where(entry => (StatusFilter.SelectedIndex switch
            {
                1 => entry.State == StartupState.Enabled,
                2 => entry.State == StartupState.Disabled,
                3 => entry.State == StartupState.Unknown,
                _ => true
            }) && (entry.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.DisplayName.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.Publisher.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.Command.Contains(_search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Rows.ItemsSource = entries
            .Select(entry => new DisplayEntry(entry, StateText(entry.State), LoadText(entry), entry.Source switch
            {
                StartupSource.UserRun => Strings.StartupRegistryUser,
                StartupSource.MachineRun => Strings.StartupRegistryMachine,
                StartupSource.UserFolder => Strings.StartupFolderUser,
                _ => Strings.StartupFolderMachine
            })).ToArray();
        var retainedSelection = Rows.Items.Cast<DisplayEntry>().FirstOrDefault(item => selected is not null &&
            item.Entry.Source == selected.Source && item.Entry.Name == selected.Name &&
            item.Entry.Location == selected.Location);
        Rows.SelectedItem = retainedSelection ?? (selectFirst ? Rows.Items.Cast<DisplayEntry>().FirstOrDefault() : null);
        var observationSummary = _load is { } observation
            ? Strings.Format(Strings.StartupObservedWindowFormat,
                (observation.Through - observation.Since).TotalSeconds)
            : Strings.StartupObserving;
        var coverage = _inventoryComplete ? Strings.StartupInventoryCoverage : Strings.StartupInventoryPartial;
        AutomationProperties.SetHelpText(Rows, $"{observationSummary} {coverage}");
        StartupPartialValue.Text = _inventoryComplete ? "" : $"{Strings.StartupPartialLabel}  ·  ";
        StartupCounts.ToolTip = _inventoryComplete ? null : Strings.StartupInventoryPartial;
        StartupTotalValue.Text = entries.Length.ToString("N0");
        StartupEnabledValue.Text = entries.Count(entry => entry.State == StartupState.Enabled).ToString("N0");
        StartupDisabledValue.Text = entries.Count(entry => entry.State == StartupState.Disabled).ToString("N0");
        StartupUnknownValue.Text = entries.Count(entry => entry.State == StartupState.Unknown).ToString("N0");
        UpdateActionBar();
    }

    private string LoadText(StartupEntry entry)
    {
        var app = _load is { } observation ? StartupLoadMatcher.Match(entry, observation.Apps) : null;
        return app is null ? Strings.MissingReading :
            Strings.Format(Strings.StartupLoadFormat, app.CpuTicks / 10_000_000d, app.IoBytes / 1_000_000d);
    }

    private static string StateText(StartupState state) => state switch
    {
        StartupState.Enabled => Strings.StartupEnabled,
        StartupState.Disabled => Strings.Disabled,
        _ => Strings.Unknown
    };

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionBar();
    }

    private void UpdateActionBar()
    {
        var row = Rows.SelectedItem as DisplayEntry;
        SelectionName.Text = row?.Name ?? Strings.StartupApps;
        SelectionIdentity.Text = row?.Identity ?? "";
        PropertiesButton.IsEnabled = row is not null;
        CopyButton.IsEnabled = row is not null;
        MoreActions.IsEnabled = row is not null;
        ActionAccent.SetResourceReference(Border.BackgroundProperty, row is null ? "Line" : "Accent");
        ActionsDrawer.Summarize(SelectionName.Text, SelectionIdentity.Text, row is not null);
    }

    private static string DetailsText(DisplayEntry row)
    {
        var entry = row.Entry;
        return $"{row.Name}{Environment.NewLine}" +
               $"{Strings.StartupRegistered}: {entry.Name}{Environment.NewLine}" +
               $"{Strings.ProcessPublisherLabel}: {(entry.Publisher.Length > 0 ? entry.Publisher : Strings.MissingReading)}{Environment.NewLine}" +
               $"{Strings.ServiceStatus}: {row.Status}{Environment.NewLine}" +
               $"{Strings.StartupObservedLoad}: {row.Load}{Environment.NewLine}" +
               $"{Strings.StartupSource}: {row.Source}{Environment.NewLine}" +
               Strings.Format(Strings.StartupCommandFormat, entry.Command, entry.Location);
    }

    private void OnProperties(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is DisplayEntry row) PropertiesRequested?.Invoke(row.Name, DetailsText(row));
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is DisplayEntry row) CopyRequested?.Invoke(DetailsText(row));
    }

    private void OnManageInWindows(object sender, RoutedEventArgs e) => ManageRequested?.Invoke();

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        _contextRow = null;
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Rows, source) is not ListBoxItem item) return;
        _contextRow = item.DataContext as DisplayEntry;
        item.IsSelected = true;
        item.Focus();
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = e.CursorLeft < 0 ? Rows.SelectedItem as DisplayEntry :
            e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Rows, source) is ListBoxItem item
                ? item.DataContext as DisplayEntry : _contextRow;
        if (row is null || !Rows.Items.Contains(row))
        {
            e.Handled = true;
            return;
        }
        Rows.SelectedItem = row;
        Rows.ContextMenu = CreateEntryMenu(row);
    }

    internal void ShowMoreActions(bool show) =>
        MoreActions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    internal ContextMenu CreateEntryMenu(DisplayEntry row) => BuildEntryMenu(row, moreOnly: false);

    internal ContextMenu? CreateMoreMenu() => Rows.SelectedItem is DisplayEntry row
        ? ActionBarMenu.WithItems(BuildEntryMenu(row, moreOnly: true)) : null;

    private void OnMoreActions(object sender, RoutedEventArgs e) =>
        ActionBarMenu.Open(MoreActions, CreateMoreMenu());

    private ContextMenu BuildEntryMenu(DisplayEntry row, bool moreOnly)
    {
        var menu = ActionBarMenu.Create();
        AddAskAiMenuItems?.Invoke(menu, row.Entry);
        if (moreOnly) return menu;
        var properties = ProcessRow.ActionItem(Strings.Properties, ButtonIcon.Info);
        properties.Click += (_, _) => PropertiesRequested?.Invoke(row.Name, DetailsText(row));
        menu.Items.Add(properties);
        var copy = ProcessRow.ActionItem(Strings.CopyDetails, ButtonIcon.Copy);
        copy.Click += (_, _) => CopyRequested?.Invoke(DetailsText(row));
        menu.Items.Add(copy);
        menu.Items.Add(new Separator());
        var manage = ProcessRow.ActionItem(Strings.StartupManageInWindows, ButtonIcon.Cog);
        manage.Click += (_, _) => ManageRequested?.Invoke();
        menu.Items.Add(manage);
        return menu;
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    internal sealed record DisplayEntry(StartupEntry Entry, string Status, string Load, string Source)
    {
        public string Name => Entry.DisplayName.Length > 0 ? Entry.DisplayName : Entry.Name;
        public string AccessibleName => $"{Name}, {Status}, {Source}";
        public string Identity => Entry.Publisher.Length > 0
            ? Entry.DisplayName.Length > 0 && !Entry.Name.Equals(Entry.DisplayName, StringComparison.CurrentCultureIgnoreCase)
                ? $"{Entry.Publisher} · {Entry.Name}"
                : Entry.Publisher
            : Entry.DisplayName.Length > 0 && !Entry.Name.Equals(Entry.DisplayName, StringComparison.CurrentCultureIgnoreCase)
                ? Entry.Name : "";
    }
}
