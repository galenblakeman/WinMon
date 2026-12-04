using System.Runtime.CompilerServices;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

public sealed class TerminalTabState
{
    public int Sort { get; set; }
    public string Filter { get; set; } = "";
    public string Draft { get; set; } = "";
    public bool Editing { get; set; }
    public bool AppsOnly { get; set; }
    public bool Grouped { get; set; }
    public bool PinnedOnly { get; set; }
    public bool Workers { get; set; } = true;
    public int Status { get; set; }
    public int TrafficSeconds { get; set; } = 300;
    public int Top { get; set; }
    public int Offset { get; set; }
    public string? SelectedKey { get; set; }
    public bool Details { get; set; }
    public int DetailOffset { get; set; }
    public int HorizontalOffset { get; set; }
    public int ColumnOffset { get; set; }
    public bool RevealSort { get; set; } = true;
    public Dictionary<string, TerminalRow> Pins { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CliPin> SavedPins { get; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<TerminalRow> Rows { get; set; } = [];
}

public sealed record TerminalObservations(
    IReadOnlyList<ServiceFrame> Services,
    IReadOnlyList<AppUsage> Usage,
    DateTimeOffset UsageSince,
    long MachineBusyTicks,
    IReadOnlyList<ConnectionCapture> Connections,
    ProcessNetworkFrame? Network)
{
    public bool UsageAvailable { get; init; } = true;
    public bool UsageComplete { get; init; } = true;
    public bool PeriodUsage { get; init; }
    public static TerminalObservations Empty { get; } = new([], [], DateTimeOffset.Now, 0, [], null);
}

/// <summary>Only the terminal owner thread reads or changes this state.</summary>
public sealed class InteractiveState
{
    private CapturedFrame? _latest, _frozen;
    private IReadOnlyList<MonitorSample> _latestSamples = [], _frozenSamples = [];

    private TerminalObservations _observations = TerminalObservations.Empty,
        _frozenObservations = TerminalObservations.Empty;

    private SamplingError? _latestError, _frozenError;
    private NetworkTrafficState _networkStatus, _frozenNetworkStatus;
    private MonitorSession? _session;
    public int UsagePeriodSeconds { get; private set; } = 300;

    private readonly TerminalTabState[] _tabs = Enumerable.Range(0, Enum.GetValues<TerminalTab>().Length)
        .Select(_ => new TerminalTabState()).ToArray();

    private TerminalTable? _hardwareTable;

    public HardwareInventorySnapshot? Hardware
    {
        get;
        set
        {
            field = value;
            _hardwareTable = null;
        }
    }

    internal TerminalTable HardwareTable => Hardware is { } inventory
        ? _hardwareTable ??= HardwareReport.Table(inventory, false)
        : HardwareReport.Table(null, HardwareLoading);

    public bool HardwareLoading { get; set; }
    public bool HardwareReadAttempted { get; set; }
    public bool HardwareReadFailed { get; set; }
    public bool HardwareRefreshRequested { get; private set; }

    public InteractiveState(ProcessSort sort, string filter)
    {
        _tabs[0].Sort = (int)sort;
        _tabs[0].Filter = _tabs[0].Draft = filter;
    }

    public TerminalTab Tab { get; private set; }
    public TerminalTabState Active => _tabs[(int)Tab];
    public CapturedFrame? DisplayedFrame => Paused ? _frozen : _latest;
    public IReadOnlyList<MonitorSample> DisplayedSamples => Paused ? _frozenSamples : _latestSamples;
    public TerminalObservations Observations => Paused ? _frozenObservations : _observations;
    public bool Paused { get; private set; }
    public bool EditingFilter => Active.Editing;
    public bool Quit { get; private set; }
    public bool Help { get; private set; }
    public bool NetworkEnabled { get; set; }
    public bool SettingsSaveFailed { get; set; }

    public NetworkTrafficState NetworkStatus
    {
        get => Paused ? _frozenNetworkStatus : _networkStatus;
        set => _networkStatus = value;
    }

    public NetworkTrafficState LiveNetworkStatus => _networkStatus;
    public ProcessSort Sort => (ProcessSort)_tabs[0].Sort;
    public string Filter => Active.Filter;
    public string Draft => Active.Draft;
    public string Query => EditingFilter ? Draft : Filter;
    public int Offset => Active.Offset;
    public SamplingError? Error => Paused ? _frozenError : _latestError;
    public TerminalRow? Selected => Active.Rows.FirstOrDefault(row => row.Key == Active.SelectedKey);

    public void Configure(int top, bool grouped, bool appsOnly, TerminalTab tab = TerminalTab.Processes)
    {
        foreach (var settings in _tabs) settings.Top = top;
        _tabs[0].Grouped = grouped;
        _tabs[0].AppsOnly = _tabs[2].AppsOnly = _tabs[3].AppsOnly = appsOnly;
        if (tab != TerminalTab.Processes)
        {
            _tabs[(int)tab].Filter = _tabs[(int)tab].Draft = _tabs[0].Filter;
            _tabs[0].Filter = _tabs[0].Draft = "";
        }

        Tab = tab;
    }

    public void Observe(MonitorSample? sample, SamplingError? error, IReadOnlyList<MonitorSample>? history = null)
    {
        _latestError = error;
        if (sample is null) return;
        _latest = new CapturedFrame(sample, Error: error);
        _latestSamples = history is { Count: > 0 } ? new SampleList(history, history.Count, sample) : [sample];
    }

    public void ObserveSession(MonitorSession session)
    {
        _session = session;
        Observe(session.LatestFull, session.Error, session.History.Samples);
        _observations = new TerminalObservations(session.Services.Frames.ToArray(), session.Usage.Apps,
            session.Usage.Since, session.Usage.MachineBusyTicks, session.Connections.Captures, session.ProcessNetwork);
    }

    public void NavigateHistory(int direction)
    {
        var samples = _session?.History.Samples ?? _latestSamples;
        if (samples.Count == 0) return;
        var moment = DisplayedFrame is { } displayed ? ProcessRanking.Moment(displayed.Full) : double.MaxValue;
        var index = samples.Count - 1;
        while (index > 0 && ProcessRanking.Moment(samples[index]) > moment) index--;
        if (Paused) index = Math.Clamp(index + direction, 0, samples.Count - 1);
        else if (direction < 0) index = Math.Max(0, index + direction);
        SelectHistory(samples[index]);
    }

    private void SelectHistory(MonitorSample sample)
    {
        var end = ProcessRanking.Moment(sample);
        _frozen = new CapturedFrame(sample);
        _frozenSamples = HistoryThrough(end);
        if (_frozenSamples is MonitorSample[] { Length: > 0 } frozen && SampleKey.Of(sample).Matches(frozen[^1]))
            frozen[^1] = sample;
        _frozenError = sample.IsGap ? SamplingError.ReadingsUnavailable : null;
        _frozenNetworkStatus = _networkStatus;
        _frozenObservations = FrozenObservations(sample, end);
        Paused = true;
    }

    private MonitorSample[] HistoryThrough(double end)
    {
        return (_session?.History.Samples ?? _latestSamples).Where(sample =>
            ProcessRanking.Moment(sample) <= end &&
            ProcessRanking.Moment(sample) >= end - TerminalCharts.HistorySeconds).ToArray();
    }

    private TerminalObservations FrozenObservations(MonitorSample sample, double end)
    {
        if (_session is not { } session) return _observations;
        var period = session.UsageHistory.Query(sample, UsagePeriodSeconds);
        var connections = session.Connections.Captures.Where(capture => ProcessRanking.Moment(capture.Sample) <= end)
            .ToArray();
        var observations = new TerminalObservations(
                session.Services.Frames.Where(frame => ProcessRanking.Moment(frame.Sample) <= end).ToArray(),
                period?.Apps ?? [], period?.Since ?? sample.Timestamp, period?.MachineBusyTicks ?? 0, connections,
                connections.LastOrDefault()?.Network)
            { PeriodUsage = true, UsageAvailable = period is not null, UsageComplete = period?.Complete == true };
        _frozenNetworkStatus = FrozenNetworkStatus(observations.Network?.Quality);
        return IncludeSelectedService(observations, sample);
    }

    private static NetworkTrafficState FrozenNetworkStatus(ProcessNetworkQuality? quality)
    {
        return quality is null || quality.Value.HasFlag(ProcessNetworkQuality.Unavailable)
            ? NetworkTrafficState.Unavailable
            : (quality.Value & ~ProcessNetworkQuality.Provisional) != 0
                ? NetworkTrafficState.Incomplete
                : NetworkTrafficState.Active;
    }

    private static TerminalObservations IncludeSelectedService(TerminalObservations observations, MonitorSample sample)
    {
        if (observations.Services.LastOrDefault() is { } service && SampleKey.Of(sample).Matches(service.Sample))
            return observations;
        return observations with { Services = [.. observations.Services, new ServiceFrame(sample, [], false)] };
    }

    public void RestorePreferences(CliPreferences preferences)
    {
        preferences.Normalize();
        Tab = preferences.ActiveTab;
        NetworkEnabled = preferences.Network;
        for (var i = 0; i < _tabs.Length; i++)
        {
            var source = preferences.Tabs[i];
            var target = _tabs[i];
            target.Sort = source.Sort;
            target.Top = source.Top;
            target.AppsOnly = source.AppsOnly;
            target.Grouped = source.Grouped;
            target.PinnedOnly = source.PinnedOnly;
            target.Workers = source.Workers;
            target.Status = source.Status;
            target.TrafficSeconds = source.TrafficSeconds;
            target.SavedPins.Clear();
            target.Pins.Clear();
            foreach (var pin in source.Pins) target.SavedPins[pin.Identity] = pin;
        }
    }

    public CliPreferences CapturePreferences()
    {
        return new CliPreferences
        {
            ActiveTab = Tab, Network = NetworkEnabled,
            Tabs = _tabs.Select(tab => new CliTabPreferences
            {
                Sort = tab.Sort, Top = tab.Top, AppsOnly = tab.AppsOnly, Grouped = tab.Grouped,
                PinnedOnly = tab.PinnedOnly, Workers = tab.Workers, Status = tab.Status,
                TrafficSeconds = tab.TrafficSeconds, Pins = tab.SavedPins.Values.ToArray()
            }).ToArray()
        };
    }

    public SamplingOptions RetentionOptions()
    {
        var pins = new ProcessPins();
        foreach (var row in _tabs[0].Pins.Values)
            if (row.Process is { } process && !pins.Contains(process, row.Grouped))
                pins.Toggle(process, row.Grouped);
        if (Tab == TerminalTab.Processes && Selected is { Process: { } selected } selectedRow &&
            !pins.Contains(selected, selectedRow.Grouped))
            pins.Toggle(selected, selectedRow.Grouped);
        return new SamplingOptions(Retain: pins.RetentionSnapshot(), RetainAll: _tabs[0].Top == 0);
    }

    public TerminalTable Present(TerminalTable table, int pageSize)
    {
        var pins = Active.Pins;
        var visible = table.Rows.ToDictionary(row => row.Key, StringComparer.OrdinalIgnoreCase);
        RefreshSavedPins(table.Rows, visible);
        RefreshVisiblePins(visible);
        var pinned = PinnedRows(table, visible);
        var unpinned = table.Rows.Where(row => !pins.ContainsKey(row.Key));
        if (Active.Top > 0) unpinned = unpinned.Take(Active.Top);
        var rows = pinned.Concat(Active.PinnedOnly ? [] : unpinned).ToArray();
        Active.Rows = rows;
        SelectVisibleRow(rows, pageSize);
        return table with { Rows = rows };
    }

    private void RefreshSavedPins(IReadOnlyList<TerminalRow> rows, IReadOnlyDictionary<string, TerminalRow> visible)
    {
        foreach (var saved in Active.SavedPins.Values) RefreshSavedPin(saved, rows, visible);
    }

    private void RefreshSavedPin(CliPin saved, IReadOnlyList<TerminalRow> rows,
        IReadOnlyDictionary<string, TerminalRow> visible)
    {
        var matching = rows.Where(row => StringComparer.OrdinalIgnoreCase.Equals(row.PinIdentity, saved.Identity))
            .ToArray();
        var live = matching.Where(IsLivePin).ToArray();
        if (live.Length > 0) matching = live;
        if (matching.Length > 0)
        {
            ReplaceSavedPin(saved, matching);
            return;
        }

        RemoveReplacedSavedPin(saved, visible);
        AddMissingSavedPin(saved);
    }

    private bool IsLivePin(TerminalRow row)
    {
        return row.Process is null || row.Grouped ||
               DisplayedFrame?.Full.Processes.Any(process => process.Identity == row.Process.Identity) == true;
    }

    private void ReplaceSavedPin(CliPin saved, IReadOnlyList<TerminalRow> matching)
    {
        foreach (var key in Active.Pins
                     .Where(pair => StringComparer.OrdinalIgnoreCase.Equals(pair.Value.PinIdentity, saved.Identity))
                     .Select(pair => pair.Key).ToArray()) Active.Pins.Remove(key);
        foreach (var row in matching) Active.Pins[row.Key] = row;
    }

    private void RemoveReplacedSavedPin(CliPin saved, IReadOnlyDictionary<string, TerminalRow> visible)
    {
        foreach (var key in Active.Pins.Where(pair =>
                         StringComparer.OrdinalIgnoreCase.Equals(pair.Value.PinIdentity, saved.Identity) &&
                         visible.TryGetValue(pair.Key, out var replacement) &&
                         !StringComparer.OrdinalIgnoreCase.Equals(replacement.PinIdentity, saved.Identity))
                     .Select(pair => pair.Key).ToArray()) Active.Pins.Remove(key);
    }

    private void AddMissingSavedPin(CliPin saved)
    {
        if (Active.Pins.Values.Any(row =>
                StringComparer.OrdinalIgnoreCase.Equals(row.PinIdentity, saved.Identity))) return;
        Active.Pins["saved:" + saved.Identity] =
            new TerminalRow("saved:" + saved.Identity, [saved.Name], Strings.Unavailable)
                { PinIdentity = saved.Identity, Grouped = Active.Grouped };
    }

    private void RefreshVisiblePins(IReadOnlyDictionary<string, TerminalRow> visible)
    {
        foreach (var key in Active.Pins.Keys.ToArray())
            if (visible.TryGetValue(key, out var row))
                Active.Pins[key] = row;
    }

    private IEnumerable<TerminalRow> PinnedRows(TerminalTable table, IReadOnlyDictionary<string, TerminalRow> visible)
    {
        var pinned = Active.Pins.Keys.Where(visible.ContainsKey).Select(key => visible[key]);
        return CanShowUnavailablePins() ? pinned.Concat(UnavailablePins(table, visible)) : pinned;
    }

    private bool CanShowUnavailablePins()
    {
        return Query.Trim().Length == 0 && !Active.AppsOnly && (Tab != TerminalTab.Services || Active.Status == 0);
    }

    private IEnumerable<TerminalRow> UnavailablePins(TerminalTable table,
        IReadOnlyDictionary<string, TerminalRow> visible)
    {
        return Active.Pins.Values.Where(row =>
            !visible.ContainsKey(row.Key) && (Tab != TerminalTab.Processes || row.Grouped == Active.Grouped ||
                                              (row.PinIdentity is { } identity &&
                                               Active.SavedPins.ContainsKey(identity)))).Select(row => row with
        {
            Cells = Enumerable.Range(0, table.Columns.Length)
                .Select(index => index == 0 ? row.Cells[0] : Strings.Unavailable).ToArray(),
            Details = Strings.Unavailable + "\n" + row.Cells[0]
        });
    }

    private void SelectVisibleRow(TerminalRow[] rows, int pageSize)
    {
        if (!rows.Any(row => row.Key == Active.SelectedKey)) Active.SelectedKey = rows.FirstOrDefault()?.Key;
        ClampOffset(rows.Length, pageSize);
        var selected = Array.FindIndex(rows, row => row.Key == Active.SelectedKey);
        if (selected < Active.Offset) Active.Offset = Math.Max(0, selected);
        if (selected >= Active.Offset + pageSize) Active.Offset = selected - pageSize + 1;
    }

    public void ClampOffset(int count, int pageSize)
    {
        Active.Offset = Math.Clamp(Offset, 0, Math.Max(0, count - pageSize));
    }

    public void Handle(ConsoleKeyInfo key, int pageSize)
    {
        var active = Active;
        if (EditingFilter)
        {
            HandleFilterKey(key, active);
            return;
        }

        if ((uint)(key.Key - ConsoleKey.F1) <= (uint)(ConsoleKey.F5 - ConsoleKey.F1))
        {
            SelectTab((TerminalTab)(key.Key - ConsoleKey.F1));
            return;
        }

        if (key.Key == ConsoleKey.Tab)
        {
            CycleTab(key.Modifiers);
            return;
        }

        if (key.KeyChar == '?')
        {
            Help = !Help;
            return;
        }

        if (key.Key == ConsoleKey.Q)
        {
            Quit = true;
            return;
        }

        if (key.Key == ConsoleKey.B)
        {
            NetworkEnabled = !NetworkEnabled;
            return;
        }

        if (key.Key == ConsoleKey.Escape)
        {
            CloseOverlay(active);
            return;
        }

        if (active.Details || Help)
        {
            NavigateDetails(key.Key, active, pageSize);
            return;
        }

        if ((uint)(key.Key - ConsoleKey.D1) <= (uint)(ConsoleKey.D6 - ConsoleKey.D1) && (uint)(key.KeyChar - '1') <= 5)
        {
            SortFromShortcut(active, key.KeyChar - '1');
            return;
        }

        if (key.Key > ConsoleKey.F5 && key.KeyChar == '\0') return;
        HandleActiveKey(key, active, pageSize);
    }

    private void HandleFilterKey(ConsoleKeyInfo key, TerminalTabState active)
    {
        if (key.Key == ConsoleKey.Enter)
        {
            active.Filter = Draft;
            active.Editing = false;
        }
        else if (key.Key == ConsoleKey.Escape)
        {
            active.Draft = Filter;
            active.Editing = false;
        }
        else if (key.Key == ConsoleKey.Backspace && Draft.Length > 0)
        {
            active.Draft =
                Draft[..(Draft.Length - (Draft.Length >= 2 && char.IsSurrogatePair(Draft, Draft.Length - 2) ? 2 : 1))];
        }
        else if (!char.IsControl(key.KeyChar) && key.KeyChar != '\0' && Draft.Length < 128)
        {
            active.Draft += key.KeyChar;
        }

        active.Offset = 0;
        active.SelectedKey = null;
    }

    private void CycleTab(ConsoleModifiers modifiers)
    {
        var count = _tabs.Length;
        var step = modifiers.HasFlag(ConsoleModifiers.Shift) ? count - 1 : 1;
        SelectTab((TerminalTab)(((int)Tab + step) % count));
    }

    private void SelectTab(TerminalTab tab)
    {
        Tab = tab;
        Help = false;
    }

    private void CloseOverlay(TerminalTabState active)
    {
        if (Help)
        {
            Help = false;
        }
        else if (active.Details)
        {
            active.Details = false;
        }
        else
        {
            active.Filter = active.Draft = "";
            active.Offset = 0;
        }
    }

    private static void NavigateDetails(ConsoleKey key, TerminalTabState active, int pageSize)
    {
        if (key == ConsoleKey.RightArrow) active.HorizontalOffset += 16;
        if (key == ConsoleKey.LeftArrow) active.HorizontalOffset = Math.Max(0, active.HorizontalOffset - 16);
        active.DetailOffset =
            key == ConsoleKey.Home ? 0 : Math.Max(0, active.DetailOffset + DetailDelta(key, pageSize));
    }

    private static int DetailDelta(ConsoleKey key, int pageSize)
    {
        return key switch
        {
            ConsoleKey.UpArrow => -1, ConsoleKey.DownArrow => 1, ConsoleKey.PageUp => -pageSize,
            ConsoleKey.PageDown => pageSize, _ => 0
        };
    }

    private void CycleUsagePeriod()
    {
        UsagePeriodSeconds = UsagePeriodSeconds switch { 60 => 300, 300 => 1800, _ => 60 };
        if (Paused && _frozen is { } frame) SelectHistory(frame.Full);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void HandleActiveKey(ConsoleKeyInfo key, TerminalTabState active, int pageSize)
    {
        var navigationKey = (uint)(key.Key - ConsoleKey.PageUp) <= (uint)(ConsoleKey.DownArrow - ConsoleKey.PageUp);
        if (navigationKey && key.Modifiers.HasFlag(ConsoleModifiers.Alt) && TryNavigateHistory(key.Key)) return;
        if (key.KeyChar is '[' or ']')
        {
            NavigateHistory(key.KeyChar == '[' ? -1 : 1);
            return;
        }

        if (key.Key == ConsoleKey.U && Tab == TerminalTab.Usage)
        {
            CycleUsagePeriod();
            return;
        }

        if (key.Key == ConsoleKey.Spacebar)
        {
            TogglePause();
            return;
        }

        if (navigationKey)
        {
            NavigateTable(key.Key, active, pageSize);
            return;
        }

        if (key.Key == ConsoleKey.Enter)
        {
            OpenDetails(active);
            return;
        }

        if ((uint)(key.Key - ConsoleKey.A) <= (uint)(ConsoleKey.Z - ConsoleKey.A) &&
            TryHandleTabOption(key.Key, active)) return;
        HandleShortcut(key, active);
    }

    private bool TryNavigateHistory(ConsoleKey key)
    {
        if (key is not (ConsoleKey.LeftArrow or ConsoleKey.RightArrow)) return false;
        NavigateHistory(key == ConsoleKey.LeftArrow ? -60 : 60);
        return true;
    }

    private void NavigateTable(ConsoleKey key, TerminalTabState active, int pageSize)
    {
        switch (key)
        {
            case ConsoleKey.UpArrow: Move(-1, pageSize); break;
            case ConsoleKey.DownArrow: Move(1, pageSize); break;
            case ConsoleKey.PageUp: Move(-pageSize, pageSize); break;
            case ConsoleKey.PageDown: Move(pageSize, pageSize); break;
            case ConsoleKey.Home:
                active.SelectedKey = active.Rows.FirstOrDefault()?.Key;
                active.Offset = 0;
                break;
            case ConsoleKey.End:
                active.SelectedKey = active.Rows.LastOrDefault()?.Key;
                active.Offset = Math.Max(0, active.Rows.Count - pageSize);
                break;
            case ConsoleKey.RightArrow: active.ColumnOffset++; break;
            case ConsoleKey.LeftArrow: active.ColumnOffset = Math.Max(0, active.ColumnOffset - 1); break;
        }
    }

    private void OpenDetails(TerminalTabState active)
    {
        active.Details = Selected is not null;
        active.DetailOffset = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryHandleTabOption(ConsoleKey key, TerminalTabState active)
    {
        return key switch
        {
            ConsoleKey.P or ConsoleKey.N => TryHandlePinOption(key, active),
            ConsoleKey.G or ConsoleKey.A or ConsoleKey.T => TryHandleProcessOption(key, active),
            ConsoleKey.W or ConsoleKey.S => TryHandleServiceOption(key, active),
            ConsoleKey.R => TryHandleRefreshOption(active),
            _ => false
        };
    }

    private bool TryHandlePinOption(ConsoleKey key, TerminalTabState active)
    {
        if (key == ConsoleKey.P && Tab != TerminalTab.Hardware)
        {
            TogglePin(active);
            return true;
        }

        if (key != ConsoleKey.N || Tab == TerminalTab.Hardware) return false;
        TogglePinnedOnly(active);
        return true;
    }

    private bool TryHandleProcessOption(ConsoleKey key, TerminalTabState active)
    {
        if (key == ConsoleKey.G && Tab == TerminalTab.Processes)
        {
            ToggleGrouped(active);
            return true;
        }

        if (key == ConsoleKey.A && Tab is not (TerminalTab.Services or TerminalTab.Hardware))
        {
            ToggleAppsOnly(active);
            return true;
        }

        if (key != ConsoleKey.T || Tab == TerminalTab.Hardware) return false;
        CycleTop(active);
        return true;
    }

    private bool TryHandleServiceOption(ConsoleKey key, TerminalTabState active)
    {
        if (Tab != TerminalTab.Services) return false;
        if (key == ConsoleKey.W)
        {
            active.Workers = !active.Workers;
            return true;
        }

        if (key != ConsoleKey.S) return false;
        active.Status = (active.Status + 1) % 3;
        return true;
    }

    private bool TryHandleRefreshOption(TerminalTabState active)
    {
        if (Tab == TerminalTab.Hardware)
        {
            RequestHardwareRefresh();
            return true;
        }

        if (Tab != TerminalTab.Connections) return false;
        active.TrafficSeconds = active.TrafficSeconds switch { 0 => 60, 60 => 300, 300 => 1800, _ => 0 };
        return true;
    }

    private void RequestHardwareRefresh()
    {
        if (!HardwareLoading) HardwareRefreshRequested = true;
    }

    private void TogglePause()
    {
        if (!Paused && _session is not null && _latest is { } latest)
        {
            SelectHistory(latest.Full);
            return;
        }

        if (!Paused) FreezeLatest();
        Paused = !Paused;
    }

    private void FreezeLatest()
    {
        _frozen = _latest;
        var end = _latestSamples.Count > 0 ? ProcessRanking.Moment(_latestSamples[^1]) : 0;
        _frozenSamples = _latestSamples
            .Where(sample => ProcessRanking.Moment(sample) >= end - TerminalCharts.HistorySeconds).ToArray();
        _frozenObservations = _observations;
        _frozenError = _latestError;
        _frozenNetworkStatus = _networkStatus;
    }

    private void TogglePin(TerminalTabState active)
    {
        if (Selected is not { } row) return;
        if (row.PinIdentity is not { } identity)
        {
            if (!active.Pins.Remove(row.Key)) active.Pins[row.Key] = row;
            return;
        }

        if (active.SavedPins.Remove(identity))
        {
            RemovePinIdentity(active, identity);
            return;
        }

        var name = SnapshotReport.SafeText(row.PinName ?? row.Cells[0]);
        active.SavedPins[identity] = new CliPin(identity, name[..Math.Min(name.Length, 256)]);
        active.Pins[row.Key] = row;
    }

    private static void RemovePinIdentity(TerminalTabState active, string identity)
    {
        foreach (var key in active.Pins
                     .Where(pair => StringComparer.OrdinalIgnoreCase.Equals(pair.Value.PinIdentity, identity))
                     .Select(pair => pair.Key).ToArray()) active.Pins.Remove(key);
    }

    private static void TogglePinnedOnly(TerminalTabState active)
    {
        active.PinnedOnly = !active.PinnedOnly;
        active.Offset = 0;
    }

    private static void ToggleGrouped(TerminalTabState active)
    {
        active.Grouped = !active.Grouped;
        active.SelectedKey = null;
        active.Offset = 0;
    }

    private static void ToggleAppsOnly(TerminalTabState active)
    {
        active.AppsOnly = !active.AppsOnly;
        active.SelectedKey = null;
        active.Offset = 0;
    }

    private void CycleTop(TerminalTabState active)
    {
        active.Top = active.Top switch { 5 => 10, 10 => 15, 15 => 20, 20 => 50, 50 => 0, _ => 5 };
        if (Tab == TerminalTab.Services && active.Top != 0 && active.Sort == 3) active.Sort = 0;
        active.Offset = 0;
    }

    private void HandleShortcut(ConsoleKeyInfo key, TerminalTabState active)
    {
        if (key.KeyChar == '/' && Tab != TerminalTab.Hardware)
        {
            active.Editing = true;
            active.Draft = Filter;
            active.Offset = 0;
            return;
        }

        var index = key.KeyChar - '1';
        if ((uint)index > 5) return;
        SortFromShortcut(active, index);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SortFromShortcut(TerminalTabState active, int index)
    {
        if (Tab == TerminalTab.Processes) active.Sort = (int)ProcessSortFor(index);
        else if (CanSortTab(index, active)) active.Sort = index;
        active.Offset = 0;
        active.SelectedKey = null;
        active.RevealSort = true;
    }

    private static ProcessSort ProcessSortFor(int index)
    {
        return index switch
        {
            0 => ProcessSort.Cpu, 1 => ProcessSort.Memory, 2 => ProcessSort.Gpu, 3 => ProcessSort.Io,
            4 => ProcessSort.Threads, _ => ProcessSort.Handles
        };
    }

    private bool CanSortTab(int index, TerminalTabState active)
    {
        return (Tab == TerminalTab.Services && index <= 3 && (index != 3 || active.Top == 0)) ||
               (Tab == TerminalTab.Usage && index <= 4) || Tab == TerminalTab.Connections;
    }

    public bool TakeHardwareRefreshRequest()
    {
        if (!HardwareRefreshRequested) return false;
        HardwareRefreshRequested = false;
        return true;
    }

    private void Move(int delta, int pageSize)
    {
        if (Active.Rows.Count == 0)
        {
            Active.Offset = Math.Max(0, Offset + delta);
            return;
        }

        var index = Active.Rows.ToList().FindIndex(row => row.Key == Active.SelectedKey);
        index = Math.Clamp(index + delta, 0, Active.Rows.Count - 1);
        Active.SelectedKey = Active.Rows[index].Key;
        Active.Offset = Math.Clamp(Offset, Math.Max(0, index - pageSize + 1), index);
    }
}