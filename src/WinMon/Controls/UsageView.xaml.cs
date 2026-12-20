using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>How the Usage tab ranks apps; stored by number in preferences.</summary>
internal enum UsageSort
{
    CpuTime,
    Io,
    GpuTime,
    Processes,
    LastActive
}

/// <summary>The Usage tab's list choices, stored in preferences.</summary>
internal sealed record UsageListSettings(int TopCount, UsageSort Sort, bool AppsOnly);

/// <summary>One refresh of the Usage tab: the ledger's totals and the newest sample's time.</summary>
internal sealed record UsageFrame(
    IReadOnlyList<AppUsage> Apps,
    long MachineBusyTicks,
    long NotAttributedTicks,
    DateTimeOffset Since,
    DateTimeOffset? Latest,
    bool Capturing,
    bool Complete = true,
    bool Available = true)
{
    public string? Notice { get; init; }
    public bool Archived { get; init; }
}

/// <summary>Per-app CPU time, I/O and GPU time since WinMon started; see docs/design/USAGE-TAB.md.</summary>
public partial class UsageView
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

    private ObservableCollection<UsageDisplayRow> _rows = [];
    private readonly Dictionary<string, UsageDisplayRow> _rowsByKey = new(StringComparer.OrdinalIgnoreCase);
    private UsageFrame? _frame;
    private UsageDisplayRow? _contextRow;
    private bool _ready;
    private bool? _wideActionBar;
    private bool _refreshingRows;

    // The user's choice, kept while its app is out of the list (search, top count, a sort change) so it comes back.
    private string? _selectedKey;

    internal bool ActionsHidden
    {
        get => ActionsDrawer.Collapsed;
        set => ActionsDrawer.SetCollapsed(value);
    }

    internal event Action<bool>? ActionsHiddenChanged;

    internal event Action<UsageListSettings>? SettingsChanged;
    internal event Action<string>? CopyRequested;
    internal event Action<string, string>? PropertiesRequested;
    internal event Action? ResetRequested;
    internal event Action? PeriodChanged;
    internal int ArchiveDays => ArchiveScope.SelectedIndex switch { 1 => 1, 2 => 7, _ => 0 };
    private DateTime? _archiveDate;
    private DatePicker? _archivePicker;
    internal DatePicker? ArchivePicker => _archivePicker;
    private bool _refreshingArchiveCalendar;
    internal Func<DateTime> GetArchiveToday { get; set; } = () => DateTime.Today;
    internal DateTime ArchiveDate => _archiveDate ?? GetArchiveToday();
    internal AppUsage? SelectedApp => (Rows.SelectedItem as UsageDisplayRow)?.App;
    internal Action<ContextMenu, AppUsage>? AddAskAiMenuItems { get; set; }
    internal Action<AppUsage>? PopOutRequested { get; set; }

    private void UpdateArchiveDateHost()
    {
        ArchiveDateHost.Visibility = ArchiveDays > 0 ? Visibility.Visible : Visibility.Collapsed;
        ArchiveDateHost.Content = IsVisible && ArchiveDays > 0 ? ArchiveDate : null;
    }

    private void OnArchiveDateLoaded(object sender, RoutedEventArgs e)
    {
        _archivePicker = (DatePicker)sender;
        RefreshArchiveCalendar();
    }

    private void OnArchiveDateUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_archivePicker, sender)) _archivePicker = null;
    }

    internal void RefreshArchiveCalendar()
    {
        if (_archivePicker is not { } picker) return;
        var today = GetArchiveToday();
        if (picker.DisplayDateEnd == today) return;
        var oldest = today.AddDays(1 - UsageArchive.RetainedDays);
        if (_archiveDate.HasValue)
            _archiveDate = _archiveDate.Value < oldest ? oldest :
                _archiveDate.Value > today ? today : _archiveDate.Value;
        _refreshingArchiveCalendar = true;
        try
        {
            picker.SelectedDate = null;
            picker.DisplayDateStart = null;
            picker.DisplayDateEnd = today;
            picker.DisplayDateStart = oldest;
            picker.SelectedDate = _archiveDate ?? today;
        }
        finally
        {
            _refreshingArchiveCalendar = false;
        }
    }

    private void OnArchiveChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || _refreshingArchiveCalendar) return;
        if (sender is DatePicker picker) _archiveDate = picker.SelectedDate;
        UpdateArchiveDateHost();
        PeriodChanged?.Invoke();
    }

    internal event Action<AppUsage>? ShowInProcessesRequested;

    /// <summary>Whether Show in Processes can find this app now; the window owns history and selection.</summary>
    internal Func<AppUsage, bool>? CanShowInProcesses { get; set; }

    public UsageView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => UpdateArchiveDateHost();
        ActionsDrawer.CollapsedChanged += hidden => ActionsHiddenChanged?.Invoke(hidden);
        foreach (var header in new[] { CpuHeader, IoHeader, GpuHeader, ProcessesHeader, LastActiveHeader })
        {
            header.MouseEnter += (_, _) => header.TextDecorations = TextDecorations.Underline;
            header.MouseLeave += (_, _) => header.TextDecorations = null;
        }

        Rows.ItemsSource = _rows;
        Rows.ContextMenu = new ContextMenu();
        RefreshLabels(new UsageListSettings(20, UsageSort.CpuTime, false));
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

    internal int TopLimit { get; set; } = 20;

    /// <summary>The current list choices.</summary>
    internal UsageListSettings Settings => new(
        TopLimit,
        (UsageSort)Math.Clamp(Sort.SelectedIndex, 0, 4), AppsOnly.IsChecked == true);

    /// <summary>Show saved list choices without raising <see cref="SettingsChanged"/>.</summary>
    internal void Load(UsageListSettings settings)
    {
        _ready = false;
        RefreshLabels(settings);
        _ready = true;
        RefreshRows();
    }

    internal void Update(UsageFrame frame)
    {
        _frame = frame;
        RefreshRows();
    }

    internal event Action<string>? SearchRequested;
    internal event Action? ShowAllRequested;

    private void ApplyNavigationSearch(string query)
    {
        if (SearchRequested is { } request) request(query);
        else SearchText = query;
    }

    internal bool ShowApp(ProcessUsage process)
    {
        var app = Find(process);
        if (app is null) return false;
        AppsOnly.IsChecked = false;
        ApplyNavigationSearch(string.Empty);
        RefreshRows();
        var row = _rows.FirstOrDefault(row => ProcessIdentityPolicy.Windows.Comparer.Equals(row.Key, app.Key));
        if (row is null)
        {
            if (ShowAllRequested is { } request) request();
            else TopLimit = 0;
            RefreshRows();
            row = _rows.FirstOrDefault(row => ProcessIdentityPolicy.Windows.Comparer.Equals(row.Key, app.Key));
        }

        if (row is null) return false;
        Rows.SelectedItem = row;
        Rows.ScrollIntoView(row);
        return true;
    }

    private AppUsage? Find(ProcessUsage process)
    {
        var key = ProcessIdentityPolicy.Windows.ExecutableKey(process);
        return _frame?.Apps.FirstOrDefault(app => app.Key != UsageLedger.OtherAppsKey &&
                                                  ProcessIdentityPolicy.Windows.Comparer.Equals(app.Key, key));
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Load(Settings);
        ArrangeActionBar();
    }

    private void ArrangeActionBar()
    {
        if (!_ready || ContentColumn.ActualWidth <= 0) return;
        ActionControls.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var wide = ContentColumn.ActualWidth >=
                   ActionControls.DesiredSize.Width - ActionDrawer.CollapseButtonSpace + 300;
        if (_wideActionBar == wide) return;
        _wideActionBar = wide;
        ActionBarGrid.ColumnDefinitions[1].Width = wide ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(ActionControls, wide ? 0 : 1);
        Grid.SetColumn(ActionControls, wide ? 1 : 0);
        ActionControls.Margin = wide ? new Thickness() : new Thickness(0, 6, 0, 0);
    }

    private void RefreshLabels(UsageListSettings settings)
    {
        TopLimit = TopCountChoices.IsSupported(settings.TopCount) ? settings.TopCount : 20;
        Sort.ItemsSource = new[]
            { Strings.UsageCpuTime, Strings.IO, Strings.UsageGpuTime, Strings.ProcessesTab, Strings.UsageLastActive };
        Sort.SelectedIndex = Math.Clamp((int)settings.Sort, 0, 4);
        AppsOnly.IsChecked = settings.AppsOnly;
    }

    private void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SettingsChanged?.Invoke(Settings);
        RefreshRows();
    }

    private void OnRankHeader(object sender, MouseButtonEventArgs e)
    {
        Sort.SelectedIndex = ReferenceEquals(sender, CpuHeader) ? 0 :
            ReferenceEquals(sender, IoHeader) ? 1 :
            ReferenceEquals(sender, GpuHeader) ? 2 :
            ReferenceEquals(sender, ProcessesHeader) ? 3 : 4;
        e.Handled = true;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroll || scroll.ViewportWidth <= 0) return;
        HeaderScroll.Width = scroll.ViewportWidth;
        ColumnHeaders.Width = Math.Max(ColumnHeaders.MinWidth,
            scroll.ViewportWidth - ColumnHeaders.Margin.Left - ColumnHeaders.Margin.Right);
        NotAttributedRow.Width = ColumnHeaders.Width;
        HeaderScroll.ScrollToHorizontalOffset(e.HorizontalOffset);
    }

    private void UpdateRankHeaders()
    {
        (TextBlock Header, string Label, string Help)[] headers =
        [
            (CpuHeader, Strings.UsageCpuTime, Strings.UsageCpuTimeHelp), (IoHeader, Strings.IO, Strings.UsageIoHelp),
            (GpuHeader, Strings.UsageGpuTime, Strings.UsageGpuTimeHelp),
            (ProcessesHeader, Strings.ProcessesTab, Strings.UsageProcessesHelp),
            (LastActiveHeader, Strings.UsageLastActive, Strings.UsageLastActive)
        ];
        for (var i = 0; i < headers.Length; i++)
        {
            var (header, label, help) = headers[i];
            var active = Sort.SelectedIndex == i;
            header.Text = active ? label + " ▾" : label;
            header.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            header.ToolTip = help;
            if (header.Tag is bool shown && shown == active) continue;
            header.Tag = active;
            header.SetResourceReference(TextBlock.ForegroundProperty, active ? "Text" : "Muted");
        }
    }

    /// <summary>The apps the list shows, in order, after search, App only and the Top N limit.</summary>
    internal static IReadOnlyList<AppUsage> Visible(IReadOnlyList<AppUsage> apps, UsageListSettings settings,
        string query)
    {
        return UsageQuery.Select(apps, (int)settings.Sort, query, settings.AppsOnly, settings.TopCount,
            UsageText.DisplayName);
    }

    private void RefreshRows()
    {
        if (!_ready) return;
        UpdateRankHeaders();
        var frame = _frame;
        var visible = frame is null ? [] : Visible(frame.Apps, Settings, SearchText);
        var desired = new List<UsageDisplayRow>(visible.Count);
        foreach (var app in visible)
        {
            if (!_rowsByKey.TryGetValue(app.Key, out var row))
            {
                _rowsByKey[app.Key] = row = new UsageDisplayRow(app.Key);
                LoadIcon(row, app.ImagePath);
            }

            row.Update(app, frame!.MachineBusyTicks, frame.Latest, frame.Archived);
            desired.Add(row);
        }

        var selectedKey = _selectedKey;
        _refreshingRows = true;
        try
        {
            ApplyRowOrder(desired);
            Rows.SelectedItem = selectedKey is null ? null : _rows.FirstOrDefault(row => row.Key == selectedKey);
        }
        finally
        {
            _refreshingRows = false;
        }

        if (frame is not null && _rowsByKey.Count > frame.Apps.Count * 2 + 64)
        {
            // A reset clears the ledger; drop rows for apps it no longer has.
            var keys = frame.Apps.Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in _rowsByKey.Keys.Where(key => !keys.Contains(key)).ToArray()) _rowsByKey.Remove(key);
        }

        UpdateFrameControls(frame);
        UpdateActionBar();
    }

    private void ApplyRowOrder(List<UsageDisplayRow> desired)
    {
        var sharedCount = Math.Min(_rows.Count, desired.Count);
        var firstChanged = 0;
        while (firstChanged < sharedCount && ReferenceEquals(_rows[firstChanged], desired[firstChanged]))
            firstChanged++;

        if (HasLargeRowChange(desired, firstChanged, sharedCount))
        {
            _rows = new ObservableCollection<UsageDisplayRow>(desired);
            Rows.ItemsSource = _rows;
            return;
        }

        // Keep containers in place for ordinary frame updates.
        for (var i = firstChanged; i < desired.Count; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], desired[i])) continue;
            var from = _rows.IndexOf(desired[i]);
            if (from > i) _rows.Move(from, i);
            else _rows.Insert(i, desired[i]);
        }

        while (_rows.Count > desired.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    private bool HasLargeRowChange(List<UsageDisplayRow> desired, int firstChanged, int sharedCount)
    {
        const int largeListSize = 256;
        const int changedRowsLimit = 32;
        if (Math.Max(_rows.Count, desired.Count) < largeListSize) return false;

        var changed = Math.Abs(_rows.Count - desired.Count);
        for (var i = firstChanged; i < sharedCount && changed < changedRowsLimit; i++)
            if (!ReferenceEquals(_rows[i], desired[i]))
                changed++;
        return changed >= changedRowsLimit;
    }

    private void UpdateFrameControls(UsageFrame? frame)
    {
        NotAttributedCpu.Text = frame?.Available != true
            ? Strings.MissingReading
            : UsageText.CpuTime(frame.NotAttributedTicks);
        NotAttributedShare.Text =
            frame?.Available != true
                ? Strings.MissingReading
                : UsageText.Share(frame.NotAttributedTicks, frame.MachineBusyTicks);
        CopyUsage.IsEnabled = frame?.Available == true;
        ArchiveScope.IsEnabled = frame is not { Capturing: true, Archived: false };
        ArchiveDateHost.IsEnabled = ArchiveScope.IsEnabled;
        ResetUsage.IsEnabled = frame is { Available: true, Capturing: false };
        Notice.Text = frame is null ? "" :
            frame.Capturing ? UsageText.PeriodNote(frame) :
            _rows.Count == 0 ? Strings.UsageNoAppsMatch : "";
        Notice.Visibility = Notice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingRows) return;
        _selectedKey = (Rows.SelectedItem as UsageDisplayRow)?.Key;
        UpdateActionBar();
    }

    private void UpdateActionBar()
    {
        var row = Rows.SelectedItem as UsageDisplayRow;
        var app = row?.App;
        var other = app?.Key == UsageLedger.OtherAppsKey;
        SelectionName.Text = row?.Name ?? Strings.UsageApp;
        SelectionDetail.Text = row?.Detail ?? "";
        SelectionDetail.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        SelectionIcon.Source = row?.Icon;
        SelectionIcon.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        ActionAccent.SetResourceReference(Border.BackgroundProperty, row is null ? "Line" : "Accent");
        ActionsDrawer.Summarize(SelectionName.Text, SelectionDetail.Text, row is not null);
        Properties.IsEnabled = app is not null && _frame is not null;
        CopyDetails.IsEnabled = app is not null && _frame is not null;
        OpenFileLocation.IsEnabled = app is { ImagePath.Length: > 0 } && !other;
        MoreActions.IsEnabled = app is not null && _frame is not null && !other;
        ArrangeActionBar();
    }

    private void OnProperties(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is UsageDisplayRow { App: { } app } row && _frame is { } frame)
            PropertiesRequested?.Invoke(row.Name, UsageText.Details(app, frame));
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is UsageDisplayRow { App: { } app } && _frame is { } frame)
            CopyRequested?.Invoke(UsageText.Details(app, frame));
    }

    private void OnOpenFileLocation(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is UsageDisplayRow { App: { ImagePath.Length: > 0 } app } &&
            app.Key != UsageLedger.OtherAppsKey)
            OpenLocation(app.ImagePath);
    }

    private static void LoadIcon(UsageDisplayRow row, string path)
    {
        var task = ProcessIconProvider.GetForPathAsync(path);
        if (task.IsCompletedSuccessfully) row.SetIcon(task.Result);
        else _ = SetWhenLoadedAsync();
        return;

        async Task SetWhenLoadedAsync()
        {
            row.SetIcon(await task);
        }
    }

    private void OnCopyUsage(object sender, RoutedEventArgs e)
    {
        if (_frame is { } frame) CopyRequested?.Invoke(UsageText.Report(frame, Settings, SearchText));
    }

    internal string CaptureReport(UsageFrame frame)
    {
        return Strings.UsageTab + Environment.NewLine +
               UsageText.Report(frame, Settings, SearchText);
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        ResetRequested?.Invoke();
    }

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        _contextRow = null;
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Rows, source) is not ListBoxItem item) return;
        _contextRow = item.DataContext as UsageDisplayRow;
        item.IsSelected = true;
        item.Focus();
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = e.OriginalSource is DependencyObject source &&
                  ItemsControl.ContainerFromElement(Rows, source) is ListBoxItem item
            ? item.DataContext as UsageDisplayRow
            : e.CursorLeft < 0
                ? Rows.SelectedItem as UsageDisplayRow
                : _contextRow;
        if (row?.App is not { } app || _frame is not { } frame)
        {
            e.Handled = true;
            return;
        }

        Rows.ContextMenu = CreateMenu(app, frame);
    }

    internal ContextMenu CreateMenu(AppUsage app, UsageFrame frame) => BuildUsageMenu(app, frame, moreOnly: false);

    internal ContextMenu? CreateMoreMenu() =>
        Rows.SelectedItem is UsageDisplayRow { App: { } app } && _frame is { } frame &&
        app.Key != UsageLedger.OtherAppsKey ? BuildUsageMenu(app, frame, moreOnly: true) : null;

    private void OnMoreActions(object sender, RoutedEventArgs e) =>
        ActionBarMenu.Open(MoreActions, CreateMoreMenu());

    private ContextMenu BuildUsageMenu(AppUsage app, UsageFrame frame, bool moreOnly)
    {
        var menu = ActionBarMenu.Create();
        var other = app.Key == UsageLedger.OtherAppsKey;
        if (!other) AddAskAiMenuItems?.Invoke(menu, app);
        var canShow = !other && CanShowInProcesses?.Invoke(app) == true;
        var show = Add(Strings.UsageShowInProcesses, ButtonIcon.Process, canShow,
            () => ShowInProcessesRequested?.Invoke(app));
        if (!canShow && !other) ToolTipService.SetShowOnDisabled(show, true);
        if (!canShow && !other) show.ToolTip = Strings.UsageNotInHistory;
        if (!moreOnly)
            Add(Strings.CopyDetails, ButtonIcon.Copy, true, () => CopyRequested?.Invoke(UsageText.Details(app, frame)));
        if (!other && PopOutRequested is { } popOut)
            Add(Strings.PopOutMonitor, ButtonIcon.Compact, true, () => popOut(app));
        if (moreOnly) return menu;
        Add(Strings.OpenFileLocation, ButtonIcon.Folder, app.ImagePath.Length > 0 && !other,
            () => OpenLocation(app.ImagePath));
        Add(Strings.Properties, ButtonIcon.Info, true,
            () => PropertiesRequested?.Invoke(UsageText.DisplayName(app), UsageText.Details(app, frame)));
        return menu;

        MenuItem Add(string label, Geometry icon, bool enabled, Action action)
        {
            var entry = ProcessRow.ActionItem(label, icon);
            entry.IsEnabled = enabled;
            entry.Click += (_, _) =>
            {
                if (enabled) action();
            };
            menu.Items.Add(entry);
            return entry;
        }
    }

    private void OpenLocation(string path)
    {
        try
        {
            if (!File.Exists(path)) throw new IOException(Strings.ProcessFileMissing);
            var start = new ProcessStartInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = false, Arguments = $"/select,\"{path}\"" };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException
                                       or InvalidOperationException)
        {
            MessageDialog.ShowNotice(Window.GetWindow(this), ex.Message, Strings.OpenFileLocation);
        }
    }
}

/// <summary>One app's row; it raises a change only when something it shows changed.</summary>
internal sealed class UsageDisplayRow(string key) : INotifyPropertyChanged
{
    public string Key { get; } = key;
    public string Name { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string Tooltip { get; private set; } = "";
    public string AccessibleName { get; private set; } = "";
    public string CpuTime { get; private set; } = "";
    public string Share { get; private set; } = "";
    public string Io { get; private set; } = "";
    public string GpuTime { get; private set; } = "";
    public string Processes { get; private set; } = "";
    public string LastActive { get; private set; } = "";
    public ImageSource? Icon { get; private set; }
    internal AppUsage? App { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(AppUsage app, long machineBusyTicks, DateTimeOffset? latest, bool archived = false)
    {
        var shown = Shown();
        App = app;
        Name = UsageText.DisplayName(app);
        Detail = DetailText(app);
        Tooltip = Detail.Length == 0 ? Name : $"{Name}\n{Detail}";
        CpuTime = UsageText.CpuTime(app.CpuTicks);
        Share = UsageText.Share(app.CpuTicks, machineBusyTicks);
        Io = UsageText.Bytes(app.IoBytes);
        GpuTime = app.GpuSeconds is { } gpu ? UsageText.Duration(TimeSpan.FromSeconds(gpu)) : Strings.MissingReading;
        Processes = UsageText.Processes(app, archived);
        LastActive = UsageText.LastActive(app.LastActive, latest);
        AccessibleName = $"{Name}, {Strings.UsageCpuTime} {CpuTime}, {Strings.UsageShare} {Share}";
        if (Shown() != shown) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private static string DetailText(AppUsage app)
    {
        var kind = app.IsApp ? Strings.ProcessKindApp : Strings.ProcessKindBackground;
        return app.Key == UsageLedger.OtherAppsKey ? "" :
            app.ImagePath.Length > 0 ? $"{kind} · {app.ImagePath}" : $"{kind} · {app.Name}";
    }

    internal void SetIcon(BitmapSource icon)
    {
        Icon = icon;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }

    private (string, string, string, string, string, string, string, string, string, string) Shown()
    {
        return (Name, Detail, Tooltip, AccessibleName, CpuTime, Share, Io, GpuTime, Processes, LastActive);
    }
}

/// <summary>Text for the Usage tab and its copied reports.</summary>
internal static partial class UsageText
{
    internal static string DisplayName(AppUsage app)
    {
        return app.Key == UsageLedger.OtherAppsKey ? Strings.UsageOtherApps :
            app.AppName.Length > 0 ? app.AppName : app.Name;
    }

    /// <summary>Processor time as hours:minutes:seconds; hours keep counting past a day.</summary>
    internal static string CpuTime(long ticks)
    {
        return Duration(TimeSpan.FromTicks(Math.Max(0, ticks)));
    }

    internal static string Duration(TimeSpan time)
    {
        var whole = TimeSpan.FromSeconds(Math.Floor(Math.Max(0, time.TotalSeconds)));
        return string.Create(CultureInfo.CurrentCulture,
            $"{(long)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}");
    }

    internal static string Share(long part, long whole)
    {
        return whole > 0 ? Strings.Format(Strings.PercentOneDecimal, 100d * part / whole) : Strings.MissingReading;
    }

    internal static string Processes(AppUsage app, bool archived = false)
    {
        return archived
            ? string.Create(CultureInfo.CurrentCulture, $"{app.Lifetimes:N0} ({Strings.MissingReading})")
            : string.Create(CultureInfo.CurrentCulture, $"{app.Lifetimes:N0} ({app.Running:N0})");
    }

    /// <summary>"now" within five seconds of the newest sample, else the local time, with the date if not today.</summary>
    internal static string LastActive(SampleKey? active, DateTimeOffset? latest)
    {
        if (active is not { } key) return Strings.MissingReading;
        if (latest is { } now && (now - key.Timestamp).TotalSeconds <= 5) return Strings.UsageNow;
        var local = key.Timestamp.ToLocalTime();
        return local.Date == DateTimeOffset.Now.Date
            ? local.ToString("T", CultureInfo.CurrentCulture)
            : local.ToString("g", CultureInfo.CurrentCulture);
    }

    internal static string Details(AppUsage app, UsageFrame frame)
    {
        var text = new StringBuilder();
        text.AppendLine(DisplayName(app));
        if (app.ImagePath.Length > 0) text.AppendLine(app.ImagePath);
        if (app.Publisher.Length > 0) text.AppendLine(app.Publisher);
        text.AppendLine(app.IsApp ? Strings.ProcessKindApp : Strings.ProcessKindBackground);
        text.AppendLine(Strings.Format(Strings.UsageReportSince, frame.Since.ToLocalTime().DateTime));
        if (frame.Capturing) text.AppendLine(PeriodNote(frame));
        text.AppendLine(
            $"{Strings.UsageCpuTime}: {CpuTime(app.CpuTicks)} ({Share(app.CpuTicks, frame.MachineBusyTicks)})");
        text.AppendLine($"{Strings.IO}: {Bytes(app.IoBytes)}");
        text.AppendLine(
            $"{Strings.UsageGpuTime}: {(app.GpuSeconds is { } gpu ? Duration(TimeSpan.FromSeconds(gpu)) : Strings.MissingReading)}");
        text.AppendLine($"{Strings.ProcessesTab}: {Processes(app, frame.Archived)}");
        text.AppendLine($"{Strings.UsageLastActive}: {LastActive(app.LastActive, frame.Latest)}");
        return text.ToString();
    }

    internal static string Report(UsageFrame frame, UsageListSettings settings, string query)
    {
        var text = new StringBuilder();
        text.AppendLine(Strings.Format(Strings.ProductVersion, AppInfo.Version));
        text.AppendLine(Strings.Format(Strings.UsageReportSince, frame.Since.ToLocalTime().DateTime));
        if (frame.Capturing) text.AppendLine(PeriodNote(frame));
        text.AppendLine(Strings.Format(Strings.UsageReportBusy, CpuTime(frame.MachineBusyTicks),
            WindowsCpuClock.LogicalProcessorCount));
        var sort = settings.Sort switch
        {
            UsageSort.Io => Strings.IO, UsageSort.GpuTime => Strings.UsageGpuTime,
            UsageSort.Processes => Strings.ProcessesTab, UsageSort.LastActive => Strings.UsageLastActive,
            _ => Strings.UsageCpuTime
        };
        text.Append(Strings.Format(Strings.UsageReportView,
            settings.TopCount == 0 ? Strings.AllEntries : settings.TopCount.ToString(CultureInfo.CurrentCulture),
            sort));
        if (settings.AppsOnly) text.Append(" · " + Strings.AppOnlyFilter);
        if (query.Trim().Length > 0) text.Append($" · \"{query.Trim()}\"");
        text.AppendLine();
        text.AppendLine();
        text.AppendLine(string.Join('\t', Strings.UsageApp, Strings.UsageCpuTime, Strings.UsageShare, Strings.IO,
            Strings.UsageGpuTime, Strings.ProcessesTab, Strings.UsageLastActive));
        foreach (var app in UsageView.Visible(frame.Apps, settings, query))
            text.AppendLine(string.Join('\t', DisplayName(app), CpuTime(app.CpuTicks),
                Share(app.CpuTicks, frame.MachineBusyTicks), Bytes(app.IoBytes),
                app.GpuSeconds is { } gpu ? Duration(TimeSpan.FromSeconds(gpu)) : Strings.MissingReading,
                Processes(app, frame.Archived), LastActive(app.LastActive, frame.Latest)));
        text.AppendLine(string.Join('\t', Strings.UsageNotAttributed, CpuTime(frame.NotAttributedTicks),
            Share(frame.NotAttributedTicks, frame.MachineBusyTicks)));
        return text.ToString();
    }

    internal static string PeriodNote(UsageFrame frame)
    {
        if (frame.Archived)
            return (frame.Available
                ? Strings.Format(Strings.UsageArchivePeriodNote, frame.Since.Date, frame.Latest?.AddTicks(-1).Date)
                : Strings.UsagePeriodUnavailable) + " " + frame.Notice;
        return (!frame.Available
                   ? Strings.UsagePeriodUnavailable
                   : Strings.Format(Strings.UsagePeriodNote, frame.Since.ToLocalTime().DateTime,
                         frame.Latest?.ToLocalTime().DateTime) +
                     (frame.Complete ? "" : " " + Strings.UsagePeriodPartial)) +
               (frame.Notice is null ? "" : " " + frame.Notice);
    }
}
