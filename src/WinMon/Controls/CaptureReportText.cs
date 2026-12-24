using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using MonCore.Monitoring;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>Text for automatic captures: rule descriptions, report files and notifications.</summary>
internal static class CaptureReportText
{
    internal const int AppLimit = 10;
    internal const int ConnectionLimit = 5;

    /// <summary>The resource color of a rule's marker, matching that resource's chart trace.</summary>
    internal static string BrushKey(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Memory or CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory or
                CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond => "MemoryAccent",
            CaptureMetric.PrimaryDisk or CaptureMetric.PrimaryDiskLatency => "DiskAccent",
            CaptureMetric.SecondaryDisk or CaptureMetric.SecondaryDiskLatency => "SecondaryDiskAccent",
            CaptureMetric.Network or CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork or
                CaptureMetric.NetworkProbeLatency or CaptureMetric.NetworkProbeTimeout =>
                "NetworkAccent",
            CaptureMetric.Gpu or CaptureMetric.GpuTemperature or CaptureMetric.GpuThermalLimited => "GpuAccent",
            CaptureMetric.PrimaryDiskTemperature => "DiskAccent",
            CaptureMetric.SecondaryDiskTemperature => "SecondaryDiskAccent",
            // A freeze is not a reading of any one resource, so it takes no resource color.
            CaptureMetric.AppNotResponding => "Text", _ => "CpuAccent"
        };
    }

    /// <summary>Disk and network process lists cannot be attributed to that drive or adapter.</summary>
    internal static bool AttributesProcesses(CaptureMetric metric)
    {
        return !ThermalMetrics.IsThermal(metric) && !CaptureRules.IsDiskLatency(metric) &&
               !CaptureRules.IsProbeMetric(metric) &&
               metric is not (CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.Network or
                   CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork);
    }

    internal static string MetricName(CaptureMetric metric, ResourceSample resources)
    {
        if (ThermalMetrics.IsThermal(metric)) return ThermalMetricName(metric, resources.CpuTemperature);
        return metric switch
        {
            CaptureMetric.Cpu => Strings.CPU, CaptureMetric.Memory => Strings.Memory,
            CaptureMetric.CommitUtilizationPercent => Strings.FlightRecorderTrendCommitUtilization,
            CaptureMetric.PagingReadsPerSecond => Strings.DetailPagingReads,
            CaptureMetric.NetworkProbeLatency => Strings.GaugeDetailsLatency,
            CaptureMetric.NetworkProbeTimeout => Strings.CaptureProbeTimeout,
            CaptureMetric.AppNotResponding => Strings.CaptureAppNotResponding,
            CaptureMetric.PrimaryDisk => DiskName(resources.DiskName, Strings.Disk),
            CaptureMetric.SecondaryDisk => DiskName(resources.SecondaryDiskName, Strings.SecondDrive),
            CaptureMetric.PrimaryDiskLatency => DiskLatencyName(resources.DiskName,
                Strings.FlightRecorderTrendPrimaryDisk),
            CaptureMetric.SecondaryDiskLatency => DiskLatencyName(resources.SecondaryDiskName,
                Strings.FlightRecorderTrendSecondaryDisk),
            CaptureMetric.Network => Strings.Network, CaptureMetric.Gpu => Strings.GPU,
            CaptureMetric.ApplicationCpu => Strings.CaptureAppCpu,
            CaptureMetric.ApplicationMemory => Strings.CaptureAppMemory,
            CaptureMetric.ApplicationNetwork => Strings.CaptureAppNetwork,
            CaptureMetric.ServiceCpu => Strings.CaptureServiceCpu,
            CaptureMetric.ServiceMemory => Strings.CaptureServiceMemory,
            CaptureMetric.ServiceNetwork => Strings.CaptureServiceNetwork,
            _ => Strings.AutoCaptureAnyProcess
        };
    }

    private static string ThermalMetricName(CaptureMetric metric, CpuTemperatureReading? temperature) => metric switch
    {
        CaptureMetric.CpuTemperature => Strings.CPU + " · " + Strings.DetailTemperature
            + (temperature is { } cpu ? " · " + cpu.SensorName : ""),
        CaptureMetric.GpuTemperature => Strings.GPU + " · " + Strings.DetailTemperature,
        CaptureMetric.PrimaryDiskTemperature => Strings.FlightRecorderTrendPrimaryDisk + " · " + Strings.DetailTemperature,
        CaptureMetric.SecondaryDiskTemperature => Strings.FlightRecorderTrendSecondaryDisk + " · " + Strings.DetailTemperature,
        CaptureMetric.CpuPerformanceLimited => Strings.CPU + " · " + Strings.PerformanceLimited,
        CaptureMetric.GpuThermalLimited => Strings.GPU + " · " + Strings.ThermalLimit,
        _ => Strings.AutoCaptureAnyProcess
    };

    private static string DiskLatencyName(string volume, string fallback)
    {
        return DiskName(volume, fallback) + " · " + Strings.DetailAverageResponse;
    }

    private static string DiskName(string volume, string fallback) =>
        volume.Length > 0 ? Strings.Format(Strings.DiskLabel, volume) : fallback;

    internal static string Latency(double milliseconds)
    {
        return milliseconds.ToString("F1", CultureInfo.CurrentCulture) + " ms";
    }

    internal static string Value(CaptureMetric metric, double value)
    {
        if (ThermalMetrics.IsThermal(metric)) return ThermalValue(metric, value);
        return metric switch
        {
            CaptureMetric.PrimaryDiskLatency or CaptureMetric.SecondaryDiskLatency or
                CaptureMetric.NetworkProbeLatency => Latency(value),
            CaptureMetric.NetworkProbeTimeout => Strings.NetworkProbeTimedOut,
            CaptureMetric.AppNotResponding => Strings.FlightRecorderCrashNotResponding,
            CaptureMetric.PagingReadsPerSecond => value.ToString("0.##", CultureInfo.CurrentCulture) + " " +
                                                   Strings.CaptureReadsPerSecond,
            CaptureMetric.Network or CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork =>
                RateText.Format(value * 1_000_000),
            CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => UsageText.Bytes(value * 1024 * 1024),
            CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => Strings.Format(
                Strings.AutoCapturePercentOfCoreValue, value),
            _ => Strings.Format(Strings.PercentOneDecimal, value)
        };
    }

    private static string ThermalValue(CaptureMetric metric, double value) =>
        ThermalMetrics.IsTemperature(metric)
            ? Strings.Format(Strings.TemperatureCelsiusValue, value.ToString("G", CultureInfo.CurrentCulture))
            : value > 0 ? Strings.SettingsOn : Strings.SettingsOff;

    /// <summary>"CPU above 90% for 10 s", or for a process rule, the process's name in place of the resource.</summary>
    internal static string Rule(CaptureFired fired)
    {
        if (fired.Rule.IsProbe) return ProbeRule(fired.Rule, includeTarget: true);
        if (fired is { Rule.Metric: CaptureMetric.AppNotResponding, Process: { } frozen })
            return Rule(fired.Rule, DisplayName(frozen) + " · " + Strings.FlightRecorderCrashNotResponding);
        return Rule(fired.Rule, fired.Process is { } process
            ? DisplayName(process)
            : MetricName(fired.Rule.Metric, fired.Fired.Resources));
    }

    /// <summary>A rule as set, before it fires. A probe rule leaves out its target address.</summary>
    internal static string Rule(CaptureRuleSetting rule, ResourceSample resources) => rule.IsProbe
        ? ProbeRule(rule, includeTarget: false)
        : Rule(rule, MetricName(rule.Metric, resources));

    private static string Rule(CaptureRuleSetting rule, string name)
    {
        if (rule.IsTargeted) name = rule.Target + " · " + name;
        if (rule.Metric == CaptureMetric.AppNotResponding)
            return Strings.Format(Strings.ThermalCaptureRuleText, name, rule.Seconds);
        if (ThermalMetrics.IsThermal(rule.Metric))
            return Strings.Format(Strings.ThermalCaptureRuleText,
                name + (ThermalMetrics.IsTemperature(rule.Metric)
                    ? " ≥ " + Value(rule.Metric, rule.Threshold)
                    : ""), rule.Seconds);
        return Strings.Format(Strings.AutoCaptureRuleText, name, Value(rule.Metric, rule.Threshold), rule.Seconds);
    }

    /// <summary>What an alert reports, such as "editor.exe exited"; used as set and when it fires.</summary>
    internal static string Alert(AlertSetting alert, ResourceSample resources) => alert.Condition switch
    {
        AlertCondition.ApplicationExited => Strings.Format(Strings.AlertApplicationExited, alert.Target),
        AlertCondition.ServiceStopped => Strings.Format(Strings.AlertServiceStopped, alert.Target),
        _ => Strings.Format(Strings.AlertDiskSpaceRule, alert.Condition == AlertCondition.PrimaryDiskSpace
                ? DiskName(resources.DiskName, Strings.Disk)
                : DiskName(resources.SecondaryDiskName, Strings.SecondDrive),
            FreeSpace(alert.FreeGiB), alert.Seconds)
    };

    internal static string AlertDetail(AlertFired fired) => fired.FreeBytes is { } free
        ? Strings.Format(Strings.AlertFreeNow, FreeSpace(free / (double)(1L << 30)), fired.Sample.Timestamp)
        : Strings.Format(Strings.AlertDetected, fired.Sample.Timestamp);

    // The setting is in GiB, so the alert uses the same unit.
    private static string FreeSpace(double gib) => gib.ToString("0.##", CultureInfo.CurrentCulture) + " GiB";

    internal static string ProbeRule(CaptureRuleSetting rule, bool includeTarget)
    {
        var condition = rule.Metric == CaptureMetric.NetworkProbeTimeout
            ? Strings.CaptureProbeTimeout
            : Strings.GaugeDetailsLatency + " > " + Value(rule.Metric, rule.Threshold);
        if (includeTarget) condition = rule.Target + " · " + condition;
        return Strings.Format(Strings.CaptureProbeRuleText, condition, rule.Seconds);
    }

    /// <summary>The report saved to the folder: the trigger header, then the Copy capture text of the peak.</summary>
    /// <param name="fired">The rule trigger and its peak reading.</param>
    /// <param name="id">The capture identifier written into the report header.</param>
    /// <param name="snapshot">The peak's <see cref="Snapshot"/>, shared with <see cref="Notification"/>.</param>
    /// <param name="networkCapture">The captured connections and traffic at the peak, when available.</param>
    /// <param name="topConnectionCount">The maximum number of connections to include.</param>
    /// <param name="connectionHistory">The observations used to calculate connection rates, when available.</param>
    internal static string Report(CaptureFired fired, Guid id, SnapshotReport snapshot,
        ConnectionCapture? networkCapture = null, int topConnectionCount = AppLimit,
        IReadOnlyList<ConnectionCapture>? connectionHistory = null)
    {
        var metric = fired.Rule.Metric;
        var text = new StringBuilder();
        text.AppendLine(CaptureReports.FirstLine(id));
        text.AppendLine(Strings.Format(Strings.AutoCaptureReportTitle, Rule(fired)));
        text.AppendLine(Strings.Format(Strings.AutoCaptureReportFired, fired.Fired.Timestamp,
            Value(metric, fired.PeakValue), fired.Peak.Timestamp));
        // Every reading in a freeze is the same, so listing them would say nothing.
        if (metric != CaptureMetric.AppNotResponding)
            text.AppendLine(Strings.Format(Strings.AutoCaptureReportRun, MetricName(metric, fired.Peak.Resources),
                string.Join(fired.Rule.IsProbe ? ", " : " ", fired.Run.Select(v => fired.Rule.IsProbe
                    ? Value(metric, v) : v.ToString("0.0", CultureInfo.CurrentCulture)))));
        if (fired.Rule.IsProbe || metric is CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond)
            text.AppendLine(Strings.CaptureProcessContext);
        else if (!AttributesProcesses(metric)) text.AppendLine(Strings.AutoCaptureIoDisclaimer);
        text.AppendLine();
        text.Append(SnapshotText.Format(snapshot));
        text.AppendLine();
        if (metric == CaptureMetric.Network) text.Append(NetworkLeaders(networkCapture, topConnectionCount));
        text.Append(ConnectionLeaders(networkCapture, topConnectionCount, history: connectionHistory,
            trigger: fired.Process));
        return text.ToString();
    }

    internal static string NetworkLeaders(ConnectionCapture? capture, int topCount = 20)
    {
        var text = new StringBuilder();
        text.AppendLine(Strings.ExportTraffic);
        text.AppendLine(Strings.ConnectionsNetworkOwnerTotals);
        text.AppendLine(Strings.ConnectionsRateTiming);
        text.AppendLine(Strings.AutoCaptureNetworkScope);
        var network = capture?.Network;
        if (network is null || network.Quality.HasFlag(ProcessNetworkQuality.Unavailable))
        {
            text.AppendLine(Strings.NetworkProcessMonitoringUnavailable);
            return text.ToString();
        }

        if ((network.Quality & (ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.Discontinuity |
                                ProcessNetworkQuality.CapacityExceeded)) != 0)
            text.AppendLine(Strings.NetworkProcessMonitoringIncomplete);
        if (network.Quality.HasFlag(ProcessNetworkQuality.WarmingUp))
            text.AppendLine(Strings.NetworkProcessMonitoringWarmingUp);
        var owners = capture!.Owners.Concat(network.Owners).DistinctBy(owner => owner.Identity)
            .ToDictionary(owner => owner.Identity);
        var groups = network.Processes.Where(reading => network.CurrentLifetimes is null ||
                                                        network.CurrentLifetimes.Contains(new ProcessLifetimeIdentity(
                                                            reading.ProcessId, reading.CreationTicks,
                                                            ProcessLifetimeIdentity.WindowsFileTime)))
            .Select(reading => new
            {
                Reading = reading,
                Owner = owners.GetValueOrDefault(new ProcessLifetimeIdentity(reading.ProcessId, reading.CreationTicks,
                    ProcessLifetimeIdentity.WindowsFileTime))
            })
            .GroupBy(row => row.Owner is { ImagePath.Length: > 0 } owner
                ? owner.ImagePath
                : $"{row.Reading.ProcessId}:{row.Reading.CreationTicks}", StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                Name = group.First().Owner is { } owner
                    ? DisplayName(owner)
                    : Strings.Format(Strings.PID, group.First().Reading.ProcessId),
                Receive = SumRates(group.Select(row => row.Reading.ReceiveBytesPerSecond)),
                Send = SumRates(group.Select(row => row.Reading.SendBytesPerSecond))
            })
            .OrderByDescending(row => row.Receive + row.Send ?? -1)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(topCount == 0 ? int.MaxValue : topCount).ToArray();
        foreach (var row in groups)
            text.AppendLine(
                $"{row.Name}: ↓ {ConnectionsView.NetworkRate(row.Receive)}  ↑ {ConnectionsView.NetworkRate(row.Send)}");
        if (groups.Length == 0) text.AppendLine(Strings.MissingReading);
        return text.ToString();
    }

    /// <summary>Traffic groups and their endpoint observations aligned with one captured resource sample.</summary>
    internal static string ConnectionLeaders(ConnectionCapture? capture, int topCount = AppLimit,
        ConnectionQueryOptions? options = null, IReadOnlySet<string>? pinnedKeys = null, bool pinnedOnly = false,
        IReadOnlyList<ConnectionCapture>? history = null, ProcessUsage? trigger = null)
    {
        var text = new StringBuilder();
        text.AppendLine();
        text.AppendLine(Strings.ConnectionsDetails);
        if (capture is null || (capture.Connections?.Available != true &&
                                capture.Network is not { FlowTrafficSupported: true, Flows.Count: > 0 }))
        {
            text.AppendLine(Strings.ConnectionsHistoryUnavailable);
            return text.ToString();
        }

        var automatic = options is null;
        options ??= new ConnectionQueryOptions(ConnectionSortMetric.Receive,
            NetworkEnabled: capture.Network is not null);
        var (groups, eligibleGroups, extraTrigger) = SelectConnectionGroups(capture, topCount, options, automatic,
            pinnedKeys, pinnedOnly, history, trigger);
        if (extraTrigger) text.AppendLine(Strings.CaptureReportExtraTrigger);
        AppendConnectionNetworkStatus(text, capture);

        text.AppendLine(Strings.ConnectionsNetworkOwnerTotals);
        text.AppendLine(Strings.ConnectionsRateTiming);
        var endpointRows = 0;
        var totals = ConnectionTrafficTotals.Build(history ?? [capture], capture, options.TrafficSeconds);
        text.AppendLine($"{Strings.ConnectionsTrafficPeriod}: " + (options.TrafficSeconds == 0
            ? Strings.ConnectionsSinceStart
            : Strings.Format(Strings.GaugePeakWindowMinutes, options.TrafficSeconds / 60d)));
        text.AppendLine(ConnectionsView.TrafficDetails(totals));
        foreach (var group in groups) endpointRows += AppendConnectionGroup(text, capture, group);

        text.AppendLine(Strings.Format(Strings.CaptureReportConnectionCount,
            topCount == 0 ? Strings.AllEntries : topCount.ToString(CultureInfo.CurrentCulture),
            groups.Length, eligibleGroups, eligibleGroups - groups.Length, endpointRows));
        if (groups.Length == 0) text.AppendLine(Strings.MissingReading);
        return text.ToString();
    }

    private static string Protocol(TransportProtocol protocol)
    {
        return protocol == TransportProtocol.Tcp ? "TCP" : "UDP";
    }

    private static string State(TcpState? state)
    {
        return state?.ToString() ?? Strings.MissingReading;
    }

    private static ProcessNetworkFlowReading? Flow(ProcessNetworkFrame? network, NetworkConnection connection)
    {
        if (network is not { FlowTrafficSupported: true } || connection.ProcessCreationTicks is not { } created ||
            connection.RemoteEndpoint is not { } remote) return null;
        var local = ConnectionQuery.Endpoint(connection.LocalEndpoint);
        var remoteText = ConnectionQuery.Endpoint(remote);
        return network.Flows.FirstOrDefault(flow => flow.ProcessId == connection.ProcessId &&
                                                    flow.CreationTicks == created &&
                                                    flow.Protocol == connection.Protocol &&
                                                    flow.LocalEndpoint == local && flow.RemoteEndpoint == remoteText);
    }

    private static ProcessNetworkFlowIdentity FlowIdentity(ProcessNetworkFlowReading flow)
    {
        return new ProcessNetworkFlowIdentity(flow.ProcessId, flow.CreationTicks, flow.Protocol,
            flow.LocalEndpoint, flow.RemoteEndpoint);
    }

    private static string Bytes(long? value)
    {
        return value is { } bytes ? UsageText.Bytes(bytes) : Strings.MissingReading;
    }

    internal static string TrafficWindow(ProcessNetworkFrame network)
    {
        if (network.Frequency <= 0 || network.WindowEndQpc < network.WindowStartQpc ||
            network.WindowEndQpc == 0) // An unavailable frame has no window.
            return Strings.CaptureConnectionTrafficScope;
        var seconds = (network.WindowEndQpc - network.WindowStartQpc) / (double)network.Frequency;
        var age = Math.Max(0, network.TimestampQpc - network.WindowEndQpc) / (double)network.Frequency;
        return Strings.CaptureConnectionTrafficScope + " " +
               Strings.Format(Strings.CaptureConnectionTrafficWindow, seconds, age);
    }

    private static double? SumRates(IEnumerable<double?> rates)
    {
        var total = 0d;
        foreach (var rate in rates)
        {
            if (rate is not { } value || !double.IsFinite(value) || value < 0) return null;
            total += value;
        }

        return double.IsFinite(total) ? total : null;
    }

    /// <summary>The peak ranked by the rule's resource, retaining an out-of-limit triggering app.</summary>
    internal static SnapshotReport Snapshot(CaptureFired fired, IReadOnlyList<MonitorSample> history,
        int topCount = AppLimit,
        bool grouped = false)
    {
        var key = SampleKey.Of(fired.Peak);
        var index = -1;
        for (var i = history.Count - 1; i >= 0; i--)
            if (key.Matches(history[i]))
            {
                index = i;
                break;
            }

        // Rank on the window ending at the peak, with the peak's own uncompacted values, as live ranking does.
        IReadOnlyList<MonitorSample>
            window = index >= 0 ? new SampleList(history, index + 1, fired.Peak) : [fired.Peak];
        var metric = fired.Rule.Metric;
        var sort = SnapshotSort(metric);
        var rankedProcesses = ProcessRanking.Rank(window, sort: sort, grouped: grouped).Processes;
        var processes = TopCountChoices.Limit(rankedProcesses, topCount).ToList();
        var triggerOutsideTop = fired.Process is { } trigger &&
                                IncludeSnapshotTrigger(processes, rankedProcesses, trigger, grouped);

        var label = AttributesProcesses(metric)
            ? sort switch
            {
                ProcessSort.Memory => Strings.Memory, ProcessSort.Gpu => Strings.GPU, _ => Strings.CPU
            }
            : Strings.AutoCaptureTotalIo;
        return new SnapshotReport(index >= 0 ? history[index] : fired.Peak, processes, grouped, label, "", false, "",
            null) { TopCount = topCount, TriggerIncludedOutsideTop = triggerOutsideTop };
    }

    private static ProcessSort SnapshotSort(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Memory or CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory or
                CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond =>
                ProcessSort.Memory,
            CaptureMetric.Gpu => ProcessSort.Gpu,
            CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.PrimaryDiskLatency
                or CaptureMetric.SecondaryDiskLatency or
                CaptureMetric.Network or CaptureMetric.ApplicationNetwork
                or CaptureMetric.ServiceNetwork or CaptureMetric.NetworkProbeLatency or CaptureMetric.NetworkProbeTimeout =>
                ProcessSort.Io,
            _ => ProcessSort.Cpu
        };
    }

    private static bool IncludeSnapshotTrigger(List<ProcessUsage> processes, IReadOnlyList<ProcessUsage> ranked,
        ProcessUsage trigger, bool grouped)
    {
        var groupKey = grouped ? ProcessRanking.GroupKey(trigger) : null;
        var rankedRows = ranked as ProcessUsage[] ?? ranked.ToArray();
        // The visible rows are a prefix of the ranking. Only grouped rows may recover a representative beyond it.
        var eligible = groupKey is null ? rankedRows.AsSpan(0, processes.Count) : rankedRows.AsSpan();
        var row = IndexOfSnapshotTrigger(eligible, trigger.Identity, groupKey);
        var first = row < 0 ? trigger : rankedRows[row];
        var outsideTop = row < 0 || row >= processes.Count;
        if (!outsideTop) processes.RemoveAt(row);
        processes.Insert(0, first);
        return outsideTop;
    }

    private static int IndexOfSnapshotTrigger(ReadOnlySpan<ProcessUsage> rows, ProcessLifetimeIdentity identity,
        string? groupKey)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (groupKey is null
                    ? row.Identity == identity
                    : ProcessIdentityPolicy.Windows.Comparer.Equals(ProcessRanking.GroupKey(row), groupKey)) return i;
        }

        return -1;
    }

    /// <summary>The notification body: the peak, and the busiest process where the rule can attribute one.</summary>
    /// <param name="fired">The rule trigger and its peak reading.</param>
    /// <param name="snapshot">The peak's <see cref="Snapshot"/>, ranked by the rule's resource.</param>
    internal static string Notification(CaptureFired fired, SnapshotReport snapshot)
    {
        var metric = fired.Rule.Metric;
        if (metric == CaptureMetric.AppNotResponding)
            return Strings.Format(Strings.AlertDetected, fired.Peak.Timestamp);
        var peak = Strings.Format(Strings.AutoCaptureNotificationPeak, Value(metric, fired.PeakValue),
            fired.Peak.Timestamp);
        if (fired.Rule.IsTargeted ||
            metric is CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond) return peak;
        if (!AttributesProcesses(metric) || snapshot.Processes.FirstOrDefault() is not { } busiest) return peak;
        // The process's own share of the resource it was ranked by. A process rule's peak is already that process's.
        var value = metric switch
        {
            CaptureMetric.Process => null,
            CaptureMetric.Memory => (snapshot.Grouped ? busiest.PrivateBytes : busiest.WorkingSetBytes) is { } bytes
                ? UsageText.Bytes(bytes)
                : null,
            CaptureMetric.Gpu => busiest.GpuPercent is { } gpu ? Strings.Format(Strings.PercentOneDecimal, gpu) : null,
            _ => Strings.Format(Strings.PercentOneDecimal, busiest.CpuPercent)
        };
        return value is null ? $"{peak} · {DisplayName(busiest)}" : $"{peak} · {DisplayName(busiest)} {value}";
    }

    private static string DisplayName(ProcessUsage process)
    {
        return process.AppName.Length > 0 ? process.AppName : process.Name;
    }

    private static (ConnectionQueryRow[] Groups, int EligibleGroups, bool ExtraTrigger) SelectConnectionGroups(
        ConnectionCapture capture, int topCount, ConnectionQueryOptions options, bool automatic,
        IReadOnlySet<string>? pinnedKeys, bool pinnedOnly, IReadOnlyList<ConnectionCapture>? history,
        ProcessUsage? trigger)
    {
        var all = ConnectionQuery.Build(capture.Connections, capture.Owners, capture.Network, history ?? [capture],
            capture,
            options);
        var pinned = all.Where(group => pinnedKeys?.Contains(group.Key) == true).ToArray();
        var unpinned = pinnedOnly ? [] : all.Where(group => pinnedKeys?.Contains(group.Key) != true);
        var ranked = RankConnectionGroups(unpinned, automatic);
        var groups = pinned.Concat(TopCountChoices.Limit(ranked, topCount)).ToArray();
        var triggering = trigger is null
            ? null
            : all.FirstOrDefault(group => group.Key == ConnectionQuery.OwnerKey(trigger));
        var triggerOutsideFilter = false;
        if (trigger is not null && triggering is null)
        {
            triggering = ConnectionQuery.Build(capture.Connections, capture.Owners, capture.Network,
                    history ?? [capture],
                    capture, options with { Search = "", AppsOnly = false })
                .FirstOrDefault(group => group.Key == ConnectionQuery.OwnerKey(trigger));
            triggerOutsideFilter = triggering is not null;
        }

        var extraTrigger = false;
        if (triggering is not null && groups.All(group => group.Key != triggering.Key))
        {
            groups = [triggering, .. groups];
            extraTrigger = true;
        }

        var eligibleGroups = (pinnedOnly ? pinned.Length : all.Count) +
                             (triggering is not null && (triggerOutsideFilter ||
                                                         (pinnedOnly && pinned.All(group =>
                                                             group.Key != triggering.Key)))
                                 ? 1
                                 : 0);
        return (groups, eligibleGroups, extraTrigger);
    }

    private static IEnumerable<ConnectionQueryRow> RankConnectionGroups(IEnumerable<ConnectionQueryRow> groups,
        bool automatic)
    {
        return automatic
            ? groups.OrderByDescending(group =>
                    group.Network.ReceiveBytesPerSecond + group.Network.SendBytesPerSecond ?? -1)
                .ThenBy(group => group.Process is { } owner ? DisplayName(owner) : group.Key,
                    StringComparer.CurrentCultureIgnoreCase)
            : groups;
    }

    private static void AppendConnectionNetworkStatus(StringBuilder text, ConnectionCapture capture)
    {
        if (capture.Network is not { } network)
        {
            text.AppendLine(Strings.NetworkProcessMonitoringUnavailable);
        }
        else
        {
            if (network.Quality.HasFlag(ProcessNetworkQuality.Unavailable))
                text.AppendLine(Strings.NetworkProcessMonitoringUnavailable);
            else if ((network.Quality & (ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.Discontinuity |
                                         ProcessNetworkQuality.CapacityExceeded)) != 0)
                text.AppendLine(Strings.NetworkProcessMonitoringIncomplete);
            else if (network.Quality.HasFlag(ProcessNetworkQuality.WarmingUp))
                text.AppendLine(Strings.NetworkProcessMonitoringWarmingUp);
            if (!network.FlowTrafficSupported)
            {
                text.AppendLine(Strings.CaptureConnectionTrafficUnavailable);
            }
            else
            {
                if ((network.FlowQuality & (ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.Discontinuity |
                                            ProcessNetworkQuality.CapacityExceeded |
                                            ProcessNetworkQuality.Unavailable)) != 0)
                    text.AppendLine(Strings.CaptureFlowIncomplete);
                text.AppendLine(TrafficWindow(network));
            }
        }
    }

    private static void AppendConnectionGroupSummary(StringBuilder text, ConnectionQueryRow group)
    {
        var processId = group.Connections.FirstOrDefault()?.ProcessId ?? group.Flows.FirstOrDefault()?.ProcessId;
        var name = group.Process is { } owner
            ? DisplayName(owner)
            : processId is { } pid
                ? Strings.Format(Strings.PID, pid)
                : Strings.ConnectionsUnknownProcess;
        text.AppendLine(
            $"{name}: ↓ {ConnectionsView.NetworkRate(group.Network.ReceiveBytesPerSecond)}  ↑ {ConnectionsView.NetworkRate(group.Network.SendBytesPerSecond)}");
        text.AppendLine(
            $"{Strings.ProcessPathLabel}: {(group.Process?.ImagePath is { Length: > 0 } path ? path : Strings.ExecutablePathUnavailable)}");
        var prefix = group.Traffic.Incomplete ? "≈ " : "";
        text.AppendLine($"{Strings.ConnectionsReceived} / {Strings.ConnectionsSent}: " +
                        (group.Traffic.Available
                            ? $"{prefix}{UsageText.Bytes(group.Traffic.ReceivedBytes)} / {prefix}{UsageText.Bytes(group.Traffic.SentBytes)}"
                            : Strings.MissingReading));
    }

    private static int AppendConnectionGroup(StringBuilder text, ConnectionCapture capture, ConnectionQueryRow group)
    {
        AppendConnectionGroupSummary(text, group);
        var (included, total) = AppendEndpoints(text, capture.Network, group.Connections, group.Flows, State,
            ConnectionLimit);
        text.AppendLine(Strings.Format(Strings.CaptureConnectionLimit, ConnectionLimit, included, total - included));
        return included;
    }

    /// <summary>Endpoints with their observed traffic, busiest first, including flows the endpoint poll missed.</summary>
    /// <param name="stacked">Puts traffic on its own line, for windows too narrow for nine columns.</param>
    internal static (int Included, int Total) AppendEndpoints(StringBuilder text, ProcessNetworkFrame? network,
        IReadOnlyList<NetworkConnection> connections, IReadOnlyList<ProcessNetworkFlowReading> flows,
        Func<TcpState?, string> stateText, int limit = int.MaxValue, bool stacked = false)
    {
        text.AppendLine(
            $"PID\t{Strings.ConnectionsProtocol}\t{Strings.ConnectionsLocalEndpoint}\t{Strings.ConnectionsRemoteEndpoint}\t{Strings.ConnectionsState}" +
            (stacked
                ? ""
                : $"\t{Strings.ConnectionsReceiveRate}\t{Strings.ConnectionsSendRate}\t{Strings.ConnectionsReceived}\t{Strings.ConnectionsSent}"));
        var reportedFlows = new HashSet<ProcessNetworkFlowIdentity>();
        var rows =
            new List<(int Pid, TransportProtocol Protocol, string Local, string Remote, string State,
                ProcessNetworkFlowReading? Flow)>();
        foreach (var connection in connections)
        {
            var flow = Flow(network, connection);
            if (flow is not null) reportedFlows.Add(FlowIdentity(flow));
            rows.Add((connection.ProcessId, connection.Protocol, ConnectionQuery.Endpoint(connection.LocalEndpoint),
                connection.RemoteEndpoint is { } remote ? ConnectionQuery.Endpoint(remote) : Strings.MissingReading,
                stateText(connection.State), flow));
        }

        foreach (var flow in flows.Where(flow => !reportedFlows.Contains(FlowIdentity(flow))))
            rows.Add((flow.ProcessId, flow.Protocol, flow.LocalEndpoint, flow.RemoteEndpoint,
                Strings.CaptureObservedFlowMissingEndpoint, flow));
        var selectedRows = rows
            .OrderByDescending(row => row.Flow?.ReceiveBytesPerSecond + row.Flow?.SendBytesPerSecond ?? -1)
            .ThenBy(row => row.Pid).ThenBy(row => row.Protocol)
            .ThenBy(row => row.Local, StringComparer.Ordinal).ThenBy(row => row.Remote, StringComparer.Ordinal)
            .Take(limit).ToArray();
        foreach (var row in selectedRows)
        {
            var receive = ConnectionsView.NetworkRate(row.Flow?.ReceiveBytesPerSecond);
            var send = ConnectionsView.NetworkRate(row.Flow?.SendBytesPerSecond);
            var (received, sent) = (Bytes(row.Flow?.ReceivedBytes), Bytes(row.Flow?.SentBytes));
            text.Append($"{row.Pid}\t{Protocol(row.Protocol)}\t{row.Local}\t{row.Remote}\t{row.State}");
            if (!stacked)
                text.AppendLine($"\t{receive}\t{send}\t{received}\t{sent}");
            else if (row.Flow is null)
                text.AppendLine();
            else
                text.AppendLine().AppendLine($"\t↓ {receive}  ↑ {send} · " +
                                             $"{Strings.ConnectionsReceived}: {received} · {Strings.ConnectionsSent}: {sent}");
        }

        return (selectedRows.Length, rows.Count);
    }
}
