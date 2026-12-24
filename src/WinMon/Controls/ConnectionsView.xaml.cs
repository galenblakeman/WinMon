// Nested data members retain native or binding names; outer static members are qualified at call sites.
// ReSharper disable MemberHidesStaticFromOuterClass

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

internal enum ConnectionSort
{
    Receive,
    Send,
    Tcp,
    Udp,
    Received,
    Sent
}

internal sealed record ConnectionListSettings(
    int TopCount = 10,
    ConnectionSort Sort = ConnectionSort.Receive,
    bool AppsOnly = false,
    bool PinnedOnly = false,
    int TrafficSeconds = 300,
    int BackgroundHours = 0);

public partial class ConnectionsView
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

    public static readonly DependencyProperty ConnectionRowMinWidthProperty = DependencyProperty.Register(
        nameof(ConnectionRowMinWidth), typeof(double), typeof(ConnectionsView), new PropertyMetadata(758d));

    private readonly ObservableCollection<ConnectionDisplayRow> _rows = [];
    private readonly ConnectionGraphData.Reuse _graphReuse = new();
    private readonly Dictionary<string, ConnectionDisplayRow> _cache = new(StringComparer.Ordinal);
    internal ProcessPins Pins { get; } = new();
    internal event Action? PinsChanged;
    internal SavedProcessPin[] SavedPins => Pins.Snapshot();
    private NetworkConnectionsFrame? _frame;
    private IReadOnlyList<ProcessUsage> _processes = [];
    private ProcessNetworkFrame? _network;
    private bool _networkEnabled;
    private bool _historical;
    private ProcessUsage? _captureTrigger;
    private IReadOnlyList<ConnectionCapture> _history = [];
    private ConnectionTrafficTotals? _trafficTotals;
    private ConnectionCapture? _capture;
    private bool _refreshing;
    private bool _loadingSettings;
    private string? _selectedKey;
    private ConnectionDisplayRow? _contextRow;
    private ConnectionListSettings _settings = new();
    private BackgroundTrafficFrame? _backgroundFrame;

    internal event Action<string>? CopyRequested;
    internal event Action<string>? CopyHistoryRequested;
    internal event Action<IReadOnlyList<ProcessUsage>>? GroupRequested;
    internal event Action<bool>? ActionsHiddenChanged;
    internal event Action<ConnectionListSettings>? SettingsChanged;
    internal event Action<string, string>? PropertiesRequested;
    internal Action<ProcessUsage, bool, string>? PopOutRequested { get; set; }
    internal event Action? TrafficSettingsRequested;
    internal event Action? TrafficSetupDismissRequested;
    internal Func<ProcessUsage, bool>? CanShowInProcesses { get; set; }

    internal bool ActionsHidden
    {
        // Keep the same readable drawer state contract as the other activity views.
        // ReSharper disable once UnusedMember.Global
        get => ActionsDrawer.Collapsed;
        set => ActionsDrawer.SetCollapsed(value);
    }

    internal IReadOnlyList<ConnectionDisplayRow> DisplayedRows => _rows;

    internal ConnectionListSettings Settings => _settings;

    internal ConnectionDisplayRow? SelectedConnection =>
        ShowsBackground ? null : Rows.SelectedItem as ConnectionDisplayRow;

    /// <summary>
    /// Whether the list shows recorded background traffic. Capture keeps showing the connections of its moment.
    /// </summary>
    internal bool ShowsBackground => _settings.BackgroundHours > 0 && !_historical && NetworkSetupBroker.Supported;

    internal Action<ContextMenu, ConnectionDisplayRow>? AddAskAiMenuItems { get; set; }
    internal ProcessUsage? SelectedProcessForFixture => SelectedConnection?.Process;
    internal string? SelectedDetailsForFixture => Rows.SelectedItem is ConnectionDisplayRow row ? Details(row, stacked: true) : null;

    public double ConnectionRowMinWidth
    {
        get => (double)GetValue(ConnectionRowMinWidthProperty);
        set => SetValue(ConnectionRowMinWidthProperty, value);
    }

    public ConnectionsView()
    {
        InitializeComponent();
        Rows.ItemsSource = _rows;
        Rows.PreviewKeyDown += OnRowKeyDown;
        Rows.ContextMenu = new ContextMenu();
        Rows.PreviewMouseRightButtonDown += OnRowRightClick;
        Rows.ContextMenuOpening += OnRowMenuOpening;
        ActionsDrawer.CollapsedChanged += hidden => ActionsHiddenChanged?.Invoke(hidden);
        BackgroundTraffic.SelectionChanged += UpdateActionBar;
        BackgroundTraffic.PropertiesRequested += row => PropertiesRequested?.Invoke(row.Name, BackgroundDetails(row));
        BackgroundTraffic.CopyRequested += row => CopyRequested?.Invoke(BackgroundDetails(row));
        Load(_settings);
        Strings.Text.PropertyChanged += OnLanguageChanged;
        Unloaded += (_, _) => Strings.Text.PropertyChanged -= OnLanguageChanged;
        Loaded += (_, _) =>
        {
            Strings.Text.PropertyChanged -= OnLanguageChanged;
            Strings.Text.PropertyChanged += OnLanguageChanged;
        };
        RefreshRows();
    }

    internal void Update(NetworkConnectionsFrame? frame, IReadOnlyList<ProcessUsage> processes, bool historical,
        ProcessNetworkFrame? network = null, bool networkEnabled = false,
        IReadOnlyList<ConnectionCapture>? history = null, ConnectionCapture? capture = null,
        ConnectionTrafficTotals? trafficTotals = null, ProcessUsage? captureTrigger = null,
        bool trafficSetupBannerDismissed = false)
    {
        _frame = frame;
        _processes = processes;
        var historicalChanged = _historical != historical;
        _historical = historical;
        _captureTrigger = captureTrigger;
        _history = history ?? [];
        _capture = capture;
        _trafficTotals = trafficTotals;
        _network = network;
        var availabilityChanged = _networkEnabled != networkEnabled;
        _networkEnabled = networkEnabled;
        if (availabilityChanged || historicalChanged) Load(_settings);
        PinnedOnly.IsEnabled = !historical;
        UpdateTrafficPrompt(networkEnabled, historical, trafficSetupBannerDismissed);
        UpdateColumnLayout(networkEnabled);
        RefreshRows();
    }

    /// <summary>Shows recorded traffic while a background period is selected and no captured moment is open.</summary>
    internal void UpdateBackground(BackgroundTrafficFrame frame)
    {
        _backgroundFrame = frame;
        if (_historical)
        {
            _historical = false;
            _captureTrigger = null;
            PinnedOnly.IsEnabled = true;
            Load(_settings);
        }
        else RefreshRows();
    }

    private void UpdateTrafficPrompt(bool networkEnabled, bool historical, bool dismissed)
    {
        var promptVisibility = !networkEnabled && !historical && NetworkSetupBroker.Supported &&
                               !dismissed && !ShowsBackground
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (TrafficPrompt.Visibility != promptVisibility)
        {
            var moveFocus = TrafficPrompt.IsKeyboardFocusWithin;
            TrafficPrompt.Visibility = promptVisibility;
            if (moveFocus)
            {
                if (FocusSearchRequested is { } focusSearch) focusSearch();
                else Rank.Focus();
            }
        }
    }

    private void UpdateColumnLayout(bool networkEnabled)
    {
        ReceiveHeaderColumn.Width = networkEnabled ? new GridLength(80) : new GridLength(0);
        SendHeaderColumn.Width = networkEnabled ? new GridLength(80) : new GridLength(0);
        ReceivedHeaderColumn.Width = SentHeaderColumn.Width = networkEnabled ? new GridLength(82) : new GridLength(0);
        ReceivedHeader.Visibility = SentHeader.Visibility = networkEnabled ? Visibility.Visible : Visibility.Collapsed;
        ReceiveHeader.Visibility = networkEnabled ? Visibility.Visible : Visibility.Collapsed;
        SendHeader.Visibility = networkEnabled ? Visibility.Visible : Visibility.Collapsed;
        ConnectionHeaders.MinWidth = networkEnabled ? 740 : 595;
        ConnectionRowMinWidth = networkEnabled ? 758 : 613;
    }

    internal void RestorePins(IEnumerable<SavedProcessPin> pins)
    {
        Pins.Restore(pins);
        RefreshRows();
    }

    internal void Load(ConnectionListSettings settings)
    {
        _loadingSettings = true;
        try
        {
            _settings = settings;
            LoadRanking();
            AppsOnly.IsChecked = settings.AppsOnly;
            PinnedOnly.IsChecked = !_historical && settings.PinnedOnly;
            TrafficPeriod.ItemsSource = PeriodItems();
            TrafficPeriod.SelectedIndex = ShowsBackground
                ? FirstBackgroundPeriod + Math.Max(0, Array.IndexOf(BackgroundPeriods, settings.BackgroundHours))
                : settings.TrafficSeconds switch { 60 => 0, 1800 => 2, 0 => 3, _ => 1 };
            UpdateMode();
        }
        finally
        {
            _loadingSettings = false;
        }

        RefreshRows();
    }

    // Four live periods, then a heading that cannot be chosen, then the background periods.
    private const int FirstBackgroundPeriod = 5;
    private static readonly int[] BackgroundPeriods = [12, 24, 168];

    private object[] PeriodItems()
    {
        object[] live =
        [
            Strings.ConnectionsLastMinute, Strings.ConnectionsLastFiveMinutes,
            Strings.ConnectionsLastThirtyMinutes, Strings.ConnectionsSinceStart
        ];
        if (_historical || !NetworkSetupBroker.Supported) return live;
        var heading = new ComboBoxItem
        {
            Content = Strings.BackgroundTrafficPeriods, IsEnabled = false, FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        return
        [
            .. live, heading, Strings.BackgroundTrafficTwelveHours, Strings.FlightRecorderTrend24Hours,
            Strings.FlightRecorderTrend7Days
        ];
    }

    private void UpdateMode()
    {
        var background = ShowsBackground;
        var live = background ? Visibility.Collapsed : Visibility.Visible;
        HeaderScroller.Visibility = Rows.Visibility = live;
        AppsOnly.Visibility = PinnedOnly.Visibility = LiveCounts.Visibility = live;
        BackgroundTraffic.Visibility = BackgroundTotals.Visibility =
            background ? Visibility.Visible : Visibility.Collapsed;
        if (background) TrafficPrompt.Visibility = Notice.Visibility = Visibility.Collapsed;
        TrafficPeriod.MinWidth = background ? 120 : 102;
        TrafficPeriod.ToolTip = background ? Strings.BackgroundTrafficHelp : Strings.ConnectionsTrafficHelp;
    }

    private void LoadRanking()
    {
        var loading = _loadingSettings;
        _loadingSettings = true;
        try
        {
            var background = ShowsBackground;
            var help = NetworkSetupBroker.Supported
                ? Strings.ConnectionsTrafficRankingUnavailable
                : Strings.NetworkProcessMonitoringStoreUnavailable;
            Rank.ItemsSource = new[]
            {
                Strings.ConnectionsReceiveRate, Strings.ConnectionsSendRate,
                Strings.ConnectionsTcpCount, Strings.ConnectionsUdpCount,
                Strings.ConnectionsReceived, Strings.ConnectionsSent
            }.Select((label, index) =>
            {
                var available = background || _networkEnabled || !IsTrafficSort((ConnectionSort)index);
                var item = new ComboBoxItem
                {
                    Content = label, IsEnabled = available, ToolTip = available ? null : help,
                    // Rates and endpoint counts are not recorded in the background.
                    Visibility = background && (ConnectionSort)index is not
                        (ConnectionSort.Received or ConnectionSort.Sent) ? Visibility.Collapsed : Visibility.Visible
                };
                ToolTipService.SetShowOnDisabled(item, true);
                return item;
            }).ToArray();
            Rank.ToolTip = background ? Strings.BackgroundTrafficHelp :
                _networkEnabled ? Strings.ConnectionsRankingHelp : help;
            AutomationProperties.SetHelpText(Rank, (string)Rank.ToolTip);
            Rank.SelectedIndex = (int)(background ? BackgroundSort : EffectiveSort);
        }
        finally
        {
            _loadingSettings = loading;
        }
    }

    internal void SetTopCount(int count)
    {
        _settings = _settings with { TopCount = count };
    }

    internal bool HasOpenDropDown => Rank.IsDropDownOpen || TrafficPeriod.IsDropDownOpen;

    internal void SelectConnectionForFixture(int processId, long creationTicks)
    {
        var match = Query("", false).FirstOrDefault(row => row.Connections.Any(connection =>
            connection.ProcessId == processId && connection.ProcessCreationTicks == creationTicks));
        if (match is null) return;
        Rows.SelectedItem = _rows.FirstOrDefault(row => row.Key == match.Key);
    }

    internal Action? FocusSearchRequested { get; set; }

    internal event Action<string>? SearchRequested;
    internal event Action? ShowAllRequested;

    private void ApplyNavigationSearch(string query)
    {
        if (SearchRequested is { } request) request(query);
        else SearchText = query;
    }

    internal bool ShowApp(ProcessUsage process)
    {
        if (ShowsBackground)
        {
            // Navigation targets a current process, so return to the live list first.
            Load(_settings with { BackgroundHours = 0 });
            SettingsChanged?.Invoke(_settings);
        }

        var match = Query("", false).FirstOrDefault(row => (row.Process is { ImagePath.Length: > 0 } owner &&
                                                            process.ImagePath.Length > 0 &&
                                                            ProcessIdentityPolicy.Windows.Comparer.Equals(
                                                                owner.ImagePath, process.ImagePath)) ||
                                                           row.Connections.Any(connection =>
                                                               connection.ProcessId == process.ProcessId &&
                                                               connection.ProcessCreationTicks ==
                                                               process.CreationTicks));
        if (match is null) return false;
        AppsOnly.IsChecked = false;
        PinnedOnly.IsChecked = false;
        ApplyNavigationSearch(string.Empty);
        RefreshRows();
        var row = _rows.FirstOrDefault(row => row.Key == match.Key);
        if (row is null)
        {
            if (ShowAllRequested is { } request) request();
            else SetTopCount(0);
            RefreshRows();
            row = _rows.FirstOrDefault(row => row.Key == match.Key);
        }

        if (row is null) return false;
        Rows.SelectedItem = row;
        Rows.ScrollIntoView(row);
        return true;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Load(_settings);
    }

    private void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || Rank.SelectedIndex < 0) return;
        var changesPeriod = ReferenceEquals(sender, TrafficPeriod);
        if ((changesPeriod && TrafficPeriod.SelectedIndex is < 0 or FirstBackgroundPeriod - 1) ||
            (!ShowsBackground && !_networkEnabled && IsTrafficSort((ConnectionSort)Rank.SelectedIndex)))
        {
            Load(_settings);
            return;
        }

        _settings = new ConnectionListSettings(_settings.TopCount,
            ReferenceEquals(sender, Rank) ? (ConnectionSort)Rank.SelectedIndex : _settings.Sort,
            AppsOnly.IsChecked == true, _historical ? _settings.PinnedOnly : PinnedOnly.IsChecked == true,
            !changesPeriod || TrafficPeriod.SelectedIndex >= FirstBackgroundPeriod
                ? _settings.TrafficSeconds
                : TrafficPeriod.SelectedIndex switch { 0 => 60, 2 => 1800, 3 => 0, _ => 300 },
            !changesPeriod ? _settings.BackgroundHours :
            TrafficPeriod.SelectedIndex >= FirstBackgroundPeriod
                ? BackgroundPeriods[TrafficPeriod.SelectedIndex - FirstBackgroundPeriod]
                : 0);
        if (changesPeriod)
        {
            LoadRanking();
            UpdateMode();
        }

        _trafficTotals = _networkEnabled
            ? ConnectionTrafficTotals.Build(_history, _capture, _settings.TrafficSeconds)
            : null;
        SettingsChanged?.Invoke(_settings);
        RefreshRows();
    }

    private void OnSettingsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox) OnSettingsChanged(sender, new RoutedEventArgs());
    }

    private void OnTrafficSettings(object sender, RoutedEventArgs e)
    {
        TrafficSettingsRequested?.Invoke();
    }

    private void OnDismissTrafficSetup(object sender, RoutedEventArgs e)
    {
        TrafficSetupDismissRequested?.Invoke();
    }

    private static bool IsTrafficSort(ConnectionSort sort)
    {
        return sort is ConnectionSort.Receive or ConnectionSort.Send or ConnectionSort.Received or ConnectionSort.Sent;
    }

    private ConnectionSort EffectiveSort => !_networkEnabled && IsTrafficSort(_settings.Sort)
        ? ConnectionSort.Tcp
        : _settings.Sort;

    private ConnectionSort BackgroundSort =>
        _settings.Sort is ConnectionSort.Sent or ConnectionSort.Send ? ConnectionSort.Sent : ConnectionSort.Received;

    private void RefreshRows()
    {
        if (ShowsBackground)
        {
            var background = _backgroundFrame?.Hours == _settings.BackgroundHours
                ? _backgroundFrame
                : _backgroundFrame = new BackgroundTrafficFrame(_settings.BackgroundHours);
            BackgroundTraffic.Update(background,
                new BackgroundTrafficOptions(BackgroundSort, _settings.TopCount, SearchText.Trim()));
            BackgroundTotals.Text = BackgroundTrafficRow.Volume(background);
            UpdateActionBar();
            return;
        }

        var frame = _frame;
        var query = SearchText.Trim();
        var rows = Query(query, _settings.AppsOnly);
        var unfiltered = query.Length == 0 && !_settings.AppsOnly ? rows : null;
        IReadOnlyList<ConnectionQueryRow> All() => unfiltered ??= Query("", false);
        var desired = new List<ConnectionDisplayRow>();
        var pinnedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pins = ResolvePins();
        AddPinnedRows(frame, rows, All, pins, query, pinnedKeys, desired);
        if (!_settings.PinnedOnly || _historical)
            foreach (var row in rows.Where(row => !pinnedKeys.Contains(row.Key))
                         .Take(_historical ? CaptureReportText.AppLimit :
                             _settings.TopCount == 0 ? int.MaxValue : _settings.TopCount))
                AddDisplayRow(desired, frame, row, false);
        if (_historical && _captureTrigger is { } trigger &&
            All().FirstOrDefault(row => row.Key == ConnectionQuery.OwnerKey(trigger)) is { } triggering &&
            desired.All(row => row.Key != triggering.Key))
            AddDisplayRow(desired, frame, triggering, false);
        PinnedCountLabel.Text = Strings.Format(Strings.PinnedProcessCount, pins.Length);
        PinSummary.Visibility = !_historical && pins.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateRowGraphs(desired);
        PublishRows(desired);
        if (frame is not null) PruneRowCache(All(), pinnedKeys);
        UpdateNotice(frame);
        UpdateActionBar();
    }

    /// <summary>Builds the shared Connections ranking; empty while the endpoint table is unavailable.</summary>
    private IReadOnlyList<ConnectionQueryRow> Query(string search, bool appsOnly)
    {
        return _frame?.Available == true
            ? ConnectionQuery.Build(_frame, _processes, _networkEnabled ? _network : null, _history, _capture,
                new ConnectionQueryOptions((ConnectionSortMetric)_settings.Sort, appsOnly, search, _networkEnabled,
                    _settings.TrafficSeconds, Strings.ConnectionsUnknownProcess), _trafficTotals)
            : [];
    }

    private SavedProcessPin[] ResolvePins()
    {
        var pins = Pins.Snapshot();
        if (pins.Any(pin => !pin.Grouped))
        {
            var resolved = pins.Select(pin =>
            {
                var owner = !pin.Grouped
                    ? _processes.FirstOrDefault(process =>
                        process.Identity ==
                        new ProcessLifetimeIdentity(pin.ProcessId, pin.CreationTicks, pin.LifetimeDomain) &&
                        process.ImagePath.Length > 0)
                    : null;
                return owner is null
                    ? pin
                    : pin with
                    {
                        Grouped = true, ImagePath = owner.ImagePath,
                        Name = owner.Name, AppName = owner.AppName, HasAppWindow = owner.HasAppWindow
                    };
            }).ToArray();
            if (!pins.SequenceEqual(resolved))
            {
                Pins.Restore(resolved);
                pins = Pins.Snapshot();
                PinsChanged?.Invoke();
            }
        }

        return pins;
    }

    private void AddPinnedRows(NetworkConnectionsFrame? frame, IReadOnlyList<ConnectionQueryRow> rows,
        Func<IReadOnlyList<ConnectionQueryRow>> all, SavedProcessPin[] pins, string query,
        HashSet<string> pinnedKeys, List<ConnectionDisplayRow> desired)
    {
        foreach (var pin in _historical ? [] : pins)
        {
            var saved = new ProcessUsage(pin.ProcessId, pin.CreationTicks, pin.Name, 0)
            {
                ImagePath = pin.ImagePath, AppName = pin.AppName, HasAppWindow = pin.HasAppWindow,
                LifetimeDomain = pin.LifetimeDomain
            };
            var key = ConnectionQuery.OwnerKey(saved);
            pinnedKeys.Add(key);
            var row = rows.FirstOrDefault(row => row.Key == key);
            if (row is null)
            {
                // A pin with no observed endpoint or flow keeps a placeholder row; a filtered-out group does not.
                if (all().Any(group => group.Key == key) || !PlaceholderMatches(saved, query)) continue;
                row = new ConnectionQueryRow(key, saved, [], [],
                    _networkEnabled ? ConnectionNetworkSummary.Unavailable : ConnectionNetworkSummary.Disabled,
                    new ConnectionTrafficSummary(0, 0, false, _trafficTotals?.Incomplete == true,
                        _trafficTotals?.CoveredSeconds ?? 0));
            }
            else if (row.Process is null)
            {
                row = row with { Process = saved };
            }

            AddDisplayRow(desired, frame, row, true);
        }
    }

    private bool PlaceholderMatches(ProcessUsage saved, string text)
    {
        return ConnectionQuery.Matches(text, [saved], [], [], Strings.ConnectionsUnknownProcess) &&
               (!_settings.AppsOnly || saved.HasHadAppWindow || saved.HasAppWindow == true);
    }

    private void AddDisplayRow(List<ConnectionDisplayRow> desired, NetworkConnectionsFrame? frame,
        ConnectionQueryRow group, bool pinned)
    {
        pinned |= _historical && group.Process is { } owner && Pins.Contains(owner, true);
        var row = Row(group.Key);
        var status = group.Connections.Count > 0 ? null :
            frame?.Available != true ? Strings.Unavailable :
            _historical && group.Flows.Count == 0 ? Strings.ProcessNotRecorded : Strings.ConnectionsNoObservedEndpoints;
        row.UpdateGroup(group, pinned, status, _historical);
        desired.Add(row);
    }

    private void UpdateRowGraphs(List<ConnectionDisplayRow> desired)
    {
        var graphs = BuildRowGraphs(desired);
        var firstRanked = !_historical && desired.Any(row => row.Pinned)
            ? desired.FirstOrDefault(row => !row.Pinned)
            : null;
        foreach (var row in desired)
        {
            row.UpdateTraffic(_trafficTotals);
            row.SetRankedLabel(ReferenceEquals(row, firstRanked)
                ? Strings.Format(Strings.RankedByMetric, ((ComboBoxItem)Rank.SelectedItem).Content)
                : "");
            row.Graph.Visibility = _networkEnabled && row.Process is not null
                ? Visibility.Visible
                : Visibility.Hidden;
            if (row.Graph.Visibility != Visibility.Visible) continue;
            row.Graph.SetProcessData(graphs![ConnectionGraphData.Key(row.Process!)], TrafficGraphSeconds, row.Process!);
        }
    }

    private Dictionary<string, ProcessGraphData>? BuildRowGraphs(List<ConnectionDisplayRow> desired)
    {
        var graphHistory = _history.Where(capture => _capture is null || _settings.TrafficSeconds == 0 ||
                                                     CpuGraph.Moment(capture.Sample) >=
                                                     CpuGraph.Moment(_capture.Sample) - _settings.TrafficSeconds)
            .ToArray();
        return _networkEnabled
            ? ConnectionGraphData.Build(graphHistory, desired, _graphReuse)
            : null;
    }

    private void PublishRows(List<ConnectionDisplayRow> desired)
    {
        _refreshing = true;
        try
        {
            for (var i = 0; i < desired.Count; i++)
            {
                if (i < _rows.Count && ReferenceEquals(_rows[i], desired[i])) continue;
                var from = _rows.IndexOf(desired[i]);
                if (from >= 0) _rows.Move(from, i);
                else _rows.Insert(i, desired[i]);
            }

            while (_rows.Count > desired.Count) _rows.RemoveAt(_rows.Count - 1);
            Rows.SelectedItem = _selectedKey is null ? null : _rows.FirstOrDefault(row => row.Key == _selectedKey);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void PruneRowCache(IReadOnlyList<ConnectionQueryRow> rows, HashSet<string> pinnedKeys)
    {
        var valid = rows.Select(row => row.Key).Concat(pinnedKeys).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _cache.Keys.Where(key => !valid.Contains(key)).ToArray()) _cache.Remove(key);
    }

    private void UpdateNotice(NetworkConnectionsFrame? frame)
    {
        Notice.Text = frame is null ? _historical ? Strings.ConnectionsHistoryUnavailable : Strings.ConnectionsLoading :
            !frame.Available ? Strings.ConnectionsUnavailable :
            frame.PartiallyAvailable ? Strings.ConnectionsPartial :
            _historical ? Strings.ConnectionsHistoryNote :
            _rows.Count == 0 ? Strings.ConnectionsEmpty : NetworkStateText();
        Notice.Visibility = _rows.Count == 0 && Notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_historical && frame?.Available == true)
            Notice.Text = string.Join(Environment.NewLine, new[]
                {
                    Strings.ConnectionsHistoryNote,
                    frame.PartiallyAvailable ? Strings.ConnectionsPartial : "", NetworkStateText()
                }
                .Where(text => text.Length > 0));
    }

    private string NetworkStateText()
    {
        if (!_networkEnabled)
            return IsTrafficSort(_settings.Sort)
                ? Strings.NetworkProcessMonitoringDisabled
                : "";
        var quality = _network?.Quality ?? ProcessNetworkQuality.WarmingUp;
        return quality.HasFlag(ProcessNetworkQuality.Unavailable) ? Strings.NetworkProcessMonitoringUnavailable :
            quality.HasFlag(ProcessNetworkQuality.WarmingUp) ? Strings.NetworkProcessMonitoringWarmingUp :
            quality.HasFlag(ProcessNetworkQuality.Incomplete) || quality.HasFlag(ProcessNetworkQuality.Discontinuity) ||
            quality.HasFlag(ProcessNetworkQuality.CapacityExceeded) ? Strings.NetworkProcessMonitoringIncomplete :
            quality.HasFlag(ProcessNetworkQuality.Provisional) ? Strings.ConnectionsNetworkProvisional : "";
    }

    private ConnectionDisplayRow Row(string key)
    {
        if (_cache.TryGetValue(key, out var row)) return row;
        _cache[key] = row = new ConnectionDisplayRow(key);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionDisplayRow.Icon) && ReferenceEquals(Rows.SelectedItem, row))
                UpdateActionBar();
        };
        return row;
    }

    private void OnRowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        if (e.Key == Key.Enter && Rows.SelectedItem is ConnectionDisplayRow { Connections.Count: > 0 } selected)
        {
            PropertiesRequested?.Invoke(selected.Name, Details(selected, stacked: true));
            e.Handled = true;
            return;
        }
    }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ConnectionDisplayRow { Process: { } process }) return;
        TogglePin(process);
        e.Handled = true;
    }

    internal void TogglePin(ProcessUsage process)
    {
        Pins.Toggle(process, process.ImagePath.Length > 0);
        PinsChanged?.Invoke();
        RefreshRows();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _selectedKey = (Rows.SelectedItem as ConnectionDisplayRow)?.Key;
        UpdateActionBar();
    }

    private void OnRowsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.ExtentWidthChange != 0)
            HeaderScroller.ScrollToHorizontalOffset(e.HorizontalOffset);
    }

    private string BackgroundDetails(BackgroundTrafficRow row) =>
        row.Details(TrafficPeriod.SelectedItem as string ?? "", BackgroundTraffic.Coverage);

    private void UpdateActionBar()
    {
        if (ShowsBackground)
        {
            var app = BackgroundTraffic.SelectedRow;
            SelectionName.Text = app?.Name ?? Strings.BackgroundTrafficTitle;
            SelectionIcon.Source = app?.Icon;
            SelectionIcon.Visibility = app?.Icon is null ? Visibility.Collapsed : Visibility.Visible;
            SelectionDetail.Text = app is null
                ? ""
                : $"{Strings.ConnectionsReceived}: {app.Received} · {Strings.ConnectionsSent}: {app.Sent} · " +
                  $"{Strings.UsageShare}: {app.Share}";
            SelectionDetail.ToolTip = app is null ? null : SelectionDetail.Text;
            ActionsDrawer.Summarize(SelectionName.Text, SelectionDetail.Text, app is not null);
            Properties.IsEnabled = CopyDetails.IsEnabled = MoreActions.IsEnabled = app is not null;
            return;
        }

        var row = Rows.SelectedItem as ConnectionDisplayRow;
        SelectionName.Text = row?.Name ?? Strings.ConnectionsTab;
        SelectionIcon.Source = row?.Icon;
        SelectionIcon.Visibility = row?.Icon is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateSelectionDetail(row);
        ActionsDrawer.Summarize(SelectionName.Text, SelectionDetail.Text, row is not null);
        CopyDetails.IsEnabled = row is { Connections.Count: > 0 } && _frame?.Available == true;
        Properties.IsEnabled = CopyDetails.IsEnabled;
        MoreActions.IsEnabled = row is not null;
    }

    private void UpdateSelectionDetail(ConnectionDisplayRow? row)
    {
        var network = row?.NetworkSummary ?? ConnectionNetworkSummary.Disabled;
        SelectionDetail.Text = string.Join(" · ",
            new[]
                {
                    row?.Detail ?? "",
                    _historical ? row?.TrafficAccessibleName ?? "" : network.Enabled ? NetworkTotals(network) : ""
                }
                .Where(text => text.Length > 0));
        var details = string.Join(Environment.NewLine,
            new[] { row?.Detail ?? "", NetworkDetails(network), _historical ? row?.TrafficToolTip ?? "" : "" }
                .Where(text => text.Length > 0));
        SelectionDetail.ToolTip = details;
    }

    private void OnProperties(object sender, RoutedEventArgs e)
    {
        if (ShowsBackground)
        {
            if (BackgroundTraffic.SelectedRow is { } app) PropertiesRequested?.Invoke(app.Name, BackgroundDetails(app));
            return;
        }

        if (Rows.SelectedItem is ConnectionDisplayRow { Connections.Count: > 0 } row)
            PropertiesRequested?.Invoke(row.Name, Details(row, stacked: true));
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        if (ShowsBackground)
        {
            if (BackgroundTraffic.SelectedRow is { } app) CopyRequested?.Invoke(BackgroundDetails(app));
            return;
        }

        if (Rows.SelectedItem is ConnectionDisplayRow { Connections.Count: > 0 } row)
            CopyRequested?.Invoke(Details(row));
    }

    private int TrafficGraphSeconds => _settings.TrafficSeconds == 0
        ? (int)Math.Max(1, _trafficTotals?.CoveredSeconds ?? MonitorPreferences.ShortRangeSeconds)
        : _settings.TrafficSeconds;

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        _contextRow = ActionBarMenu.SelectClickedRow<ConnectionDisplayRow>(Rows, e);
    }

    private void OnRowMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = ActionBarMenu.MenuRow(Rows, e, _contextRow);
        if (row is null || CreateConnectionMenu(row) is not { } menu)
        {
            e.Handled = true;
            return;
        }

        Rows.ContextMenu = menu;
    }

    internal ContextMenu? CreateConnectionMenu(ConnectionDisplayRow row)
    {
        if (!_rows.Contains(row)) return null;
        Rows.SelectedItem = row;
        return BuildConnectionMenu(row, moreOnly: false);
    }

    internal ContextMenu? CreateMoreMenu() => ShowsBackground
        ? BackgroundTraffic.SelectedRow is { } app ? BackgroundTraffic.CreateMenu(app, moreOnly: true) : null
        : Rows.SelectedItem is ConnectionDisplayRow row ? BuildConnectionMenu(row, moreOnly: true) : null;

    private void OnMoreActions(object sender, RoutedEventArgs e) =>
        ActionBarMenu.Open(MoreActions, CreateMoreMenu());

    private ContextMenu BuildConnectionMenu(ConnectionDisplayRow row, bool moreOnly)
    {
        var menu = ActionBarMenu.Create();
        AddAskAiMenuItems?.Invoke(menu, row);

        if (moreOnly)
        {
            var members = row.Members;
            var show = ProcessRow.ActionItem(Strings.ConnectionsShowProcess, ButtonIcon.Process);
            show.IsEnabled = CanShowProcesses(members);
            show.Click += (_, _) =>
            {
                if (show.IsEnabled && CanShowProcesses(members)) GroupRequested?.Invoke(members);
            };
            menu.Items.Add(show);
        }
        else
        {
            var properties = ProcessRow.ActionItem(Strings.Properties, ButtonIcon.Info);
            var details = ProcessRow.ActionItem(Strings.CopyDetails, ButtonIcon.Copy);
            details.IsEnabled = row.Connections.Count > 0 && _frame?.Available == true;
            properties.IsEnabled = details.IsEnabled;
            if (details.IsEnabled)
            {
                var name = row.Name;
                var text = Details(row);
                var propertiesText = Details(row, stacked: true);
                properties.Click += (_, _) => PropertiesRequested?.Invoke(name, propertiesText);
                details.Click += (_, _) => CopyRequested?.Invoke(text);
            }
            menu.Items.Add(properties);
            menu.Items.Add(details);
        }

        if (row.Process is { } selectedProcess && PopOutRequested is { } popOut && selectedProcess.ProcessId > 0)
        {
            var grouped = row.Key.StartsWith("image:", StringComparison.OrdinalIgnoreCase);
            var name = row.Name;
            var item = ProcessRow.ActionItem(Strings.PopOutMonitor, ButtonIcon.Compact);
            item.Click += (_, _) => popOut(selectedProcess, grouped, name);
            menu.Items.Add(item);
        }

        var copy = ProcessRow.ActionItem(Strings.CopyTrafficHistory, ButtonIcon.Copy);
        copy.IsEnabled = _networkEnabled && _capture is not null && row.Process is not null && _history.Count > 0;
        if (copy.IsEnabled && _capture is { } capture && row.Process is { } process)
        {
            var name = row.Name;
            var history = _history;
            var seconds = TrafficGraphSeconds;
            var (totals, members, flows) = (row.Traffic, row.Members, row.Flows);
            var sinceStart = _settings.TrafficSeconds == 0;
            // The row's total since start can include traffic older than the history the copy describes.
            copy.Click += (_, _) => CopyHistoryRequested?.Invoke(
                RowHistoryText.Traffic(name, process, history, capture, seconds, sinceStart
                    ? ConnectionQuery.TrafficSummary(ConnectionTrafficTotals.Build(history, capture, seconds), members, flows)
                    : totals));
        }

        menu.Items.Add(copy);
        return menu;
    }

    private bool CanShowProcesses(IReadOnlyList<ProcessUsage> members) =>
        members.Any(member => CanShowInProcesses?.Invoke(member) ?? true);

    private string Details(ConnectionDisplayRow row, bool stacked = false)
    {
        if (_historical && _capture is not null)
            return CaptureReportText.ConnectionLeaders(_capture, CaptureReportText.AppLimit,
                new ConnectionQueryOptions((ConnectionSortMetric)EffectiveSort, NetworkEnabled: _networkEnabled,
                    TrafficSeconds: _settings.TrafficSeconds),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.Key },
                true, _history);
        var text = new StringBuilder();
        text.AppendLine(row.Name);
        text.AppendLine(
            $"PID: {string.Join(", ", row.Connections.Select(connection => connection.ProcessId).Distinct())}");
        AppendProcessPath(text, row.Process);
        if (_networkEnabled && _network is { FlowTrafficSupported: true } network)
        {
            CaptureReportText.AppendEndpoints(text, network, row.Connections, row.Flows, TableMetricText.ConnectionState,
                stacked: stacked);
            text.AppendLine(CaptureReportText.TrafficWindow(network));
            AppendNetworkDetails(text, row.NetworkSummary);
            return text.ToString();
        }

        text.AppendLine(
            $"PID\t{Strings.ConnectionsProtocol}\t{Strings.ConnectionsLocalEndpoint}\t{Strings.ConnectionsRemoteEndpoint}\t{Strings.ConnectionsState}");
        foreach (var endpoint in row.Connections)
            text.AppendLine($"{endpoint.ProcessId}\t{ProtocolText(endpoint.Protocol)}\t" +
                            $"{ConnectionQuery.Endpoint(endpoint.LocalEndpoint)}\t" +
                            $"{(endpoint.RemoteEndpoint is { } remote ? ConnectionQuery.Endpoint(remote) : Strings.MissingReading)}\t" +
                            TableMetricText.ConnectionState(endpoint.State));
        AppendNetworkDetails(text, row.NetworkSummary);
        return text.ToString();
    }

    private static void AppendProcessPath(StringBuilder text, ProcessUsage? process)
    {
        text.AppendLine(
            $"{Strings.ProcessPathLabel}: {(process?.ImagePath is { Length: > 0 } path ? path : Strings.ExecutablePathUnavailable)}");
    }

    private static void AppendNetworkDetails(StringBuilder text, ConnectionNetworkSummary network)
    {
        var details = NetworkDetails(network);
        if (details.Length == 0) return;
        text.AppendLine();
        text.Append(details);
    }

    internal static string NetworkDetails(ConnectionNetworkSummary network)
    {
        if (!network.Enabled) return "";
        var quality = network.Quality.HasFlag(ProcessNetworkQuality.Unavailable)
            ? Strings.NetworkProcessMonitoringUnavailable
            : network.Quality.HasFlag(ProcessNetworkQuality.Incomplete) ||
              network.Quality.HasFlag(ProcessNetworkQuality.Discontinuity) ||
              network.Quality.HasFlag(ProcessNetworkQuality.CapacityExceeded)
                ? Strings.NetworkProcessMonitoringIncomplete
                : network.Quality.HasFlag(ProcessNetworkQuality.WarmingUp)
                    ? Strings.NetworkProcessMonitoringWarmingUp
                    : network.Quality.HasFlag(ProcessNetworkQuality.Provisional)
                        ? Strings.ConnectionsNetworkProvisional
                        : "";
        return string.Join(Environment.NewLine, new[]
        {
            Strings.ConnectionsNetworkOwnerTotals,
            $"↓ {NetworkRate(network.RatesAvailable ? network.ReceiveBytesPerSecond : null)}  ↑ {NetworkRate(network.RatesAvailable ? network.SendBytesPerSecond : null)}",
            NetworkTotals(network),
            Strings.ConnectionsRateTiming,
            quality
        }.Where(text => text.Length > 0));
    }

    private static string NetworkTotals(ConnectionNetworkSummary network)
    {
        return
            $"{Strings.DetailReceivedSent}: {(network.HasTotals ? $"{UsageText.Bytes(network.ReceivedBytes)} / {UsageText.Bytes(network.SentBytes)}" : Strings.MissingReading)}";
    }

    internal static string NetworkRate(double? value)
    {
        return value is { } rate ? TableMetricText.IoRate(rate) : Strings.MissingReading;
    }

    internal static string TrafficDetails(ConnectionTrafficTotals? totals)
    {
        return Strings.ConnectionsTrafficHelp + Environment.NewLine + (totals?.Available == true
            ? Strings.Format(Strings.ConnectionsTrafficCoverage, (int)totals.CoveredSeconds) +
              (totals.Incomplete ? Environment.NewLine + Strings.NetworkProcessMonitoringIncomplete : "")
            : Strings.NetworkProcessMonitoringUnavailable);
    }

    internal static string ProtocolText(TransportProtocol protocol)
    {
        return protocol == TransportProtocol.Tcp ? "TCP" : "UDP";
    }
}

internal sealed class ConnectionDisplayRow(string key) : INotifyPropertyChanged
{
    public CpuGraph Graph { get; } = new() { Height = 24, ShowGrid = false, SparklineAccentKey = "NetworkChartAccent" };
    public bool Pinned { get; private set; }
    public string PinLabel { get; private set; } = "";
    public string PinAccessibleName => $"{PinLabel}: {Name}";
    public Geometry PinIcon { get; private set; } = ButtonIcon.Pin;
    public bool CanPin => Process is not null;
    public string Key { get; } = key;
    public string Name { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string AccessibleName { get; private set; } = "";
    public string Tcp { get; private set; } = "";
    public string Udp { get; private set; } = "";
    public string RankedLabel { get; private set; } = "";
    public Visibility RankedVisibility => RankedLabel.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Network { get; private set; } = "";
    public string Receive { get; private set; } = "";
    public string Send { get; private set; } = "";
    public string Received { get; private set; } = "";
    public string Sent { get; private set; } = "";
    public string TrafficToolTip { get; private set; } = "";

    public string TrafficAccessibleName =>
        $"{Strings.ConnectionsReceived}: {Received}, {Strings.ConnectionsSent}: {Sent}";

    public GridLength TotalColumnWidth => NetworkVisibility == Visibility.Visible ? new(82) : new(0);
    public string NetworkToolTip { get; private set; } = "";
    public GridLength ReceiveColumnWidth { get; private set; }
    public GridLength SendColumnWidth { get; private set; }
    public Visibility NetworkVisibility { get; private set; } = Visibility.Collapsed;
    public BitmapSource? Icon { get; private set; }
    internal ProcessUsage? Process { get; private set; }
    internal IReadOnlyList<NetworkConnection> Connections { get; private set; } = [];
    internal IReadOnlyList<ProcessUsage> Members { get; private set; } = [];
    internal ConnectionNetworkSummary NetworkSummary { get; private set; } = ConnectionNetworkSummary.Disabled;
    internal IReadOnlyList<ProcessNetworkFlowReading> Flows { get; private set; } = [];
    internal ConnectionTrafficSummary? Traffic { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateTraffic(ConnectionTrafficTotals? totals)
    {
        var available = Traffic?.Available == true;
        var received = available ? UsageText.Bytes(Traffic!.ReceivedBytes) : Strings.MissingReading;
        var sent = available ? UsageText.Bytes(Traffic!.SentBytes) : Strings.MissingReading;
        if (available && Traffic!.Incomplete)
        {
            received = "≈ " + received;
            sent = "≈ " + sent;
        }

        var help = ConnectionsView.TrafficDetails(totals);
        if ((Received, Sent, TrafficToolTip) == (received, sent, help)) return;
        (Received, Sent, TrafficToolTip) = (received, sent, help);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void SetRankedLabel(string label)
    {
        if (RankedLabel == label) return;
        RankedLabel = label;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void UpdateGroup(ConnectionQueryRow group, bool pinned, string? status = null, bool historical = false)
    {
        var shown = Shown();
        var wasPinned = Pinned;
        var network = group.Network;
        Process = group.Process;
        Pinned = pinned;
        Connections = group.Connections;
        Members = group.Members;
        NetworkSummary = network;
        Flows = group.Flows;
        Traffic = group.Traffic;
        UpdateLabels(status, historical);
        SetNetwork(network);
        UpdateAccessibleName(network);
        PinLabel = pinned ? Strings.UnpinProcess : Strings.PinProcess;
        PinIcon = pinned ? ButtonIcon.PinFilled : ButtonIcon.Pin;
        EnsureIcon();
        if (!Shown().Equals(shown) || pinned != wasPinned)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private void UpdateAccessibleName(ConnectionNetworkSummary network)
    {
        AccessibleName = $"{Name}, {Detail}, {Tcp} TCP, {Udp} UDP" +
                         (network.Enabled
                             ? $", {Strings.ConnectionsNetworkOwnerTotals}, {Network}, {TrafficAccessibleName}"
                             : "");
    }

    private void SetNetwork(ConnectionNetworkSummary network)
    {
        ReceiveColumnWidth = network.Enabled ? new GridLength(80) : new GridLength(0);
        SendColumnWidth = network.Enabled ? new GridLength(80) : new GridLength(0);
        NetworkVisibility = network.Enabled ? Visibility.Visible : Visibility.Collapsed;
        Receive = network.Enabled
            ? ConnectionsView.NetworkRate(network.RatesAvailable ? network.ReceiveBytesPerSecond : null)
            : "";
        Send = network.Enabled
            ? ConnectionsView.NetworkRate(network.RatesAvailable ? network.SendBytesPerSecond : null)
            : "";
        Network = network.Enabled ? $"↓ {Receive}  ↑ {Send}" : "";
        NetworkToolTip = network.Enabled ? ConnectionsView.NetworkDetails(network) : "";
    }

    private async Task LoadIconAsync(ProcessUsage process)
    {
        var icon = await ProcessIconProvider.GetAsync(process);
        if (Process?.Identity != process.Identity) return;
        Icon = icon;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }

    private ProcessLifetimeIdentity? _iconIdentity;

    private void EnsureIcon()
    {
        if (Icon is not null && _iconIdentity == Process?.Identity) return;
        Icon = ProcessIconProvider.Fallback;
        _iconIdentity = Process?.Identity;
        if (Process is not null) _ = LoadIconAsync(Process);
    }

    private (string, string, string, string, string, string, string, string, string, string, GridLength, GridLength,
        Visibility) Shown()
    {
        return (Name, Detail, AccessibleName, Tcp, Udp, PinLabel, Network, NetworkToolTip, Receive, Send,
            ReceiveColumnWidth, SendColumnWidth, NetworkVisibility);
    }

    private void UpdateLabels(string? status, bool historical)
    {
        Name = ConnectionQuery.DisplayName(Process, Strings.ConnectionsUnknownProcess);
        // Count endpoint owners; Members also holds same-executable processes with no endpoint.
        var owners = Connections.Select(connection => (connection.ProcessId, connection.ProcessCreationTicks))
            .Distinct().Count();
        Detail = status ?? (owners > 1
            ? Strings.Format(Strings.ConnectionsProcessCount, owners)
            : $"PID {(Connections.Count > 0 ? Connections[0].ProcessId : Process!.ProcessId).ToString(CultureInfo.InvariantCulture)}");
        var countsAvailable = status is null || status == Strings.ConnectionsNoObservedEndpoints;
        if (historical)
            Detail += " · " + (Process?.ImagePath is { Length: > 0 } path ? path : Strings.ExecutablePathUnavailable);
        Tcp = countsAvailable
            ? Connections.Count(connection => connection.Protocol == TransportProtocol.Tcp)
                .ToString(CultureInfo.CurrentCulture)
            : Strings.MissingReading;
        Udp = countsAvailable
            ? Connections.Count(connection => connection.Protocol == TransportProtocol.Udp)
                .ToString(CultureInfo.CurrentCulture)
            : Strings.MissingReading;
    }
}
