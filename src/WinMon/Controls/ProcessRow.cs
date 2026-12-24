using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Monitoring;
using Path = System.Windows.Shapes.Path;

namespace WinMon.Controls;

/// <summary>Process CPU/GPU utilization with resident memory and interval read/write I/O.</summary>
public sealed class ProcessRow : Grid
{
    private readonly TextBlock _name = new() { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _pid = new() { FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _value = Cell();
    private readonly TextBlock _memory = Cell();
    private readonly TextBlock _io = Cell();
    private readonly TextBlock _gpu = Cell();
    private readonly TextBlock _gpuMemory = Cell();
    private readonly TextBlock _threads = Cell();
    private readonly TextBlock _handles = Cell();

    private readonly Image _icon = new()
        { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), Source = ProcessIconProvider.Fallback };

    private readonly CpuGraph _graph = new()
    {
        Height = 22, Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };

    // The pin, the tree's branch button, the icon and the name.
    private readonly Grid _process = new() { ClipToBounds = true };

    private (int, long)? _identity;
    private (string?, string?, string?) _nameTipParts;
    private ProcessUsage? _usage;
    private Func<ProcessUsage, bool>? _canEnd;
    private Action<ProcessUsage>? _end;
    private Func<ProcessUsage, bool>? _canEndTree;
    private Action<ProcessUsage>? _endTree;
    private Action<ProcessUsage, bool>? _setCollapsed;
    private Button? _branch;
    private bool _branchCollapsed;
    private Func<ProcessUsage, bool>? _canSetPriority;
    private Func<ProcessUsage, ProcessPriorityClass?>? _readPriority;
    private Action<ProcessUsage, ProcessPriorityClass>? _setPriority;
    private Func<ProcessUsage, bool>? _canControl;
    private Func<ProcessUsage, bool>? _canSuspend;
    private Func<ProcessUsage, bool>? _suspendedByWinMon;
    private Func<ProcessUsage, bool?>? _isSuspended;
    private Func<ProcessUsage, EfficiencyModeState>? _readEfficiency;
    private Func<ProcessUsage, bool>? _showSuspendedStatus;
    private bool _suspensionStatusShown;
    private Action<string, ProcessDetailsSnapshot>? _control;

    private readonly Button _pin = new()
    {
        Width = 24, Height = 28, MinHeight = 0, Padding = new Thickness(4),
        VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
    };

    private Func<ProcessUsage, bool, bool>? _isPinned;
    private Action<ProcessUsage, bool>? _togglePin;
    private bool _grouped;
    private bool _unavailable;
    private DateTimeOffset? _sampleAt;
    private SampleKey? _sampleKey;
    private string _state = "";
    private Action<ProcessDetailsSnapshot>? _properties;
    private Action<ProcessDetailsSnapshot>? _copyDetails;
    private Action<string>? _copyHistory;
    private IReadOnlyList<MonitorSample> _historySamples = [];
    private int _historySeconds;
    private Action<ProcessUsage>? _openLocation;
    private Action<string>? _addCaptureRule;
    private Action<ProcessUsage>? _dump;
    private Func<ProcessUsage, bool>? _canDump;
    private Func<bool>? _historical;
    private Action<string, ProcessDetailsSnapshot>? _navigate;
    private Func<string, ProcessDetailsSnapshot, bool>? _canNavigate;
    private string? _pinForeground;
    private string? _background;
    private string? _nameForeground = "Text";
    private bool _remainderMuted;

    private readonly Border _selection = new()
        { BorderThickness = new Thickness(3, 0, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    internal event Action<ProcessUsage, bool>? ProcessSelected;
    internal Action<ContextMenu, ProcessUsage>? AddAskAiMenuItems { get; set; }
    internal Action<ProcessUsage, bool, string>? PopOutRequested { get; set; }

    internal void SetSelected(bool selected)
    {
        _selection.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool Represents(Func<ProcessUsage, bool, bool> matches)
    {
        return _usage is { } usage && matches(usage, _grouped);
    }

    /// <summary>The lifetime or executable group this row last showed, matched the same way as pins.</summary>
    internal (int, long, string?)? Identity => _usage is { } usage ? IdentityOf(usage, _grouped) : null;

    internal static (int, long, string?) IdentityOf(ProcessUsage usage, bool grouped)
    {
        return grouped
            ? (0, 0, ProcessRanking.GroupKey(usage).ToUpperInvariant())
            : (usage.ProcessId, usage.CreationTicks, null);
    }

    internal void EnablePinning(Func<ProcessUsage, bool, bool> isPinned, Action<ProcessUsage, bool> toggle)
    {
        _isPinned = isPinned;
        _togglePin = toggle;
        ButtonIcon.SetData(_pin, ButtonIcon.Pin);
        _pin.SetResourceReference(StyleProperty, "CaptionButton");
        _pin.Visibility = Visibility.Visible;
        _pin.Click += (_, _) =>
        {
            if (_usage is { } target) toggle(target, _grouped);
        };
    }

    internal void EnableProcessActions(Func<ProcessUsage, bool> canEnd, Action<ProcessUsage> end)
    {
        // A real background lets right-click and keyboard context menus work across the row.
        Background = Brushes.Transparent;
        Focusable = true;
        _canEnd = canEnd;
        _end = end;
        ContextMenu = new ContextMenu();
        ContextMenu.SetResourceReference(BackgroundProperty, "Raised");
        ContextMenu.SetResourceReference(Control.ForegroundProperty, "Text");
        ContextMenuOpening += (_, e) => { e.Handled = !PrepareProcessMenu(); };
    }

    internal void EnableTreeActions(Func<ProcessUsage, bool> canEnd, Action<ProcessUsage> end,
        Action<ProcessUsage, bool> setCollapsed)
    {
        _canEndTree = canEnd;
        _endTree = end;
        _setCollapsed = setCollapsed;
    }

    internal static MenuItem EndTreeItem(bool enabled, Action end)
    {
        var item = ActionItem(Strings.EndProcessTree + "…", ButtonIcon.Cancel);
        item.IsEnabled = enabled;
        item.ToolTip = Strings.EndProcessTreeAvailability;
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += (_, _) => end();
        return item;
    }

    /// <summary>Indent the row to its place in the tree, or show a plain row for null.</summary>
    /// <param name="node">The row's place, or null outside the tree.</param>
    /// <param name="canCollapse">Whether to offer the button that hides its children.</param>
    /// <param name="collapsed">Whether its children are hidden.</param>
    internal void ShowBranch(ProcessTreeRow? node, bool canCollapse, bool collapsed)
    {
        if (node is not { } row)
        {
            if (_branch is not null) _branch.Visibility = Visibility.Collapsed;
            return;
        }

        var branch = _branch ??= CreateBranchButton();
        _branchCollapsed = collapsed;
        branch.Visibility = canCollapse ? Visibility.Visible : Visibility.Hidden;
        // Deep branches stop indenting so the name keeps some room, sooner when the columns are narrow.
        var narrow = ColumnDefinitions[1].Width.Value < 100;
        var indent = Math.Min(row.Depth, narrow ? 3 : 8) * (narrow ? 8 : 14);
        if (branch.Margin.Left != indent) branch.Margin = new Thickness(indent, 0, 0, 0);
        ButtonIcon.SetData(branch, collapsed ? ButtonIcon.ChevronRight : ButtonIcon.ChevronDown);
        if (canCollapse) AutomationProperties.SetName(branch, Strings.Format(Strings.ExpandService, _name.Text));
        if (row.Parent is not { } parent) return;
        var started = Strings.Format(Strings.ProcessStartedBy, parent.Name, parent.ProcessId);
        ToolTip = $"{ToolTip}\n{started}";
        AutomationProperties.SetName(this, $"{AutomationProperties.GetName(this)} · {started}");
    }

    internal Button? BranchButton => _branch;

    private Button CreateBranchButton()
    {
        var branch = new Button
        {
            Width = 20, Height = 28, MinHeight = 0, Padding = new Thickness(4), Focusable = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        branch.SetResourceReference(StyleProperty, "CaptionButton");
        branch.SetResourceReference(Control.ForegroundProperty, "Muted");
        branch.Click += (_, _) => SetCollapsed(!_branchCollapsed);
        SetColumn(branch, 1);
        _process.Children.Add(branch);
        return branch;
    }

    private bool SetCollapsed(bool collapsed)
    {
        if (_branch?.Visibility != Visibility.Visible || _usage is not { } usage) return false;
        if (collapsed != _branchCollapsed) _setCollapsed?.Invoke(usage, collapsed);
        return true;
    }

    internal void EnablePriorityActions(Func<ProcessUsage, bool> canSet,
        Func<ProcessUsage, ProcessPriorityClass?> read, Action<ProcessUsage, ProcessPriorityClass> set)
    {
        _canSetPriority = canSet;
        _readPriority = read;
        _setPriority = set;
    }

    internal void EnableControlActions(Func<ProcessUsage, bool> canControl, Func<ProcessUsage, bool> canSuspend,
        Func<ProcessUsage, bool> suspendedByWinMon,
        Func<ProcessUsage, bool?> isSuspended, Func<ProcessUsage, EfficiencyModeState> readEfficiency,
        Action<string, ProcessDetailsSnapshot> control, Func<ProcessUsage, bool>? showSuspendedStatus = null)
    {
        _showSuspendedStatus = showSuspendedStatus;
        _canControl = canControl;
        _canSuspend = canSuspend;
        _suspendedByWinMon = suspendedByWinMon;
        _isSuspended = isSuspended;
        _readEfficiency = readEfficiency;
        _control = control;
    }

    internal void EnableInspectionActions(Action<ProcessDetailsSnapshot> properties,
        Action<ProcessDetailsSnapshot> copy,
        Action<ProcessUsage> location, Action<ProcessUsage> dump, Func<ProcessUsage, bool> canDump,
        Func<bool> historical, Action<string, ProcessDetailsSnapshot>? navigate = null,
        Func<string, ProcessDetailsSnapshot, bool>? canNavigate = null, Action<string>? copyHistory = null)
    {
        _properties = properties;
        _copyDetails = copy;
        _copyHistory = copyHistory;
        _openLocation = location;
        _dump = dump;
        _canDump = canDump;
        _historical = historical;
        _navigate = navigate;
        _canNavigate = canNavigate;
    }

    internal static MenuItem ActionItem(string header, Geometry geometry)
    {
        var item = new MenuItem { Header = header };
        var icon = new Path
        {
            Data = geometry, Width = 16, Height = 16,
            Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        icon.SetBinding(Shape.StrokeProperty,
            new Binding(nameof(MenuItem.Foreground)) { Source = item });
        item.Icon = icon;
        return item;
    }

    internal void EnableCaptureRuleAction(Action<string> add)
    {
        _addCaptureRule = add;
    }

    internal bool PrepareProcessMenu()
    {
        if (ContextMenu is null) return false;
        ContextMenu.Items.Clear();
        if (_usage is not { } target || _canEnd is null || _end is null) return false;
        // Capture now: live ranking may replace this row while the menu is open.
        AddAskAiMenuItems?.Invoke(ContextMenu, target);
        var item = ActionItem(
            target.MemberIds.Count > 0
                ? Strings.Format(Strings.EndGroupMenu, target.Name)
                : Strings.Format(Strings.EndPID, target.Name, target.ProcessId), ButtonIcon.Cancel);
        item.IsEnabled = _canEnd(target);
        item.ToolTip = Strings.AvailableForLiveProcesses;
        AddDetailsItems();
        AddPopOutMenuItem(ContextMenu, target, _grouped, PopOutRequested);

        if (_togglePin is not null && _isPinned is not null)
        {
            var grouped = _grouped;
            var pinItem = ActionItem(_isPinned(target, grouped) ? Strings.UnpinProcess : Strings.PinProcess,
                ButtonIcon.Pin);
            pinItem.Click += (_, _) => _togglePin(target, grouped);
            ContextMenu.Items.Add(pinItem);
        }

        if (_addCaptureRule is { } addCaptureRule && target.ProcessId > 0)
        {
            var executable = target.ImagePath.Length <= 512 && System.IO.Path.IsPathFullyQualified(target.ImagePath)
                ? target.ImagePath
                : target.Name.Trim();
            if (executable.Length is > 0 and <= 512)
            {
                var capture = ActionItem(Strings.CaptureAddRuleMenu, ButtonIcon.CaptureFrame);
                capture.Click += (_, _) => addCaptureRule(executable);
                ContextMenu.Items.Add(capture);
            }
        }

        AddDumpItem();
        AddPriorityItem(target);
        if (_canControl is not null) AddProcessControlItems(target);

        if (_canEndTree is not null && _endTree is not null && !_grouped)
            ContextMenu.Items.Add(EndTreeItem(!_unavailable && _canEndTree(target), () => _endTree(target)));

        item.IsEnabled &= !_unavailable;
        item.Click += (_, _) => _end(target);
        ContextMenu.Items.Add(item);
        return true;

        void AddDetailsItems()
        {
            if (_properties is not null && _copyDetails is not null && _openLocation is not null && _dump is not null)
            {
                var snapshot = new ProcessDetailsSnapshot(target, _grouped, _sampleAt, _historical?.Invoke() == true,
                    !_unavailable, _state, _sampleKey);
                var properties = ActionItem(Strings.ProcessProperties + "…", ButtonIcon.Info);
                properties.Click += (_, _) => _properties(snapshot);
                ContextMenu.Items.Add(properties);
                var location = ActionItem(Strings.OpenFileLocation, ButtonIcon.Folder);
                location.IsEnabled = !string.IsNullOrWhiteSpace(target.ImagePath);
                location.Click += (_, _) => _openLocation(target);
                ContextMenu.Items.Add(location);
                var copy = ActionItem(Strings.CopyDetails, ButtonIcon.Copy);
                copy.Click += (_, _) => _copyDetails(snapshot);
                ContextMenu.Items.Add(copy);
                if (_copyHistory is { } copyHistory)
                {
                    var samples = _historySamples;
                    var seconds = _historySeconds;
                    var name = _name.Text;
                    var history = ActionItem(Strings.CopyHistory, ButtonIcon.Copy);
                    history.IsEnabled = samples.Count > 0;
                    history.Click += (_, _) => copyHistory(RowHistoryText.Process(name, snapshot, samples, seconds));
                    ContextMenu.Items.Add(history);
                }

                if (_navigate is not null)
                    foreach (var (label, action) in new[]
                                 { (Strings.ShowInConnections, "connections"), (Strings.ShowInUsage, "usage") })
                    {
                        var navigate = ActionItem(label, ButtonIcon.Process);
                        navigate.IsEnabled = _canNavigate?.Invoke(action, snapshot) == true;
                        navigate.Click += (_, _) => _navigate(action, snapshot);
                        ContextMenu.Items.Add(navigate);
                    }

                ContextMenu.Items.Add(new Separator());
            }
        }

        void AddDumpItem()
        {
            if (_dump is not null)
            {
                var dump = ActionItem(Strings.CreateDumpFile + "…", ButtonIcon.Save);
                dump.IsEnabled = !_unavailable && _canDump?.Invoke(target) == true;
                dump.ToolTip = Strings.ProcessDumpUnavailable;
                dump.Click += (_, _) => _dump(target);
                ContextMenu.Items.Add(dump);
                ContextMenu.Items.Add(new Separator());
            }
        }
    }

    private void AddPriorityItem(ProcessUsage target)
    {
        if (_canSetPriority is not null && _readPriority is not null && _setPriority is not null)
        {
            ContextMenu.Items.Add(ProcessPriorityMenu.Create(target,
                !_unavailable && _canSetPriority(target), _readPriority, _setPriority));
            ContextMenu.Items.Add(new Separator());
        }
    }

    private void AddProcessControlItems(ProcessUsage target)
    {
        if (_suspendedByWinMon is not null && _control is not null)
        {
            var snapshot = new ProcessDetailsSnapshot(target, _grouped, _sampleAt, _historical?.Invoke() == true,
                !_unavailable, _state, _sampleKey);
            var enabled = !_unavailable && !_grouped && _historical?.Invoke() != true && _canControl!(target);
            var owned = _suspendedByWinMon(target);
            var observed = enabled ? _isSuspended?.Invoke(target) : null;
            AddSuspensionItem(target, enabled, observed);
            var affinity = ActionItem(Strings.SetAffinity, ButtonIcon.Process);
            affinity.IsEnabled = enabled;
            affinity.Click += (_, _) => _control("affinity", snapshot);
            ContextMenu.Items.Add(affinity);
            AddEfficiencyItem(target, enabled);

            void AddSuspensionItem(ProcessUsage process, bool eligible, bool? status)
            {
                var suspend = ActionItem(owned ? Strings.ResumeProcess : Strings.SuspendProcess, ButtonIcon.Cancel);
                suspend.IsEnabled = eligible && (owned || status != true) &&
                                    (owned || _canSuspend?.Invoke(process) == true);
                suspend.ToolTip = status == true && !owned
                    ? Strings.ProcessStillSuspended
                    : Strings.SuspendProcessUnavailable;
                suspend.Click += (_, _) => _control(owned ? "resume" : "suspend", snapshot);
                ContextMenu.Items.Add(suspend);
            }

            void AddEfficiencyItem(ProcessUsage process, bool eligible)
            {
                var efficiency = ActionItem(Strings.EfficiencyMode, ButtonIcon.Peak);
                efficiency.IsCheckable = true;
                efficiency.IsEnabled = eligible;
                var efficiencyState = eligible
                    ? _readEfficiency?.Invoke(process) ?? EfficiencyModeState.Unavailable
                    : EfficiencyModeState.Unavailable;
                efficiency.IsChecked = efficiencyState == EfficiencyModeState.On;
                efficiency.ToolTip = efficiencyState is EfficiencyModeState.Mixed or EfficiencyModeState.Unavailable
                    ? Strings.EfficiencyModeMixed
                    : Strings.EfficiencyModeWindows10Note;
                efficiency.Click += (_, _) => _control("efficiency", snapshot);
                ContextMenu.Items.Add(efficiency);
            }
        }
    }

    public ProcessRow()
    {
        Height = 36;
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2 ||
                e.OriginalSource is DependencyObject source && (ReferenceEquals(source, _pin) || _pin.IsAncestorOf(source)) ||
                _usage is not { } usage || _properties is null)
                return;
            _properties(new ProcessDetailsSnapshot(usage, _grouped, _sampleAt, _historical?.Invoke() == true,
                !_unavailable, _state, _sampleKey));
            e.Handled = true;
        };
        PreviewMouseDown += (_, _) =>
        {
            if (_usage is { } usage) ProcessSelected?.Invoke(usage, _grouped);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.None &&
                SetCollapsed(e.Key == Key.Left))
            {
                e.Handled = true;
                return;
            }

            if (e.Key is not (Key.Enter or Key.Space) || _usage is not { } usage) return;
            ProcessSelected?.Invoke(usage, _grouped);
            e.Handled = true;
        };
        _selection.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _selection.SetResourceReference(Border.BackgroundProperty, "Raised");
        SetColumnSpan(_selection, 9);
        Children.Add(_selection);
        var separator = new Border { BorderThickness = new Thickness(0, 0, 0, 1), IsHitTestVisible = false };
        separator.SetResourceReference(Border.BorderBrushProperty, "Line");
        SetColumnSpan(separator, 9);
        Children.Add(separator);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(55) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        stack.Children.Add(_name);
        stack.Children.Add(_pid);
        _process.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _process.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _process.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _process.ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(_icon, 2);
        SetColumn(stack, 3);
        _process.Children.Add(_pin);
        _process.Children.Add(_icon);
        _process.Children.Add(stack);
        Children.Add(_process);
        Children.Add(_graph);
        SetColumn(_graph, 1);
        Children.Add(_value);
        SetColumn(_value, 2);
        Children.Add(_gpu);
        SetColumn(_gpu, 3);
        Children.Add(_memory);
        SetColumn(_memory, 4);
        Children.Add(_gpuMemory);
        SetColumn(_gpuMemory, 5);
        _io.Margin = new Thickness(0, 0, 8, 0);
        Children.Add(_io);
        SetColumn(_io, 6);
        Children.Add(_threads);
        SetColumn(_threads, 7);
        Children.Add(_handles);
        SetColumn(_handles, 8);
        foreach (var text in new[] { _name, _value, _gpu, _memory, _gpuMemory, _io, _threads, _handles })
            text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _pid.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _memory.ToolTip = Strings.ResidentWorkingSetIncludingSharedPagesDoesNotSumTo;
        _io.ToolTip = Strings.ReadWriteIOIncludesFileNetworkAndDeviceOperations;
    }

    /// <summary>Size the shared columns. A narrow tree gives the history column's space to the indented names.</summary>
    /// <param name="gpuMemory">Show GPU memory, which has no room beside every other column in a small window.</param>
    /// <param name="handles">Show handles, which give their space to GPU memory when a small window sorts by it.</param>
    internal static void SetColumnWidths(Grid grid, bool narrow, bool tree, bool gpuMemory, bool handles)
    {
        grid.ColumnDefinitions[1].Width = new GridLength(narrow ? tree ? 0 : 64 : 160);
        grid.ColumnDefinitions[2].Width = new GridLength(narrow ? 45 : 55);
        grid.ColumnDefinitions[3].Width = new GridLength(narrow ? 46 : 62);
        grid.ColumnDefinitions[4].Width = new GridLength(narrow ? 76 : 90);
        grid.ColumnDefinitions[5].Width = new GridLength(gpuMemory ? narrow ? 76 : 84 : 0);
        grid.ColumnDefinitions[6].Width = new GridLength(narrow ? 83 : 95);
        grid.ColumnDefinitions[8].Width = new GridLength(handles ? 66 : 0);
    }

    internal void Update(ProcessUsage usage, IReadOnlyList<MonitorSample> samples, int seconds, bool showPid,
        ProcessGraphData? data, bool grouped = false, PinnedProcessState state = PinnedProcessState.Present)
    {
        ArgumentNullException.ThrowIfNull(usage);
        _io.ToolTip = Strings.ReadWriteIOIncludesFileNetworkAndDeviceOperations;
        _usage = usage;
        _grouped = grouped;
        _unavailable = state != PinnedProcessState.Present;
        _historySamples = data?.Samples ?? samples;
        _historySeconds = seconds;
        _sampleAt = samples.LastOrDefault()?.Timestamp;
        _sampleKey = samples.LastOrDefault() is { } observed ? SampleKey.Of(observed) : null;
        _state = StateText(state);
        UpdatePinAppearance(usage, grouped);
        var members = usage.MemberCount > 1;
        var (name, tooltipName, identity, publisherAndPath) = UpdateName(usage, grouped);
        var kind = usage.NotResponding ? Strings.FlightRecorderCrashNotResponding : usage.HasAppWindow switch
        {
            true => Strings.ProcessKindApp, false => Strings.ProcessKindBackground, null => Strings.Unknown
        };
        _pid.Text = showPid
            ? $"{(members ? Strings.Format(Strings.Processes, usage.MemberCount) : Strings.Format(Strings.PID, usage.ProcessId))} · {kind}"
            : kind;
        _pid.Visibility = Visibility.Visible;
        UpdateCpuAndGpu(usage);
        var history = UpdateGraph(usage, samples, seconds, data, grouped);
        ToolTip = Strings.Format(Strings.LastMinSameScaleForEveryRow, tooltipName, identity, publisherAndPath, history,
            seconds / 60d);
        UpdateIcon(usage);
        UpdateResourceColumns(usage, grouped);
        if (_unavailable) ShowUnavailable(usage.ProcessId, state);
        UpdateAccessibleName(usage, name, members, kind, state);
        RefreshSuspensionStatus();
    }

    private void UpdatePinAppearance(ProcessUsage usage, bool grouped)
    {
        var pinned = _isPinned?.Invoke(usage, grouped) == true;
        ButtonIcon.SetData(_pin, pinned ? ButtonIcon.PinFilled : ButtonIcon.Pin);
        ButtonIcon.SetFilled(_pin, pinned);
        _pin.ToolTip = pinned ? Strings.UnpinProcess : Strings.PinProcess;
        AutomationProperties.SetName(_pin,
            $"{_pin.ToolTip}: {(string.IsNullOrWhiteSpace(usage.AppName) ? usage.Name : usage.AppName)}");
        SetResourceKey(ref _pinForeground, _pin, Control.ForegroundProperty, pinned ? "ProcessPinAccent" : "Muted");
        SetResourceKey(ref _background, this, BackgroundProperty, pinned ? "SectionHeaderSurface" : "Surface");
        SetResourceKey(ref _nameForeground, _name, TextBlock.ForegroundProperty, _unavailable ? "Muted" : "Text");
    }

    internal static void AddPopOutMenuItem(ContextMenu menu, ProcessUsage process, bool grouped,
        Action<ProcessUsage, bool, string>? open)
    {
        if (open is null || process.ProcessId <= 0) return;
        var name = PopOutName(process);
        var item = ActionItem(Strings.PopOutMonitor, ButtonIcon.Compact);
        item.Click += (_, _) => open(process, grouped, name);
        menu.Items.Add(item);
    }

    internal static string DisplayName(ProcessUsage usage) =>
        !string.IsNullOrWhiteSpace(usage.AppName) ? usage.AppName
        : !string.IsNullOrWhiteSpace(usage.ProductName) ? usage.ProductName : usage.Name;

    internal static string PopOutName(ProcessUsage usage) => NameWithMembers(usage, DisplayName(usage));

    private static string NameWithMembers(ProcessUsage usage, string name) =>
        usage.MemberCount > 1 ? $"{name} ×{usage.MemberCount}" : name;

    private (string Name, string TooltipName, string Identity, string PublisherAndPath) UpdateName(
        ProcessUsage usage, bool grouped)
    {
        var name = DisplayName(usage);
        _name.Text = NameWithMembers(usage, name);
        var tooltipName = name == usage.Name ? _name.Text : $"{_name.Text} ({usage.Name})";
        var path = usage.ImagePath.Length > 0 ? usage.ImagePath : Strings.ExecutablePathUnavailable;
        var publisherAndPath = string.IsNullOrWhiteSpace(usage.Publisher) ? path : $"{usage.Publisher}\n{path}";
        var identity = grouped ? MemberList(usage) : Strings.Format(Strings.PID, usage.ProcessId);
        // The name tooltip rarely changes for a row; build it only when one of its parts does.
        if (_nameTipParts != (tooltipName, identity, publisherAndPath))
        {
            _nameTipParts = (tooltipName, identity, publisherAndPath);
            _name.ToolTip = $"{tooltipName} · {identity}\n{publisherAndPath}";
        }

        return (name, tooltipName, identity, publisherAndPath);
    }

    private void UpdateCpuAndGpu(ProcessUsage usage)
    {
        _value.Text = Strings.Format(Strings.PercentOneDecimal, usage.CpuPercent);
        _gpu.Text = usage.GpuPercent is { } percent
            ? Strings.Format(Strings.PercentOneDecimal, percent)
            : Strings.MissingReading;
        _gpu.ToolTip = usage.GpuPercent is not null
            ? Strings.Format(Strings.BusiestEnginePerIntervalAveragedOverReadableIntervalsInThe, usage.GpuEngine,
                usage.GpuId)
            : Strings.GPUUtilizationUnavailableForThisProcessNoValidCounterOr;
    }

    private string UpdateGraph(ProcessUsage usage, IReadOnlyList<MonitorSample> samples, int seconds,
        ProcessGraphData? data, bool grouped)
    {
        if (data is null) _graph.SetData(samples, seconds, null, usage);
        else _graph.SetProcessData(data, seconds, usage);
        var scale = _graph.ScaleMaximum;
        return (data?.Sort ?? ProcessSort.Cpu) switch
        {
            ProcessSort.Gpu => Strings.Format(Strings.History0GPUUtilization,
                grouped ? Strings.BusiestMemberGpuTitle : Strings.GPU, scale),
            ProcessSort.Memory => Strings.Format(Strings.History0MiB,
                grouped ? Strings.SummedPrivateMemoryTitle : Strings.ResidentMemory, scale / 1_048_576d),
            ProcessSort.Io => Strings.Format(Strings.History0MBS,
                grouped ? Strings.SummedReadWriteIO : Strings.ReadWriteIO, scale / 1_000_000d),
            ProcessSort.Threads => Strings.Format(Strings.HistoryCount, Strings.Threads, scale),
            ProcessSort.Handles => Strings.Format(Strings.HistoryCount, Strings.Handles, scale),
            ProcessSort.GpuMemory => Strings.Format(Strings.History0MiB, Strings.GpuMemory, scale / 1_048_576d),
            _ => Strings.Format(Strings.History0OfTotalMachineCPU, grouped ? Strings.SummedCpuTitle : Strings.CPU,
                scale)
        };
    }

    private void UpdateIcon(ProcessUsage usage)
    {
        var nextIdentity = (usage.ProcessId, usage.CreationTicks);
        if (_identity != nextIdentity)
        {
            _identity = nextIdentity;
            _icon.Source = ProcessIconProvider.Fallback;
            _ = LoadIconAsync(usage, nextIdentity);
        }
    }

    private void UpdateResourceColumns(ProcessUsage usage, bool grouped)
    {
        // Working sets share pages, so a group shows summed private bytes instead.
        _memory.Text = (grouped ? usage.PrivateBytes : usage.WorkingSetBytes) is { } bytes
            ? TableMetricText.Memory(bytes)
            : Strings.MissingReading;
        _memory.ToolTip = grouped
            ? Strings.PrivateBytesSummedAcrossThisExecutableSCurrentProcesses
            : Strings.ResidentWorkingSetIncludingSharedPagesDoesNotSumTo;
        _gpuMemory.Text = GpuMemoryText(usage.GpuMemoryBytes);
        _gpuMemory.ToolTip = Strings.ProcessGpuMemoryExplanation;
        _io.Text = usage.IoBytesPerSecond is { } rate
            ? TableMetricText.IoRate(rate)
            : Strings.MissingReading;
        _threads.Text = usage.ThreadCount?.ToString("N0") ?? Strings.MissingReading;
        _handles.Text = usage.HandleCount?.ToString("N0") ?? Strings.MissingReading;
        _threads.ToolTip = Strings.ProcessThreadsExplanation;
        _handles.ToolTip = Strings.ProcessHandlesExplanation;
    }

    private static string GpuMemoryText(ulong? bytes)
    {
        return bytes is { } used ? TableMetricText.Memory(used) : Strings.MissingReading;
    }

    private void ShowUnavailable(int processId, PinnedProcessState state)
    {
        var status = StateText(state);
        _pid.Text = $"{Strings.Format(Strings.PID, processId)} · {status}";
        foreach (var text in new[] { _value, _gpu, _memory, _gpuMemory, _io, _threads, _handles })
            text.Text = Strings.MissingReading;
        _gpu.ToolTip = status;
    }

    private void UpdateAccessibleName(ProcessUsage usage, string name, bool members, string kind,
        PinnedProcessState state)
    {
        AutomationProperties.SetName(this,
            Strings.Format(Strings.OfTotalCPUAveragedOver5SecondsGPUAveragedOver, name,
                members
                    ? Strings.Format(Strings.Processes, usage.MemberCount)
                    : Strings.Format(Strings.Process, usage.ProcessId), _value.Text, _gpu.Text, _memory.Text,
                _io.Text) + $" · {kind} · {Strings.Threads}: {_threads.Text} · {Strings.Handles}: {_handles.Text} · {Strings.GpuMemory}: {_gpuMemory.Text}");
        if (_unavailable)
            AutomationProperties.SetName(this,
                AutomationProperties.GetName(this) + $" · {StateText(state)}");
    }

    internal void RefreshSuspensionStatus()
    {
        var suspended = !_unavailable && !_grouped && _historical?.Invoke() != true &&
                        _usage is { } usage && _showSuspendedStatus?.Invoke(usage) == true;
        if (!suspended && !_suspensionStatusShown) return;
        var suffix = " · " + Strings.ProcessSuspendedByWinMon;
        if (suspended && !_pid.Text.EndsWith(suffix, StringComparison.Ordinal))
        {
            _pid.Text += suffix;
            AutomationProperties.SetName(this, AutomationProperties.GetName(this) + suffix);
        }
        else if (!suspended && _pid.Text.EndsWith(suffix, StringComparison.Ordinal))
        {
            _pid.Text = _pid.Text[..^suffix.Length];
            var name = AutomationProperties.GetName(this);
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                AutomationProperties.SetName(this, name[..^suffix.Length]);
        }

        _suspensionStatusShown = suspended;
    }

    // A new resource reference is re-resolved through the element tree, so set one only when the key changes.
    internal static void SetResourceKey(ref string? current, FrameworkElement element, DependencyProperty property,
        string key)
    {
        if (current == key) return;
        current = key;
        element.SetResourceReference(property, key);
    }

    internal static string StateText(PinnedProcessState state)
    {
        return state switch
        {
            PinnedProcessState.Exited => Strings.ProcessExited,
            PinnedProcessState.NotRecorded => Strings.ProcessNotRecorded,
            PinnedProcessState.Unavailable => Strings.Unavailable,
            _ => ""
        };
    }

    /// <summary>Show the measured processes ranked below the visible rows as one muted summary line.</summary>
    /// <param name="count">Measured processes outside the visible rows.</param>
    /// <param name="cpuPercent">Their summed CPU as a percentage of total machine capacity.</param>
    /// <param name="ioBytesPerSecond">Their summed read/write I/O, if any was readable.</param>
    /// <param name="grouped">Whether the count represents executable groups.</param>
    /// <param name="gpuMemoryBytes">Their summed GPU memory, if any was readable.</param>
    internal void ShowRemainder(int count, double cpuPercent, double? ioBytesPerSecond, bool grouped = false,
        ulong? gpuMemoryBytes = null)
    {
        _icon.Visibility = Visibility.Hidden;
        _graph.Visibility = Visibility.Hidden;
        _pid.Visibility = Visibility.Collapsed;
        if (!_remainderMuted)
        {
            _remainderMuted = true;
            _value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _io.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _gpuMemory.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }
        SetResourceKey(ref _nameForeground, _name, TextBlock.ForegroundProperty, "Muted");
        _name.Text = grouped
            ? Strings.Format(Strings.OtherExecutables, count)
            : Strings.Format(Strings.OtherProcesses, count);
        _name.ToolTip = null;
        _nameTipParts = default;
        _value.Text = Strings.Format(Strings.PercentOneDecimal, cpuPercent);
        _memory.Text = "";
        _gpuMemory.Text = GpuMemoryText(gpuMemoryBytes);
        _gpuMemory.ToolTip = Strings.ProcessGpuMemoryExplanation;
        _threads.Text = "";
        _handles.Text = "";
        _gpu.Text = Strings.MissingReading;
        _gpu.ToolTip = Strings.GPUPercentagesRepresentDifferentEnginesAndCannotBeSummed;
        _io.Text = ioBytesPerSecond is { } rate
            ? TableMetricText.IoRate(rate)
            : Strings.MissingReading;
        ToolTip = Strings.RemainingProcessesInTheCurrentRankingCPUAndIO;
        AutomationProperties.SetName(this,
            Strings.Format(Strings.OtherOfTotalCPUCombinedAveragedOver5Seconds, count,
                grouped ? Strings.Executables : Strings.ProcessesLowercase, _value.Text));
    }

    private static string MemberList(ProcessUsage usage)
    {
        if (usage.MemberIds.Count <= 1) return Strings.Format(Strings.PID, usage.ProcessId);
        var shown = string.Join(", ", usage.MemberIds.Take(12));
        return usage.MemberIds.Count > 12
            ? Strings.Format(Strings.PIDsMore, shown, usage.MemberIds.Count - 12)
            : Strings.Format(Strings.PIDs, shown);
    }

    private async Task LoadIconAsync(ProcessUsage usage, (int, long) requestedIdentity)
    {
        var source = await ProcessIconProvider.GetAsync(usage);
        // Ranking can replace this row while the executable icon is being read.
        if (_identity == requestedIdentity) _icon.Source = source;
    }

    internal async Task SetExampleIconAsync(string path)
    {
        if (_usage is not { } usage) return;
        var identity = _identity;
        await ProcessIconProvider.GetAsync(usage);
        var icon = await ProcessIconProvider.GetForPathAsync(path);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        if (_identity == identity) _icon.Source = icon;
    }

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new RowAutomationPeer(this);
    }

    private static TextBlock Cell()
    {
        return new TextBlock
        {
            FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>
    /// Exposes the row as one element whose name already carries every cell, plus the pin button.
    /// WPF re-walks the automation tree after each layout pass while a client listens, so hiding the
    /// per-cell text, icon and graph peers keeps that walk proportional to the row count.
    /// </summary>
    private sealed class RowAutomationPeer(ProcessRow owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore()
        {
            return nameof(ProcessRow);
        }

        // WPF re-checks every Custom peer's subtree on each layout pass; a data item is re-checked only when invalidated.
        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            return AutomationControlType.DataItem;
        }

        // WPF compares Name after every layout pass and raises an event when it differs, so the name carries
        // only the identity; the per-tick readings travel as help text, which is never compared.
        protected override string GetNameCore()
        {
            var row = (ProcessRow)Owner;
            return row._pid.Visibility == Visibility.Visible ? $"{row._name.Text} · {row._pid.Text}" : row._name.Text;
        }

        protected override string GetHelpTextCore()
        {
            return AutomationProperties.GetName(Owner);
        }

        protected override List<AutomationPeer>? GetChildrenCore()
        {
            var row = (ProcessRow)Owner;
            List<AutomationPeer>? children = null;
            if (row._pin.Visibility == Visibility.Visible && CreatePeerForElement(row._pin) is { } pin)
                children = [pin];
            if (row._branch is { Visibility: Visibility.Visible } button && CreatePeerForElement(button) is { } branch)
                (children ??= []).Add(branch);
            return children;
        }
    }
}
