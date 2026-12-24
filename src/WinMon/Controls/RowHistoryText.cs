using System.Globalization;
using System.Text;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

/// <summary>Formats retained row observations on demand for pasting into a support ticket.</summary>
internal static class RowHistoryText
{
    private const int TimelineSlices = 10;
    private const int AddressLimit = 10;

    internal static string Process(string name, ProcessDetailsSnapshot target, IReadOnlyList<MonitorSample> history,
        int seconds)
    {
        var cpu = ProcessGraphData.Build(history, seconds, [target.Process], target.Grouped)[0];
        var memory =
            ProcessGraphData.Build(cpu.Samples, seconds, [target.Process], target.Grouped, ProcessSort.Memory)[0];
        var io = ProcessGraphData.Build(cpu.Samples, seconds, [target.Process], target.Grouped, ProcessSort.Io)[0];
        var title = target.Grouped ? name : $"{name} · {Strings.Format(Strings.PID, target.Process.ProcessId)}";
        var text = Header(Strings.History, title, cpu.Samples.Select(sample => sample.Timestamp).ToArray());
        if (target.Grouped) text.AppendLine(Strings.IdleGroupMembersMayBeOmitted);
        AppendMetric(text, Strings.CPU, cpu, Percent);
        AppendMetric(text, target.Grouped ? Strings.SummedPrivateMemory : Strings.Memory, memory, Memory);
        AppendMetric(text, Strings.IO, io, TableMetricText.IoRate);
        return text.ToString();
    }

    internal static string Service(string name, string? serviceName, string groupKey,
        ProcessLifetimeIdentity? identity, IReadOnlyList<ServiceFrame> history)
    {
        var moments = history.Select(frame => frame.Sample.Timestamp).ToArray();
        var title = serviceName is not null && !name.Equals(serviceName, StringComparison.OrdinalIgnoreCase)
            ? $"{name} ({serviceName})"
            : name;
        var text = Header(Strings.History, title, moments);
        var changes = new List<string>();
        var cpu = new double?[history.Count];
        var memory = new double?[history.Count];
        var io = new double?[history.Count];
        (uint State, int Pid)? previous = null;
        var observed = 0;
        for (var i = 0; i < history.Count; i++)
        {
            var (group, service) = FindObservedGroup(history[i], serviceName, groupKey);
            if (group is null)
            {
                previous = null;
                continue;
            }

            if (service is not null)
            {
                previous = RecordServiceChange(service, previous, moments[i], changes);
                observed++;
            }

            var process = identity is { } lifetime
                ? group.Processes.FirstOrDefault(item => item.Identity == lifetime)
                : group.Host;
            cpu[i] = process?.ObservedCpuPercent;
            memory[i] = process?.PrivateBytes;
            io[i] = process?.IoBytesPerSecond;
        }

        if (serviceName is not null) AppendServiceChanges(text, changes, observed, history.Count);
        if (identity is null) text.AppendLine(Strings.ServiceHostOnly);
        AppendPeak(text, Strings.CPU, cpu, moments, Percent);
        AppendPeak(text, Strings.Memory, memory, moments, Memory);
        AppendPeak(text, Strings.IO, io, moments, TableMetricText.IoRate);
        return text.ToString();
    }

    private static (ServiceGroup? Group, ServiceObservation? Service) FindObservedGroup(
        ServiceFrame frame, string? serviceName, string groupKey)
    {
        if (!frame.Available || frame.Sample.IsGap) return default;
        if (serviceName is null) return (frame.Index.Find(groupKey), null);
        for (var groupIndex = 0; groupIndex < frame.Groups.Count; groupIndex++)
        {
            var group = frame.Groups[groupIndex];
            for (var serviceIndex = 0; serviceIndex < group.Services.Count; serviceIndex++)
            {
                var service = group.Services[serviceIndex];
                if (string.Equals(service.Name, serviceName, StringComparison.OrdinalIgnoreCase))
                    return (group, service);
            }
        }

        return default;
    }

    private static (uint State, int Pid) RecordServiceChange(ServiceObservation service,
        (uint State, int Pid)? previous, DateTimeOffset moment, List<string> changes)
    {
        var current = (service.State, service.ProcessId);
        if (current != previous)
        {
            var label = ServiceDisplayRow.StateText(service.State);
            if (service.ProcessId > 0) label += $" · {Strings.Format(Strings.PID, service.ProcessId)}";
            changes.Add($"{Clock(moment)} · {label}");
        }

        return current;
    }

    private static void AppendServiceChanges(StringBuilder text, List<string> changes, int observed, int count)
    {
        text.AppendLine($"{Strings.ServiceStatus} · {Coverage(observed, count)}");
        foreach (var change in changes.Take(5)) text.AppendLine(change);
        if (changes.Count <= 5) return;
        if (changes.Count > 6) text.AppendLine(Strings.Format(Strings.RowHistoryOmitted, changes.Count - 6));
        text.AppendLine(changes[^1]);
    }

    internal static string Traffic(string name, ProcessUsage process, IReadOnlyList<ConnectionCapture> history,
        ConnectionCapture end, int seconds, ConnectionTrafficSummary? totals = null)
    {
        var finish = CpuGraph.Moment(end.Sample);
        var window = history.Where(capture =>
        {
            var moment = CpuGraph.Moment(capture.Sample);
            return moment <= finish && (seconds == 0 || moment >= finish - seconds);
        }).ToArray();
        var moments = window.Select(capture => capture.Sample.Timestamp).ToArray();
        var text = Header(Strings.CopyTrafficHistoryLabel, name, moments, end.Sample.Timestamp);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { process.ImagePath };
        var identities = new HashSet<ProcessLifetimeIdentity> { process.Identity };
        var owners = new Dictionary<ProcessLifetimeIdentity, ProcessUsage>();
        var readings = new Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading>();
        var received = new double?[window.Length];
        var sent = new double?[window.Length];
        var lifetimes = new HashSet<ProcessLifetimeIdentity>();
        var incomplete = false;
        for (var i = 0; i < window.Length; i++)
        {
            var capture = window[i];
            if (UsableNetwork(capture) is not { } network) continue;
            incomplete |= (network.Quality & (ProcessNetworkQuality.Incomplete |
                                              ProcessNetworkQuality.CapacityExceeded |
                                              ProcessNetworkQuality.Discontinuity)) != 0;
            owners.Clear();
            readings.Clear();
            ConnectionGraphData.ResolveCaptureOwnersAndReadings(capture, network, paths, identities, owners, readings);
            double? receive = 0, send = 0;
            var observed = false;
            foreach (var (identity, owner) in owners)
            {
                if (!string.Equals(owner.ImagePath, process.ImagePath, StringComparison.OrdinalIgnoreCase)) continue;
                lifetimes.Add(identity);
                if (network.CurrentLifetimes is { } current && !current.Contains(identity)) continue;
                readings.TryGetValue(identity, out var reading);
                receive += Valid(reading?.ReceiveBytesPerSecond);
                send += Valid(reading?.SendBytesPerSecond);
                observed = true;
            }

            if (!observed) continue;
            received[i] = Valid(receive);
            sent[i] = Valid(send);
        }

        if (process.ImagePath.Length > 0) text.AppendLine(process.ImagePath);
        if (lifetimes.Count > 0)
            text.AppendLine($"PID: {string.Join(", ", lifetimes.Select(item => item.ProcessId).Distinct().Order())}");
        AppendTraffic(text, Strings.ConnectionsReceived, received, moments, PeriodBytes(totals, totals?.ReceivedBytes));
        AppendTraffic(text, Strings.ConnectionsSent, sent, moments, PeriodBytes(totals, totals?.SentBytes));
        text.AppendLine(Strings.RowHistoryTrafficTiming);
        if (incomplete) text.AppendLine(Strings.NetworkProcessMonitoringIncomplete);
        AppendTimeline(text, window, received, sent);
        AppendAddresses(text, window, lifetimes, totals);
        return text.ToString();
    }

    private static ProcessNetworkFrame? UsableNetwork(ConnectionCapture capture)
    {
        return !capture.Sample.IsGap && capture.Network is { } network &&
               (network.Quality & (ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp)) == 0
            ? network
            : null;
    }

    private static string PeriodBytes(ConnectionTrafficSummary? totals, long? bytes)
    {
        return totals is { Available: true } && bytes is { } value
            ? (totals.Incomplete ? "≈ " : "") + UsageText.Bytes(value)
            : Strings.MissingReading;
    }

    private static void AppendTimeline(StringBuilder text, ConnectionCapture[] window, double?[] received,
        double?[] sent)
    {
        var slices = Math.Min(TimelineSlices, window.Length);
        if (slices < 2 || (received.All(value => value is null) && sent.All(value => value is null))) return;
        var start = CpuGraph.Moment(window[0].Sample);
        var width = (CpuGraph.Moment(window[^1].Sample) - start) / slices;
        if (width <= 0) return;
        var bySlice = Enumerable.Range(0, window.Length)
            .ToLookup(i => Math.Min(slices - 1, (int)((CpuGraph.Moment(window[i].Sample) - start) / width)));
        var time = RowClock(window);
        text.AppendLine().AppendLine(Strings.RowHistoryTimeline);
        text.AppendLine($"{Strings.ExportTime}\t{Strings.ConnectionsReceived}\t{Strings.ConnectionsSent}");
        for (var slice = 0; slice < slices; slice++)
            text.AppendLine($"{time(window[0].Sample.Timestamp.AddSeconds(slice * width))}\t" +
                            $"{ConnectionsView.NetworkRate(bySlice[slice].Average(i => received[i]))}\t" +
                            ConnectionsView.NetworkRate(bySlice[slice].Average(i => sent[i])));
    }

    private sealed class AddressTraffic
    {
        internal HashSet<string> Ports { get; } = [];
        internal HashSet<ProcessNetworkFlowIdentity> Flows { get; } = [];
        internal DateTimeOffset FirstSeen { get; init; }
        internal DateTimeOffset? LastActive { get; set; }
        internal long Received { get; set; }
        internal long Sent { get; set; }
    }

    private static void AppendAddresses(StringBuilder text, ConnectionCapture[] window,
        HashSet<ProcessLifetimeIdentity> lifetimes, ConnectionTrafficSummary? totals)
    {
        var usable = window.Where(capture => UsableNetwork(capture) is not null).ToArray();
        if (usable.Length == 0) return;
        text.AppendLine().AppendLine(Strings.RowHistoryAddresses);
        // The app total covers only the newest counter session, so the addresses must too.
        var newest = usable[^1].Network!;
        // A capture shed to a traffic baseline has no flows; reading it as empty would recount every later flow.
        var detailed = usable.Where(capture => capture.Network!.FlowTrafficSupported &&
                                               capture.Network.CounterSessionId == newest.CounterSessionId &&
                                               capture.Network.AllProcesses == newest.AllProcesses &&
                                               (capture.Connections is not null || capture.Network.Flows.Count > 0))
            .ToArray();
        if (detailed.Length == 0)
        {
            text.AppendLine(Strings.CaptureConnectionTrafficUnavailable);
            return;
        }

        var addresses = AddressTotals(detailed, lifetimes);
        var ranked = addresses.OrderByDescending(pair => (double)pair.Value.Received + pair.Value.Sent)
            .ThenBy(pair => pair.Key.Address, StringComparer.Ordinal).ThenBy(pair => pair.Key.Protocol).ToArray();
        var time = RowClock(window);
        if (ranked.Length == 0)
            text.AppendLine(Strings.RowHistoryNoTraffic);
        else
            text.AppendLine($"{Strings.RowHistoryAddress}\t{Strings.ConnectionsProtocol}\t{Strings.RowHistoryPort}\t" +
                            $"{Strings.ConnectionsTab}\t{Strings.RowHistoryFirstSeen}\t{Strings.UsageLastActive}\t" +
                            $"{Strings.ConnectionsReceived}\t{Strings.ConnectionsSent}");
        foreach (var ((address, protocol), row) in ranked.Take(AddressLimit))
            text.AppendLine($"{address}\t{ConnectionsView.ProtocolText(protocol)}\t{PortText(row.Ports)}\t" +
                            $"{row.Flows.Count}\t{time(row.FirstSeen)}\t" +
                            $"{(row.LastActive is { } last ? time(last) : Strings.MissingReading)}\t" +
                            $"≥ {UsageText.Bytes(row.Received)}\t≥ {UsageText.Bytes(row.Sent)}");
        if (ranked.Length > AddressLimit)
        {
            var others = ranked.Skip(AddressLimit).Select(pair => pair.Value).ToArray();
            text.AppendLine($"{Strings.Format(Strings.RowHistoryOtherAddresses, others.Length)}\t\t\t\t\t\t" +
                            $"≥ {UsageText.Bytes(others.Sum(row => (double)row.Received))}\t" +
                            $"≥ {UsageText.Bytes(others.Sum(row => (double)row.Sent))}");
        }

        if (totals is { Available: true })
            text.AppendLine($"{Strings.RowHistoryUnmatched}\t\t\t\t\t\t" +
                            $"≈ {Remainder(totals.ReceivedBytes, addresses.Values.Sum(row => (double)row.Received))}\t" +
                            $"≈ {Remainder(totals.SentBytes, addresses.Values.Sum(row => (double)row.Sent))}");
        text.AppendLine(Strings.Format(Strings.RowHistoryAddressScope, Clock(detailed[0].Sample.Timestamp),
            Clock(detailed[^1].Sample.Timestamp)));
        if (detailed.Any(capture => (capture.Network!.FlowQuality &
                                     (ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded |
                                      ProcessNetworkQuality.Discontinuity | ProcessNetworkQuality.Unavailable)) != 0))
            text.AppendLine(Strings.CaptureFlowIncomplete);
    }

    /// <summary>Counter growth between captures. Flow counters start at zero when WinMon first sees the flow.</summary>
    private static Dictionary<(string Address, TransportProtocol Protocol), AddressTraffic> AddressTotals(
        ConnectionCapture[] captures, HashSet<ProcessLifetimeIdentity> lifetimes)
    {
        var addresses = new Dictionary<(string Address, TransportProtocol Protocol), AddressTraffic>();
        Dictionary<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading>? previous = null;
        foreach (var capture in captures)
        {
            var network = capture.Network!;
            var current = new Dictionary<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading>();
            foreach (var flow in network.Flows)
            {
                if (flow.ReceivedBytes < 0 || flow.SentBytes < 0 || !lifetimes.Contains(
                        new ProcessLifetimeIdentity(flow.ProcessId, flow.CreationTicks,
                            ProcessLifetimeIdentity.WindowsFileTime))) continue;
                var identity = new ProcessNetworkFlowIdentity(flow.ProcessId, flow.CreationTicks, flow.Protocol,
                    flow.LocalEndpoint, flow.RemoteEndpoint);
                if (!current.TryAdd(identity, flow)) continue;
                var separator = flow.RemoteEndpoint.LastIndexOf(':');
                var address = separator < 0 ? flow.RemoteEndpoint : flow.RemoteEndpoint[..separator].Trim('[', ']');
                if (!addresses.TryGetValue((address, flow.Protocol), out var row))
                    addresses[(address, flow.Protocol)] =
                        row = new AddressTraffic { FirstSeen = capture.Sample.Timestamp };
                if (separator >= 0) row.Ports.Add(flow.RemoteEndpoint[(separator + 1)..]);
                row.Flows.Add(identity);
                // Traffic before the first capture falls outside the period.
                if (previous is null) continue;
                var (received, sent) = Growth(flow, previous.GetValueOrDefault(identity));
                if (received == 0 && sent == 0) continue;
                row.Received = ConnectionQuery.SaturatingAdd(row.Received, received);
                row.Sent = ConnectionQuery.SaturatingAdd(row.Sent, sent);
                row.LastActive = capture.Sample.Timestamp;
            }

            previous = current;
        }

        return addresses;
    }

    private static (long Received, long Sent) Growth(ProcessNetworkFlowReading flow, ProcessNetworkFlowReading? before)
    {
        // Either counter going backwards means the endpoint pair was reused and both restarted.
        return before is null || flow.ReceivedBytes < before.ReceivedBytes || flow.SentBytes < before.SentBytes
            ? (flow.ReceivedBytes, flow.SentBytes)
            : (flow.ReceivedBytes - before.ReceivedBytes, flow.SentBytes - before.SentBytes);
    }

    private static string Remainder(long total, double matched)
    {
        return UsageText.Bytes(Math.Max(0, total - matched));
    }

    private static string PortText(HashSet<string> ports)
    {
        return ports.Count == 0
            ? Strings.MissingReading
            : string.Join(", ", ports.OrderBy(port => port.Length).ThenBy(port => port, StringComparer.Ordinal).Take(3)) +
              (ports.Count > 3 ? ", …" : "");
    }

    /// <summary>Table times omit the date the header already gives, unless the period crosses midnight.</summary>
    private static Func<DateTimeOffset, string> RowClock(ConnectionCapture[] window)
    {
        var oneDay = window[0].Sample.Timestamp.ToLocalTime().Date == window[^1].Sample.Timestamp.ToLocalTime().Date;
        return time => time.ToLocalTime().ToString(oneDay ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture);
    }

    private static StringBuilder Header(string historyLabel, string name, IReadOnlyList<DateTimeOffset> times,
        DateTimeOffset? end = null)
    {
        var text = new StringBuilder().AppendLine($"{name} · {historyLabel}");
        if (times.Count > 0)
            text.AppendLine($"{Clock(times[0])} – {Clock(end ?? times[^1])}");
        else if (end is { } moment)
            text.AppendLine(Clock(moment));
        return text;
    }

    private static void AppendMetric(StringBuilder text, string label, ProcessGraphData graph,
        Func<double, string> format)
    {
        AppendPeak(text, label, graph.Values, graph.Samples.Select(sample => sample.Timestamp).ToArray(), format);
    }

    private static void AppendPeak(StringBuilder text, string label, IReadOnlyList<double?> values,
        IReadOnlyList<DateTimeOffset> times, Func<double, string> format)
    {
        var (count, _, _, peak) = Summarize(values);
        var value = peak >= 0
            ? Strings.Format(Strings.RowHistoryPeakAt, format(values[peak]!.Value), Clock(times[peak]))
            : Strings.Unavailable;
        text.AppendLine($"{label} · {value} · {Coverage(count, values.Count)}");
    }

    private static void AppendTraffic(StringBuilder text, string label, IReadOnlyList<double?> values,
        IReadOnlyList<DateTimeOffset> times, string total)
    {
        var (count, first, last, peak) = Summarize(values);
        var activity = first >= 0
            ? Strings.Format(Strings.RowHistoryTrafficActivity, Clock(times[first]), Clock(times[last]),
                TableMetricText.IoRate(values[peak]!.Value), Clock(times[peak]))
            : count > 0
                ? Strings.RowHistoryNoTraffic
                : Strings.Unavailable;
        var average = count > 0
            ? $" · {Strings.Format(Strings.RowHistoryAverage, TableMetricText.IoRate(values.Average(Valid)!.Value))}"
            : "";
        text.AppendLine($"{label} · {total}{average} · {activity} · {Coverage(count, values.Count)}");
    }

    private static (int Count, int First, int Last, int Peak) Summarize(IReadOnlyList<double?> values)
    {
        int count = 0, first = -1, last = -1, peak = -1;
        for (var i = 0; i < values.Count; i++)
        {
            if (Valid(values[i]) is not { } value) continue;
            count++;
            if (peak < 0 || value > values[peak]) peak = i;
            if (value <= 0) continue;
            if (first < 0) first = i;
            last = i;
        }

        return (count, first, last, peak);
    }

    private static double? Valid(double? value)
    {
        return value is >= 0 && double.IsFinite(value.Value) ? value : null;
    }

    private static string Coverage(int count, int total)
    {
        return Strings.Format(Strings.RowHistoryCoverage, count, total);
    }

    private static string Clock(DateTimeOffset time)
    {
        return time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    }

    private static string Percent(double value)
    {
        return Strings.Format(Strings.PercentOneDecimal, value);
    }

    private static string Memory(double value)
    {
        return TableMetricText.Memory((ulong)Math.Min(value, (double)long.MaxValue));
    }
}