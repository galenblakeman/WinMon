using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon;

public partial class MainWindow
{
    private void SetGaugeDetailsHeight(double height, bool settled)
    {
        var opening = FullGaugeDetails.DetailsHeight == 0 && height > 0;
        FullGaugeDetails.DetailsHeight = CompactGaugeDetails.DetailsHeight = height;
        if (CompactMode) SizeCompactWindow();
        else MinHeight = FullMinimumHeight + height;
        if (opening) RefreshPresentation();
        if (settled && CompactMode) EnsureVisible();
    }

    private void UpdateGaugeDetails(ResourceSample? resource, GpuThermalReading? gpuThermal)
    {
        var strip = CompactMode ? CompactGaugeDetails : FullGaugeDetails;
        if (strip.DetailsHeight == 0) return;

        var sensors = _preferences.TemperatureChartsEnabled;
        var gpuFan = sensors && resource?.GpuDeviceInstanceId is { } deviceId
            ? _preferences.GpuFanChannels.GetValueOrDefault(deviceId)
            : null;
        var boardFans = resource is not null && sensors &&
                        (_preferences.CpuFanChannel is not null || gpuFan is { Source: null })
            ? (_diagnosticMode ? resource.HardwareFans : _cpuTemperature?.Fans) ?? []
            : [];
        strip.Update(CpuGaugeDetails(resource, sensors, boardFans), MemoryGaugeDetails(resource),
            PrimaryDiskGaugeDetails(resource), SecondaryDiskGaugeDetails(resource), NetworkGaugeDetails(resource),
            GpuGaugeDetails(resource, gpuThermal, sensors, gpuFan, boardFans));
    }

    private GaugeDetailsStrip.Column CpuGaugeDetails(ResourceSample? resource, bool sensors,
        IReadOnlyList<HardwareFanReading> boardFans)
    {
        var watts = sensors ? CpuPackageWatts(resource) : null;
        return new(
            sensors
                ? CpuFanDetails(resource, boardFans)
                : new(Strings.GaugeDetailsProcesses, CompactCount(resource?.ProcessCount)),
            sensors
                ? new(Strings.DetailPower, watts is { } power ? F("{0:0} W", power) : Dash,
                    Strings.DetailCpuPackagePower)
                : new(Strings.Threads, CompactCount(resource?.ThreadCount)),
            new(Strings.GaugeDetailsKernel, Percent(resource?.CpuKernelPercent)));
    }

    private static GaugeDetailsStrip.Column MemoryGaugeDetails(ResourceSample? resource)
    {
        return new GaugeDetailsStrip.Column(
            new(Strings.GaugeDetailsCommit, Percent(resource is { CommittedBytes: { } committed, CommitLimitBytes: > 0 }
                ? 100d * committed / resource.CommitLimitBytes.Value
                : null), Strings.DetailCommittedLimit),
            new(Strings.DetailCached, Bytes(resource?.CachedBytes)),
            new(Strings.GaugeDetailsPaging, resource?.PagingReadsPerSecond is { } reads ? F("{0:0.0}/s", reads) : Dash,
                Strings.DetailPagingReads));
    }

    private GaugeDetailsStrip.Column PrimaryDiskGaugeDetails(ResourceSample? resource)
    {
        var primary = resource?.DiskName == _preferences.PrimaryDrive ? resource : null;
        return DiskGaugeDetails(primary?.DiskResponseSeconds, primary?.DiskQueueLength, primary?.DiskFreeBytes);
    }

    private GaugeDetailsStrip.Column? SecondaryDiskGaugeDetails(ResourceSample? resource)
    {
        if (_preferences.SecondaryDrive is not { } drive) return null;
        var observed = resource?.SecondaryDiskName == drive ? resource : null;
        return DiskGaugeDetails(observed?.SecondaryDiskResponseSeconds, observed?.SecondaryDiskQueueLength,
            observed?.SecondaryDiskFreeBytes);
    }

    private static GaugeDetailsStrip.Column NetworkGaugeDetails(ResourceSample? resource)
    {
        return new GaugeDetailsStrip.Column(
            new(Strings.GaugeDetailsSession, Bytes(resource?.ReceivedBytesSinceStart),
                Strings.GaugeDetailsReceivedSession),
            new(Strings.GaugeDetailsLink,
                resource?.LinkBitsPerSecond is > 0 and { } link ? RateText.LinkSpeed(link) : Dash,
                Strings.DetailLinkSpeed),
            new(Strings.DetailAdapter, ReadingOrDash(resource?.NetworkName)));
    }

    private GaugeDetailsStrip.Column GpuGaugeDetails(ResourceSample? resource, GpuThermalReading? gpuThermal,
        bool sensors, FanChannelPreference? gpuFan, IReadOnlyList<HardwareFanReading> boardFans)
    {
        GaugeDetailsStrip.Reading vram = new(Strings.GaugeDetailsVram,
            PairBytes(resource?.GpuMemoryUsedBytes, resource?.GpuMemoryTotalBytes), Strings.DetailDedicatedMemory);
        GaugeDetailsStrip.Reading shared = new(Strings.GaugeDetailsShared, Bytes(resource?.GpuSharedMemoryUsedBytes),
            Strings.DetailSharedMemory);
        return sensors
            ? new(GpuFanDetails(gpuThermal, gpuFan, boardFans), vram, shared)
            : new(vram, shared,
                new(Strings.GaugeDetailsEngine, ReadingOrDash(resource?.GpuEngine), Strings.DetailBusiestEngine));
    }

    private GaugeDetailsStrip.Reading CpuFanDetails(ResourceSample? resource,
        IReadOnlyList<HardwareFanReading> boardFans)
    {
        return _preferences.CpuFanChannel is { } choice
            ? SelectedFanDetails(choice, choice.FindRpm(boardFans, []))
            : new(Strings.GaugeDetailsFan, FanSpeed(resource?.HardwareFans.FirstOrDefault(fan => fan.IsCpu)?.Rpm),
                Strings.DetailCpuFans);
    }

    private GaugeDetailsStrip.Reading GpuFanDetails(GpuThermalReading? thermal, FanChannelPreference? choice,
        IReadOnlyList<HardwareFanReading> boardFans)
    {
        if (choice is null) return new(Strings.GaugeDetailsFan, FanSpeed(thermal?.FanRpm), Strings.DetailFanSpeed);
        var rpm = choice.Source is null
            ? choice.FindRpm(boardFans, [])
            : choice.FindRpm([], _diagnosticMode ? HardwareSensorsForFixture : _cpuTemperature?.HardwareSensors ?? []);
        return SelectedFanDetails(choice, rpm);
    }

    private static GaugeDetailsStrip.Reading SelectedFanDetails(FanChannelPreference choice, double? rpm)
    {
        var value = FanSpeed(rpm);
        var description = $"{choice.Name} — {(rpm.HasValue ? value : Strings.Unavailable)}";
        return new(Strings.GaugeDetailsFan, value, description, description);
    }

    private double? CpuPackageWatts(ResourceSample? resource)
    {
        return resource is null ? null :
            _diagnosticMode ? CpuPackageWattsForFixture :
            _preferences.CpuTemperatureMonitoringEnabled ? _cpuTemperature?.PackageWatts : null;
    }

    private static GaugeDetailsStrip.Column DiskGaugeDetails(double? response, double? queue, ulong? free)
    {
        return new GaugeDetailsStrip.Column(
            new(Strings.GaugeDetailsLatency, response is { } seconds ? F("{0:0.0} ms", seconds * 1000) : Dash,
                Strings.DetailAverageResponse),
            new(Strings.GaugeDetailsQueue, queue is { } length ? F("{0:0.##}", length) : Dash,
                Strings.DetailQueueLength),
            new(Strings.GaugeDetailsFree,
                free is >= 1_099_511_627_776 ? F("{0:0.0} TiB", free.Value / 1_099_511_627_776d) : Bytes(free),
                Strings.DetailFreeSpace));
    }

    private static string FanSpeed(double? rpm)
    {
        return rpm is { } speed ? Strings.Format(Strings.TemperatureFanRpmValue, speed) : Dash;
    }

    private static string ReadingOrDash(string? text)
    {
        return string.IsNullOrEmpty(text) ? Dash : text;
    }
}