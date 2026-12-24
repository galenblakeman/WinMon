using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Security;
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
using MonCore.Windows.Monitoring;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Monitoring;
using WinMon.Shortcuts;
using WinMon.Updates;
using Path = System.Windows.Shapes.Path;

namespace WinMon.Preferences;

/// <summary>A page of the Settings window, in sidebar order.</summary>
internal enum SettingsSection
{
    General,
    Appearance,
    Devices,
    Monitoring,
    HardwareSensors,
    ProcessTraffic,
    BackgroundCollection,
    AutomaticCaptures,
    Ai,
    Updates
}

/// <summary>
/// Provides controls for editing monitor preferences before they are persisted, one sidebar section at a time.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private sealed record ThemeChoice(string Name, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    // WPF reads the selected value through SelectedValuePath.
    // ReSharper disable once NotAccessedPositionalProperty.Local
    private sealed record GaugeChoice(GaugeStyle Style, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    private sealed record TemperatureUnitChoice(TemperatureUnit Unit, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    // WPF reads the selected value through SelectedValuePath.
    // ReSharper disable once NotAccessedPositionalProperty.Local
    private sealed record StartupViewChoice(StartupViewMode Mode, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    /// <summary>Hosts the appearance illustration; assistive technology skips its sample controls.</summary>
    private sealed class PreviewHost : Border
    {
        protected override AutomationPeer OnCreateAutomationPeer()
        {
            return new Peer(this);
        }

        private sealed class Peer(PreviewHost owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override List<AutomationPeer>? GetChildrenCore()
            {
                return null;
            }

            protected override bool IsControlElementCore()
            {
                return false;
            }

            protected override bool IsContentElementCore()
            {
                return false;
            }
        }
    }

    private readonly MonitorPreferences _initialPreferences;
    private readonly ComboBox _themeSelector;
    private readonly ComboBox _paletteSelector;
    private readonly ComboBox _gaugeSelector;
    private readonly ComboBox _temperatureUnitSelector;
    private readonly ComboBox _gaugePeakWindowSelector;
    private readonly AppearancePreview _appearancePreview;
    private readonly ComboBox _retentionSelector;
    private readonly ComboBox _startupViewSelector;
    private readonly Func<NetworkChoice[]> _loadNetworkInterfaces;
    private readonly string? _currentNetworkName;
    private readonly Func<WindowsGpuDevice[]> _loadGpuDevices;
    private readonly TextBlock _gpuStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private Task? _gpuLoadTask;
    private bool _gpuDiscoveryFailed;
    internal Func<ResourceSample?>? GetGpuSample { get; set; }
    private Task? _networkLoadTask;
    private readonly CheckBox _keepHistoryCheckBox;
    private readonly CheckBox _keepResourceTrendsCheckBox;
    private readonly CheckBox _networkProbesCheckBox;
    private readonly TextBox _networkProbeTargets;
    private readonly CheckBox _processNetworkMonitoringCheckBox;
    private readonly CheckBox _cpuTemperatureMonitoringCheckBox;

    private readonly TextBlock _cpuTemperatureMonitoringStatus =
        new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };

    private readonly Button _repairCpuTemperatureMonitoringButton;
    private readonly Button _removeCpuTemperatureServiceButton;
    private readonly Func<bool, CancellationToken, Task<SensorMonitoringChangeResult>>? _changeCpuTemperatureMonitoring;
    private readonly Func<CancellationToken, Task<SensorMonitoringChangeResult>>? _removeCpuTemperatureService;
    private SensorMonitoringState _cpuTemperatureMonitoringState;
    private CancellationTokenSource? _cpuTemperatureMonitoringCancellation;
    private bool _cpuTemperatureMonitoringBusy;
    private bool _cpuTemperatureMonitoringEnabledAtOpen;

    private readonly TextBlock _processNetworkMonitoringStatus =
        new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };

    private readonly Button _repairNetworkMonitoringButton;
    private readonly Button _removeNetworkMonitoringServiceButton;
    private readonly Func<bool, CancellationToken, Task<NetworkMonitoringChangeResult>>? _changeNetworkMonitoring;
    private readonly Func<CancellationToken, Task<NetworkMonitoringChangeResult>>? _removeNetworkService;
    private NetworkMonitoringState _networkMonitoringState;
    private CancellationTokenSource? _networkMonitoringCancellation;
    private bool _serviceSaveCancelled;
    private bool _networkMonitoringBusy;
    private bool _networkMonitoringEnabledAtOpen;
    private readonly CheckBox _minimizeToTrayCheckBox;
    private readonly CheckBox _startupCheckBox;
    private readonly StartupAvailability _startupAvailability;
    private readonly CheckBox _automaticUpdateCheckBox;
    private readonly CheckBox _performanceRecordingCheckBox;
    private readonly TextBlock _performanceRecordingStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _openPerformanceLogsButton;
    private readonly Func<PerformanceRecordingStatus>? _getPerformanceRecordingStatus;
    private readonly DispatcherTimer? _performanceRecordingStatusTimer;
    private bool _performanceRecordingEnabledAtOpen;
    private readonly TextBlock _updateCheckStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _shortcutBox;
    private readonly TextBlock _shortcutStatus;
    private readonly Func<HotkeyGesture, bool> _isShortcutAvailable;
    private HotkeyGesture? _shortcut;
    private readonly Func<DriveChoice[]> _loadDrives;
    private readonly string _defaultCaptureFolder;
    private readonly AiSettingsSection _aiSettings;
    internal AiSettingsSection AiSettings => _aiSettings;
    internal AiCredentialChanges? AiCredentialChanges { get; private set; }
    private Task? _driveLoadTask;
    private bool _closed;

    private readonly ListBox _navigation = new()
        { BorderThickness = new Thickness(0), Background = Brushes.Transparent };

    internal const double DesignedHeight = 768;

    private readonly ScrollViewer _page = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
    };

    private readonly List<(SettingsSection Section, string Label, Geometry Icon, FrameworkElement Page)> _pages = [];

    private readonly Dictionary<SettingsSection, Action<string>> _setNavigationStatus = [];

    private readonly TextBlock _lastChecked = new();
    private Button? _saveButton;


    private static readonly Geometry Monitoring = Geometry.Parse("M 1,9 L 4,9 L 6,3 L 9,13 L 11,7 L 15,7");

    private static readonly Geometry DevicesIcon =
        Geometry.Parse("M 1,2 L 15,2 L 15,11 L 1,11 Z M 6,11 L 6,14 M 10,11 L 10,14 M 4,14 L 12,14");

    private static readonly Geometry NetworkIcon = Geometry.Parse(
        "M 5,1 L 11,1 L 11,5 L 5,5 Z M 8,5 L 8,8 M 3,8 L 13,8 M 3,8 L 3,11 M 13,8 L 13,11 M 1,11 L 5,11 L 5,15 L 1,15 Z M 11,11 L 15,11 L 15,15 L 11,15 Z");

    private static readonly Geometry AppearanceIcon =
        Geometry.Parse("M 2,2 L 14,2 L 14,12 L 2,12 Z M 8,12 L 8,15 M 5,15 L 11,15 M 4,8 L 7,5 L 9,8 L 12,5");

    private static readonly Geometry Capture = Geometry.Parse("M 2,3 L 14,3 L 8,13 Z");

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsWindow"/> class.
    /// </summary>
    /// <param name="preferences">The preferences shown when the dialog opens.</param>
    /// <param name="isShortcutAvailable">Reports whether no other application holds a recorded shortcut.</param>
    /// <param name="shortcutStatus">Describes whether the current shortcut works.</param>
    /// <param name="checkForUpdates">Checks for an update and describes the result.</param>
    /// <param name="captureFolder">The default automatic capture folder; the installed default when omitted.</param>
    /// <param name="lastUpdateCheck">When this session last finished an update check, if it has.</param>
    /// <param name="currentNetworkName">Name of the currently selected network adapter.</param>
    /// <param name="changeNetworkMonitoring">Applies the requested process network monitoring state.</param>
    /// <param name="removeNetworkService">Removes the shared network monitoring service.</param>
    /// <param name="networkMonitoringState">Current availability of process network monitoring.</param>
    public SettingsWindow(MonitorPreferences preferences, Func<HotkeyGesture, bool>? isShortcutAvailable = null,
        string shortcutStatus = "", Func<Task<string>>? checkForUpdates = null, string? captureFolder = null,
        DateTimeOffset? lastUpdateCheck = null, string? currentNetworkName = null,
        Func<bool, CancellationToken, Task<NetworkMonitoringChangeResult>>? changeNetworkMonitoring = null,
        Func<CancellationToken, Task<NetworkMonitoringChangeResult>>? removeNetworkService = null,
        NetworkMonitoringState networkMonitoringState = NetworkMonitoringState.Disabled,
        Func<bool, CancellationToken, Task<SensorMonitoringChangeResult>>? changeCpuTemperatureMonitoring = null,
        Func<CancellationToken, Task<SensorMonitoringChangeResult>>? removeCpuTemperatureService = null,
        SensorMonitoringState cpuTemperatureMonitoringState = SensorMonitoringState.Disabled)
        : this(preferences, DiscoverDrives, isShortcutAvailable, shortcutStatus, checkForUpdates, captureFolder,
            lastUpdateCheck, currentNetworkName: currentNetworkName, changeNetworkMonitoring: changeNetworkMonitoring,
            removeNetworkService: removeNetworkService, networkMonitoringState: networkMonitoringState,
            changeCpuTemperatureMonitoring: changeCpuTemperatureMonitoring,
            removeCpuTemperatureService: removeCpuTemperatureService,
            cpuTemperatureMonitoringState: cpuTemperatureMonitoringState)
    {
    }

    internal SettingsWindow(MonitorPreferences preferences, Func<DriveChoice[]>? loadDrives,
        Func<HotkeyGesture, bool>? isShortcutAvailable = null, string shortcutStatus = "",
        Func<Task<string>>? checkForUpdates = null, string? captureFolder = null,
        DateTimeOffset? lastUpdateCheck = null, StartupAvailability? startupAvailability = null,
        Func<NetworkChoice[]>? loadNetworkInterfaces = null, string? currentNetworkName = null,
        Func<bool, CancellationToken, Task<NetworkMonitoringChangeResult>>? changeNetworkMonitoring = null,
        Func<CancellationToken, Task<NetworkMonitoringChangeResult>>? removeNetworkService = null,
        NetworkMonitoringState networkMonitoringState = NetworkMonitoringState.Disabled,
        Func<bool, CancellationToken, Task<SensorMonitoringChangeResult>>? changeCpuTemperatureMonitoring = null,
        Func<CancellationToken, Task<SensorMonitoringChangeResult>>? removeCpuTemperatureService = null,
        SensorMonitoringState cpuTemperatureMonitoringState = SensorMonitoringState.Disabled,
        Func<WindowsGpuDevice[]>? loadGpuDevices = null,
        Func<PerformanceRecordingStatus>? getPerformanceRecordingStatus = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        (_loadDrives, _loadGpuDevices, _loadNetworkInterfaces) =
            HardwareDiscovery(loadDrives, loadGpuDevices, loadNetworkInterfaces);
        _currentNetworkName = preferences.NetworkInterfaceId is null ? currentNetworkName : null;
        _startupAvailability = startupAvailability ?? StartupRegistration.Availability;
        _getPerformanceRecordingStatus = getPerformanceRecordingStatus;
        _initialPreferences = preferences;
        _cpuFanDraft = preferences.CpuFanChannel;
        _gpuFanDraft = new(preferences.GpuFanChannels, StringComparer.OrdinalIgnoreCase);
        _networkMonitoringEnabledAtOpen = preferences.ProcessNetworkMonitoringEnabled;
        _changeNetworkMonitoring = changeNetworkMonitoring;
        _removeNetworkService = removeNetworkService;
        _cpuTemperatureMonitoringEnabledAtOpen = preferences.CpuTemperatureMonitoringEnabled;
        _changeCpuTemperatureMonitoring = changeCpuTemperatureMonitoring;
        _removeCpuTemperatureService = removeCpuTemperatureService;
        (_cpuTemperatureMonitoringState, _networkMonitoringState) = AvailableMonitoringStates(
            cpuTemperatureMonitoringState, networkMonitoringState);
        _isShortcutAvailable = isShortcutAvailable ?? (_ => true);
        _shortcut = preferences.ShowGesture;
        (_performanceRecordingEnabledAtOpen, _performanceRecordingCheckBox, _openPerformanceLogsButton,
            _performanceRecordingStatusTimer) = CreatePerformanceRecordingControls(getPerformanceRecordingStatus);
        RefreshPerformanceRecordingStatus();
        WindowTheme.Attach(this);
        _navigation.SetResourceReference(StyleProperty, "SettingsNavigation");

        Title = Strings.WinMonSettings;
        // Every section fits this size; a section that outgrows it scrolls on its own.
        Width = 780;
        Height = Math.Min(DesignedHeight, Math.Max(320, SystemParameters.WorkArea.Height - 32));
        MinWidth = 640;
        MinHeight = 320;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Text");

        _themeSelector = CreateSelector([], "");
        ThemeChoice[] standardThemes =
        {
            new("System", Strings.ThemeSystem),
            new("Light", Strings.ThemeLight),
            new("Dark", Strings.ThemeDark)
        };
        ThemeChoice[] customThemes =
        {
            new("Candy", Strings.ThemeCandy),
            new("Copper", Strings.ThemeCopper),
            new("Crystal", Strings.ThemeCrystal),
            new("EvergreenInstrument", Strings.ThemeEvergreenInstrument),
            new("FrostedPorcelain", Strings.ThemeFrostedPorcelain),
            new("Gunmetal", Strings.ThemeGunmetal),
            new("MidnightInk", Strings.ThemeMidnightInk),
            new("Porcelain", Strings.ThemePorcelain),
            new("Prism", Strings.ThemePrism),
            new("SmokedSapphire", Strings.ThemeSmokedSapphire),
            new("Slate", Strings.ThemeSlate),
            new("Wildberry", Strings.ThemeWildberry)
        };
        _themeSelector.ItemsSource = standardThemes.Concat(customThemes
            .OrderBy(choice => choice.Label, StringComparer.CurrentCultureIgnoreCase)).ToArray();
        _themeSelector.DisplayMemberPath = nameof(ThemeChoice.Label);
        _themeSelector.SelectedValuePath = nameof(ThemeChoice.Name);
        _themeSelector.SelectedValue = preferences.Theme;
        LanguageSelector = CreateSelector([], "");
        LanguageSelector.ItemsSource = AppLanguages.Choices;
        LanguageSelector.DisplayMemberPath = nameof(AppLanguages.Choice.Label);
        LanguageSelector.SelectedValuePath = nameof(AppLanguages.Choice.Name);
        LanguageSelector.SelectedValue = AppLanguages.Normalize(preferences.Language);
        LanguageSelector.ToolTip = Strings.LanguageApplyNote;
        _paletteSelector = CreateSelector([], "");
        var (savedPalettes, selectedPalette) = NamedChartPalette.Load(preferences);
        _paletteDraft.AddRange(savedPalettes);
        _appliedPalette = selectedPalette;
        _paletteChoices = new(ChartPalettes.Names.Select(name => new PaletteChoice(name))
            .OrderBy(choice => choice.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        var paletteView = new ListCollectionView(_paletteChoices);
        paletteView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PaletteChoice.Group)));
        _paletteSelector.ItemsSource = paletteView;
        _paletteSelector.SelectedValuePath = nameof(PaletteChoice.Name);
        RefreshPaletteLibrary(selectedPalette);
        TextSearch.SetTextPath(_paletteSelector, nameof(PaletteChoice.DisplayName));
        var paletteResources = new ResourceDictionary
        {
            Source = new Uri("/WinMon;component/Preferences/PaletteResources.xaml", UriKind.Relative)
        };
        _paletteSelector.ItemTemplate = paletteResources["PaletteChoiceTemplate"] as DataTemplate
                                        ?? throw new InvalidOperationException(
                                            "Palette choice template was not found.");
        _paletteSelector.GroupStyle.Add(new GroupStyle
            { HeaderTemplate = (DataTemplate)paletteResources["PaletteGroupHeader"] });
        var previousTheme = _themeSelector.SelectedValue as string;
        _themeSelector.SelectionChanged += (_, _) =>
        {
            // Follow the theme's palette only while the user has kept the default or the previous theme's pair.
            var theme = _themeSelector.SelectedValue as string;
            if (_paletteSelector.SelectedValue is "Classic" ||
                _paletteSelector.SelectedValue as string == ChartPalettes.ForTheme(previousTheme))
                _paletteSelector.SelectedValue = ChartPalettes.ForTheme(theme);
            previousTheme = theme;
            UpdatePalettePreviews();
            UpdateAppearancePreview();
        };
        _paletteSelector.ToolTip = Strings.PaletteSwatchOrder;
        _gaugeSelector = CreateSelector([], "");
        _gaugeSelector.ItemsSource = new[]
        {
            new GaugeChoice(GaugeStyle.Bowl, Strings.GaugeBowl),
            new GaugeChoice(GaugeStyle.Needle, Strings.GaugeNeedle),
            new GaugeChoice(GaugeStyle.SegmentedArc, Strings.GaugeSegmentedArc),
            new GaugeChoice(GaugeStyle.LeftBar, Strings.GaugeLeftBar),
            new GaugeChoice(GaugeStyle.BottomBar, Strings.GaugeBottomBar),
            new GaugeChoice(GaugeStyle.SegmentedBar, Strings.GaugeSegmentedBar),
            new GaugeChoice(GaugeStyle.HistoryLine, Strings.GaugeHistoryLine),
            new GaugeChoice(GaugeStyle.HistoryBars, Strings.GaugeHistoryBars),
            new GaugeChoice(GaugeStyle.HistoryBackdrop, Strings.GaugeHistoryBackdrop),
            new GaugeChoice(GaugeStyle.None, Strings.None)
        };
        _gaugeSelector.DisplayMemberPath = nameof(GaugeChoice.Label);
        _gaugeSelector.SelectedValuePath = nameof(GaugeChoice.Style);
        _gaugeSelector.SelectedValue = preferences.GaugeStyle;
        _temperatureUnitSelector = CreateSelector([], "");
        _temperatureUnitSelector.ItemsSource = new[]
        {
            new TemperatureUnitChoice(TemperatureUnit.Celsius, Strings.TemperatureCelsius),
            new TemperatureUnitChoice(TemperatureUnit.Fahrenheit, Strings.TemperatureFahrenheit)
        };
        _temperatureUnitSelector.DisplayMemberPath = nameof(TemperatureUnitChoice.Label);
        _temperatureUnitSelector.SelectedValuePath = nameof(TemperatureUnitChoice.Unit);
        _temperatureUnitSelector.SelectedValue = preferences.TemperatureUnit;
        _gaugePeakWindowSelector = CreateSelector(new[] { 60, 120, 300, 600 }.Select(seconds =>
                Strings.Format(Strings.GaugePeakWindowMinutes, seconds / 60)).ToArray(),
            Strings.Format(Strings.GaugePeakWindowMinutes, preferences.GaugePeakWindowSeconds / 60));
        _gaugePeakWindowSelector.ToolTip = Strings.GaugePeakWindowExplanation;
        AutomationProperties.SetHelpText(_gaugePeakWindowSelector, Strings.GaugePeakWindowExplanation);
        _appearancePreview = new AppearancePreview();
        UpdateAppearancePreview();
        _paletteSelector.SelectionChanged += (_, _) =>
        {
            if (_refreshingPaletteLibrary) return;
            UpdatePaletteRows();
            UpdateAppearancePreview();
        };
        _gaugeSelector.SelectionChanged += (_, _) => UpdateAppearancePreview();
        _temperatureUnitSelector.SelectionChanged += (_, _) => UpdateAppearancePreview();
        InitializePaletteLibrary();
        _retentionSelector = CreateSelector([Strings.Value10Minutes, Strings.Value30Minutes, Strings.Value60Minutes],
            RetentionLabel(preferences.RetentionSeconds));
        _startupViewSelector = CreateSelector([], "");
        _startupViewSelector.ItemsSource = new[]
        {
            new StartupViewChoice(StartupViewMode.LastUsed, Strings.StartupViewLastUsed),
            new StartupViewChoice(StartupViewMode.Full, Strings.FullView),
            new StartupViewChoice(StartupViewMode.Compact, Strings.CompactView)
        };
        _startupViewSelector.DisplayMemberPath = nameof(StartupViewChoice.Label);
        _startupViewSelector.SelectedValuePath = nameof(StartupViewChoice.Mode);
        _startupViewSelector.SelectedValue = preferences.StartupView;
        _keepHistoryCheckBox = CreateCheckBox(Strings.KeepHistoryAcrossRestarts,
            preferences.KeepHistoryAcrossRestarts);
        _keepResourceTrendsCheckBox = CreateCheckBox(Strings.KeepResourceTrends, preferences.KeepResourceTrends);
        _networkProbesCheckBox = CreateCheckBox(Strings.NetworkProbesEnable, preferences.NetworkProbesEnabled);
        _networkProbeTargets = new TextBox
            { Text = string.Join(", ", preferences.NetworkProbeTargets), MaxLength = 768 };
        _networkProbeTargets.SetResourceReference(BackgroundProperty, "Raised");
        _networkProbeTargets.SetResourceReference(ForegroundProperty, "Text");
        _processNetworkMonitoringCheckBox = CreateCheckBox(Strings.NetworkProcessMonitoringEnabled,
            preferences.ProcessNetworkMonitoringEnabled);
        _cpuTemperatureMonitoringCheckBox = CreateCheckBox(Strings.SensorEnableHardware,
            preferences.CpuTemperatureMonitoringEnabled);
        _cpuTemperatureMonitoringCheckBox.IsEnabled = SensorSetupBroker.Supported;
        _cpuTemperatureMonitoringStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(_cpuTemperatureMonitoringStatus, AutomationLiveSetting.Polite);
        _repairCpuTemperatureMonitoringButton = new Button
            { Content = Strings.CpuTemperatureMonitoringRepair, MinWidth = 180, Margin = new Thickness(0, 4, 0, 0) };
        _repairCpuTemperatureMonitoringButton.Click += async (_, _) => await ChangeCpuTemperatureMonitoringAsync(true);
        _removeCpuTemperatureServiceButton = new Button
            { Content = Strings.CpuTemperatureMonitoringRemove, MinWidth = 220, Margin = new Thickness(0, 4, 0, 0) };
        _removeCpuTemperatureServiceButton.Click += async (_, _) => await RemoveCpuTemperatureServiceAsync();
        _processNetworkMonitoringCheckBox.IsEnabled = NetworkSetupBroker.Supported;
        _processNetworkMonitoringStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(_processNetworkMonitoringStatus, AutomationLiveSetting.Polite);
        _repairNetworkMonitoringButton = new Button
        {
            Content = Strings.NetworkProcessMonitoringRepair,
            MinWidth = 180,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _repairNetworkMonitoringButton.SetResourceReference(BackgroundProperty, "Raised");
        _repairNetworkMonitoringButton.Click += RepairNetworkMonitoringButton_Click;
        _removeNetworkMonitoringServiceButton = new Button
        {
            Content = Strings.NetworkProcessMonitoringRemove,
            MinWidth = 220,
            Margin = new Thickness(0, 4, 0, 0),
            IsEnabled = NetworkSetupBroker.Supported && removeNetworkService is not null
        };
        _removeNetworkMonitoringServiceButton.SetResourceReference(BackgroundProperty, "Raised");
        _removeNetworkMonitoringServiceButton.Click += RemoveNetworkMonitoringServiceButton_Click;
        _minimizeToTrayCheckBox = CreateCheckBox(Strings.MinimizeToTheNotificationArea, preferences.MinimizeToTray);
        _startupCheckBox = CreateCheckBox(Strings.StartWinMonWhenISignIn, preferences.StartWithWindows);
        _automaticUpdateCheckBox =
            CreateCheckBox(Strings.AutomaticallyCheckForUpdates, preferences.AutomaticallyCheckForUpdates);
        _shortcutBox = CreateShortcutBox();
        _shortcutStatus = new TextBlock
            { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _shortcutStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(_shortcutStatus, AutomationLiveSetting.Polite);
        ShowShortcut(shortcutStatus);

        PrimaryDriveSelector = CreateDriveSelector(preferences.PrimaryDrive, false);
        SecondaryDriveSelector = CreateDriveSelector(preferences.SecondaryDrive, true);
        GpuSelector = CreateSelector([], "");
        SetGpuChoices([], preferences.GpuDeviceId);
        GpuSelector.SelectionChanged += (_, _) =>
        {
            UpdateGpuStatus();
            if (GpuSelector.SelectedItem is GpuChoice) RefreshFanChoices();
        };
        _gpuStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        NetworkInterfaceSelector = CreateNetworkInterfaceSelector(preferences.NetworkInterfaceId, _currentNetworkName);
        NetworkInterfaceSelector.SelectionChanged += (_, _) =>
            NetworkInterfaceSelector.ToolTip = (NetworkInterfaceSelector.SelectedItem as NetworkChoice)?.Label;
        _defaultCaptureFolder = captureFolder ?? new PreferenceStore().DefaultCaptureFolder;
        AutoCapture = new AutoCaptureSection(preferences.AutoCapture, _defaultCaptureFolder, preferences.PrimaryDrive,
            preferences.SecondaryDrive);
        _aiSettings = new AiSettingsSection(preferences.Ai);
        ContentRendered += async (_, _) => await LoadDrivesAsync();
        ContentRendered += async (_, _) => await LoadNetworkInterfacesAsync();
        ContentRendered += async (_, _) => await LoadGpuDevicesAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _performanceRecordingStatusTimer?.Stop();
        };
        Loaded += (_, _) => _performanceRecordingStatusTimer?.Start();
        Closing += SettingsWindow_Closing;

        PrimaryDriveSelector.SelectionChanged += (_, _) => FollowDrives();
        SecondaryDriveSelector.SelectionChanged += (_, _) => FollowDrives();

        BuildSettingsLayout(checkForUpdates, lastUpdateCheck);
    }

    private static (Func<DriveChoice[]> Drives, Func<WindowsGpuDevice[]> Gpus, Func<NetworkChoice[]> Network)
        HardwareDiscovery(
            Func<DriveChoice[]>? drives, Func<WindowsGpuDevice[]>? gpus, Func<NetworkChoice[]>? network)
    {
        return (drives ?? DiscoverDrives, gpus ?? WindowsGpuDevices.Discover, network ?? DiscoverNetworkInterfaces);
    }

    private static (SensorMonitoringState Sensors, NetworkMonitoringState Network) AvailableMonitoringStates(
        SensorMonitoringState sensors, NetworkMonitoringState network)
    {
        return (SensorSetupBroker.Supported ? sensors : SensorMonitoringState.StoreUnavailable,
            NetworkSetupBroker.Supported ? network : NetworkMonitoringState.StoreUnavailable);
    }

    private (bool Recording, CheckBox CheckBox, Button OpenFolder, DispatcherTimer? Timer)
        CreatePerformanceRecordingControls(
            Func<PerformanceRecordingStatus>? getPerformanceRecordingStatus)
    {
        var performanceStatus = getPerformanceRecordingStatus?.Invoke();
        var recording = performanceStatus?.State is PerformanceRecordingState.Starting or
            PerformanceRecordingState.Recording || _initialPreferences.RecordPerformanceLog;
        var checkBox = CreateCheckBox(Strings.RecordPerformanceLog, recording);
        AutomationProperties.SetName(checkBox, Strings.RecordPerformanceLog);
        _performanceRecordingStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var openFolder = new Button { Content = Strings.OpenPerformanceLogsFolder, MinWidth = 120 };
        ButtonIcon.SetData(openFolder, ButtonIcon.Folder);
        openFolder.SetResourceReference(BackgroundProperty, "Raised");
        openFolder.SetResourceReference(ForegroundProperty, "Text");
        openFolder.Click += (_, _) => OpenPerformanceLogsRequested?.Invoke();
        DispatcherTimer? timer = null;
        if (getPerformanceRecordingStatus is not null)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => RefreshPerformanceRecordingStatus();
        }

        return (recording, checkBox, openFolder, timer);
    }

    private void BuildSettingsLayout(Func<Task<string>>? checkForUpdates, DateTimeOffset? lastUpdateCheck)
    {
        _pages.Add((SettingsSection.General, Strings.SettingsGeneral, ButtonIcon.Settings, CreateGeneralPage()));
        _pages.Add((SettingsSection.Appearance, Strings.Appearance, AppearanceIcon, CreateAppearancePage()));
        _pages.Add((SettingsSection.Devices, Strings.SettingsDevices, DevicesIcon, CreateDevicesPage()));
        _pages.Add((SettingsSection.Monitoring, Strings.SettingsHistory, ButtonIcon.History, CreateHistoryPage()));
        _pages.Add((SettingsSection.HardwareSensors, Strings.ServicesHardwareHeading, Monitoring,
            CreateHardwareSensorsPage()));
        _pages.Add((SettingsSection.ProcessTraffic, Strings.SettingsProcessTraffic, NetworkIcon,
            CreateProcessTrafficPage()));
        _pages.Add((SettingsSection.BackgroundCollection, Strings.BackgroundCollectionTitle, ButtonIcon.BackgroundCollection,
            CreateBackgroundCollectionPage()));
        _pages.Add((SettingsSection.AutomaticCaptures, Strings.AutoCaptureHeading, Capture, CreateCapturePage()));
        var aiPage = Page(Strings.AskAi);
        aiPage.Children.Add(_aiSettings);
        _pages.Add((SettingsSection.Ai, Strings.AskAi, ButtonIcon.Settings, aiPage));
        // Store builds update through the Store, so they have no Updates section.
        if (UpdatePolicy.GitHubUpdatesEnabled)
            _pages.Add((SettingsSection.Updates, Strings.Updates, ButtonIcon.Live,
                CreateUpdatesPage(checkForUpdates, lastUpdateCheck)));
        foreach (var page in _pages) _navigation.Items.Add(CreateNavItem(page.Section, page.Label, page.Icon));
        ShowCpuTemperatureMonitoringStatus(_cpuTemperatureMonitoringState);
        ShowNetworkMonitoringStatus(_networkMonitoringState);
        SetNavigationStatus(SettingsSection.BackgroundCollection, Strings.Unavailable);
        _navigation.SelectionChanged += (_, _) =>
        {
            if (_navigation.SelectedIndex < 0) return;
            _page.Content = _pages[_navigation.SelectedIndex].Page;
            _page.ScrollToTop();
            if (Section == SettingsSection.HardwareSensors) RefreshFanChoices();
        };
        _navigation.SelectedIndex = 0;
        AutomationProperties.SetName(_navigation, Strings.SettingsSections);
        ScrollViewer.SetHorizontalScrollBarVisibility(_navigation, ScrollBarVisibility.Disabled);
        PreviewKeyDown += OnSectionKeyDown;

        var navigation = new Border
        {
            Child = _navigation, Width = 216, Padding = new Thickness(8, 12, 8, 12),
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        navigation.SetResourceReference(Border.BackgroundProperty, "SectionHeaderSurface");
        navigation.SetResourceReference(Border.BorderBrushProperty, "Line");
        var footer = new Border
        {
            Child = CreateButtons(), Padding = new Thickness(20, 12, 20, 12),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.SetResourceReference(Border.BorderBrushProperty, "Line");
        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(navigation, Dock.Left);
        layout.Children.Add(footer);
        layout.Children.Add(navigation);
        layout.Children.Add(_page);
        Border surface = new() { Child = layout };
        surface.SetResourceReference(Border.BackgroundProperty, "Surface");
        Content = surface;
    }

    /// <summary>
    /// Gets the edited preferences when the dialog is accepted, or <see langword="null"/> when it is cancelled.
    /// </summary>
    public MonitorPreferences? Result { get; private set; }

    internal bool ResetChartPreferencesRequested { get; private set; }

    internal Button ResetChartPreferencesButton { get; } = new();

    internal Button ClearResourceTrendsButton { get; } = new();

    internal CheckBox KeepResourceTrendsCheckBox => _keepResourceTrendsCheckBox;

    /// <summary>Raised after the user confirms deletion of locally saved resource trends.</summary>
    internal event Func<Task>? ClearResourceTrendsRequested;

    internal event Action? OpenPerformanceLogsRequested;

    /// <summary>Whether Save requests a performance recording state change, or null when it leaves the live recorder alone.</summary>
    internal bool? PerformanceRecordingRequested =>
        _performanceRecordingCheckBox.IsChecked == _performanceRecordingEnabledAtOpen
            ? null
            : _performanceRecordingCheckBox.IsChecked == true;

    internal CheckBox PerformanceRecordingCheckBox => _performanceRecordingCheckBox;

    internal TextBlock PerformanceRecordingStatus => _performanceRecordingStatus;

    /// <summary>Refreshes the live recording state for diagnostics after a controlled state change.</summary>
    internal void RefreshPerformanceRecordingStatusForDiagnostics()
    {
        RefreshPerformanceRecordingStatus();
    }

    internal ComboBox GaugeSelector => _gaugeSelector;

    internal ComboBox TemperatureUnitSelector => _temperatureUnitSelector;

    internal ComboBox GaugePeakWindowSelector => _gaugePeakWindowSelector;

    internal ComboBox StartupViewSelector => _startupViewSelector;

    internal ComboBox NetworkInterfaceSelector { get; }
    internal ComboBox GpuSelector { get; }
    internal TextBlock GpuStatus => _gpuStatus;

    internal CheckBox ProcessNetworkMonitoringCheckBox => _processNetworkMonitoringCheckBox;

    internal CheckBox CpuTemperatureMonitoringCheckBox => _cpuTemperatureMonitoringCheckBox;

    internal TextBlock ProcessNetworkMonitoringStatus => _processNetworkMonitoringStatus;

    internal TextBlock CpuTemperatureMonitoringStatus => _cpuTemperatureMonitoringStatus;

    internal Button RepairNetworkMonitoringButton => _repairNetworkMonitoringButton;

    internal Button RepairCpuTemperatureMonitoringButton => _repairCpuTemperatureMonitoringButton;

    internal Button RemoveCpuTemperatureServiceButton => _removeCpuTemperatureServiceButton;

    internal Button RemoveNetworkMonitoringServiceButton => _removeNetworkMonitoringServiceButton;

    internal ComboBox ThemeSelector => _themeSelector;

    internal ComboBox PaletteSelector => _paletteSelector;

    internal MetricReadout GaugePreview => _appearancePreview.GaugePreview;

    internal AppearancePreview CombinedPreview => _appearancePreview;

    private GaugeStyle SelectedGaugeStyle => _gaugeSelector.SelectedValue as GaugeStyle? ?? GaugeStyle.Bowl;

    /// <summary>Copy the preferences this dialog edits from <paramref name="settings"/> onto <paramref name="current"/>.</summary>
    /// <remarks>
    /// Everything else, such as grouping, pins and compact mode, belongs to the main window and may change while
    /// a confirmed result is being saved, so applying a result must not restore the values the dialog opened with.
    /// </remarks>
    internal static MonitorPreferences ApplySettings(MonitorPreferences current, MonitorPreferences settings,
        bool resetChartPreferences = false)
    {
        var result = current with
        {
            PrimaryDrive = settings.PrimaryDrive,
            SecondaryDrive = settings.SecondaryDrive,
            NetworkInterfaceId = settings.NetworkInterfaceId,
            GpuDeviceId = settings.GpuDeviceId,
            CpuFanChannel = settings.CpuFanChannel,
            GpuFanChannels = settings.GpuFanChannels,
            StartupView = settings.StartupView,
            Theme = settings.Theme,
            BackgroundPicture = settings.BackgroundPicture,
            BackgroundPictureOpacity = settings.BackgroundPictureOpacity,
            Language = settings.Language,
            ChartPalette = settings.ChartPalette,
            CustomPalette = settings.CustomPalette,
            CustomPalettes = settings.CustomPalettes,
            GaugeStyle = settings.GaugeStyle,
            TemperatureUnit = settings.TemperatureUnit,
            GaugePeakWindowSeconds = settings.GaugePeakWindowSeconds,
            RetentionSeconds = settings.RetentionSeconds,
            KeepHistoryAcrossRestarts = settings.KeepHistoryAcrossRestarts,
            RecordPerformanceLog = settings.RecordPerformanceLog,
            KeepResourceTrends = settings.KeepResourceTrends,
            NetworkProbesEnabled = settings.NetworkProbesEnabled,
            NetworkProbeTargets = settings.NetworkProbeTargets,
            ProcessNetworkMonitoringEnabled = settings.ProcessNetworkMonitoringEnabled,
            CpuTemperatureMonitoringEnabled = settings.CpuTemperatureMonitoringEnabled,
            MinimizeToTray = settings.MinimizeToTray,
            StartWithWindows = settings.StartWithWindows,
            AutomaticallyCheckForUpdates = settings.AutomaticallyCheckForUpdates,
            ShowShortcut = settings.ShowShortcut,
            AutoCapture = settings.AutoCapture,
            Ai = settings.Ai
        };
        return resetChartPreferences ? result.ResetChartPreferences() : result;
    }

    internal sealed record DriveChoice(string? Name, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    private static ComboBox CreateDriveSelector(string? selected, bool optional)
    {
        var selector = CreateSelector([], "");
        SetDriveChoices(selector, [], selected, optional, true);
        return selector;
    }

    internal sealed record NetworkChoice(string? Id, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    internal sealed record GpuChoice(string? Id, string Label, bool Available = true)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    private void SetGpuChoices(WindowsGpuDevice[] devices, string? selected)
    {
        _fanGpuDevices = devices;
        var choices = new List<GpuChoice> { new(null, Strings.NetworkAutomatic) };
        foreach (var device in devices)
        {
            var duplicate = devices.Count(other => other.Name == device.Name) > 1;
            choices.Add(new GpuChoice(device.Id, duplicate ? $"{device.Name} — {device.Id}" : device.Name));
        }

        if (selected is not null &&
            !choices.Any(choice => string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new GpuChoice(selected, Strings.GpuDeviceUnavailable, false));
        GpuSelector.ItemsSource = choices;
        GpuSelector.SelectedItem =
            choices.First(choice => string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase));
        UpdateGpuStatus();
    }

    private void UpdateGpuStatus()
    {
        var choice = GpuSelector.SelectedItem as GpuChoice;
        GpuSelector.ToolTip = choice?.Label;
        _gpuStatus.Text = _gpuDiscoveryFailed
            ? Strings.GpuDiscoveryFailed
            : choice is { Available: false }
                ? Strings.GpuDeviceUnavailableNote
                : choice?.Id is null && GetGpuSample?.Invoke()?.GpuName is { Length: > 0 } name
                    ? Strings.Format(Strings.GpuCurrentDevice, name)
                    : "";
    }

    internal Task LoadGpuDevicesAsync()
    {
        return _gpuLoadTask ??= LoadGpuDevicesCoreAsync();
    }

    private async Task LoadGpuDevicesCoreAsync()
    {
        try
        {
            var devices = await Task.Run(_loadGpuDevices);
            if (_closed) return;
            SetGpuChoices(devices, (GpuSelector.SelectedItem as GpuChoice)?.Id);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("WinMon GPU device discovery: {0}", ex);
            if (!_closed)
            {
                _gpuDiscoveryFailed = true;
                UpdateGpuStatus();
            }
        }
    }

    private static ComboBox CreateNetworkInterfaceSelector(string? selected, string? currentName)
    {
        var selector = CreateSelector([], "");
        SetNetworkChoices(selector, [], selected, currentName);
        return selector;
    }

    internal Task LoadNetworkInterfacesAsync()
    {
        return _networkLoadTask ??= LoadNetworkInterfacesCoreAsync();
    }

    private async Task LoadNetworkInterfacesCoreAsync()
    {
        try
        {
            var interfaces = await Task.Run(_loadNetworkInterfaces);
            if (_closed) return;
            var selected = (NetworkInterfaceSelector.SelectedItem as NetworkChoice)?.Id;
            SetNetworkChoices(NetworkInterfaceSelector, interfaces, selected, _currentNetworkName);
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException or
                                       UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon network interface discovery: {0}", ex);
        }
    }

    private static NetworkChoice[] DiscoverNetworkInterfaces()
    {
        return
        [
            .. NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.NetworkInterfaceType is NetworkInterfaceType.Ethernet or
                    NetworkInterfaceType.Wireless80211)
                .OrderBy(network => network.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(network => new NetworkChoice(network.Id,
                    network.OperationalStatus == OperationalStatus.Up
                        ? network.Name
                        : $"{network.Name} — {Strings.Unavailable}"))
        ];
    }

    private static void SetNetworkChoices(ComboBox selector, IReadOnlyList<NetworkChoice> interfaces,
        string? selected, string? currentName)
    {
        var automatic = string.IsNullOrWhiteSpace(currentName)
            ? Strings.NetworkAutomatic
            : Strings.Format(Strings.NetworkAutomaticCurrent, currentName);
        var choices = new List<NetworkChoice> { new(null, automatic) };
        choices.AddRange(interfaces);
        if (selected is not null && choices.All(choice =>
                !string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new NetworkChoice(selected,
                Strings.Format(Strings.NetworkInterfaceUnavailable, selected)));
        selector.ItemsSource = choices;
        selector.SelectedItem = choices.FirstOrDefault(choice =>
            string.Equals(choice.Id, selected, StringComparison.OrdinalIgnoreCase));
        selector.ToolTip = (selector.SelectedItem as NetworkChoice)?.Label;
    }

    // Start after the dialog's first render; neither construction nor painting waits for a drive.
    internal Task LoadDrivesAsync()
    {
        return _driveLoadTask ??= LoadDrivesCoreAsync();
    }

    private async Task LoadDrivesCoreAsync()
    {
        try
        {
            var drives = await Task.Run(_loadDrives);
            if (_closed) return;
            // Read the current selections, since the user may have changed them while loading.
            var primary = (PrimaryDriveSelector.SelectedItem as DriveChoice)?.Name;
            var secondary = (SecondaryDriveSelector.SelectedItem as DriveChoice)?.Name;
            SetDriveChoices(PrimaryDriveSelector, drives, primary, false);
            SetDriveChoices(SecondaryDriveSelector, drives, secondary, true);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("WinMon drive discovery: {0}", ex);
        }
    }

    private static DriveChoice[] DiscoverDrives()
    {
        var choices = new List<DriveChoice>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                var name = PreferenceStore.NormalizeDrive(drive.Name);
                if (name is null) continue;
                var label = name;
                try
                {
                    if (drive is { IsReady: true, VolumeLabel: { Length: > 0 } volumeLabel })
                        label += $" — {volumeLabel}";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                }

                choices.Add(new DriveChoice(name, label));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
        }

        return [.. choices];
    }

    private static void SetDriveChoices(ComboBox selector, IReadOnlyList<DriveChoice> drives, string? selected,
        bool optional, bool loading = false)
    {
        var choices = new List<DriveChoice>();
        if (optional) choices.Add(new DriveChoice(null, Strings.None));
        choices.AddRange(drives);
        if (selected is not null && choices.All(c => c.Name != selected))
            choices.Add(new DriveChoice(selected,
                loading ? selected : Strings.Format(Strings.UnavailableDrive, selected)));
        selector.ItemsSource = choices;
        selector.SelectedItem = choices.FirstOrDefault(c => c.Name == selected);
    }

    private static ComboBox CreateSelector(IReadOnlyList<string> choices, string selectedValue)
    {
        ComboBox selector = new()
        {
            ItemsSource = choices,
            SelectedItem = selectedValue,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        selector.SetResourceReference(BackgroundProperty, "Raised");
        selector.SetResourceReference(ForegroundProperty, "Text");
        return selector;
    }

    private static CheckBox CreateCheckBox(string content, bool isChecked)
    {
        CheckBox checkBox = new()
        {
            Content = content,
            IsChecked = isChecked,
            Margin = new Thickness(0, 2, 0, 2)
        };
        checkBox.SetResourceReference(ForegroundProperty, "Text");
        return checkBox;
    }

    private TextBox CreateShortcutBox()
    {
        TextBox box = new()
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Width = 210,
            ToolTip = Strings.ClickHereThenPressTheCombinationAtLeastTwoOf
        };
        box.SetResourceReference(BackgroundProperty, "Raised");
        box.SetResourceReference(ForegroundProperty, "Text");
        box.PreviewKeyDown += OnShortcutKeyDown;
        box.PreviewKeyUp += (_, _) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.None) box.Text = ShortcutText(_shortcut);
        };
        box.LostKeyboardFocus += (_, _) => box.Text = ShortcutText(_shortcut);
        return box;
    }

    private void OnShortcutKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        CaptureShortcut(key, modifiers, e);
    }

    private void RecordShortcut(HotkeyGesture gesture)
    {
        if (gesture.Problem is { } problem)
        {
            ShowShortcut(Strings.Format(Strings.CanTBeUsed, gesture.DisplayText, problem));
        }
        else if (gesture != _shortcut && !_isShortcutAvailable(gesture))
        {
            ShowShortcut(Strings.Format(Strings.AnotherAppIsUsingChooseAnother, gesture.DisplayText));
        }
        else
        {
            _shortcut = gesture;
            ShowShortcut(Strings.AppliesWhenYouSaveIfACombinationDoesnTAppear);
        }
    }

    private void ShowShortcut(string status)
    {
        _shortcutBox.Text = ShortcutText(_shortcut);
        _shortcutStatus.Text = status;
    }

    private static string ShortcutText(HotkeyGesture? gesture)
    {
        return gesture?.DisplayText ?? Strings.None;
    }

    private static HotkeyModifiers ToHotkeyModifiers(ModifierKeys modifiers)
    {
        return (modifiers.HasFlag(ModifierKeys.Control) ? HotkeyModifiers.Control : 0) |
               (modifiers.HasFlag(ModifierKeys.Alt) ? HotkeyModifiers.Alt : 0) |
               (modifiers.HasFlag(ModifierKeys.Shift) ? HotkeyModifiers.Shift : 0) |
               (modifiers.HasFlag(ModifierKeys.Windows) ? HotkeyModifiers.Windows : 0);
    }

    /// <summary>The section on screen.</summary>
    internal SettingsSection Section => _pages[Math.Max(0, _navigation.SelectedIndex)].Section;

    /// <summary>Show a section, as choosing it in the sidebar does.</summary>
    internal void ShowSection(SettingsSection section)
    {
        var index = _pages.FindIndex(page => page.Section == section);
        if (index >= 0) _navigation.SelectedIndex = index;
    }

    /// <summary>DIPs of the shown section that need scrolling after the last layout pass.</summary>
    internal double PageOverflow => Math.Max(0, _page.ExtentHeight - _page.ViewportHeight);

    internal void ScrollSettingsPageToTop()
    {
        _page.ScrollToTop();
    }

    internal void ScrollSettingsPageToBottom()
    {
        _page.ScrollToBottom();
    }

    /// <summary>Whether the work area left the dialog shorter than its designed height.</summary>
    internal bool HeightLimitedByWorkArea => Height < DesignedHeight;

    internal ComboBox LanguageSelector { get; }

    internal ComboBox PrimaryDriveSelector { get; }

    internal ComboBox SecondaryDriveSelector { get; }

    internal Button SaveButton => _saveButton!;
    internal ListBox Navigation => _navigation;
    internal AutoCaptureSection AutoCapture { get; }

    internal void ShowCaptureRuleEditor(bool isService, string target)
    {
        ShowSection(SettingsSection.AutomaticCaptures);
        AutoCapture.StartTargetRule(isService, target);
        Loaded += (_, _) => AutoCapture.TargetMetric.Focus();
    }

    // Ctrl+Tab and Ctrl+Shift+Tab step through the sections, except while the shortcut box records a combination.
    private void OnSectionKeyDown(object sender, KeyEventArgs e)
    {
        HandleSectionKeyDown(e, null);
    }

    private void FollowDrives()
    {
        AutoCapture.UpdateDrives((PrimaryDriveSelector.SelectedItem as DriveChoice)?.Name,
            (SecondaryDriveSelector.SelectedItem as DriveChoice)?.Name);
    }

    private ListBoxItem CreateNavItem(SettingsSection section, string label, Geometry icon)
    {
        var path = new Path
        {
            Data = icon, Width = 16, Height = 16, StrokeThickness = 1.5, Stretch = Stretch.None,
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var content = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(path, Dock.Left);
        content.Children.Add(path);
        var item = new ListBoxItem { Content = content };
        path.SetBinding(Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = item });
        if (section is SettingsSection.HardwareSensors or SettingsSection.ProcessTraffic or SettingsSection.BackgroundCollection
            or SettingsSection.AutomaticCaptures or SettingsSection.Ai)
        {
            var status = new TextBlock
            {
                FontSize = 11, MaxWidth = 78, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(status, Dock.Right);
            content.Children.Add(status);
            _setNavigationStatus.Add(section, ShowStatus);
            item.Selected += (_, _) => UpdateStatusColor();
            item.Unselected += (_, _) => UpdateStatusColor();
            if (section == SettingsSection.AutomaticCaptures)
            {
                AutoCapture.EnabledChanged += ShowEnabled;
                ShowEnabled(AutoCapture.IsOn);
            }
            else if (section == SettingsSection.Ai)
            {
                _aiSettings.EnabledChanged += ShowEnabled;
                ShowEnabled(_aiSettings.IsOn);
            }
            else
            {
                ShowStatus(Strings.SettingsOff);
            }

            void ShowEnabled(bool enabled) => ShowStatus(enabled ? Strings.SettingsOn : Strings.SettingsOff);

            void ShowStatus(string value)
            {
                status.Text = value;
                UpdateStatusColor();
                AutomationProperties.SetName(item, $"{label}, {value}");
            }

            void UpdateStatusColor()
            {
                status.SetResourceReference(TextBlock.ForegroundProperty,
                    item.IsSelected ? "SelectedText" : status.Text == Strings.SettingsOn ? "Accent" : "Muted");
            }
        }
        else
        {
            AutomationProperties.SetName(item, label);
        }

        var labelBlock = new TextBlock
        {
            Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        labelBlock.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Foreground)) { Source = item });
        content.Children.Add(labelBlock);
        item.SetResourceReference(StyleProperty, "SettingsNavItem");
        return item;
    }

    private void SetNavigationStatus(SettingsSection section, string? value)
    {
        if (value is not null) _setNavigationStatus[section](value);
    }

    private StackPanel CreateGeneralPage()
    {
        var page = Page(Strings.SettingsGeneral);
        page.Children.Add(CreateHeading(Strings.SettingsStartupAndTray, true));
        if (_startupAvailability != StartupAvailability.Unavailable) page.Children.Add(_startupCheckBox);
        // Only Windows can undo these, so the box shows the state without offering to change it.
        if (_startupAvailability is StartupAvailability.TurnedOffInWindows or StartupAvailability.ManagedByPolicy)
        {
            _startupCheckBox.IsEnabled = false;
            var reason = _startupAvailability == StartupAvailability.TurnedOffInWindows
                ? Strings.StartupTurnedOffInWindows
                : Strings.StartupManagedByPolicy;
            page.Children.Add(Note(reason));
            AutomationProperties.SetHelpText(_startupCheckBox, reason);
        }

        page.Children.Add(Field(Strings.StartupViewLabel, _startupViewSelector));
        page.Children.Add(_minimizeToTrayCheckBox);
        page.Children.Add(CreateHeading(Strings.KeyboardShortcut));
        page.Children.Add(Field(Strings.ShowHideWinMon, _shortcutBox));
        var resetButton = new Button
        {
            Content = Strings.SettingsResetShortcut, MinWidth = 70, Margin = new Thickness(12, 4, 0, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        ButtonIcon.SetData(resetButton, ButtonIcon.Live);
        resetButton.SetResourceReference(BackgroundProperty, "Raised");
        resetButton.SetResourceReference(ForegroundProperty, "Text");
        AutomationProperties.SetName(resetButton, Strings.RestoreTheDefaultShortcut);
        resetButton.Click += (_, _) => RecordShortcut(HotkeyGesture.Default);
        var statusRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(resetButton, Dock.Right);
        statusRow.Children.Add(resetButton);
        statusRow.Children.Add(_shortcutStatus);
        page.Children.Add(statusRow);
        var language = Field(Strings.Language, LanguageSelector);
        language.Margin = new Thickness(0, 16, 0, 3);
        page.Children.Add(language);
        page.Children.Add(Note(Strings.LanguageApplyNote));
        page.Children.Add(CreateHeading(Strings.Diagnostics));
        page.Children.Add(_performanceRecordingCheckBox);
        page.Children.Add(Note(Strings.PerformanceLogNote));
        page.Children.Add(_performanceRecordingStatus);
        page.Children.Add(_openPerformanceLogsButton);
        return page;
    }

    private void RefreshPerformanceRecordingStatus()
    {
        if (_getPerformanceRecordingStatus?.Invoke() is not { } status)
        {
            _performanceRecordingCheckBox.IsEnabled = false;
            _performanceRecordingStatus.Text = Strings.PerformanceLogUnavailable;
            _openPerformanceLogsButton.IsEnabled = false;
            return;
        }

        var pendingEdit = _performanceRecordingCheckBox.IsChecked != _performanceRecordingEnabledAtOpen;
        // A saved choice stays checked after a recording ends, so the next launch records again.
        _performanceRecordingEnabledAtOpen = _initialPreferences.RecordPerformanceLog ||
            status.State is PerformanceRecordingState.Starting or PerformanceRecordingState.Recording;
        if (!pendingEdit) _performanceRecordingCheckBox.IsChecked = _performanceRecordingEnabledAtOpen;
        _performanceRecordingCheckBox.IsEnabled =
            status.State is not PerformanceRecordingState.Starting and not PerformanceRecordingState.Stopping;
        // Retained recordings can exist before this WinMon process starts a new recording.
        _openPerformanceLogsButton.IsEnabled = true;
        _performanceRecordingStatus.Text = status.State switch
        {
            PerformanceRecordingState.Starting => Strings.PerformanceLogStarting,
            PerformanceRecordingState.Recording => Strings.Format(Strings.PerformanceLogRecording, status.Elapsed,
                status.DroppedRecords),
            PerformanceRecordingState.Stopping => Strings.PerformanceLogStopping,
            PerformanceRecordingState.Complete => Strings.PerformanceLogComplete,
            PerformanceRecordingState.Incomplete => Strings.PerformanceLogIncomplete,
            _ => Strings.PerformanceLogOff
        };
    }

    private StackPanel CreateAppearancePage()
    {
        var page = Page(Strings.Appearance);
        page.Margin = new Thickness(26, 4, 26, 4);
        var themeAndCharts = new StackPanel();
        foreach (var (label, selector) in new[]
                 {
                     (Strings.Theme, _themeSelector), (Strings.ChartPalette, _paletteSelector),
                     (Strings.TemperatureUnit, _temperatureUnitSelector)
                 })
        {
            var field = Field(label, selector);
            field.ColumnDefinitions[1].Width = new GridLength(2, GridUnitType.Star);
            themeAndCharts.Children.Add(field);
        }

        AddPictureFields(themeAndCharts);

        var gauges = new StackPanel();
        gauges.Children.Add(Field(Strings.SettingsGaugeStyle, _gaugeSelector));
        gauges.Children.Add(Field(Strings.GaugePeakWindow, _gaugePeakWindowSelector));
        page.Children.Add(CreateAppearanceTabs(themeAndCharts, gauges));
        return page;
    }

    private StackPanel CreateHistoryPage()
    {
        var page = Page(Strings.SettingsHistory);
        page.Children.Add(CreateHeading(Strings.SettingsRecentHistory, true));
        page.Children.Add(Field(Strings.HistoricalRetention, _retentionSelector));
        page.Children.Add(Note(Strings.SettingsRetentionNote));
        page.Children.Add(_keepHistoryCheckBox);
        page.Children.Add(Note(Strings.KeepHistoryAcrossRestartsNote));
        page.Children.Add(CreateHeading(Strings.FlightRecorderLongerTrends));
        ClearResourceTrendsButton.Content = Strings.ClearResourceTrends;
        ClearResourceTrendsButton.HorizontalAlignment = HorizontalAlignment.Left;
        ClearResourceTrendsButton.ToolTip = Strings.KeepResourceTrendsNote;
        AutomationProperties.SetHelpText(ClearResourceTrendsButton, Strings.KeepResourceTrendsNote);
        ClearResourceTrendsButton.Click += ClearResourceTrendsButton_Click;
        var trends = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        trends.Children.Add(_keepResourceTrendsCheckBox);
        ClearResourceTrendsButton.Margin = new Thickness(12, 0, 0, 0);
        trends.Children.Add(ClearResourceTrendsButton);
        page.Children.Add(trends);
        page.Children.Add(Note(Strings.KeepResourceTrendsNote));
        return page;
    }

    private StackPanel CreateDevicesPage()
    {
        var page = Page(Strings.SettingsDevices);
        page.Children.Add(Note(Strings.DevicesNote));
        page.Children.Add(CreateHeading(Strings.DiskMonitoring));
        page.Children.Add(Note(Strings.ChooseUpTo2Volumes));
        var disks = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        disks.ColumnDefinitions.Add(new ColumnDefinition());
        disks.ColumnDefinitions.Add(new ColumnDefinition());
        disks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        disks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (label, selector, column) in new[]
                 {
                     (Strings.PrimaryDrive, PrimaryDriveSelector, 0),
                     (Strings.SecondDrive, SecondaryDriveSelector, 1)
                 })
        {
            var text = Note(label);
            text.Margin = new Thickness(column == 0 ? 0 : 8, 2, column == 0 ? 8 : 0, 4);
            selector.Margin = new Thickness(column == 0 ? 0 : 8, 0, column == 0 ? 8 : 0, 0);
            AutomationProperties.SetLabeledBy(selector, text);
            AutomationProperties.SetName(selector, label);
            Grid.SetColumn(text, column);
            Grid.SetColumn(selector, column);
            Grid.SetRow(selector, 1);
            disks.Children.Add(text);
            disks.Children.Add(selector);
        }

        page.Children.Add(disks);
        page.Children.Add(Note(Strings.SelectNoneToMonitorOneDriveActiveTimeAndRead));
        page.Children.Add(CreateHeading(Strings.Network));
        page.Children.Add(DeviceField(Strings.NetworkInterfaceLabel, NetworkInterfaceSelector));
        page.Children.Add(Note(Strings.NetworkSelectionNote));
        page.Children.Add(_networkProbesCheckBox);
        page.Children.Add(DeviceField(Strings.NetworkProbeTargets, _networkProbeTargets, "8.8.8.8"));
        page.Children.Add(Note(Strings.NetworkProbesSettingsHelp));
        page.Children.Add(CreateHeading(Strings.GPU));
        page.Children.Add(DeviceField(Strings.GpuDeviceLabel, GpuSelector));
        page.Children.Add(_gpuStatus);
        page.Children.Add(Note(Strings.GpuSelectionNote));
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateGpuStatus();
        page.IsVisibleChanged += (_, _) =>
        {
            if (page.IsVisible)
            {
                UpdateGpuStatus();
                timer.Start();
            }
            else
            {
                timer.Stop();
            }
        };
        Closed += (_, _) => timer.Stop();
        // Keep the device targets together at the dialog's designed height.
        page.Margin = new Thickness(26, 6, 26, 6);
        foreach (var text in page.Children.OfType<TextBlock>())
            if (AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level2 && text.Margin.Top > 2)
                text.Margin = new Thickness(0, 8, 0, 4);
            else if (text.FontSize == 12) text.Margin = new Thickness(0, 2, 0, 2);
        return page;
    }

    private StackPanel CreateHardwareSensorsPage()
    {
        var page = Page(Strings.ServicesHardwareHeading);
        page.Children.Add(new ServicesSettings(SensorSetupBroker.Supported, Strings.ServicesHardwareNote,
            _cpuTemperatureMonitoringCheckBox, _cpuTemperatureMonitoringStatus,
            _repairCpuTemperatureMonitoringButton, _removeCpuTemperatureServiceButton));
        if (SensorSetupBroker.Supported) page.Children.Add(CreateFanSelection());
        return page;
    }

    private StackPanel CreateProcessTrafficPage()
    {
        var page = Page(Strings.SettingsProcessTraffic);
        page.Children.Add(new ServicesSettings(NetworkSetupBroker.Supported, Strings.ServicesNetworkNote,
            _processNetworkMonitoringCheckBox, _processNetworkMonitoringStatus,
            _repairNetworkMonitoringButton, _removeNetworkMonitoringServiceButton));
        return page;
    }

    private StackPanel CreateCapturePage()
    {
        var page = Page(Strings.AutoCaptureHeading);
        page.Children.Add(AutoCapture);
        return page;
    }

    private StackPanel CreateUpdatesPage(Func<Task<string>>? checkForUpdates, DateTimeOffset? lastUpdateCheck)
    {
        var page = Page(Strings.Updates);
        var facts = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        facts.RowDefinitions.Add(new RowDefinition());
        facts.RowDefinitions.Add(new RowDefinition());
        ShowLastChecked(lastUpdateCheck);
        foreach (var (row, label, value) in new[]
                 {
                     (0, Strings.SettingsInstalledVersion, new TextBlock { Text = AppInfo.Version }),
                     (1, Strings.SettingsLastChecked, _lastChecked)
                 })
        {
            var name = new TextBlock { Text = label, Margin = new Thickness(0, 3, 12, 3) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            value.Margin = new Thickness(0, 3, 0, 3);
            AutomationProperties.SetLabeledBy(value, name);
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            facts.Children.Add(name);
            facts.Children.Add(value);
        }

        page.Children.Add(facts);
        _updateCheckStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _updateCheckStatus.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_updateCheckStatus, AutomationLiveSetting.Polite);
        var check = new DockPanel { LastChildFill = true };
        if (checkForUpdates is not null)
        {
            var button = new Button
                { Content = Strings.CheckForUpdates, MinWidth = 130, Margin = new Thickness(0, 0, 12, 0) };
            ButtonIcon.SetData(button, ButtonIcon.Live);
            button.SetResourceReference(BackgroundProperty, "Raised");
            button.SetResourceReference(ForegroundProperty, "Text");
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                _updateCheckStatus.Text = Strings.UpdateChecking;
                try
                {
                    _updateCheckStatus.Text = await checkForUpdates();
                    ShowLastChecked(DateTimeOffset.Now);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("WinMon manual update check: {0}", ex.Message);
                    _updateCheckStatus.Text = Strings.UpdateFailed;
                }
                finally
                {
                    button.IsEnabled = true;
                }
            };
            DockPanel.SetDock(button, Dock.Left);
            check.Children.Add(button);
        }

        check.Children.Add(_updateCheckStatus);
        page.Children.Add(check);
        page.Children.Add(CreateHeading(Strings.SettingsAutomaticChecks));
        page.Children.Add(_automaticUpdateCheckBox);
        page.Children.Add(Note(Strings.SettingsUpdatesNote));
        return page;

        void ShowLastChecked(DateTimeOffset? time)
        {
            _lastChecked.Text = time is { } checkedAt
                ? Strings.Format(Strings.SettingsCheckedAt, checkedAt.LocalDateTime)
                : Strings.SettingsNotChecked;
        }
    }

    private static StackPanel Page(string title)
    {
        var page = new StackPanel { Margin = new Thickness(26, 18, 26, 18) };
        var heading = new TextBlock
        {
            Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        page.Children.Add(heading);
        return page;
    }

    private static TextBlock CreateHeading(string text, bool first = false)
    {
        TextBlock heading = new()
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, first ? 2 : 16, 0, 4)
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private static TextBlock Note(string text)
    {
        var note = new TextBlock
            { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return note;
    }

    private static string RetentionLabel(int seconds)
    {
        return seconds switch
        {
            >= 3600 => Strings.Value60Minutes,
            >= 1800 => Strings.Value30Minutes,
            _ => Strings.Value10Minutes
        };
    }

    private static Grid DeviceField(string label, Control control, string? emptyHint = null)
    {
        var field = Field(label, control);
        field.ColumnDefinitions.Clear();
        field.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        field.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ((TextBlock)field.Children[0]).Margin = new Thickness(0, 0, 0, 4);
        Grid.SetColumn(control, 0);
        Grid.SetRow(control, 1);
        if (emptyHint is not null && control is TextBox textBox)
        {
            field.Children.Remove(control);
            Grid.SetRow(control, 0);
            var input = new Grid();
            input.Children.Add(control);
            var hint = new TextBlock
            {
                Text = emptyHint,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Visibility = textBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            input.Children.Add(hint);
            textBox.TextChanged += (_, _) =>
                hint.Visibility = textBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(input, 1);
            field.Children.Add(input);
        }
        return field;
    }

    private static Grid Field(string label, Control control)
    {
        Grid field = new() { Margin = new Thickness(0, 3, 0, 3) };
        field.ColumnDefinitions.Add(new ColumnDefinition());
        field.ColumnDefinitions.Add(new ColumnDefinition
            { Width = control is ComboBox ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        TextBlock text = new()
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = control is ComboBox ? new Thickness(0, 0, 8, 0) : new Thickness()
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLabeledBy(control, text);
        AutomationProperties.SetName(control, label);
        field.Children.Add(text);
        Grid.SetColumn(control, 1);
        field.Children.Add(control);
        return field;
    }

    private StackPanel CreateButtons()
    {
        Button cancelButton = new()
        {
            Content = Strings.Cancel,
            IsCancel = true,
            MinWidth = 90,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Button saveButton = new()
        {
            Content = Strings.Save,
            IsDefault = true,
            MinWidth = 90
        };
        _saveButton = saveButton;
        cancelButton.SetResourceReference(BackgroundProperty, "Raised");
        ButtonIcon.SetData(cancelButton, ButtonIcon.Cancel);
        ButtonIcon.SetData(saveButton, ButtonIcon.Save);
        cancelButton.SetResourceReference(ForegroundProperty, "Text");
        saveButton.SetResourceReference(BackgroundProperty, "Raised");
        saveButton.SetResourceReference(ForegroundProperty, "Text");
        saveButton.SetResourceReference(BorderBrushProperty, "Accent");
        saveButton.Click += SaveButton_Click;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(saveButton);
        return buttons;
    }

    /// <summary>Show the section holding a field that failed validation, then focus that field.</summary>
    private void Reject(SettingsSection section, Control? field, string message, string title)
    {
        ShowSection(section);
        UpdateLayout();
        MessageDialog.ShowNotice(this, message, title);
        field?.Focus();
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveAsync();
    }

    internal async Task SaveAsync()
    {
        if (_waitingForPicture || ServiceSaveInProgress) return;
        if (!_pictureImport.IsCompleted)
        {
            _waitingForPicture = true;
            try
            {
                // An unreadable picture has just been reported, so stay open for another choice.
                if (!await _pictureImport) return;
            }
            finally
            {
                _waitingForPicture = false;
            }

            if (_closed || ServiceSaveInProgress) return;
        }

        if (!_aiSettings.Validate(out var invalidAi, out var aiError))
        {
            Reject(SettingsSection.Ai, invalidAi, aiError!, Strings.AskAi);
            return;
        }
        var primary = (PrimaryDriveSelector.SelectedItem as DriveChoice)?.Name;
        var secondary = (SecondaryDriveSelector.SelectedItem as DriveChoice)?.Name;
        if (primary is null || primary == secondary)
        {
            Reject(SettingsSection.Devices, primary is null ? PrimaryDriveSelector : SecondaryDriveSelector,
                Strings.ChooseAPrimaryVolumeAndADifferentSecondVolumeOr, Strings.DiskMonitoring);
            return;
        }

        if (AutoCapture.Read(out var captureError, out var invalid) is not { } autoCapture)
        {
            Reject(SettingsSection.AutomaticCaptures, invalid, captureError!, Strings.AutoCaptureHeading);
            return;
        }

        if (ReadProbeTargets() is not { } probeTargets) return;

        // Only a chosen folder is probed; the default is created when the first report is written.
        if (autoCapture is { Enabled: true, Folder: { } folder } && !AutoCaptureSection.CanWrite(folder))
        {
            Reject(SettingsSection.AutomaticCaptures, AutoCapture.ShowReportOptions(),
                Strings.AutoCaptureFolderNotWritable,
                Strings.AutoCaptureHeading);
            return;
        }

        _serviceSaveCancelled = false;
        var processNetworkMonitoringEnabled = _processNetworkMonitoringCheckBox.IsChecked == true;
        var cpuTemperatureMonitoringEnabled = _cpuTemperatureMonitoringCheckBox.IsChecked == true;
        if (!await ApplyServiceChangesAsync(processNetworkMonitoringEnabled, cpuTemperatureMonitoringEnabled)) return;

        Result = ApplySettings(_initialPreferences,
            ReadSettings(primary, secondary, autoCapture, processNetworkMonitoringEnabled,
                cpuTemperatureMonitoringEnabled, probeTargets),
            ResetChartPreferencesRequested);
        AiCredentialChanges = _aiSettings.ReadCredentialChanges();
        DialogResult = true;
    }

    private string[]? ReadProbeTargets()
    {
        var targets = _networkProbeTargets.Text
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (targets.Length <= NetworkProbeReading.MaximumTargets && targets.All(NetworkProbeReading.IsValidTarget) &&
            (_networkProbesCheckBox.IsChecked != true || targets.Length > 0))
            return targets;

        Reject(SettingsSection.Devices, _networkProbeTargets, Strings.NetworkProbeTargetsInvalid,
            Strings.NetworkProbesEnable);
        return null;
    }

    private bool ServiceSaveInProgress => _networkMonitoringBusy || _cpuTemperatureMonitoringBusy ||
                                          _backgroundCollectionBusy;

    private async Task<bool> ApplyServiceChangesAsync(bool processNetworkMonitoringEnabled,
        bool cpuTemperatureMonitoringEnabled)
    {
        var networkApplied = processNetworkMonitoringEnabled == _networkMonitoringEnabledAtOpen ||
                             await ChangeNetworkMonitoringAsync(processNetworkMonitoringEnabled);
        if (_serviceSaveCancelled) return false;
        var sensorsApplied = cpuTemperatureMonitoringEnabled == _cpuTemperatureMonitoringEnabledAtOpen ||
                             await ChangeCpuTemperatureMonitoringAsync(cpuTemperatureMonitoringEnabled);
        if (_serviceSaveCancelled || !sensorsApplied) return false;
        if (networkApplied) return await SaveBackgroundCollectionAsync();

        ShowSection(SettingsSection.ProcessTraffic);
        _processNetworkMonitoringCheckBox.Focus();
        return false;
    }

    private MonitorPreferences ReadSettings(string primary, string? secondary, AutoCapturePreferences autoCapture,
        bool processNetworkMonitoringEnabled, bool cpuTemperatureMonitoringEnabled, string[] probeTargets)
    {
        return new MonitorPreferences
        {
            PrimaryDrive = primary,
            SecondaryDrive = secondary,
            NetworkInterfaceId = (NetworkInterfaceSelector.SelectedItem as NetworkChoice)?.Id,
            GpuDeviceId = (GpuSelector.SelectedItem as GpuChoice)?.Id,
            CpuFanChannel = _cpuFanDraft,
            GpuFanChannels = _gpuFanDraft,
            StartupView = _startupViewSelector.SelectedValue as StartupViewMode? ?? StartupViewMode.LastUsed,
            Theme = (_themeSelector.SelectedItem as ThemeChoice)?.Name ?? "Dark",
            BackgroundPicture = _pictureRemoved ? null : _initialPreferences.BackgroundPicture,
            BackgroundPictureOpacity = (int)_pictureOpacity.Value,
            Language = LanguageSelector.SelectedValue as string ?? AppLanguages.SystemDefault,
            ChartPalette = SelectedChartPalette,
            CustomPalettes = _paletteDraft.ToArray(),
            GaugeStyle = SelectedGaugeStyle,
            TemperatureUnit = _temperatureUnitSelector.SelectedValue is TemperatureUnit unit
                ? unit
                : TemperatureUnit.Celsius,
            GaugePeakWindowSeconds = SelectedGaugePeakWindow(),
            RetentionSeconds = SelectedRetention(),
            KeepHistoryAcrossRestarts = _keepHistoryCheckBox.IsChecked == true,
            RecordPerformanceLog = _performanceRecordingCheckBox.IsChecked == true,
            KeepResourceTrends = _keepResourceTrendsCheckBox.IsChecked == true,
            NetworkProbesEnabled = _networkProbesCheckBox.IsChecked == true,
            NetworkProbeTargets = probeTargets,
            ProcessNetworkMonitoringEnabled = processNetworkMonitoringEnabled,
            CpuTemperatureMonitoringEnabled = cpuTemperatureMonitoringEnabled,
            MinimizeToTray = _minimizeToTrayCheckBox.IsChecked == true,
            StartWithWindows = _startupCheckBox.IsChecked == true,
            AutomaticallyCheckForUpdates = _automaticUpdateCheckBox.IsChecked == true,
            ShowShortcut = _shortcut?.ToString() ?? HotkeyGesture.NoneText,
            AutoCapture = autoCapture,
            Ai = _aiSettings.Read()
        };
    }

    private int SelectedGaugePeakWindow()
    {
        return (_gaugePeakWindowSelector.SelectedItem as string) switch
        {
            var label when label == Strings.Format(Strings.GaugePeakWindowMinutes, 1) => 60,
            var label when label == Strings.Format(Strings.GaugePeakWindowMinutes, 5) => 300,
            var label when label == Strings.Format(Strings.GaugePeakWindowMinutes, 10) => 600,
            _ => MonitorPreferences.ShortRangeSeconds
        };
    }

    private int SelectedRetention()
    {
        return (_retentionSelector.SelectedItem as string) switch
        {
            var label when label == Strings.Value30Minutes => 1800,
            var label when label == Strings.Value60Minutes => 3600,
            _ => 600
        };
    }

    private async void ClearResourceTrendsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!MessageDialog.Confirm(this, Strings.ClearResourceTrendsConfirm, Strings.ClearResourceTrends,
                Strings.ClearResourceTrends)) return;
        try
        {
            ClearResourceTrendsButton.IsEnabled = false;
            if (ClearResourceTrendsRequested is { } clear)
                foreach (Func<Task> handler in clear.GetInvocationList())
                    await handler();
        }
        catch (Exception)
        {
            MessageDialog.ShowNotice(this, Strings.ResourceTrendsClearError, Strings.ResourceTrends);
        }
        finally
        {
            if (!_closed) ClearResourceTrendsButton.IsEnabled = true;
        }
    }

    private async Task<bool> ChangeNetworkMonitoringAsync(bool enabled)
    {
        ShowSection(SettingsSection.ProcessTraffic);
        if (!NetworkSetupBroker.Supported || _changeNetworkMonitoring is null)
        {
            ShowNetworkMonitoringStatus(NetworkSetupBroker.Supported
                ? NetworkMonitoringState.SetupUnavailable
                : NetworkMonitoringState.StoreUnavailable);
            _processNetworkMonitoringCheckBox.Focus();
            return false;
        }

        SetNetworkMonitoringBusy(true);
        try
        {
            var result = await GuardServiceChangeAsync(
                token => _changeNetworkMonitoring(enabled, token), _networkMonitoringCancellation!,
                new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Cancelled),
                new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Failed));

            ShowNetworkMonitoringStatus(result.State);
            // The coordinator verifies authorized collection health; warming up is a successful subscription.
            if (!result.Success || (enabled && result.State is not (NetworkMonitoringState.WarmingUp or
                    NetworkMonitoringState.Active or NetworkMonitoringState.Incomplete)))
            {
                _processNetworkMonitoringCheckBox.IsChecked = _networkMonitoringEnabledAtOpen;
                _processNetworkMonitoringCheckBox.Focus();
                return false;
            }

            _networkMonitoringEnabledAtOpen = enabled;
            return true;
        }
        finally
        {
            SetNetworkMonitoringBusy(false);
        }
    }

    private async void RemoveNetworkMonitoringServiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_removeNetworkService is null || !NetworkSetupBroker.Supported || _networkMonitoringBusy ||
            !MessageDialog.Confirm(this, Strings.NetworkProcessMonitoringRemoveConfirm,
                Strings.NetworkProcessMonitoringRemoveTitle, Strings.NetworkProcessMonitoringRemoveTitle))
            return;

        SetNetworkMonitoringBusy(true);
        try
        {
            var result = await GuardServiceChangeAsync(
                _removeNetworkService, _networkMonitoringCancellation!,
                new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Cancelled),
                new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Failed));

            ShowNetworkMonitoringStatus(result.Success ? NetworkMonitoringState.Disabled : result.State);
            if (result.Success)
            {
                _networkMonitoringEnabledAtOpen = false;
                _processNetworkMonitoringCheckBox.IsChecked = false;
            }
            else
            {
                _removeNetworkMonitoringServiceButton.Focus();
            }
        }
        finally
        {
            SetNetworkMonitoringBusy(false);
        }
    }

    private async void RepairNetworkMonitoringButton_Click(object sender, RoutedEventArgs e)
    {
        if (_networkMonitoringBusy) return;
        await ChangeNetworkMonitoringAsync(true);
    }

    private void SetNetworkMonitoringBusy(bool busy)
    {
        _networkMonitoringBusy = busy;
        if (busy)
        {
            _networkMonitoringCancellation = new CancellationTokenSource();
            _saveButton!.IsEnabled = false;
            _page.IsEnabled = false;
            _navigation.IsEnabled = false;
            _processNetworkMonitoringCheckBox.IsEnabled = false;
            _removeNetworkMonitoringServiceButton.IsEnabled = false;
            ShowNetworkMonitoringStatus(NetworkMonitoringState.Enabling);
            return;
        }

        _networkMonitoringCancellation?.Dispose();
        _networkMonitoringCancellation = null;
        _saveButton!.IsEnabled = true;
        _page.IsEnabled = true;
        _navigation.IsEnabled = true;
        _processNetworkMonitoringCheckBox.IsEnabled = NetworkSetupBroker.Supported;
        _removeNetworkMonitoringServiceButton.IsEnabled =
            NetworkSetupBroker.Supported && _removeNetworkService is not null;
        UpdateRepairButton();
    }

    /// <summary>Runs a service change, reporting a cancelled or thrown change as its result.</summary>
    private static async Task<T> GuardServiceChangeAsync<T>(Func<CancellationToken, Task<T>> change,
        CancellationTokenSource cancellation, T cancelled, T failed)
    {
        try
        {
            var result = await change(cancellation.Token);
            return cancellation.IsCancellationRequested ? cancelled : result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return cancelled;
        }
        catch
        {
            return failed;
        }
    }

    private void SettingsWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_networkMonitoringBusy && !_cpuTemperatureMonitoringBusy) return;
        _serviceSaveCancelled = true;
        _networkMonitoringCancellation?.Cancel();
        _cpuTemperatureMonitoringCancellation?.Cancel();
        e.Cancel = true;
    }

    private void ShowNetworkMonitoringStatus(NetworkMonitoringState state)
    {
        _networkMonitoringState = state;
        _processNetworkMonitoringStatus.Text = state switch
        {
            NetworkMonitoringState.Disabled => Strings.NetworkProcessMonitoringDisabled,
            NetworkMonitoringState.Enabling => Strings.NetworkProcessMonitoringEnabling,
            NetworkMonitoringState.WarmingUp => Strings.NetworkProcessMonitoringWarmingUp,
            NetworkMonitoringState.Active => Strings.NetworkProcessMonitoringActive,
            NetworkMonitoringState.Incomplete => Strings.NetworkProcessMonitoringIncomplete,
            NetworkMonitoringState.Unavailable => Strings.NetworkProcessMonitoringUnavailable,
            NetworkMonitoringState.UpdateRequired => Strings.NetworkProcessMonitoringUpdateRequired,
            NetworkMonitoringState.SetupUnavailable => Strings.NetworkProcessMonitoringSetupUnavailable,
            NetworkMonitoringState.Cancelled => Strings.NetworkProcessMonitoringCancelled,
            NetworkMonitoringState.StoreUnavailable => Strings.NetworkProcessMonitoringStoreUnavailable,
            _ => Strings.NetworkProcessMonitoringFailed
        };
        SetNavigationStatus(SettingsSection.ProcessTraffic, state switch
        {
            NetworkMonitoringState.Disabled => Strings.SettingsOff,
            NetworkMonitoringState.Active or NetworkMonitoringState.WarmingUp or NetworkMonitoringState.Incomplete =>
                Strings.SettingsOn,
            NetworkMonitoringState.Enabling or NetworkMonitoringState.Cancelled => null,
            _ => Strings.Unavailable
        });
        UpdateRepairButton();
    }

    /// <summary>Updates the displayed service state when the controller changes it while Settings is open.</summary>
    internal void RefreshNetworkMonitoringState(NetworkMonitoringState state)
    {
        if (NetworkSetupBroker.Supported && !_networkMonitoringBusy) ShowNetworkMonitoringStatus(state);
    }

    internal void RefreshCpuTemperatureMonitoringState(SensorMonitoringState state)
    {
        if (SensorSetupBroker.Supported && !_cpuTemperatureMonitoringBusy) ShowCpuTemperatureMonitoringStatus(state);
    }

    private async Task<bool> ChangeCpuTemperatureMonitoringAsync(bool enabled)
    {
        ShowSection(SettingsSection.HardwareSensors);
        if (_cpuTemperatureMonitoringBusy) return false;
        if (_changeCpuTemperatureMonitoring is null || !SensorSetupBroker.Supported)
        {
            ShowCpuTemperatureMonitoringStatus(SensorSetupBroker.Supported
                ? SensorMonitoringState.SetupUnavailable
                : SensorMonitoringState.StoreUnavailable);
            _cpuTemperatureMonitoringCheckBox.Focus();
            return false;
        }

        SetCpuTemperatureMonitoringBusy(true);
        try
        {
            var result = await GuardServiceChangeAsync(
                token => _changeCpuTemperatureMonitoring(enabled, token), _cpuTemperatureMonitoringCancellation!,
                new SensorMonitoringChangeResult(false, SensorMonitoringState.Cancelled),
                new SensorMonitoringChangeResult(false, SensorMonitoringState.Failed));

            ShowCpuTemperatureMonitoringStatus(result.State);
            if (!result.Success)
            {
                _cpuTemperatureMonitoringCheckBox.IsChecked = _cpuTemperatureMonitoringEnabledAtOpen;
                _cpuTemperatureMonitoringCheckBox.Focus();
                return false;
            }

            _cpuTemperatureMonitoringEnabledAtOpen = enabled;
            return true;
        }
        finally
        {
            SetCpuTemperatureMonitoringBusy(false);
        }
    }

    private async Task RemoveCpuTemperatureServiceAsync()
    {
        if (_removeCpuTemperatureService is null || !SensorSetupBroker.Supported || _cpuTemperatureMonitoringBusy ||
            !MessageDialog.Confirm(this, Strings.CpuTemperatureMonitoringRemoveConfirm,
                Strings.CpuTemperatureMonitoringRemoveTitle, Strings.CpuTemperatureMonitoringRemoveTitle)) return;

        SetCpuTemperatureMonitoringBusy(true);
        try
        {
            var result = await GuardServiceChangeAsync(
                _removeCpuTemperatureService, _cpuTemperatureMonitoringCancellation!,
                new SensorMonitoringChangeResult(false, SensorMonitoringState.Cancelled),
                new SensorMonitoringChangeResult(false, SensorMonitoringState.Failed));

            ShowCpuTemperatureMonitoringStatus(result.Success ? SensorMonitoringState.Disabled : result.State);
            if (result.Success)
            {
                _cpuTemperatureMonitoringEnabledAtOpen = false;
                _cpuTemperatureMonitoringCheckBox.IsChecked = false;
            }
            else
            {
                _removeCpuTemperatureServiceButton.Focus();
            }
        }
        finally
        {
            SetCpuTemperatureMonitoringBusy(false);
        }
    }

    private void SetCpuTemperatureMonitoringBusy(bool busy)
    {
        _cpuTemperatureMonitoringBusy = busy;
        if (busy)
        {
            _cpuTemperatureMonitoringCancellation = new CancellationTokenSource();
            _saveButton!.IsEnabled = false;
            _page.IsEnabled = false;
            _navigation.IsEnabled = false;
            _cpuTemperatureMonitoringCheckBox.IsEnabled = false;
            _repairCpuTemperatureMonitoringButton.IsEnabled = false;
            _removeCpuTemperatureServiceButton.IsEnabled = false;
            ShowCpuTemperatureMonitoringStatus(SensorMonitoringState.Enabling);
            return;
        }

        _cpuTemperatureMonitoringCancellation?.Dispose();
        _cpuTemperatureMonitoringCancellation = null;
        _saveButton!.IsEnabled = true;
        _page.IsEnabled = true;
        _navigation.IsEnabled = true;
        _cpuTemperatureMonitoringCheckBox.IsEnabled = SensorSetupBroker.Supported;
        _removeCpuTemperatureServiceButton.IsEnabled =
            SensorSetupBroker.Supported && _removeCpuTemperatureService is not null;
        UpdateCpuTemperatureMonitoringButtons();
    }

    private void ShowCpuTemperatureMonitoringStatus(SensorMonitoringState state)
    {
        _cpuTemperatureMonitoringState = state;
        _cpuTemperatureMonitoringStatus.Text = state switch
        {
            SensorMonitoringState.Disabled => Strings.CpuTemperatureMonitoringDisabled,
            SensorMonitoringState.Enabling => Strings.CpuTemperatureMonitoringEnabling,
            SensorMonitoringState.Starting => Strings.CpuTemperatureMonitoringStarting,
            SensorMonitoringState.Active => Strings.CpuTemperatureMonitoringActive,
            SensorMonitoringState.Unavailable => Strings.CpuTemperatureMonitoringUnavailable,
            SensorMonitoringState.UpdateRequired => Strings.CpuTemperatureMonitoringUpdateRequired,
            SensorMonitoringState.SetupUnavailable => Strings.CpuTemperatureMonitoringSetupUnavailable,
            SensorMonitoringState.Cancelled => Strings.CpuTemperatureMonitoringCancelled,
            SensorMonitoringState.StoreUnavailable => Strings.CpuTemperatureMonitoringStoreUnavailable,
            SensorMonitoringState.PawnIoSetupFailed => Strings.SensorPawnIoSetupFailed,
            SensorMonitoringState.PawnIoSetupPending => Strings.SensorPawnIoSetupPending,
            SensorMonitoringState.RestartRequired => Strings.SensorPawnIoRestartRequired,
            SensorMonitoringState.ServiceRestartRequired => Strings.SensorServiceRestartRequired,
            _ => Strings.CpuTemperatureMonitoringFailed
        };
        SetNavigationStatus(SettingsSection.HardwareSensors, state switch
        {
            SensorMonitoringState.Disabled => Strings.SettingsOff,
            SensorMonitoringState.Active or SensorMonitoringState.Starting => Strings.SettingsOn,
            SensorMonitoringState.Enabling or SensorMonitoringState.Cancelled => null,
            _ => Strings.Unavailable
        });
        UpdateCpuTemperatureMonitoringButtons();
    }

    private void UpdateCpuTemperatureMonitoringButtons()
    {
        // A working but older service also offers Repair, which replaces it with this app's version.
        _repairCpuTemperatureMonitoringButton.Visibility = _cpuTemperatureMonitoringEnabledAtOpen &&
                                                           (_cpuTemperatureMonitoringState is
                                                                SensorMonitoringState.Unavailable
                                                                or SensorMonitoringState.SetupUnavailable
                                                                or SensorMonitoringState.UpdateRequired or
                                                                SensorMonitoringState.Failed
                                                                or SensorMonitoringState.PawnIoSetupFailed
                                                                or SensorMonitoringState.RestartRequired or
                                                                SensorMonitoringState.ServiceRestartRequired
                                                                or SensorMonitoringState.PawnIoSetupPending ||
                                                            SensorSetupBroker.ServiceOutdated)
            ? Visibility.Visible
            : Visibility.Collapsed;
        _repairCpuTemperatureMonitoringButton.IsEnabled = SensorSetupBroker.Supported &&
                                                          _changeCpuTemperatureMonitoring is not null &&
                                                          !_cpuTemperatureMonitoringBusy;
        _removeCpuTemperatureServiceButton.Visibility =
            _removeCpuTemperatureService is not null && SensorSetupBroker.Supported
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void UpdateRepairButton()
    {
        _repairNetworkMonitoringButton.Visibility = _networkMonitoringEnabledAtOpen &&
                                                    (_networkMonitoringState is NetworkMonitoringState.Unavailable
                                                         or NetworkMonitoringState.SetupUnavailable or
                                                         NetworkMonitoringState.UpdateRequired
                                                         or NetworkMonitoringState.Failed ||
                                                     NetworkSetupBroker.ServiceOutdated)
            ? Visibility.Visible
            : Visibility.Collapsed;
        _repairNetworkMonitoringButton.IsEnabled =
            NetworkSetupBroker.Supported && _changeNetworkMonitoring is not null &&
            !_networkMonitoringBusy;
    }

    internal void CaptureShortcut(Key key, ModifierKeys modifiers, KeyEventArgs e)
    {
        // Tab, Shift+Tab and Esc keep their dialog meaning.
        if (key is Key.Tab or Key.Escape && (modifiers & ~ModifierKeys.Shift) == ModifierKeys.None) return;
        e.Handled = true;
        if (modifiers == ModifierKeys.None && key is Key.Back or Key.Delete)
        {
            _shortcut = null;
            ShowShortcut(Strings.OffClickTheBoxAndPressACombinationToSet);
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin)
        {
            // Echo the held modifiers until the key arrives.
            string[] held =
            [
                .. new[]
                    {
                        (ModifierKeys.Control, Strings.Ctrl), (ModifierKeys.Alt, Strings.Alt),
                        (ModifierKeys.Shift, Strings.Shift), (ModifierKeys.Windows, Strings.Win)
                    }
                    .Where(m => modifiers.HasFlag(m.Item1)).Select(m => m.Item2)
            ];
            _shortcutBox.Text = held.Length == 0 ? ShortcutText(_shortcut) : string.Join(" + ", held) + " + …";
            return;
        }

        RecordShortcut(new HotkeyGesture(ToHotkeyModifiers(modifiers), KeyInterop.VirtualKeyFromKey(key)));
    }

    // Keep the native-default event path free of an extra dispatch hop.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void HandleSectionKeyDown(KeyEventArgs e, ModifierKeys? modifiers)
    {
        if (_networkMonitoringBusy || e.Key != Key.Tab ||
            !(modifiers ?? Keyboard.Modifiers).HasFlag(ModifierKeys.Control) ||
            _shortcutBox.IsKeyboardFocusWithin) return;
        var step = (modifiers ?? Keyboard.Modifiers).HasFlag(ModifierKeys.Shift) ? -1 : 1;
        _navigation.SelectedIndex = (_navigation.SelectedIndex + step + _pages.Count) % _pages.Count;
        (_navigation.ItemContainerGenerator.ContainerFromIndex(_navigation.SelectedIndex) as ListBoxItem)?.Focus();
        e.Handled = true;
    }
}
