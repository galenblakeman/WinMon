using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace WinMon.Preferences;

/// <summary>The shared layout for each optional monitoring service.</summary>
public sealed partial class ServicesSettings : UserControl
{
    internal ServicesSettings(bool supported, string description,
        CheckBox enabled, TextBlock status, Button repair, Button remove, CheckBox? scope = null)
    {
        InitializeComponent();
        Description.Text = description;
        Description.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        EnabledPresenter.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        EnabledPresenter.Content = enabled;
        ScopePresenter.Visibility = supported && scope is not null ? Visibility.Visible : Visibility.Collapsed;
        ScopePresenter.Content = scope;
        StatusPresenter.Content = status;
        RepairPresenter.Content = repair;
        RemovePresenter.Content = remove;
        Compact(repair, Strings.ServicesRepair);
        Compact(remove, Strings.ServicesRemove);
    }

    private static void Compact(Button button, string label)
    {
        // Visible labels are short; accessible names and tooltips retain the service's identity.
        var description = button.Content?.ToString() ?? label;
        AutomationProperties.SetName(button, description);
        button.ToolTip = description;
        button.Content = label;
        button.MinWidth = 88;
        button.Margin = new Thickness(0, 2, 8, 0);
    }
}
