using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Controls;

public partial class StartupAppsView : UserControl
{
    private IReadOnlyList<StartupEntry> _entries = [];
    private string _search = "";
    private (DateTimeOffset Timestamp, TimeSpan Duration)? _boot;
    private bool _inventoryComplete = true;
    private StartupLoad? _load;

    internal event Action? RefreshRequested;

    public StartupAppsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Strings.Text.PropertyChanged += OnLanguageChanged;
        Unloaded += (_, _) => Strings.Text.PropertyChanged -= OnLanguageChanged;
        Render();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Render();

    internal void Update(IReadOnlyList<StartupEntry> entries,
        bool inventoryComplete,
        (DateTimeOffset Timestamp, TimeSpan Duration)? boot)
    {
        _entries = entries;
        _inventoryComplete = inventoryComplete;
        _boot = boot;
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
        BootSummary.Text = _boot is { } boot
            ? Strings.Format(Strings.StartupBootFormat, boot.Duration.TotalSeconds, boot.Timestamp.ToLocalTime())
            : Strings.StartupBootUnavailable;
        Coverage.Text = _inventoryComplete ? Strings.StartupInventoryCoverage : Strings.StartupInventoryPartial;
        ObservationSummary.Text = _load is { } observation
            ? Strings.Format(Strings.StartupObservedWindowFormat,
                (observation.Through - observation.Since).TotalSeconds)
            : Strings.StartupObserving;
        RenderRows();
    }

    private void RenderRows()
    {
        var selected = (Rows.SelectedItem as DisplayEntry)?.Entry;
        Rows.ItemsSource = _entries.Where(entry => entry.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                                  entry.Command.Contains(_search, StringComparison.CurrentCultureIgnoreCase))
            .Select(entry => new DisplayEntry(entry, Strings.StartupRegistered, LoadText(entry), entry.Source switch
            {
                StartupSource.UserRun => Strings.StartupRegistryUser,
                StartupSource.MachineRun => Strings.StartupRegistryMachine,
                StartupSource.UserFolder => Strings.StartupFolderUser,
                _ => Strings.StartupFolderMachine
            })).ToArray();
        Rows.SelectedItem = Rows.Items.Cast<DisplayEntry>().FirstOrDefault(item => item.Entry == selected)
                            ?? Rows.Items.Cast<DisplayEntry>().FirstOrDefault();
        if (Rows.Items.Count == 0) Details.Text = Strings.StartupNoEntries;
    }

    private string LoadText(StartupEntry entry)
    {
        var app = _load is { } observation ? StartupLoadMatcher.Match(entry, observation.Apps) : null;
        return app is null ? Strings.MissingReading :
            Strings.Format(Strings.StartupLoadFormat, app.CpuTicks / 10_000_000d, app.IoBytes / 1_000_000d);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Details.Text = Rows.SelectedItem is DisplayEntry item
            ? Strings.Format(Strings.StartupCommandFormat, item.Entry.Command, item.Entry.Location)
            : Rows.Items.Count == 0 ? Strings.StartupNoEntries : "";
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private sealed record DisplayEntry(StartupEntry Entry, string Status, string Load, string Source)
    {
        public string Name => Entry.Name;
    }
}
