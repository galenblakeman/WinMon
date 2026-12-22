using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonCore.Windows.Monitoring;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Controls;

public partial class StartupAppsView : UserControl
{
    private IReadOnlyList<StartupEntry> _entries = [];
    private string _search = "";
    private bool _inventoryComplete = true;
    private IReadOnlyList<WindowsStartupSource> _unreadable = [];
    private StartupLoad? _load;
    private DisplayEntry? _contextRow;
    private bool _restoringFilter;

    internal event Action? RefreshRequested;
    internal event Action<string>? CopyRequested;
    internal event Action<string, string>? PropertiesRequested;
    internal Action<PopOutTarget>? PopOutRequested { get; set; }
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

    private void OnWindowsTasksChanged(object sender, RoutedEventArgs e) => RenderRows(selectFirst: false);

    internal void Update(IReadOnlyList<StartupEntry> entries, bool inventoryComplete,
        IReadOnlyList<WindowsStartupSource>? unreadable = null)
    {
        _entries = entries;
        _unreadable = unreadable ?? [];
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
    internal PopOutTarget? SelectedPopOutTarget =>
        Rows.SelectedItem is DisplayEntry row ? PopOutTargetFor(row) : null;
    internal Action<ContextMenu, StartupEntry>? AddAskAiMenuItems { get; set; }

    private void RenderRows(bool selectFirst = true)
    {
        var selected = (Rows.SelectedItem as DisplayEntry)?.Entry;
        var windowsTasks = _entries.Count(entry => entry.Source == WindowsStartupSource.WindowsTask);
        WindowsTasks.Content = Strings.Format(Strings.StartupWindowsTasksFormat, windowsTasks);
        WindowsTasks.Visibility = windowsTasks > 0 ? Visibility.Visible : Visibility.Collapsed;
        var entries = _entries.Where(entry => (entry.Source != WindowsStartupSource.WindowsTask ||
                                               WindowsTasks.IsChecked == true) && (StatusFilter.SelectedIndex switch
            {
                1 => entry.State == WindowsStartupState.Enabled,
                2 => entry.State == WindowsStartupState.Disabled,
                3 => entry.State == WindowsStartupState.Unknown,
                _ => true
            }) && (entry.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.DisplayName.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.Publisher.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.Command.Contains(_search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Rows.ItemsSource = entries
            .Select(entry => new DisplayEntry(entry, StateText(entry.State), LoadText(entry), SourceText(entry.Source))).ToArray();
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
        UnreadableSources.Visibility = _unreadable.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UnreadableSources.Text = Strings.Format(Strings.StartupUnreadableFormat,
            string.Join(", ", _unreadable.Select(SourceText)));
        StartupTotalValue.Text = entries.Length.ToString("N0");
        StartupEnabledValue.Text = entries.Count(entry => entry.State == WindowsStartupState.Enabled).ToString("N0");
        StartupDisabledValue.Text = entries.Count(entry => entry.State == WindowsStartupState.Disabled).ToString("N0");
        StartupUnknownValue.Text = entries.Count(entry => entry.State == WindowsStartupState.Unknown).ToString("N0");
        UpdateActionBar();
    }

    private string LoadText(StartupEntry entry)
    {
        var app = _load is { } observation ? StartupLoadMatcher.Match(entry, observation.Apps) : null;
        return app is null ? Strings.MissingReading :
            Strings.Format(Strings.StartupLoadFormat, app.CpuTicks / 10_000_000d, app.IoBytes / 1_000_000d);
    }

    private static string SourceText(WindowsStartupSource source) => source switch
    {
        WindowsStartupSource.UserRun => Strings.StartupRegistryUser,
        WindowsStartupSource.MachineRun => Strings.StartupRegistryMachine,
        WindowsStartupSource.UserRunOnce => Strings.StartupRunOnceUser,
        WindowsStartupSource.MachineRunOnce => Strings.StartupRunOnceMachine,
        WindowsStartupSource.UserFolder => Strings.StartupFolderUser,
        WindowsStartupSource.MachineFolder => Strings.StartupFolderMachine,
        WindowsStartupSource.ScheduledTask => Strings.StartupScheduledTask,
        WindowsStartupSource.WindowsTask => Strings.StartupWindowsTask,
        WindowsStartupSource.PackagedApp => Strings.StartupPackagedApp,
        _ => Strings.Unknown
    };

    private static string StateText(WindowsStartupState state) => state switch
    {
        WindowsStartupState.Enabled => Strings.StartupEnabled,
        WindowsStartupState.Disabled => Strings.Disabled,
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

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        _contextRow = ActionBarMenu.SelectClickedRow<DisplayEntry>(Rows, e);
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = ActionBarMenu.MenuRow(Rows, e, _contextRow);
        if (row is null || !Rows.Items.Contains(row))
        {
            e.Handled = true;
            return;
        }
        Rows.SelectedItem = row;
        Rows.ContextMenu = CreateEntryMenu(row);
    }

    internal ContextMenu CreateEntryMenu(DisplayEntry row) => BuildEntryMenu(row, moreOnly: false);

    internal ContextMenu CreateMoreMenu() => BuildEntryMenu(Rows.SelectedItem as DisplayEntry, moreOnly: true);

    private void OnMoreActions(object sender, RoutedEventArgs e) =>
        ActionBarMenu.Open(MoreActions, CreateMoreMenu());

    private ContextMenu BuildEntryMenu(DisplayEntry? row, bool moreOnly)
    {
        var menu = ActionBarMenu.Create();
        if (row is not null) AddAskAiMenuItems?.Invoke(menu, row.Entry);
        if (!moreOnly && row is not null)
        {
            var properties = ProcessRow.ActionItem(Strings.Properties, ButtonIcon.Info);
            properties.Click += (_, _) => PropertiesRequested?.Invoke(row.Name, DetailsText(row));
            menu.Items.Add(properties);
            var copy = ProcessRow.ActionItem(Strings.CopyDetails, ButtonIcon.Copy);
            copy.Click += (_, _) => CopyRequested?.Invoke(DetailsText(row));
            menu.Items.Add(copy);
            menu.Items.Add(new Separator());
        }
        if (row is not null && PopOutRequested is { } popOut && PopOutTargetFor(row) is { } target)
        {
            var item = ProcessRow.ActionItem(Strings.PopOutMonitor, ButtonIcon.Compact);
            item.Click += (_, _) => popOut(target);
            menu.Items.Add(item);
        }
        var manage = ProcessRow.ActionItem(Strings.StartupManageInWindows, ButtonIcon.Cog);
        manage.Click += (_, _) => ManageRequested?.Invoke();
        menu.Items.Add(manage);
        return menu;
    }

    private static PopOutTarget? PopOutTargetFor(DisplayEntry row)
    {
        try
        {
            var path = StartupInventory.ResolveExecutableCandidate(row.Entry.Command);
            return path is not null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                   Path.IsPathFullyQualified(path)
                ? PopOutTarget.ForApp(path, row.Name, Path.GetFileName(path))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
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
