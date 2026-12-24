using System.Globalization;
using System.Text;

namespace MonCore.Monitoring;

public enum CsvExportKind
{
    ResourceHistory,
    ProcessSamples,
    UsageTotals,
    Services,
    Connections,
    NetworkTraffic
}

/// <summary>Write retained observations and session usage in stable, invariant, raw-unit CSV columns.</summary>
public static class CsvExport
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static IReadOnlyList<MonitorSample> SelectSamples(IReadOnlyList<MonitorSample> samples, int? rangeSeconds)
    {
        if (rangeSeconds is null || samples.Count == 0) return samples;
        var start = ProcessRanking.Moment(samples[^1]) - rangeSeconds.Value;
        return [.. samples.Where(sample => ProcessRanking.Moment(sample) >= start)];
    }

    /// <summary>Write to a sibling temporary file and replace the chosen file only after a complete export.</summary>
    public static void Write(string path, CsvExportKind kind, IReadOnlyList<MonitorSample> samples,
        IReadOnlyList<AppUsage> apps, DateTimeOffset usageSince, long machineBusyTicks, long notAttributedTicks,
        IReadOnlyList<ServiceFrame>? services = null, IReadOnlyList<ConnectionCapture>? connections = null,
        UsagePeriod? usagePeriod = null)
    {
        AtomicFile.Write(path, file =>
        {
            using var writer = new StreamWriter(file, new UTF8Encoding(true), 1 << 16, leaveOpen: true);
            WriteRows(writer, kind, samples, apps, usageSince, machineBusyTicks, notAttributedTicks,
                services, connections, usagePeriod);
        });
    }

    /// <summary>Write one row for each retained minute and resource. Minutes without readings have no row.</summary>
    public static void WriteTrends(string path, IReadOnlyList<ResourceTrendBucket> buckets, bool includeSensors)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        AtomicFile.Write(path, file =>
        {
            using var writer = new StreamWriter(file, new UTF8Encoding(true), 1 << 16, leaveOpen: true);
            Row(writer, "minute_utc", "resource", "average", "minimum", "maximum", "peak_utc", "observed_seconds",
                "device", "break");
            foreach (var bucket in buckets)
            foreach (var (metric, value) in bucket.Values.OrderBy(pair => pair.Key))
                if (includeSensors || !ResourceTrendArchive.IsSensor(metric))
                    WriteTrend(writer, bucket.StartUtc, metric, value);
        });
    }

    private static void WriteTrend(TextWriter writer, DateTimeOffset minute, ResourceTrendMetric metric,
        ResourceTrendValue value)
    {
        // A minute that mixes devices or clocks has no meaningful reading, so only its reason is written.
        var known = value.Average is not null;
        // Temperatures and limits keep only their extremes; the archive has no true average for them.
        var average = ResourceTrendArchive.IsThermal(metric) ? null : value.Average;
        Row(writer, Utc(minute), TrendName(metric), Number(average), known ? Number(value.Minimum) : null,
            known ? Number(value.Maximum) : null,
            known && value.PeakUtcTicks is { } peak ? Utc(new DateTimeOffset(peak, TimeSpan.Zero)) : null,
            Number((double?)value.ObservedSeconds), Safe(value.DeviceLabel),
            value.Break switch
            {
                ResourceTrendBreak.ResourceChanged => "device_changed",
                ResourceTrendBreak.ClockChanged => "clock_changed",
                ResourceTrendBreak.CollectionRestart => "collection_restarted",
                _ => null
            });
    }

    private static string TrendName(ResourceTrendMetric metric)
    {
        return metric switch
        {
            ResourceTrendMetric.Cpu => "cpu_percent",
            ResourceTrendMetric.MemoryBytes => "memory_used_bytes",
            ResourceTrendMetric.MemoryPercent => "memory_used_percent",
            ResourceTrendMetric.PrimaryDiskActive => "disk_active_percent",
            ResourceTrendMetric.PrimaryDiskRead => "disk_read_bytes_per_second",
            ResourceTrendMetric.PrimaryDiskWrite => "disk_write_bytes_per_second",
            ResourceTrendMetric.SecondaryDiskActive => "secondary_disk_active_percent",
            ResourceTrendMetric.SecondaryDiskRead => "secondary_disk_read_bytes_per_second",
            ResourceTrendMetric.SecondaryDiskWrite => "secondary_disk_write_bytes_per_second",
            ResourceTrendMetric.Receive => "network_receive_bytes_per_second",
            ResourceTrendMetric.Send => "network_send_bytes_per_second",
            ResourceTrendMetric.Gpu => "gpu_percent",
            ResourceTrendMetric.CpuTemperature => "cpu_temperature_celsius",
            ResourceTrendMetric.GpuTemperature => "gpu_temperature_celsius",
            ResourceTrendMetric.PrimaryDiskTemperature => "disk_temperature_celsius",
            ResourceTrendMetric.SecondaryDiskTemperature => "secondary_disk_temperature_celsius",
            ResourceTrendMetric.CpuPerformanceLimited => "cpu_performance_limited",
            ResourceTrendMetric.GpuThermalLimited => "gpu_thermal_limited",
            ResourceTrendMetric.PrimaryDiskLatency => "disk_latency_milliseconds",
            ResourceTrendMetric.SecondaryDiskLatency => "secondary_disk_latency_milliseconds",
            ResourceTrendMetric.CommitUtilizationPercent => "commit_utilization_percent",
            ResourceTrendMetric.PagingReadsPerSecond => "paging_reads_per_second",
            ResourceTrendMetric.CpuFanRpm => "cpu_fan_rpm",
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
    }

    private static void WriteRows(TextWriter writer, CsvExportKind kind, IReadOnlyList<MonitorSample> samples,
        IReadOnlyList<AppUsage> apps, DateTimeOffset usageSince, long machineBusyTicks, long notAttributedTicks,
        IReadOnlyList<ServiceFrame>? services, IReadOnlyList<ConnectionCapture>? connections, UsagePeriod? period)
    {
        switch (kind)
        {
            case CsvExportKind.ResourceHistory: WriteResources(writer, samples); break;
            case CsvExportKind.ProcessSamples: WriteProcesses(writer, samples); break;
            case CsvExportKind.UsageTotals:
                WriteSelectedUsage(writer, apps, usageSince, machineBusyTicks, notAttributedTicks, period); break;
            case CsvExportKind.Services: WriteServices(writer, services ?? []); break;
            case CsvExportKind.Connections: WriteConnections(writer, connections ?? []); break;
            case CsvExportKind.NetworkTraffic: WriteNetworkTraffic(writer, connections ?? []); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static void WriteSelectedUsage(TextWriter writer, IReadOnlyList<AppUsage> apps, DateTimeOffset since,
        long machineBusyTicks, long notAttributedTicks, UsagePeriod? period)
    {
        WriteUsage(writer, period?.Apps ?? apps, period?.Since ?? since, period?.MachineBusyTicks ?? machineBusyTicks,
            period?.NotAttributedTicks ?? notAttributedTicks, period);
    }

    private static void WriteResources(TextWriter writer, IReadOnlyList<MonitorSample> samples)
    {
        Row(writer, "timestamp_utc", "is_gap", "interval_seconds", "cpu_percent", "cpu_kernel_percent",
            "cpu_clock_mhz", "memory_used_bytes", "memory_total_bytes", "gpu_percent", "gpu_engine",
            "gpu_dedicated_used_bytes", "gpu_shared_used_bytes", "disk_name", "disk_active_percent",
            "paging_reads_per_second", "standby_bytes", "modified_bytes", "free_bytes", "compression_store_bytes",
            "disk_read_bytes_per_second", "disk_write_bytes_per_second", "secondary_disk_name",
            "secondary_disk_active_percent", "secondary_disk_read_bytes_per_second",
            "secondary_disk_write_bytes_per_second", "network_name", "network_receive_bytes_per_second",
            "network_send_bytes_per_second");
        foreach (var sample in samples)
        {
            var r = sample.Resources;
            Row(writer, Utc(sample.Timestamp), Bool(sample.IsGap), Number(sample.IntervalSeconds),
                Number(sample.TotalCpuPercent), Number(r.CpuKernelPercent), Number(r.CpuClockMhz),
                Number(r.UsedMemoryBytes), Number(r.TotalMemoryBytes), Number(r.GpuPercent), Safe(r.GpuEngine),
                Number(r.GpuMemoryUsedBytes), Number(r.GpuSharedMemoryUsedBytes), Safe(r.DiskName),
                Number(r.DiskActivePercent), Number(r.PagingReadsPerSecond), Number(r.StandbyBytes),
                Number(r.ModifiedBytes), Number(r.FreeBytes), Number(r.CompressionStoreBytes),
                Number(r.DiskReadBytesPerSecond), Number(r.DiskWriteBytesPerSecond),
                Safe(r.SecondaryDiskName), Number(r.SecondaryDiskActivePercent),
                Number(r.SecondaryDiskReadBytesPerSecond),
                Number(r.SecondaryDiskWriteBytesPerSecond), Safe(r.NetworkName), Number(r.ReceiveBytesPerSecond),
                Number(r.SendBytesPerSecond));
        }
    }

    private static void WriteProcesses(TextWriter writer, IReadOnlyList<MonitorSample> samples)
    {
        var portable = samples.Any(sample => sample.IndependentProcessReadings || sample.Processes.Any(process =>
            process.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime || process.StartedAtUtc is not null));
        string[] columns =
        [
            "timestamp_utc", "pid", "creation_ticks", "parent_pid", "name", "app_name",
            "image_path", "publisher", "cpu_percent", "gpu_percent", "working_set_bytes", "private_bytes",
            "io_bytes_per_second", "threads", "handles", "has_app_window", "sample_compacted_processes"
        ];
        // New columns go last so that existing column positions do not move.
        Row(writer, [.. columns, .. portable ? ["lifetime_domain", "started_at_utc"] : Array.Empty<string>(), "gpu_memory_bytes"]);
        foreach (var sample in samples)
        foreach (var process in sample.Processes)
        {
            string?[] row =
            [
                Utc(sample.Timestamp), Number(process.ProcessId), Number(process.CreationTicks),
                Number(process.ParentProcessId), Safe(process.Name), Safe(process.AppName), Safe(process.ImagePath),
                Safe(process.Publisher), Number(process.ObservedCpuPercent), Number(process.GpuPercent),
                Number(process.WorkingSetBytes), Number(process.PrivateBytes), Number(process.IoBytesPerSecond),
                Number(process.ThreadCount), Number(process.HandleCount), Bool(process.HasAppWindow),
                Number(sample.CompactedProcesses)
            ];
            var memory = Number(process.GpuMemoryBytes);
            Row(writer, portable
                ?
                [
                    .. row, Safe(process.LifetimeDomain.ToString()),
                    process.StartedAtUtc is { } start ? Utc(start) : "", memory
                ]
                : [.. row, memory]);
        }
    }

    private static void WriteUsage(TextWriter writer, IReadOnlyList<AppUsage> apps, DateTimeOffset since,
        long machineBusyTicks, long notAttributedTicks, UsagePeriod? period)
    {
        string[] columns =
        [
            "since_utc", "key", "name", "app_name", "image_path", "publisher", "cpu_seconds",
            "share_percent", "io_bytes", "gpu_seconds", "process_lifetimes", "running_processes", "is_app",
            "last_active_utc", "is_not_attributed"
        ];
        if (period?.Archived == true) columns[10] = "daily_lifetime_observations";
        Row(writer, period is null ? columns : [.. columns, "until_utc", "coverage_complete"]);
        foreach (var app in apps.OrderByDescending(app => app.CpuTicks))
            WriteUsageApp(writer, app, since, machineBusyTicks, period);
        UsageRow(writer, period, Utc(since), "not_attributed", null, null, null, null,
            period?.ActivityOnly == true ? null : Number(notAttributedTicks / (double)TimeSpan.TicksPerSecond),
            Share(notAttributedTicks, machineBusyTicks), null, null, null, null, null, null, "true");
    }

    private static void WriteUsageApp(TextWriter writer, AppUsage app, DateTimeOffset since, long machineBusyTicks,
        UsagePeriod? period)
    {
        var other = app.Key == UsageLedger.OtherAppsKey;
        UsageRow(writer, period, Utc(since), other ? "other_apps" : Safe(app.Key),
            other ? "Other apps" : Safe(app.Name),
            Safe(app.AppName), Safe(app.ImagePath), Safe(app.Publisher),
            Number(app.CpuTicks / (double)TimeSpan.TicksPerSecond), Share(app.CpuTicks, machineBusyTicks),
            Number(app.IoBytes), Number(app.GpuSeconds), period?.ActivityOnly == true ? null : Number(app.Lifetimes),
            period?.Archived == true ? null : Number(app.Running),
            Bool(app.IsApp), app.LastActive is { } active ? Utc(active.Timestamp) : null, "false");
    }

    private static void UsageRow(TextWriter writer, UsagePeriod? period, params string?[] values)
    {
        Row(writer, period is null ? values : [.. values, Utc(period.Latest), Bool(period.Complete)]);
    }

    private static void WriteServices(TextWriter writer, IReadOnlyList<ServiceFrame> frames)
    {
        Row(writer, "timestamp_utc", "available", "service_name", "display_name", "state", "pid",
            "controls_accepted", "shared_host", "host_creation_ticks", "host_name", "host_image_path",
            "host_cpu_percent", "host_private_bytes", "host_io_bytes_per_second");
        foreach (var frame in frames) WriteServiceFrame(writer, frame);
    }

    private static void WriteServiceFrame(TextWriter writer, ServiceFrame frame)
    {
        if (!frame.Available || frame.Groups.Count == 0)
        {
            Row(writer, Utc(frame.Sample.Timestamp), Bool(frame.Available), null, null, null, null,
                null, null, null, null, null, null, null, null);
            return;
        }

        foreach (var group in frame.Groups)
        foreach (var service in group.Services)
            WriteServiceRow(writer, frame, group, service);
    }

    private static void WriteServiceRow(TextWriter writer, ServiceFrame frame, ServiceGroup group,
        ServiceObservation service)
    {
        var host = group.Host;
        var (name, path) = OwnerText(host);
        Row(writer, Utc(frame.Sample.Timestamp), "true", Safe(service.Name), Safe(service.DisplayName),
            Number((long)service.State), Number(service.ProcessId), Number((long)service.ControlsAccepted),
            Bool(group.Shared), Number(host?.CreationTicks), name, path, Number(host?.ObservedCpuPercent),
            Number(host?.PrivateBytes), Number(host?.IoBytesPerSecond));
    }

    private static void WriteConnections(TextWriter writer, IReadOnlyList<ConnectionCapture> captures)
    {
        var portable = captures.Any(capture => capture.Connections?.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime && capture.Connections is not null ||
            capture.Connections is { Available: true, Connections.Count: > 0 } && capture.Owners.Any(owner => owner.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime));
        string[] columns = ["timestamp_utc", "ipv4_available", "ipv6_available", "pid", "creation_ticks",
            "name", "image_path", "protocol", "local_address", "local_port", "remote_address", "remote_port", "tcp_state"];
        Row(writer, portable ? [.. columns, "lifetime_domain", "observation_incomplete", "unavailable_processes", "unavailable_sockets", "limit_reached"] : columns);
        foreach (var (sample, frame, owners, _) in captures)
        {
            void Write(string?[] fields, ProcessLifetimeDomain? domain)
            {
                Row(writer, portable ? [.. fields, domain?.ToString(), Bool(frame?.Incomplete ?? true),
                    Number(frame?.UnavailableProcesses), Number(frame?.UnavailableSockets), Bool(frame?.LimitReached ?? false)] : fields);
            }
            if (frame is null || !frame.Available || frame.Connections.Count == 0)
            {
                Write([Utc(sample.Timestamp), Bool(frame?.Ipv4.Available ?? false), Bool(frame?.Ipv6.Available ?? false),
                    null, null, null, null, null, null, null, null, null, null], frame?.LifetimeDomain);
                continue;
            }
            var byIdentity = owners.ToDictionary(owner => owner.Identity);
            foreach (var connection in frame.Connections)
            {
                var owner = connection.Identity is { } identity ? byIdentity.GetValueOrDefault(identity) : null;
                Write([Utc(sample.Timestamp), Bool(frame.Ipv4.Available), Bool(frame.Ipv6.Available),
                    Number(connection.ProcessId), Number(connection.ProcessCreationTicks), Safe(owner?.Name ?? ""), Safe(owner?.ImagePath ?? ""),
                    connection.Protocol.ToString(), Safe(connection.LocalEndpoint.Address.ToString()), Number(connection.LocalEndpoint.Port),
                    Safe(connection.RemoteEndpoint?.Address.ToString() ?? ""), Number(connection.RemoteEndpoint?.Port), connection.State?.ToString()], connection.LifetimeDomain);
            }
        }
    }
    private static void WriteNetworkTraffic(TextWriter writer, IReadOnlyList<ConnectionCapture> captures)
    {
        Row(writer, "timestamp_utc", "quality_flags", "pid", "creation_ticks", "name", "image_path",
            "received_bytes", "sent_bytes", "receive_bytes_per_second", "send_bytes_per_second");
        foreach (var capture in captures) WriteNetworkCapture(writer, capture);
    }

    private static void WriteNetworkCapture(TextWriter writer, ConnectionCapture capture)
    {
        var network = capture.Network;
        var quality = Number((long)(network?.Quality ?? ProcessNetworkQuality.Unavailable));
        if (network is null || network.Processes.Count == 0)
        {
            Row(writer, Utc(capture.Sample.Timestamp), quality, null, null, null, null, null, null, null, null);
            return;
        }

        var owners = capture.Owners.Concat(network.Owners).DistinctBy(owner => owner.Identity)
            .ToDictionary(owner => owner.Identity);
        var unavailable = network.Quality.HasFlag(ProcessNetworkQuality.Unavailable);
        foreach (var reading in network.Processes)
        {
            var owner = owners.GetValueOrDefault(reading.Identity);
            WriteNetworkRow(writer, capture.Sample.Timestamp, quality, reading, owner, unavailable);
        }
    }

    private static void WriteNetworkRow(TextWriter writer, DateTimeOffset timestamp, string quality,
        ProcessNetworkReading reading, ProcessUsage? owner, bool unavailable)
    {
        var (name, path) = OwnerText(owner);
        Row(writer, Utc(timestamp), quality, Number(reading.ProcessId),
            Number(reading.CreationTicks), name, path, Number(reading.ReceivedBytes), Number(reading.SentBytes),
            Number(unavailable ? null : reading.ReceiveBytesPerSecond),
            Number(unavailable ? null : reading.SendBytesPerSecond));
    }

    private static (string Name, string Path) OwnerText(ProcessUsage? owner)
    {
        return (Safe(owner?.Name ?? ""), Safe(owner?.ImagePath ?? ""));
    }

    private static string? Share(long part, long whole)
    {
        return whole > 0 ? Number(100d * part / whole) : null;
    }

    private static string Safe(string value)
    {
        var trimmed = value.TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
    }

    private static string Utc(DateTimeOffset timestamp)
    {
        return timestamp.UtcDateTime.ToString("O", Invariant);
    }

    private static string Bool(bool value)
    {
        return value ? "true" : "false";
    }

    private static string? Bool(bool? value)
    {
        return value is { } present ? Bool(present) : null;
    }

    private static string Number(int value)
    {
        return value.ToString(Invariant);
    }

    private static string Number(long value)
    {
        return value.ToString(Invariant);
    }

    private static string? Number(long? value)
    {
        return value?.ToString(Invariant);
    }

    private static string? Number(ulong? value)
    {
        return value?.ToString(Invariant);
    }

    private static string? Number(double? value)
    {
        return value?.ToString("G17", Invariant);
    }

    private static void Row(TextWriter writer, params string?[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0) writer.Write(',');
            var value = values[i] ?? "";
            if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            {
                writer.Write(value);
            }
            else
            {
                writer.Write('"');
                writer.Write(value.Replace("\"", "\"\"", StringComparison.Ordinal));
                writer.Write('"');
            }
        }

        writer.WriteLine();
    }
}
