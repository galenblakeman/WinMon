// Pinned and ranked rows deliberately enumerate an in-memory, repeatable group query separately.
// ReSharper disable PossibleMultipleEnumeration

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

public partial class ServicesView
{
    private string _searchText = string.Empty;

    internal string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value) return;
            _searchText = value;
            RefreshRows();
        }
    }

    private readonly ObservableCollection<ServiceDisplayRow> _rows = [];
    private readonly Dictionary<string, ServiceDisplayRow> _spareRows = [];
    private readonly HashSet<string> _expanded = [];
    private readonly Dictionary<string, int> _pins = new(StringComparer.OrdinalIgnoreCase);
    private ServiceFrame? _frame;
    private IReadOnlyList<ServiceFrame> _history = [];
    private bool _historical, _busy, _ready, _refreshing;
    private string? _error;
    private bool? _wideActionBar;
    private ActionSelection? _actionSelection;
    private ServiceDisplayRow? _actionRow;
    internal ServiceDisplayRow? SelectedService => _actionRow;
    internal Action<ContextMenu, ServiceDisplayRow>? AddAskAiMenuItems { get; set; }
    internal Action<ServiceObservation, bool>? PopOutRequested { get; set; }
    private ServiceDisplayRow? _contextRow;

    internal bool ActionsHidden
    {
        get => ActionsDrawer.Collapsed;
        set => ActionsDrawer.SetCollapsed(value);
    }

    internal event Action<bool>? ActionsHiddenChanged;

    private sealed record ActionSelection(string? ServiceName, string RowKey);

    internal event Action<ProcessUsage>? ProcessRequested;
    internal event Action<string, string>? PropertiesRequested;
    internal event Action<string>? CaptureRuleRequested;
    internal event Action<string>? CopyRequested;
    internal event Action? FiltersChanged;

    internal int SortColumn => Sort.SelectedIndex;
    internal int StatusFilterIndex => StatusFilter.SelectedIndex;
    internal bool IncludeWorkers => Workers.IsChecked == true;

    internal void RestoreFilters(int sort, int status, bool workers)
    {
        _ready = false;
        Sort.SelectedIndex = sort >= 0 && sort < Sort.Items.Count ? sort : 0;
        StatusFilter.SelectedIndex = status is >= 0 and <= 2 ? status : 0;
        Workers.IsChecked = workers;
        _ready = true;
        RefreshRows();
    }

    internal event Action? PinsChanged;
    internal event Action<bool>? PinnedOnlyChanged;

    internal string[] SavedPins => _pins.OrderBy(pin => pin.Value).Select(pin => pin.Key).ToArray();

    internal bool PinnedOnly
    {
        get => PinnedOnlyCheckBox.IsChecked == true;
        set => PinnedOnlyCheckBox.IsChecked = value;
    }

    internal void RestorePins(IEnumerable<string>? names)
    {
        _pins.Clear();
        foreach (var name in PreferenceStore.NormalizeServicePins(names)) _pins.Add(name, _pins.Count);
        RefreshRows();
    }

    private int PinOrder(ServiceGroup group)
    {
        if (_pins.Count == 0) return int.MaxValue;
        var order = int.MaxValue;
        foreach (var service in group.Services)
            if (_pins.TryGetValue(service.Name, out var index))
                order = Math.Min(order, index);
        return order;
    }

    internal void TogglePin(ServiceDisplayRow row)
    {
        if (!_rows.Contains(row) || !row.CanPin) return;
        var names = row.Service is { } service ? new[] { service.Name } : row.Group.Services.Select(s => s.Name);
        var remove = row.Pinned;
        var order = _pins.Count == 0 ? 0 : _pins.Values.Max() + 1;
        foreach (var name in names)
            if (remove) _pins.Remove(name);
            else _pins.TryAdd(name, order++);
        RefreshRows();
        PinsChanged?.Invoke();
    }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ServiceDisplayRow row } button)
        {
            var focused = button.IsKeyboardFocusWithin;
            TogglePin(row);
            if (focused && !_rows.Contains(row)) PinnedOnlyCheckBox.Focus();
        }

        e.Handled = true;
    }

    private void OnPinnedOnlyChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshRows();
        PinnedOnlyChanged?.Invoke(PinnedOnly);
    }

    private int _topServiceCount = 20;

    internal int TopServiceCount
    {
        get => _topServiceCount;
        set
        {
            var count = TopCountChoices.IsSupported(value) ? value : 20;
            if (_topServiceCount == count) return;
            var includeNameSort = _topServiceCount == 0 || count == 0;
            _topServiceCount = count;
            if (includeNameSort)
            {
                var sort = SortColumn;
                RefreshSortChoices();
                if (sort != SortColumn) FiltersChanged?.Invoke();
            }

            RefreshRows();
        }
    }

    internal event Action<ServiceObservation, ProcessUsage?, string>? ActionRequested;

    public ServicesView()
    {
        InitializeComponent();
        ActionsDrawer.CollapsedChanged += hidden => ActionsHiddenChanged?.Invoke(hidden);
        foreach (var header in new[] { CpuHeader, MemoryHeader, IoHeader })
        {
            header.MouseEnter += (_, _) => header.TextDecorations = TextDecorations.Underline;
            header.MouseLeave += (_, _) => header.TextDecorations = null;
        }

        Rows.ItemsSource = _rows;
        Rows.ContextMenu = new ContextMenu();
        RefreshLabels();
        _ready = true;
        Strings.Text.PropertyChanged += OnLanguageChanged;
        Unloaded += (_, _) => Strings.Text.PropertyChanged -= OnLanguageChanged;
        Loaded += (_, _) =>
        {
            Strings.Text.PropertyChanged -= OnLanguageChanged;
            Strings.Text.PropertyChanged += OnLanguageChanged;
            ArrangeActionBar();
        };
        SizeChanged += (_, _) => { ArrangeActionBar(); };
        ActionControls.SizeChanged += (_, _) => ArrangeActionBar();
        RefreshRows();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshLabels();
        RefreshRows();
        foreach (var row in _rows) row.RefreshPinLabels();
        ArrangeActionBar();
    }

    private void ArrangeActionBar()
    {
        if (!_ready || ContentColumn.ActualWidth <= 0) return;
        ActionControls.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var wide = ContentColumn.ActualWidth >=
                   ActionControls.DesiredSize.Width - ActionDrawer.CollapseButtonSpace + 264;
        if (_wideActionBar == wide) return;
        _wideActionBar = wide;
        ActionBarGrid.ColumnDefinitions[1].Width = wide ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(ActionControls, wide ? 0 : 1);
        Grid.SetColumn(ActionControls, wide ? 1 : 0);
        ActionControls.Margin = wide ? new Thickness() : new Thickness(0, 6, 0, 0);
    }

    private void RefreshLabels()
    {
        var status = StatusFilter.SelectedIndex;
        var sort = Sort.SelectedIndex;
        var ready = _ready;
        _ready = false;
        StatusFilter.ItemsSource = new[] { Strings.AllServiceStatuses, Strings.ServiceRunning, Strings.ServiceStopped };
        StatusFilter.SelectedIndex = Math.Max(0, status);
        Sort.ItemsSource = SortChoices();
        Sort.SelectedIndex = sort >= 0 && sort < Sort.Items.Count ? sort : 0;
        _ready = ready;
    }

    private string[] SortChoices()
    {
        return TopServiceCount == 0
            ? [Strings.CPU, Strings.Memory, Strings.IO, Strings.ServiceName]
            : [Strings.CPU, Strings.Memory, Strings.IO];
    }

    private void RefreshSortChoices()
    {
        var sort = Sort.SelectedIndex;
        _ready = false;
        Sort.ItemsSource = SortChoices();
        Sort.SelectedIndex = sort >= 0 && sort < Sort.Items.Count ? sort : 0;
        _ready = true;
    }

    internal void Update(ServiceFrame? frame, IReadOnlyList<ServiceFrame> history, bool historical)
    {
        _frame = frame;
        _history = history;
        _historical = historical;
        RefreshRows();
    }

    internal void SetBusy(bool busy, string? error = null)
    {
        _busy = busy;
        _error = error;
        RefreshRows();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        FiltersChanged?.Invoke();
        RefreshRows();
    }

    private void OnRankHeader(object sender, MouseButtonEventArgs e)
    {
        Sort.SelectedIndex = ReferenceEquals(sender, CpuHeader) ? 0 : ReferenceEquals(sender, MemoryHeader) ? 1 : 2;
        e.Handled = true;
    }

    private void UpdateRankHeaders()
    {
        (TextBlock Header, string Label)[] headers =
            [(CpuHeader, Strings.CPU), (MemoryHeader, Strings.Memory), (IoHeader, Strings.IO)];
        for (var i = 0; i < headers.Length; i++)
        {
            var (header, label) = headers[i];
            var active = Sort.SelectedIndex == i;
            header.Text = active ? label + " ▾" : label;
            header.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            header.ToolTip = $"{Strings.ServiceSort} {label}";
            // Each new resource reference is resolved again, so set one only when the heading changes state.
            if (header.Tag is bool shown && shown == active) continue;
            header.Tag = active;
            header.SetResourceReference(TextBlock.ForegroundProperty, active ? "Text" : "Muted");
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _actionRow = Rows.SelectedItem as ServiceDisplayRow;
        _actionSelection = _actionRow is { } row ? new ActionSelection(row.Service?.Name, row.Key) : null;
        UpdateButtons();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroll || scroll.ViewportWidth <= 0) return;
        // Match the row viewport, including the vertical scrollbar gutter, at every horizontal offset.
        HeaderScroll.Width = scroll.ViewportWidth;
        ColumnHeaders.Width = Math.Max(ColumnHeaders.MinWidth,
            scroll.ViewportWidth - ColumnHeaders.Margin.Left - ColumnHeaders.Margin.Right);
        HeaderScroll.ScrollToHorizontalOffset(e.HorizontalOffset);
    }

    private void OnExpand(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ServiceDisplayRow row) return;
        if (!_expanded.Add(row.Key)) _expanded.Remove(row.Key);
        RefreshRows();
    }

    internal void ExpandAll()
    {
        if (_frame is null) return;
        foreach (var group in _frame.Groups) _expanded.Add(group.Key);
        RefreshRows();
    }

    internal void ExpandGroup(string key)
    {
        _expanded.Add(key);
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (!_ready) return;
        UpdateRankHeaders();
        _refreshing = true;
        try
        {
            var old = _rows.ToDictionary(r => r.Key);
            foreach (var (key, spare) in _spareRows) old.TryAdd(key, spare);
            var desired = new List<ServiceDisplayRow>();
            var groups = _frame?.Groups ?? [];
            var workers = Workers.IsChecked == true;
            var ranking = ServiceRanking.Build(_history, workers);
            var moments = _history.Select(f => f.Sample).ToArray();
            // Expansion state is session-local and bounded to retained service lifetimes.
            _expanded.RemoveWhere(k => !Retained(k));
            var query = SearchText.Trim();
            var filtered = groups.Where(g => Matches(g, query) && StatusFilter.SelectedIndex switch
            {
                1 => g.Services.Any(s => s.State == 4),
                2 => g.Services.Any(s => s.State == 1),
                _ => true
            });
            var ordered = Sort.SelectedIndex switch
            {
                1 => filtered.OrderByDescending(g => RankedMetrics(g).PrivateBytes),
                2 => filtered.OrderByDescending(g => RankedMetrics(g).Io),
                3 when TopServiceCount == 0 => filtered.OrderBy(g => g.Services[0].DisplayName,
                    StringComparer.CurrentCultureIgnoreCase),
                _ => filtered.OrderByDescending(g => RankedMetrics(g).Cpu)
            };
            var scale = GraphScale(workers);
            var sorted = ordered.ThenBy(g => g.Services[0].DisplayName, StringComparer.CurrentCultureIgnoreCase);
            var pinned = _pins.Count == 0
                ? []
                : filtered.Where(g => PinOrder(g) != int.MaxValue)
                    .OrderBy(PinOrder).ToArray();
            var ranked = UnpinnedRanks(sorted);
            foreach (var group in pinned.Concat(ranked))
            {
                Add(group.Key, group, null, null, false, true);
                if (!_expanded.Contains(group.Key)) continue;
                AddExpandedRows(group);
            }

            PublishRows(desired, old, groups);
            RefreshStatus();

            ServiceMetrics RankedMetrics(ServiceGroup group)
            {
                return ranking.Groups.GetValueOrDefault(group.Key) ?? ServiceMetrics.None;
            }

            // Newest first: an expanded group is almost always in the latest frame.
            bool Retained(string key)
            {
                for (var i = _history.Count - 1; i >= 0; i--)
                    if (_history[i].Index.IndexOf(key) >= 0)
                        return true;
                return false;
            }

            void Add(string key, ServiceGroup group, ProcessUsage? process, ServiceObservation? service, bool child,
                bool header)
            {
                if (!old.TryGetValue(key, out var row)) row = new ServiceDisplayRow(key);
                var metrics = service is not null && group.Shared ? ServiceMetrics.None :
                    process is null ? RankedMetrics(group) :
                    ranking.Processes.GetValueOrDefault((process.ProcessId, process.CreationTicks)) ??
                    ServiceMetrics.None;
                row.Update(group, process, service, child, header, _expanded.Contains(group.Key), workers, metrics);
                var isPinned = process is null && (service is not null
                    ? _pins.ContainsKey(service.Name)
                    : PinOrder(group) != int.MaxValue);
                row.UpdatePin(process is null, isPinned, header && isPinned,
                    header && pinned.Length > 0 && ranked.Length > 0 && ReferenceEquals(group, ranked[0])
                        ? Strings.Format(Strings.RankedByMetric, Sort.SelectedItem)
                        : "");
                UpdateRowGraph(row, group, process, service, workers, moments, scale);
                desired.Add(row);
            }

            void AddExpandedRows(ServiceGroup group)
            {
                if (group.Shared)
                    foreach (var service in group.Services.OrderBy(s => s.DisplayName,
                                 StringComparer.CurrentCultureIgnoreCase))
                        Add(group.Key + ":service:" + service.Name, group, null, service, true, false);
                var processes = Workers.IsChecked == true ? group.Processes :
                    group.Host is null ? [] : new[] { group.Host };
                foreach (var process in processes.OrderBy(p => p == group.Host ? 0 : 1)
                             .ThenByDescending(p =>
                                 ranking.Processes.GetValueOrDefault((p.ProcessId, p.CreationTicks))?.Cpu))
                {
                    if (group is { Shared: true, Processes.Count: 1 } && process == group.Host) continue;
                    Add($"process:{process.ProcessId}:{process.CreationTicks}", group, process, null, true, false);
                }
            }
        }
        finally
        {
            _refreshing = false;
            UpdateButtons();
        }
    }

    private ServiceGroup[] UnpinnedRanks(IEnumerable<ServiceGroup> sorted)
    {
        if (PinnedOnly) return [];
        var candidates = _pins.Count == 0 ? sorted : sorted.Where(group => PinOrder(group) == int.MaxValue);
        return TopCountChoices.Limit(candidates, TopServiceCount).ToArray();
    }

    private double GraphScale(bool workers)
    {
        var peak = 0d;
        foreach (var past in _history)
            if (past.Index.PeakCpu(workers) is var busiest && busiest > peak)
                peak = busiest;
        return Math.Max(1, peak * 1.1);
    }

    private void UpdateRowGraph(ServiceDisplayRow row, ServiceGroup group, ProcessUsage? process,
        ServiceObservation? service, bool workers, MonitorSample[] moments, double scale)
    {
        var identity = process ?? group.Host;
        if (service is not null || identity is null)
        {
            row.Graph.Visibility = Visibility.Hidden;
            return;
        }

        var values = row.GraphValues(_history.Count);
        for (var i = 0; i < values.Length; i++)
        {
            var frame = _history[i];
            values[i] = null;
            if (!frame.Available || frame.Index.IndexOf(group.Key) is not (var position and >= 0)) continue;
            values[i] = process is null
                ? frame.Index.Metrics(position, workers).Cpu
                : FindProcessCpu(frame.Groups[position].Processes, process);
        }

        row.Graph.SetProcessData(new ProcessGraphData(moments, values, scale), 120, identity);
        row.Graph.Visibility = Visibility.Visible;
    }

    private static double? FindProcessCpu(IReadOnlyList<ProcessUsage> processes, ProcessUsage identity)
    {
        for (var i = 0; i < processes.Count; i++)
        {
            var candidate = processes[i];
            if (candidate.ProcessId == identity.ProcessId && candidate.CreationTicks == identity.CreationTicks)
                return candidate.CpuPercent;
        }

        return null;
    }

    private static bool Matches(ServiceGroup group, string query)
    {
        return query.Length == 0 ||
               group.Services.Any(s =>
                   s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   s.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)) ||
               group.Processes.Any(p =>
                   p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || p.ProcessId
                       .ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal));
    }

    private void RefreshActionSelection(IReadOnlyList<ServiceGroup> groups)
    {
        var previous = _actionRow;
        _actionRow = null;
        if (_actionSelection is not { } selection || _frame?.Available != true) return;
        // Service selection follows its SCM name across status/host changes. Process and shared-host
        // selections remain bound to the original process lifetime encoded in their row key.
        foreach (var group in groups)
        {
            ServiceObservation? service = null;
            ProcessUsage? process = null;
            string key;
            bool header;
            if (selection.ServiceName is { } name)
            {
                service = group.Services.FirstOrDefault(s =>
                    string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                if (service is null) continue;
                header = !group.Shared;
                key = header ? group.Key : group.Key + ":service:" + service.Name;
            }
            else if (selection.RowKey == group.Key)
            {
                header = true;
                key = group.Key;
            }
            else
            {
                process = group.Processes.FirstOrDefault(p =>
                    $"process:{p.ProcessId}:{p.CreationTicks}" == selection.RowKey);
                if (process is null) continue;
                header = false;
                key = selection.RowKey;
            }

            _actionRow = _rows.FirstOrDefault(r => r.Key == key);
            if (_actionRow is null)
            {
                _actionRow = previous?.Key == key ? previous : new ServiceDisplayRow(key);
                _actionRow.Update(group, process, header ? null : service, !header, header,
                    _expanded.Contains(group.Key),
                    Workers.IsChecked == true, new ServiceMetrics(null, null, null));
            }

            _actionSelection = selection with { RowKey = key };
            return;
        }

        _actionSelection = null;
    }

    private void UpdateButtons()
    {
        var row = _actionRow;
        Properties.IsEnabled = row is not null && _frame?.Available == true;
        CopyDetails.IsEnabled = row is not null;
        Start.IsEnabled = CanServiceAction(row?.Service, row?.Group.Host, "start");
        Stop.IsEnabled = CanServiceAction(row?.Service, row?.Group.Host, "stop");
        Restart.IsEnabled = Stop.IsEnabled;
        MoreActions.IsEnabled = Properties.IsEnabled;
        UpdateSelectionSummary(row);
        Stop.BorderBrush = SystemParameters.HighContrast
            ? SystemColors.WindowTextBrush
            : (Brush)FindResource("ServiceStopOutline");
    }

    private void UpdateSelectionSummary(ServiceDisplayRow? row)
    {
        Summary.Text = row?.Name ?? Strings.SelectService;
        SelectionDetail.Text = row?.Detail ?? "";
        SelectionDetail.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        SelectionStatus.Text = row?.Status ?? "";
        SelectionStatusBadge.Visibility = SelectionStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ActionsDrawer.Summarize(Summary.Text, SelectionDetail.Text, row is not null);
        var statusBrush = row?.IsRunning == true ? "Accent" : "Muted";
        SelectionStatus.SetResourceReference(TextBlock.ForegroundProperty, statusBrush);
        SelectionStatusDot.SetResourceReference(Shape.FillProperty, statusBrush);
        SelectionStatusBadge.SetResourceReference(Border.BorderBrushProperty, statusBrush);
        ActionAccent.SetResourceReference(Border.BackgroundProperty, row is null ? "Line" : "Accent");
    }

    private void OnProperties(object sender, RoutedEventArgs e)
    {
        if (_actionRow is { } row && FormatDetails(row) is { } details)
            PropertiesRequested?.Invoke(row.Name, details);
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        if (_actionRow is { } row && FormatDetails(row) is { } text) CopyRequested?.Invoke(text);
    }

    internal string CaptureReport()
    {
        return Strings.Services + Environment.NewLine +
               (_frame?.Available != true
                   ? Strings.HistorySelectedUnavailable
                   : string.Join(Environment.NewLine,
                       _rows.Where(row => row.Key == row.Group.Key).Select(FormatDetails)));
    }

    private string? FormatDetails(ServiceDisplayRow row)
    {
        if (_frame?.Available != true) return null;
        var workers = Workers.IsChecked == true;
        var metrics = DetailMetrics(row, ServiceRanking.Build(_history, workers));
        var text = new StringBuilder();
        text.AppendLine(row.Name);
        text.AppendLine(row.Detail);
        if (row.Status.Length > 0) text.AppendLine($"{Strings.ServiceStatus}: {row.Status}");
        text.AppendLine($"{Strings.ProcessObservationLabel}: {_frame.Sample.Timestamp.ToLocalTime():G}");
        text.AppendLine(
            $"{Strings.ProcessViewLabel}: {(_historical ? Strings.ProcessHistoricalView : Strings.LiveMode)}");
        text.AppendLine(workers ? Strings.ServiceWorkersIncluded : Strings.ServiceHostOnly);
        text.AppendLine(
            $"{Strings.CPU}: {(metrics?.Cpu is { } cpu ? Strings.Format(Strings.PercentOneDecimal, cpu) : Strings.MissingReading)}");
        text.AppendLine(
            $"{Strings.Memory}: {(metrics?.PrivateBytes is { } memory ? TableMetricText.Memory(memory) : Strings.MissingReading)}");
        text.AppendLine(
            $"{Strings.IO}: {(metrics?.Io is { } io ? TableMetricText.IoRate(io) : Strings.MissingReading)}");
        AppendDetailMembers(text, row, workers);
        return text.ToString();
    }

    private static ServiceMetrics? DetailMetrics(ServiceDisplayRow row, ServiceRanking ranking)
    {
        // Shared service children have no individually attributable metrics.
        if (row.Service is not null && row.Group.Shared) return null;
        if (row.Key == row.Group.Key) return ranking.Groups.GetValueOrDefault(row.Group.Key);
        return row.Process is { } process
            ? ranking.Processes.GetValueOrDefault((process.ProcessId, process.CreationTicks))
            : null;
    }

    private static void AppendDetailMembers(StringBuilder text, ServiceDisplayRow row, bool workers)
    {
        text.AppendLine($"{Strings.Services}:");
        foreach (var service in row.Service is { } selected ? [selected] : row.Group.Services)
            text.AppendLine($"  {service.DisplayName} ({service.Name}) · {ServiceDisplayRow.StateText(service.State)}");
        var processes = row.Key != row.Group.Key && row.Service is null && row.Process is { } child ? [child] :
            workers ? row.Group.Processes :
            row.Group.Host is { } host ? new[] { host } : [];
        foreach (var member in processes)
            text.AppendLine($"  {member.Name} · {Strings.Format(Strings.PID, member.ProcessId)}");
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        Request("start");
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        Request("stop");
    }

    private void OnRestart(object sender, RoutedEventArgs e)
    {
        Request("restart");
    }

    private void Request(string action)
    {
        if (_actionRow is { Service: { } service } row) RequestService(service, row.Group.Host, action);
    }

    private bool CanServiceAction(ServiceObservation? service, ProcessUsage? host, string action)
    {
        return !_historical && !_busy && _frame?.Available == true && service is not null &&
               (action == "start"
                   ? service.State == 1
                   : service.State is 4 or 7 && (service.ControlsAccepted & 1) != 0 && host is not null);
    }

    private void RequestService(ServiceObservation service, ProcessUsage? host, string action)
    {
        if (!CanServiceAction(service, host, action)) return;
        // Popup targets are immutable. Reject changed status or a replaced host instead of redirecting.
        var group = _frame!.Groups.FirstOrDefault(g =>
            g.Services.Any(s => string.Equals(s.Name, service.Name, StringComparison.OrdinalIgnoreCase)));
        var current =
            group?.Services.FirstOrDefault(s =>
                string.Equals(s.Name, service.Name, StringComparison.OrdinalIgnoreCase));
        if (current is null || current.State != service.State || current.ProcessId != service.ProcessId ||
            !SameServiceHost(group?.Host, host) ||
            !CanServiceAction(current, group?.Host, action)) return;
        ActionRequested?.Invoke(service, host, action);
    }

    private static bool SameServiceHost(ProcessUsage? current, ProcessUsage? expected)
    {
        return current?.ProcessId == expected?.ProcessId && current?.CreationTicks == expected?.CreationTicks;
    }

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        _contextRow = null;
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Rows, source) is not ListBoxItem item) return;
        _contextRow = item.DataContext as ServiceDisplayRow;
        item.IsSelected = true;
        item.Focus();
    }

    private void OnServiceMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = e.OriginalSource is DependencyObject source &&
                  ItemsControl.ContainerFromElement(Rows, source) is ListBoxItem item
            ? item.DataContext as ServiceDisplayRow
            : e.CursorLeft < 0
                ? Rows.SelectedItem as ServiceDisplayRow
                : _contextRow;
        if (row is null || CreateServiceMenu(row) is not { } menu)
        {
            e.Handled = true;
            return;
        }

        // A placeholder menu already exists, so WPF can use the replacement on the first invocation.
        Rows.ContextMenu = menu;
    }

    internal ContextMenu? CreateServiceMenu(ServiceDisplayRow row)
    {
        if (!_rows.Contains(row) || _frame?.Available != true) return null;
        Rows.SelectedItem = row;
        return BuildServiceMenu(row, moreOnly: false);
    }

    internal ContextMenu? CreateMoreMenu() =>
        _actionRow is { } row && _frame?.Available == true ? BuildServiceMenu(row, moreOnly: true) : null;

    private void OnMoreActions(object sender, RoutedEventArgs e) =>
        ActionBarMenu.Open(MoreActions, CreateMoreMenu());

    private ContextMenu BuildServiceMenu(ServiceDisplayRow row, bool moreOnly)
    {
        var process = row.Process;
        var service = row.Service;
        var host = row.Group.Host;
        var name = row.Name;
        var menu = ActionBarMenu.Create();
        AddAskAiMenuItems?.Invoke(menu, row);
        Add(Strings.ViewServiceProcess, ButtonIcon.Process, process is not null, () =>
        {
            if (process is not null) ProcessRequested?.Invoke(process);
        });
        if (!moreOnly)
        {
            var details = FormatDetails(row);
            Add(Strings.Properties, ButtonIcon.Info, details is not null,
                () => PropertiesRequested?.Invoke(name, details!));
            Add(Strings.CopyDetails, ButtonIcon.Copy, details is not null, () => CopyRequested?.Invoke(details!));
        }
        if (service is not null && PopOutRequested is { } popOut)
        {
            var includeWorkers = IncludeWorkers;
            Add(Strings.PopOutMonitor, ButtonIcon.Compact, true, () => popOut(service, includeWorkers));
        }
        var history = _history;
        var groupKey = row.Group.Key;
        var identity = row.Key != groupKey && service is null ? process?.Identity : null;
        Add(Strings.CopyHistory, ButtonIcon.Copy, history.Count > 0, () =>
            CopyRequested?.Invoke(RowHistoryText.Service(name, service?.Name, groupKey, identity, history)));
        if (service is { Name.Length: > 0 } && CaptureRuleRequested is { } addCaptureRule)
            Add(Strings.CaptureAddRuleMenu, ButtonIcon.CaptureFrame, true, () => addCaptureRule(service.Name));
        if (moreOnly) return menu;
        menu.Items.Add(new Separator());
        Add(Strings.StartService, ButtonIcon.Start, CanServiceAction(service, host, "start"),
            () => RequestService(service!, host, "start"));
        Add(Strings.StopService, ButtonIcon.Stop, CanServiceAction(service, host, "stop"),
            () => RequestService(service!, host, "stop"));
        Add(Strings.RestartService, ButtonIcon.Live, CanServiceAction(service, host, "restart"),
            () => RequestService(service!, host, "restart"));
        return menu;

        void Add(string label, Geometry icon, bool enabled, Action action)
        {
            var entry = ProcessRow.ActionItem(label, icon);
            entry.IsEnabled = enabled;
            entry.Click += (_, _) =>
            {
                if (enabled) action();
            };
            menu.Items.Add(entry);
        }
    }

    private void PublishRows(List<ServiceDisplayRow> desired, Dictionary<string, ServiceDisplayRow> old,
        IReadOnlyList<ServiceGroup> groups)
    {
        // Move rows into place rather than reset the list: a reset re-creates every visible row's
        // container and lays out its text again, and the CPU order changes most seconds.
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], desired[i])) continue;
            var from = -1;
            for (var j = i + 1; j < _rows.Count; j++)
                if (ReferenceEquals(_rows[j], desired[i]))
                {
                    from = j;
                    break;
                }

            if (from >= 0) _rows.Move(from, i);
            else _rows.Insert(i, desired[i]);
        }

        while (_rows.Count > desired.Count) _rows.RemoveAt(_rows.Count - 1);
        // Keep the header rows of groups still observed, so a group re-entering the top rows keeps its row and
        // graph. Child rows are not kept: a worker that exited would otherwise be kept while its host runs.
        _spareRows.Clear();
        var shown = desired.ToHashSet();
        foreach (var (key, row) in old)
            if (!shown.Contains(row) && key == row.Group.Key && _frame?.Index.IndexOf(key) >= 0)
                _spareRows[key] = row;
        RefreshActionSelection(groups);
        Rows.SelectedItem = _actionRow is null ? null : _rows.FirstOrDefault(r => r.Key == _actionRow.Key);
    }

    private void RefreshStatus()
    {
        Notice.Text = _error ?? (_busy ? Strings.ServiceActionInProgress :
            _frame is null ? _historical ? Strings.ServiceHistoryExpired : Strings.ServicesCollecting :
            !_frame.Available ? Strings.ServicesUnavailable :
            _rows.Count == 0 ? PinnedOnly ? Strings.NoPinnedServicesMatch : Strings.NoServicesMatch : string.Empty);
        Notice.Visibility = Notice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PinSummary.Text = _pins.Count == 0 ? "" : Strings.Format(Strings.PinnedServiceCount, _pins.Count);
        PinSummary.Visibility = _pins.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}

internal sealed class ServiceDisplayRow(string key) : INotifyPropertyChanged
{
    public string Key { get; } = key;
    public string Name { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string Status { get; private set; } = "";
    public bool IsRunning { get; private set; }
    public string Cpu { get; private set; } = "";
    public string Memory { get; private set; } = "";
    public string Io { get; private set; } = "";
    public string Icon { get; private set; } = "";
    public bool CanPin { get; private set; }
    public bool Pinned { get; private set; }
    public bool PinnedHeader { get; private set; }
    public Geometry PinIcon => Pinned ? ButtonIcon.PinFilled : ButtonIcon.Pin;

    public string PinLabel => Group.Shared && Service is null
        ? Pinned ? Strings.UnpinServiceHost : Strings.PinServiceHost
        : Pinned
            ? Strings.UnpinService
            : Strings.PinService;

    public string PinAccessibleName => PinLabel + ": " + Name;
    public string RankedLabel { get; private set; } = "";
    public Visibility RankedVisibility => RankedLabel.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PinVisibility => CanPin ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IconVisibility => CanPin ? Visibility.Collapsed : Visibility.Visible;
    public string ExpandGlyph { get; private set; } = "";
    public string ExpandLabel { get; private set; } = "";
    public Visibility ExpandVisibility { get; private set; }
    public Thickness Indent { get; private set; }
    public CpuGraph Graph { get; } = new() { Height = 24, ShowGrid = false, IsHitTestVisible = false };
    internal ServiceGroup Group { get; private set; } = null!;
    internal ServiceObservation? Service { get; private set; }
    internal ProcessUsage? Process { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    internal void RefreshPinLabels()
    {
        Changed(nameof(PinLabel));
        Changed(nameof(PinAccessibleName));
    }

    internal void UpdatePin(bool canPin, bool pinned, bool header, string rankedLabel)
    {
        if ((CanPin, Pinned, PinnedHeader, RankedLabel) == (canPin, pinned, header, rankedLabel)) return;
        CanPin = canPin;
        Pinned = pinned;
        PinnedHeader = header;
        RankedLabel = rankedLabel;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void Update(ServiceGroup group, ProcessUsage? process, ServiceObservation? service, bool child,
        bool header, bool expanded, bool workers, ServiceMetrics metrics)
    {
        var shown = Shown();
        // Group is null until the first Update initializes this row.
        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        var wasShared = Group?.Shared;
        Group = group;
        UpdatePresentation(group, process, service, header, workers);
        Status = process is not null ? "" :
            header && group.Shared ? "" : StateText((service ?? group.Services[0]).State);
        IsRunning = Status.Length > 0 && (service ?? group.Services[0]).State == 4;
        Icon = process is not null ? "\uE8A5" : "\uE713";
        Indent = new Thickness(child ? 30 : 0, 4, 8, 4);
        ExpandGlyph = expanded ? "⌄" : "›";
        ExpandVisibility = !header
            ? Visibility.Collapsed
            : group.Host is not null || group.Shared
                ? Visibility.Visible
                : Visibility.Hidden;
        UpdateMetrics(metrics);
        NotifyChanges(group, wasShared, shown);
    }

    private void UpdatePresentation(ServiceGroup group, ProcessUsage? process, ServiceObservation? service,
        bool header, bool workers)
    {
        Service = service ?? (header && !group.Shared ? group.Services[0] : null);
        Process = process ?? group.Host;
        Name = process?.Name ?? (header && group.Shared
            ? Strings.Format(Strings.SharedServiceHost, group.Host?.Name ?? "", group.Services[0].ProcessId)
            : (service ?? group.Services[0]).DisplayName);
        ExpandLabel = Strings.Format(Strings.ExpandService, Name);
        Detail = DetailText(group, process, service, header, workers);
    }

    // The graph keeps this array only to draw it, and the row replaces its data before the next redraw.
    private double?[] _graphValues = [];

    internal double?[] GraphValues(int length)
    {
        return _graphValues.Length == length ? _graphValues : _graphValues = new double?[length];
    }

    private (string Name, string Detail, string Status, bool IsRunning, string Cpu, string Memory, string Io,
        string Icon, string ExpandGlyph, string ExpandLabel, Visibility ExpandVisibility, Thickness Indent)
        Shown()
    {
        return (Name, Detail, Status, IsRunning, Cpu, Memory, Io, Icon, ExpandGlyph, ExpandLabel, ExpandVisibility,
            Indent);
    }

    internal static string StateText(uint state)
    {
        return state switch
        {
            1 => Strings.ServiceStopped, 2 => Strings.ServiceStarting, 3 => Strings.ServiceStopping,
            4 => Strings.ServiceRunning,
            5 => Strings.ServiceContinuing, 6 => Strings.ServicePausing, 7 => Strings.ServicePaused,
            _ => Strings.Unavailable
        };
    }

    private static string DetailText(ServiceGroup group, ProcessUsage? process, ServiceObservation? service,
        bool header, bool workers)
    {
        // shortcut: singular/plural key pairs give one/other forms only; Polish and Russian 2–4 counts need real plural rules.
        return process is not null ? Strings.Format(Strings.ServiceProcessPid, process.ProcessId) :
            header ? group.Shared
                ? Strings.Format(Strings.SharedServiceCount, group.Services.Count)
                : group.Services[0].Name + " · " +
                  (workers && group.Processes.Count > 1
                      ? group.Processes.Count == 2
                          ? Strings.ServiceHostWorker
                          : Strings.Format(Strings.ServiceHostWorkers, group.Processes.Count - 1)
                      : Strings.ServiceDedicatedHost) : service!.Name + " · " + Strings.IncludedInHostTotal;
    }

    private void UpdateMetrics(ServiceMetrics metrics)
    {
        Cpu = metrics.Cpu is { } cpu ? Strings.Format(Strings.PercentOneDecimal, cpu) : Strings.MissingReading;
        Memory = metrics.PrivateBytes is { } memory
            ? TableMetricText.Memory(memory)
            : Strings.MissingReading;
        Io = metrics.Io is { } io
            ? TableMetricText.IoRate(io)
            : Strings.MissingReading;
    }

    private void NotifyChanges(ServiceGroup group, bool? wasShared,
        (string Name, string Detail, string Status, bool IsRunning, string Cpu, string Memory, string Io,
            string Icon, string ExpandGlyph, string ExpandLabel, Visibility ExpandVisibility, Thickness Indent) shown)
    {
        // Metric ticks must not refresh unchanged pin, identity and expansion bindings.
        if (Name != shown.Name) Changed(nameof(Name));
        if (Name != shown.Name || wasShared != group.Shared) RefreshPinLabels();
        if (Detail != shown.Detail) Changed(nameof(Detail));
        if (Status != shown.Status) Changed(nameof(Status));
        if (IsRunning != shown.IsRunning) Changed(nameof(IsRunning));
        if (Cpu != shown.Cpu) Changed(nameof(Cpu));
        if (Memory != shown.Memory) Changed(nameof(Memory));
        if (Io != shown.Io) Changed(nameof(Io));
        if (Icon != shown.Icon) Changed(nameof(Icon));
        if (ExpandGlyph != shown.ExpandGlyph) Changed(nameof(ExpandGlyph));
        if (ExpandLabel != shown.ExpandLabel) Changed(nameof(ExpandLabel));
        if (ExpandVisibility != shown.ExpandVisibility) Changed(nameof(ExpandVisibility));
        if (Indent != shown.Indent) Changed(nameof(Indent));
    }
}
