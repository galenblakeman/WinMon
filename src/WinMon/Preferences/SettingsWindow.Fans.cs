using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Preferences;

public sealed partial class SettingsWindow
{
    private sealed record FanChoice(FanChannelPreference? Channel, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    private readonly FanSelectionSettings _fanSettings = new();
    private readonly Dictionary<string, FanChannelPreference> _gpuFanDraft;
    private FanChannelPreference? _cpuFanDraft;
    private WindowsGpuDevice[] _fanGpuDevices = [];
    private ResourceSample? _fanGpuAtOpen;

    private Func<(IReadOnlyList<HardwareFanReading> Fans, IReadOnlyList<HardwareSensorReading> Sensors)>?
        _readFanChannels;

    private string? _fanGpuTarget;
    private bool _refreshingFanChoices;

    internal ComboBox CpuFanSelector => _fanSettings.Cpu;
    internal ComboBox GpuFanSelector => _fanSettings.Gpu;

    internal void ConfigureFanSelection(ResourceSample? gpuAtOpen,
        Func<(IReadOnlyList<HardwareFanReading>, IReadOnlyList<HardwareSensorReading>)> readChannels)
    {
        _fanGpuAtOpen = gpuAtOpen;
        _readFanChannels = readChannels;
        RefreshFanChoices();
    }

    private FanSelectionSettings CreateFanSelection()
    {
        CpuFanSelector.SelectionChanged += (_, _) =>
        {
            if (!_refreshingFanChoices && CpuFanSelector.SelectedItem is FanChoice choice)
            {
                _cpuFanDraft = choice.Channel;
                CpuFanSelector.ToolTip = choice.Label;
            }
        };
        GpuFanSelector.SelectionChanged += (_, _) =>
        {
            if (_refreshingFanChoices || _fanGpuTarget is not { } target ||
                GpuFanSelector.SelectedItem is not FanChoice choice) return;
            if (choice.Channel is { } channel) _gpuFanDraft[target] = channel;
            else _gpuFanDraft.Remove(target);
            GpuFanSelector.ToolTip = choice.Label;
        };
        CpuFanSelector.DropDownClosed += (_, _) => RefreshFanChoices();
        GpuFanSelector.DropDownClosed += (_, _) => RefreshFanChoices();
        return _fanSettings;
    }

    private void RefreshFanChoices()
    {
        if (!SensorSetupBroker.Supported || CpuFanSelector.IsDropDownOpen || GpuFanSelector.IsDropDownOpen) return;
        UpdateFanTarget();
        var (fans, sensors) = _readFanChannels?.Invoke() ?? ([], []);
        var boardChoices = BuildFanChoices(fans.OrderByDescending(fan => fan.IsCpu)
            .Where(fan => fan.SensorId is not null)
            .Select(fan => new FanChannelPreference(null, fan.SensorId!, fan.Name)), Strings.Motherboard);
        var gpuChoices = FindGpuFanChoices(sensors);
        ApplyFanChoices(boardChoices, gpuChoices);
    }

    private void UpdateFanTarget()
    {
        var gpuChoice = GpuSelector.SelectedItem as GpuChoice;
        var activeDevice = _fanGpuAtOpen?.GpuId is { Length: > 0 } adapter
            ? WindowsGpuDevices.FindByAdapter(_fanGpuDevices, adapter)
            : null;
        _fanGpuTarget = gpuChoice?.Id ?? activeDevice?.Id ?? _fanGpuAtOpen?.GpuDeviceInstanceId;
        var gpuName = gpuChoice?.Id is not null ? gpuChoice.Label : activeDevice?.Name ?? _fanGpuAtOpen?.GpuName;
        _fanSettings.GpuLabel.Text = string.IsNullOrEmpty(gpuName)
            ? Strings.ExpandedGpuFan
            : $"{Strings.ExpandedGpuFan} — {gpuName}";
        _fanSettings.GpuLabel.ToolTip = _fanSettings.GpuLabel.Text;
    }

    private IEnumerable<FanChoice> FindGpuFanChoices(IReadOnlyList<HardwareSensorReading> sensors)
    {
        return sensors.Where(sensor => sensor.Kind == HardwareSensorKind.GpuFan && sensor.SensorId is not null)
            .GroupBy(sensor => sensor.Target!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => DeviceLabel(group.Key), StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(group => BuildFanChoices(group.Select(sensor =>
                new FanChannelPreference(group.Key, sensor.SensorId!, sensor.Name!)), DeviceLabel(group.Key)));
    }

    private void ApplyFanChoices(FanChoice[] boardChoices, IEnumerable<FanChoice> gpuChoices)
    {
        _refreshingFanChoices = true;
        try
        {
            SetFanChoices(CpuFanSelector, _fanSettings.CpuStatus, boardChoices, _cpuFanDraft);
            var selected = _fanGpuTarget is { } target ? _gpuFanDraft.GetValueOrDefault(target) : null;
            SetFanChoices(GpuFanSelector, _fanSettings.GpuStatus,
                _fanGpuTarget is null ? [] : boardChoices.Concat(gpuChoices).ToArray(), selected,
                _fanGpuTarget is null ? Strings.Format(Strings.ExpandedFanNoGpu, Strings.SettingsDevices) : null);
            GpuFanSelector.IsEnabled = _fanGpuTarget is not null;
        }
        finally
        {
            _refreshingFanChoices = false;
        }
    }

    private string DeviceLabel(string deviceId)
    {
        return (GpuSelector.ItemsSource as IEnumerable<GpuChoice>)?
            .FirstOrDefault(choice =>
                choice.Available && string.Equals(choice.Id, deviceId, StringComparison.OrdinalIgnoreCase))?
            .Label ?? deviceId;
    }

    private static FanChoice[] BuildFanChoices(IEnumerable<FanChannelPreference> channels, string source)
    {
        var unique = channels.GroupBy(channel => channel.SensorId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
        return unique.Select(channel => new FanChoice(channel,
            unique.Count(other => string.Equals(other.Name, channel.Name, StringComparison.CurrentCultureIgnoreCase)) ==
            1
                ? $"{source} — {channel.Name}"
                : $"{source} — {channel.Name} ({channel.SensorId})")).ToArray();
    }

    private static void SetFanChoices(ComboBox selector, TextBlock status, FanChoice[] detected,
        FanChannelPreference? selected, string? unavailableReason = null)
    {
        var choices = new List<FanChoice> { new(null, Strings.NetworkAutomatic) };
        choices.AddRange(detected);
        var current = selected is null
            ? choices[0]
            : choices.FirstOrDefault(choice =>
                choice.Channel?.Matches(selected.Source, selected.SensorId) == true);
        if (current is null)
        {
            current = new FanChoice(selected, $"{selected!.Name} — {Strings.Unavailable}");
            choices.Add(current);
        }

        selector.ItemsSource = choices;
        selector.SelectedItem = current;
        selector.ToolTip = current.Label;
        status.Text = unavailableReason ?? (detected.Length == 0 ? Strings.ExpandedFanNoChannels : "");
        status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(selector, status.Text);
    }
}