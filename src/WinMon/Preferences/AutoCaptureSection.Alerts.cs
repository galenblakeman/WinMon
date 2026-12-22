using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Preferences;

/// <summary>The Alerts tab: free space on each drive, apps exiting and services stopping.</summary>
internal sealed partial class AutoCaptureSection
{
    private readonly TextBox _primaryFree = Number(0);
    private readonly TextBox _primaryFreeSeconds = Number(0);
    private readonly TextBox _secondaryFree = Number(0);
    private readonly TextBox _secondaryFreeSeconds = Number(0);
    private readonly TextBox _alertSeconds = Number(10);
    private readonly List<AlertSetting> _targetAlerts = [];

    private sealed record AlertRow(AlertSetting Alert, string Name, string Summary)
    {
        public bool Enabled { get; set; }
    }

    private void InitializeAlerts(AlertSetting[] alerts)
    {
        var normalized = AlertSetting.NormalizeAlerts(alerts);
        PrimaryFreeHost.Content = _primaryFree;
        PrimaryFreeSecondsHost.Content = _primaryFreeSeconds;
        SecondaryFreeHost.Content = _secondaryFree;
        SecondaryFreeSecondsHost.Content = _secondaryFreeSeconds;
        AlertSecondsHost.Content = _alertSeconds;
        AutomationProperties.SetLabeledBy(_alertSeconds, AlertSecondsLabel);
        ShowDrive(AlertCondition.PrimaryDiskSpace, PrimaryFreeCheckBox, _primaryFree, _primaryFreeSeconds);
        ShowDrive(AlertCondition.SecondaryDiskSpace, SecondaryFreeCheckBox, _secondaryFree, _secondaryFreeSeconds);
        AlertType.ItemsSource = new[] { Strings.AlertWhenApplicationExits, Strings.AlertWhenServiceStops };
        AlertType.SelectionChanged += (_, _) => UpdateAlertTargetLabel();
        AlertType.SelectedIndex = 0;
        _targetAlerts.AddRange(normalized.Where(alert => !alert.IsDiskSpace));
        RefreshAlertRows();
        return;

        void ShowDrive(AlertCondition condition, CheckBox enabled, TextBox free, TextBox seconds)
        {
            var alert = normalized.First(item => item.Condition == condition);
            enabled.IsChecked = alert.Enabled;
            free.Text = alert.FreeGiB.ToString("G", CultureInfo.CurrentCulture);
            seconds.Text = alert.Seconds.ToString(CultureInfo.CurrentCulture);
        }
    }

    private void UpdateAlertTargetLabel()
    {
        AlertTargetLabel.Text = AlertType.SelectedIndex == 1 ? Strings.CaptureServiceTarget : Strings.CaptureExecutablePath;
    }

    private void UpdateAlertDrives(string? primaryDrive, string? secondaryDrive)
    {
        Label(PrimaryFreeCheckBox, _primaryFree, _primaryFreeSeconds,
            primaryDrive is null ? Strings.Disk : Strings.Format(Strings.DiskLabel, primaryDrive));
        Label(SecondaryFreeCheckBox, _secondaryFree, _secondaryFreeSeconds,
            secondaryDrive is null ? Strings.SecondDrive : Strings.Format(Strings.DiskLabel, secondaryDrive));
        // The values are kept, so choosing a second drive again restores the alert as it was.
        SecondaryFreeCheckBox.IsEnabled = _secondaryFree.IsEnabled = _secondaryFreeSeconds.IsEnabled =
            secondaryDrive is not null;
        return;

        static void Label(CheckBox enabled, TextBox free, TextBox seconds, string drive)
        {
            var name = Strings.Format(Strings.AlertDiskSpace, drive);
            enabled.Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(enabled, name);
            AutomationProperties.SetName(free, Strings.Format(Strings.AutoCaptureThresholdFor, name));
            AutomationProperties.SetName(seconds, Strings.Format(Strings.AutoCaptureSecondsFor, name));
        }
    }

    private void RefreshAlertRows()
    {
        AlertList.ItemsSource = _targetAlerts.Select(alert => new AlertRow(alert, alert.Target,
            (alert.Condition == AlertCondition.ServiceStopped
                ? Strings.AlertWhenServiceStops
                : Strings.AlertWhenApplicationExits) + " · " + alert.Seconds.ToString(CultureInfo.CurrentCulture) + " " +
            Strings.AutoCaptureSecondsUnit) { Enabled = alert.Enabled }).ToArray();
        NoAlerts.Visibility = _targetAlerts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AlertEnabled_Changed(object sender, RoutedEventArgs e)
    {
        var checkbox = (CheckBox)sender;
        var enabled = checkbox.IsChecked == true;
        if (checkbox.DataContext is not AlertRow row || row.Enabled == enabled || !AlertList.Items.Contains(row)) return;
        row.Enabled = enabled;
        var index = AlertList.Items.IndexOf(row);
        _targetAlerts[index] = _targetAlerts[index] with { Enabled = enabled };
    }

    private void RemoveAlert_Click(object sender, RoutedEventArgs e)
    {
        _targetAlerts.RemoveAt(AlertList.Items.IndexOf(((Button)sender).DataContext));
        RefreshAlertRows();
        AddAlertButton.Focus();
    }

    private void AddAlert_Click(object sender, RoutedEventArgs e)
    {
        if (TryAddAlert(out var error, out var invalid)) AlertTarget.Focus();
        else
        {
            AlertError.Text = error;
            AlertError.Visibility = Visibility.Visible;
            UIElementAutomationPeer.FromElement(AlertError)?
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            invalid!.Focus();
        }
    }

    private bool TryAddAlert(out string? error, out Control? invalid)
    {
        var target = AlertTarget.Text.Trim();
        var condition = AlertType.SelectedIndex == 1 ? AlertCondition.ServiceStopped : AlertCondition.ApplicationExited;
        invalid = AlertTarget;
        error = target.Length == 0 ? Strings.AlertTargetRequired :
            _targetAlerts.Any(alert => alert.Condition == condition &&
                                       string.Equals(alert.Target, target, StringComparison.OrdinalIgnoreCase))
                ? Strings.AlertDuplicate :
            _targetAlerts.Count(alert => alert.Condition == condition) >= AlertSetting.MaxTargetsPerCondition
                ? Strings.Format(Strings.AlertLimit, AlertSetting.MaxTargetsPerCondition) : null;
        if (error is not null || !TryReadSeconds(_alertSeconds, out var seconds, out error, out invalid)) return false;
        _targetAlerts.Add(new AlertSetting(condition, true, seconds) { Target = target });
        AlertTarget.Clear();
        AlertError.Visibility = Visibility.Collapsed;
        RefreshAlertRows();
        return true;
    }

    private static bool TryReadSeconds(TextBox box, out int seconds, out string? error, out Control? invalid)
    {
        var valid = int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out seconds) &&
                    seconds is >= 1 and <= 300;
        error = valid ? null : Strings.AutoCaptureInvalidSeconds;
        invalid = valid ? null : box;
        return valid;
    }

    /// <summary>The tab's alerts, or false with the tab open at the field to fix.</summary>
    private bool TryReadAlerts(out AlertSetting[] alerts, out string? error, out Control? invalid)
    {
        alerts = [];
        if (!ReadDrive(AlertCondition.PrimaryDiskSpace, PrimaryFreeCheckBox, _primaryFree, _primaryFreeSeconds,
                out var primary, out error, out invalid) ||
            !ReadDrive(AlertCondition.SecondaryDiskSpace, SecondaryFreeCheckBox, _secondaryFree,
                _secondaryFreeSeconds, out var secondary, out error, out invalid) ||
            // A name typed but not added is added on save rather than dropped.
            (AlertTarget.Text.Trim().Length > 0 && !TryAddAlert(out error, out invalid)))
        {
            CaptureTabs.SelectedItem = AlertsTab;
            return false;
        }

        alerts = [primary!, secondary!, .. _targetAlerts];
        return true;

        static bool ReadDrive(AlertCondition condition, CheckBox enabled, TextBox freeBox, TextBox secondsBox,
            out AlertSetting? alert, out string? error, out Control? invalid)
        {
            alert = null;
            if (!double.TryParse(freeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var free) ||
                !double.IsFinite(free) || free is < 1 or > AlertSetting.MaximumFreeGiB)
            {
                error = Strings.Format(Strings.AutoCaptureInvalidThreshold, 1, AlertSetting.MaximumFreeGiB);
                invalid = freeBox;
                return false;
            }

            if (!TryReadSeconds(secondsBox, out var seconds, out error, out invalid)) return false;
            alert = new AlertSetting(condition, enabled.IsChecked == true, seconds) { FreeGiB = free };
            return true;
        }
    }
}
