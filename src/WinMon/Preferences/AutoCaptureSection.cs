using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using Microsoft.Win32;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using Path = System.IO.Path;

// ReSharper disable GrammarMistakeInComment

namespace WinMon.Preferences;

/// <summary>
/// The Settings page for automatic captures.
/// </summary>
internal sealed partial class AutoCaptureSection : UserControl
{
    private readonly CheckBox _notify;
    private readonly TextBox _cooldown;
    private readonly TextBox _folder;
    private readonly string _defaultFolder;
    private readonly List<Rule> _rules = [];

    private sealed record Rule(
        CaptureMetric Metric,
        CheckBox Enabled,
        TextBlock Label,
        TextBox Threshold,
        TextBox Seconds,
        CheckBox AlertOnly,
        UIElement[] Values,
        CaptureRuleSetting Setting);

    internal AutoCaptureSection(AutoCapturePreferences preferences, string defaultFolder, string primaryDrive,
        string? secondaryDrive)
    {
        InitializeComponent();
        InitializeTargetRules(preferences.Rules);
        InitializeAlerts(preferences.Alerts);
        _defaultFolder = defaultFolder;
        EnabledCheckBox.IsChecked = preferences.Enabled;
        EnabledCheckBox.Checked += (_, _) => EnabledChanged?.Invoke(true);
        EnabledCheckBox.Unchecked += (_, _) => EnabledChanged?.Invoke(false);

        var table = new Grid();
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var column = 1; column < 6; column++)
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var ruleHeader = Header(Strings.AutoCaptureRuleHeader);
        Place(ruleHeader, 0, 0);
        Place(Header(Strings.AutoCaptureAboveHeader), 0, 1, 2);
        Place(Header(Strings.AutoCaptureForHeader), 0, 3, 2);
        Place(Header(Strings.AlertOnly), 0, 5);
        foreach (var setting in preferences.AllRules.Where(rule => !rule.IsTargeted)) AddRule(setting);
        // The narrow layout uses two rows for each rule; unused rows take no height.
        foreach (var _ in _rules) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        table.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            ArrangeRules(e.NewSize.Width < NarrowTableWidth);
            // Each name has its own row in the narrow layout, where this column is too narrow for a heading.
            ruleHeader.Visibility = _narrowTable ? Visibility.Collapsed : Visibility.Visible;
        };

        void AddRule(CaptureRuleSetting setting)
        {
            var row = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
                { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var swatch = new Rectangle
            {
                Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
            };
            swatch.SetResourceReference(Shape.FillProperty,
                setting.Metric == CaptureMetric.Process ? "Muted" : CaptureReportText.BrushKey(setting.Metric));
            var content = new DockPanel();
            content.Children.Add(swatch);
            content.Children.Add(label);
            var enabled = new CheckBox
                { Content = content, IsChecked = setting.Enabled, VerticalAlignment = VerticalAlignment.Center };
            enabled.SetResourceReference(ForegroundProperty, "Text");
            if (setting.Metric == CaptureMetric.Process) enabled.ToolTip = Strings.AutoCaptureProcessHelp;
            var threshold = ThresholdBox(setting);
            var seconds = Number(setting.Seconds);
            if (ThermalMetrics.IsThermal(setting.Metric)) enabled.ToolTip = Strings.ThermalCaptureHelp;
            var unit = ThresholdSuffix(setting);
            var frozen = setting.Metric == CaptureMetric.AppNotResponding;
            if (frozen) enabled.ToolTip = Strings.CaptureAppNotRespondingHelp;
            if (frozen || (ThermalMetrics.IsThermal(setting.Metric) && !ThermalMetrics.IsTemperature(setting.Metric)))
            {
                threshold.IsEnabled = false;
                threshold.Visibility = Visibility.Collapsed;
            }

            threshold.ToolTip = Strings.Format(Strings.CaptureThresholdHelp, unit) +
                                (setting.Metric == CaptureMetric.Process ? " " + Strings.AutoCaptureProcessHelp : "");
            AutomationProperties.SetHelpText(threshold, (string)threshold.ToolTip);
            seconds.ToolTip = frozen ? Strings.CaptureAppNotRespondingHelp : Strings.CaptureDurationHelp;
            AutomationProperties.SetHelpText(seconds, (string)seconds.ToolTip);
            Place(enabled, row, 0);

            var alertOnly = new CheckBox
            {
                IsChecked = setting.AlertOnly, ToolTip = Strings.AlertOnlyHelp, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            AutomationProperties.SetHelpText(alertOnly, Strings.AlertOnlyHelp);
            UIElement[] values = [threshold, Muted(unit), seconds, Muted(Strings.AutoCaptureSecondsUnit), alertOnly];
            for (var column = 0; column < values.Length; column++) Place(values[column], row, column + 1);
            _rules.Add(new Rule(setting.Metric, enabled, label, threshold, seconds, alertOnly, values, setting));
        }

        UpdateDrives(primaryDrive, secondaryDrive);
        var frame = new Border
        {
            Child = table, Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 10)
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetName(table, Strings.AutoCaptureHeading);
        BuiltInHost.Content = frame;

        _cooldown = Number(preferences.CooldownMinutes);
        AutomationProperties.SetName(_cooldown, Strings.AutoCaptureCooldown);
        _cooldown.ToolTip = Strings.AutoCaptureCooldown;
        AutomationProperties.SetHelpText(_cooldown, Strings.AutoCaptureCooldown);
        _cooldown.Margin = new Thickness(0, 0, 6, 0);
        var cooldown = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        cooldown.Children.Add(Text(Strings.AutoCaptureWaitBefore));
        cooldown.Children.Add(_cooldown);
        cooldown.Children.Add(Text(Strings.AutoCaptureWaitAfter));
        ReportOptions.Children.Add(cooldown);

        var folderLabel = Muted(Strings.AutoCaptureFolder);
        ReportOptions.Children.Add(folderLabel);
        _folder = new TextBox
        {
            Text = preferences.Folder ?? defaultFolder, IsReadOnly = true, MinHeight = 28,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 0)
        };
        _folder.SetResourceReference(BackgroundProperty, "Raised");
        _folder.SetResourceReference(ForegroundProperty, "Text");
        AutomationProperties.SetLabeledBy(_folder, folderLabel);
        var change = ActionButton(Strings.AutoCaptureChangeFolder, ChooseFolder);
        var open = ActionButton(Strings.AutoCaptureOpenFolder, OpenFolder);
        ButtonIcon.SetData(change, ButtonIcon.Folder);
        ButtonIcon.SetData(open, ButtonIcon.Folder);
        var folder = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(open, Dock.Right);
        DockPanel.SetDock(change, Dock.Right);
        folder.Children.Add(open);
        folder.Children.Add(change);
        folder.Children.Add(_folder);
        ReportOptions.Children.Add(folder);
        ReportOptions.Children.Add(Note(Strings.Format(Strings.AutoCaptureKeepNote, CaptureReports.Keep),
            new Thickness(0, 4, 0, 10)));
        _notify = new CheckBox { Content = Strings.AutoCaptureNotify, IsChecked = preferences.Notify };
        _notify.SetResourceReference(ForegroundProperty, "Text");
        ReportOptions.Children.Add(_notify);
        DiskTraceCheckBox.Content = Strings.DiskTraceEnable;
        DiskTraceCheckBox.IsChecked = preferences.TraceDiskIo;
        DiskTraceCheckBox.SetResourceReference(ForegroundProperty, "Text");
#if WINMON_STORE
        DiskTraceCheckBox.IsEnabled = false;
#endif
        ReportOptions.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children = { DiskTraceCheckBox, Note(Strings.DiskTraceSettingsHelp, new Thickness(0, 4, 0, 0)) }
        });
        return;

        void Place(UIElement element, int at, int column, int span = 1)
        {
            Grid.SetRow(element, at);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, span);
            if (element is FrameworkElement framework)
                framework.Margin = new Thickness(column == 0 ? 0 : 6, 3, 0, 3);
            table.Children.Add(element);
        }
    }

    private const double NarrowTableWidth = 420;
    private bool _narrowTable;

    /// <summary>In a narrow window, put each rule's name on a row above its values so it is not cut off.</summary>
    private void ArrangeRules(bool narrow)
    {
        if (_narrowTable == narrow) return;
        _narrowTable = narrow;
        for (var i = 0; i < _rules.Count; i++)
        {
            var name = _rules[i].Enabled;
            Grid.SetRow(name, narrow ? 2 * i + 1 : i + 1);
            Grid.SetColumnSpan(name, narrow ? 6 : 1);
            foreach (var value in _rules[i].Values) Grid.SetRow(value, narrow ? 2 * i + 2 : i + 1);
        }
    }

    /// <summary>Raised when the checkbox changes, so the sidebar can show On or Off.</summary>
    internal event Action<bool>? EnabledChanged;

    internal bool IsOn => EnabledCheckBox.IsChecked == true;
    internal CheckBox DiskTraceCheckBox { get; } = new();

    internal string Folder => _folder.Text.Trim();

    internal Control ShowReportOptions()
    {
        CaptureTabs.SelectedItem = ReportTab;
        return _folder;
    }

    /// <summary>Follow the drive selectors: label the disk rules and disable the second-disk rule without one.</summary>
    internal void UpdateDrives(string? primaryDrive, string? secondaryDrive)
    {
        foreach (var rule in _rules)
        {
            rule.Label.Text = ThermalMetrics.IsThermal(rule.Metric)
                ? CaptureReportText.MetricName(rule.Metric, new ResourceSample())
                : rule.Metric switch
                {
                    CaptureMetric.Cpu => Strings.CPU, CaptureMetric.Memory => Strings.Memory,
                    CaptureMetric.PrimaryDisk => primaryDrive is null
                        ? Strings.Disk
                        : Strings.Format(Strings.DiskLabel, primaryDrive),
                    CaptureMetric.SecondaryDisk => secondaryDrive is null
                        ? Strings.SecondDrive
                        : Strings.Format(Strings.DiskLabel, secondaryDrive),
                    CaptureMetric.PrimaryDiskLatency or CaptureMetric.SecondaryDiskLatency => CaptureReportText
                        .MetricName(rule.Metric,
                            new ResourceSample
                                { DiskName = primaryDrive ?? "", SecondaryDiskName = secondaryDrive ?? "" }),
                    CaptureMetric.Network => Strings.Network, CaptureMetric.Gpu => Strings.GPU,
                    CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond or
                        CaptureMetric.AppNotResponding =>
                        CaptureReportText.MetricName(rule.Metric, new ResourceSample()),
                    _ => Strings.AutoCaptureAnyProcess
                };
            LabelFields(rule);
            if (rule.Metric is not (CaptureMetric.SecondaryDisk or CaptureMetric.SecondaryDiskLatency)) continue;
            // The values are kept, so choosing a second drive again restores the rule as it was.
            var available = secondaryDrive is not null;
            rule.Enabled.IsEnabled = rule.Threshold.IsEnabled = rule.Seconds.IsEnabled =
                rule.AlertOnly.IsEnabled = available;
        }

        UpdateAlertDrives(primaryDrive, secondaryDrive);
    }

    private static void LabelFields(Rule rule)
    {
        AutomationProperties.SetName(rule.Threshold, Strings.Format(Strings.AutoCaptureThresholdFor, rule.Label.Text));
        AutomationProperties.SetName(rule.Seconds, Strings.Format(Strings.AutoCaptureSecondsFor, rule.Label.Text));
        AutomationProperties.SetName(rule.AlertOnly, Strings.Format(Strings.AlertOnlyFor, rule.Label.Text));
    }

    /// <summary>The page's settings, or null with a message and the field to fix when a number is out of range.</summary>
    internal AutoCapturePreferences? Read(out string? error, out Control? invalid)
    {
        var builtInRules = new Queue<CaptureRuleSetting>();
        var notResponding = CaptureRuleSetting.NotResponding;
        foreach (var rule in _rules)
        {
            if (!TryReadCondition(rule.Setting, rule.Threshold, rule.Seconds, out var threshold, out var seconds,
                    out error, out invalid))
            {
                CaptureTabs.SelectedItem = BuiltInTab;
                return null;
            }

            var read = new CaptureRuleSetting(rule.Metric, rule.Enabled.IsChecked == true, threshold, seconds)
                { AlertOnly = rule.AlertOnly.IsChecked == true };
            if (rule.Metric == CaptureMetric.AppNotResponding) notResponding = read;
            else builtInRules.Enqueue(read);
        }

        if (!TryReadTargetRules(out error, out invalid)) return null;
        if (!TryReadAlerts(out var alerts, out error, out invalid)) return null;

        if (!int.TryParse(_cooldown.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var cooldown) ||
            cooldown is < 1 or > 1440)
        {
            CaptureTabs.SelectedItem = ReportTab;
            error = Strings.AutoCaptureInvalidCooldown;
            invalid = _cooldown;
            return null;
        }

        var folder = Folder;
        // A relative folder would follow the current directory, which differs when Windows starts WinMon at sign-in.
        // Anchor it beside the default reports folder instead, and show where it resolved.
        if (folder.Length > 0 && !Path.IsPathFullyQualified(folder))
            try
            {
                folder = Path.GetFullPath(folder, Path.GetDirectoryName(_defaultFolder) ?? AppContext.BaseDirectory);
                _folder.Text = folder;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                // Left as typed; the writability check on save rejects it.
            }

        return new AutoCapturePreferences
        {
            Enabled = IsOn,
            Rules = _orderedSettings.Select(rule => rule.IsTargeted ? rule : builtInRules.Dequeue()).ToArray(),
            NotResponding = notResponding,
            Alerts = alerts,
            CooldownMinutes = cooldown,
            Folder = string.Equals(folder, _defaultFolder, StringComparison.OrdinalIgnoreCase) ? null : folder,
            Notify = _notify.IsChecked == true,
            TraceDiskIo = DiskTraceCheckBox.IsChecked == true
        };
    }

    internal static bool TryReadCondition(CaptureRuleSetting setting, TextBox thresholdBox, TextBox durationBox,
        out double threshold, out int duration, out string? error, out Control? invalid)
    {
        var scale = setting.IsNetwork ? 8 : 1;
        var minimum = setting.IsNetwork ? 0.1 / scale : 1;
        var maximum = CaptureRuleSetting.MaximumThreshold(setting.Metric) / scale;
        duration = 0;
        if (!double.TryParse(thresholdBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out threshold) ||
            !double.IsFinite(threshold) || threshold < minimum || threshold > maximum)
        {
            error = Strings.Format(Strings.AutoCaptureInvalidThreshold, minimum, maximum);
            invalid = thresholdBox;
            return false;
        }

        if (!int.TryParse(durationBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out duration) ||
            duration is < 1 or > 300)
        {
            error = setting.IsProbe ? Strings.CaptureInvalidProbeCount : Strings.AutoCaptureInvalidSeconds;
            invalid = durationBox;
            return false;
        }

        threshold *= scale;
        error = null;
        invalid = null;
        return true;
    }

    internal void PrefillRule(CaptureRuleSetting draft)
    {
        if (draft.IsTargeted)
        {
            var rules = AutoCapturePreferences.WithRule(_orderedSettings, draft);
            _orderedSettings.Clear();
            _orderedSettings.AddRange(rules);
            RefreshTargetRows();
            CaptureTabs.SelectedItem = TargetsTab;
        }
        else
        {
            var row = _rules.First(rule => rule.Metric == draft.Metric);
            row.Enabled.IsChecked = true;
            SetThresholdText(row.Threshold, draft);
            row.Seconds.Text = draft.Seconds.ToString(CultureInfo.CurrentCulture);
            row.AlertOnly.IsChecked = draft.AlertOnly;
            CaptureTabs.SelectedItem = BuiltInTab;
        }
        Loaded += (_, _) => EnabledCheckBox.Focus();
    }

    private static TextBox ThresholdBox(CaptureRuleSetting rule)
    {
        var threshold = Number(rule.Threshold);
        SetThresholdText(threshold, rule);
        return threshold;
    }

    private static void SetThresholdText(TextBox threshold, CaptureRuleSetting rule)
    {
        threshold.Text = (rule.Threshold / (rule.IsNetwork ? 8 : 1)).ToString("G", CultureInfo.CurrentCulture);
    }

    internal static string ThresholdSuffix(CaptureRuleSetting rule)
    {
        return rule.Metric switch
        {
            _ when ThermalMetrics.IsTemperature(rule.Metric) => Strings.TemperatureCelsius,
            _ when ThermalMetrics.IsThermal(rule.Metric) || rule.Metric == CaptureMetric.AppNotResponding =>
                Strings.SettingsOn,
            _ when rule.IsMemory => Strings.CapturePrivateMemoryUnit,
            _ when rule.IsNetwork => Strings.MegabytesPerSecond,
            _ when rule.IsProcessCpu => Strings.AutoCapturePercentOfCore,
            CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk => Strings.AutoCapturePercentActive,
            CaptureMetric.PrimaryDiskLatency or CaptureMetric.SecondaryDiskLatency or CaptureMetric.NetworkProbeLatency => "ms",
            CaptureMetric.PagingReadsPerSecond => Strings.CaptureReadsPerSecond,
            _ => "%"
        };
    }

    /// <summary>Whether the reports folder can be created and written; checked on save for a chosen folder.</summary>
    internal static bool CanWrite(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return false;
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".winmon-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException)
        {
            return false;
        }
    }

    private void ChooseFolder()
    {
        var dialog = new OpenFolderDialog { Title = Strings.AutoCaptureFolder, InitialDirectory = Folder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _folder.Text = dialog.FolderName;
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Process.Start(new ProcessStartInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = false, Arguments = $"\"{Folder}\"" })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       Win32Exception or InvalidOperationException)
        {
            MessageDialog.ShowNotice(Window.GetWindow(this), ex.Message, Strings.AutoCaptureFolder);
        }
    }

    private static TextBox Number(double value)
    {
        var box = new TextBox
        {
            Text = value.ToString("0.##", CultureInfo.CurrentCulture), Width = 52, MinHeight = 24,
            TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(BackgroundProperty, "Raised");
        box.SetResourceReference(ForegroundProperty, "Text");
        return box;
    }

    private static TextBlock Header(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    private static TextBlock Text(string text)
    {
        var block = new TextBlock
            { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        return block;
    }

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    private static TextBlock Note(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = margin };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    private static Button ActionButton(string label, Action? click = null)
    {
        var button = new Button { Content = label, MinWidth = 70, Margin = new Thickness(0, 4, 6, 0) };
        button.SetResourceReference(BackgroundProperty, "Raised");
        button.SetResourceReference(ForegroundProperty, "Text");
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }
}
