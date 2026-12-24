using System.Diagnostics;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    internal readonly record struct GaugePeak(double? Value, MonitorSample? Sample);

    private (GaugePeak Cpu, GaugePeak Memory, GaugePeak Disk, GaugePeak SecondaryDisk,
        GaugePeak Network, GaugePeak Gpu) _gaugePeaks;

    private double _networkGaugeScale;

    private void UpdateMetricGauges(IReadOnlyList<MonitorSample> samples, MonitorSample? latest)
    {
        if (_samplingError == SamplingError.ReadingsUnavailable || latest is null)
        {
            _gaugePeaks = default;
            foreach (var metric in Metrics) ShowGaugeInActiveView(metric, null, default, 100, samples, latest);
            return;
        }

        var resource = latest.Resources;
        _gaugePeaks = GaugePeaks(samples, latest, _preferences.PrimaryDrive,
            _preferences.SecondaryDrive, _preferences.GaugePeakWindowSeconds);
        ShowGaugeInActiveView(CpuMetric, Valid(latest.TotalCpuPercent), _gaugePeaks.Cpu, 100, samples, latest);
        ShowGaugeInActiveView(MemoryMetric, Valid(resource.MemoryPercent), _gaugePeaks.Memory, 100,
            samples, latest);
        ShowGaugeInActiveView(DiskMetric, resource.DiskName == _preferences.PrimaryDrive
            ? Valid(resource.DiskActivePercent)
            : null, _gaugePeaks.Disk, 100, samples, latest);
        ShowGaugeInActiveView(SecondaryDiskMetric, _preferences.SecondaryDrive is { } drive &&
                                                   resource.SecondaryDiskName == drive
                ? Valid(resource.SecondaryDiskActivePercent)
                : null,
            _gaugePeaks.SecondaryDisk, 100, samples, latest);
        var networkScale = NetworkChartScale.Maximum(samples.Where(sample =>
            InGaugeWindow(sample, latest, _preferences.GaugePeakWindowSeconds) &&
            sample.Resources.NetworkId == resource.NetworkId));
        _networkGaugeScale = networkScale;
        ShowGaugeInActiveView(NetworkMetric, Valid(resource.ReceiveBytesPerSecond * 8),
            _gaugePeaks.Network, networkScale, samples, latest);
        ShowGaugeInActiveView(GpuMetric, Valid(resource.GpuPercent), _gaugePeaks.Gpu, 100, samples, latest);
    }

    private void ShowGaugeInActiveView(MetricReadout source, double? current, GaugePeak peak, double maximum,
        IReadOnlyList<MonitorSample> samples, MonitorSample? latest)
    {
        var showCorner = _preferences.GaugeStyle.HasPeakLabel();
        string? full = null, shortText = null;
        if (showCorner)
            if (peak.Value is { } value)
            {
                if (source == NetworkMetric)
                {
                    full = Strings.Format(Strings.GaugePeakValue, RateText.Format(value));
                    shortText = RateText.Short(value);
                }
                else
                {
                    var native = GaugePeakNativeValue(source, peak.Sample?.Resources);
                    full = native is null
                        ? Strings.Format(Strings.GaugePeak, Math.Clamp(value, 0, 100))
                        : Strings.Format(Strings.GaugePeakValue, native);
                    shortText = native ?? Strings.Format(Strings.GaugePeakShort, Math.Clamp(value, 0, 100));
                }
            }

        var target = CompactMode ? _compactMetrics[source] : source;
        var history = _preferences.GaugeStyle.IsHistory() && current is not null && latest is not null
            ? GaugeHistory(source, samples, latest, maximum)
            : null;
        target.ShowGauge(current, peak.Value, maximum, full, shortText, true, history,
            _preferences.GaugePeakWindowSeconds);
    }

    /// <summary>The metric's levels across the peak window, oldest first, with gaps kept as missing levels.</summary>
    private GaugePoint[] GaugeHistory(MetricReadout metric, IReadOnlyList<MonitorSample> samples,
        MonitorSample latest, double maximum)
    {
        var first = samples.Count;
        while (first > 0 && InGaugeWindow(samples[first - 1], latest, _preferences.GaugePeakWindowSeconds)) first--;
        var now = latest.MonotonicTimestamp > 0
            ? latest.MonotonicTimestamp / (double)Stopwatch.Frequency
            : latest.Timestamp.ToUnixTimeMilliseconds() / 1000d;
        var points = new GaugePoint[samples.Count - first];
        for (var i = 0; i < points.Length; i++)
        {
            var sample = samples[first + i];
            var level = GaugeReading(metric, sample, latest) / maximum;
            points[i] = new GaugePoint(now - ProcessRanking.SecondsBetween(sample, latest),
                level is { } value ? Math.Min(value, 1) : null);
        }

        return points;
    }

    private double? GaugeReading(MetricReadout metric, MonitorSample sample, MonitorSample latest)
    {
        if (sample.IsGap) return null;
        var resource = sample.Resources;
        return Valid(metric == CpuMetric ? sample.TotalCpuPercent
            : metric == MemoryMetric ? resource.MemoryPercent
            : metric == DiskMetric
                ? resource.DiskName == _preferences.PrimaryDrive ? resource.DiskActivePercent : null
            : metric == SecondaryDiskMetric
                ? resource.SecondaryDiskName == _preferences.SecondaryDrive ? resource.SecondaryDiskActivePercent : null
            : metric == NetworkMetric
                ? resource.NetworkId == latest.Resources.NetworkId ? resource.ReceiveBytesPerSecond * 8 : null
            : resource.GpuId == latest.Resources.GpuId ? resource.GpuPercent : null);
    }

    private string? GaugePeakNativeValue(MetricReadout metric, ResourceSample? resource)
    {
        if (resource is null) return null;
        if (metric == MemoryMetric && resource.UsedMemoryBytes is { } memory)
            return TableMetricText.Memory(memory);
        var rate = metric == DiskMetric ? resource.DiskBytesPerSecond
            : metric == SecondaryDiskMetric ? resource.SecondaryDiskBytesPerSecond : null;
        return Valid(rate) is { } bytes ? TableMetricText.IoRate(bytes) : null;
    }

    private GaugePeak PeakFor(MetricReadout metric)
    {
        return metric == CpuMetric ? _gaugePeaks.Cpu
            : metric == MemoryMetric ? _gaugePeaks.Memory
            : metric == DiskMetric ? _gaugePeaks.Disk
            : metric == SecondaryDiskMetric ? _gaugePeaks.SecondaryDisk
            : metric == NetworkMetric ? _gaugePeaks.Network : _gaugePeaks.Gpu;
    }

    private string GaugePeakTooltip(MetricReadout metric, MonitorSample? latest)
    {
        var heading = Strings.Format(
            metric == CpuMetric ? Strings.GaugeCpuUsagePeakOverWindow : Strings.GaugePeakOverWindow,
            _preferences.GaugePeakWindowSeconds / 60);
        var peak = PeakFor(metric);
        var current = CompactMode ? _compactMetrics[metric] : metric;
        if (latest is null || peak.Sample is not { } sample || peak.Value is not { } value ||
            current.Gauge.Level is null)
            return heading + "\n" + Strings.MissingReading;
        var measurement = metric == NetworkMetric
            ? Strings.GaugePeakDownload + ": " + RateText.Format(value)
            : metric.Label + ": " + TableMetricText.Percent(value);
        if (metric == NetworkMetric)
            measurement += "\n" + Strings.Format(Strings.NetworkScale0, RateText.Format(_networkGaugeScale));
        if (GaugePeakNativeValue(metric, sample.Resources) is { } native)
        {
            var name = metric == MemoryMetric ? Strings.GaugePeakRamUsed : Strings.GaugePeakDiskThroughput;
            measurement += "\n" + Strings.Format(Strings.GaugePeakNativeAtPeak, name, native);
        }

        var age = Math.Max(0, (int)ProcessRanking.SecondsBetween(sample, latest));
        return heading + "\n" + measurement + "\n" +
               Strings.Format(Strings.GaugePeakAtTime, sample.Timestamp.ToLocalTime(), age);
    }

    /// <summary>Draw every readout's gauge in the chosen style.</summary>
    internal void ApplyGaugeStyle()
    {
        foreach (var metric in Metrics)
        {
            metric.GaugeStyle = _preferences.GaugeStyle;
            _compactMetrics[metric].GaugeStyle = _preferences.GaugeStyle;
        }
    }

    internal static (GaugePeak Cpu, GaugePeak Memory, GaugePeak Disk, GaugePeak SecondaryDisk,
        GaugePeak Network, GaugePeak Gpu) GaugePeaks(IReadOnlyList<MonitorSample> samples, MonitorSample latest,
            string primaryDrive, string? secondaryDrive, int windowSeconds = 120)
    {
        GaugePeak cpu = default,
            memory = default,
            disk = default,
            secondary = default,
            network = default,
            gpu = default;
        for (var i = samples.Count - 1; i >= 0; i--)
        {
            var sample = samples[i];
            if (!InGaugeWindow(sample, latest, windowSeconds)) break;
            if (sample.IsGap) continue;
            var resource = sample.Resources;
            KeepPeak(ref cpu, sample.TotalCpuPercent, sample);
            KeepPeak(ref memory, resource.MemoryPercent, sample);
            if (resource.DiskName == primaryDrive) KeepPeak(ref disk, resource.DiskActivePercent, sample);
            if (secondaryDrive is { } drive && resource.SecondaryDiskName == drive)
                KeepPeak(ref secondary, resource.SecondaryDiskActivePercent, sample);
            if (resource.NetworkId == latest.Resources.NetworkId)
                KeepPeak(ref network, resource.ReceiveBytesPerSecond * 8, sample);
            if (resource.GpuId == latest.Resources.GpuId) KeepPeak(ref gpu, resource.GpuPercent, sample);
        }

        return (cpu, memory, disk, secondary, network, gpu);
    }

    private static void KeepPeak(ref GaugePeak peak, double? value, MonitorSample sample)
    {
        // Walking newest first keeps the most recent occurrence when peaks tie.
        if (Valid(value) is { } valid && (peak.Value is null || valid > peak.Value))
            peak = new GaugePeak(valid, sample);
    }

    private static double? Valid(double? value)
    {
        return value is >= 0 && double.IsFinite(value.Value) ? value : null;
    }

    private static bool InGaugeWindow(MonitorSample sample, MonitorSample latest, int seconds)
    {
        return ProcessRanking.SecondsBetween(sample, latest) is var age && age >= 0 && age <= seconds;
    }
}