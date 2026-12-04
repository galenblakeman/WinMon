using System.Globalization;
using System.Text;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

/// <summary>Formats retained row observations on demand for pasting into a support ticket.</summary>
internal static class RowHistoryText
{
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
        ConnectionCapture end, int seconds)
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
        var incomplete = false;
        for (var i = 0; i < window.Length; i++)
        {
            var capture = window[i];
            if (capture.Sample.IsGap || capture.Network is not { } network ||
                (network.Quality & (ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.WarmingUp)) != 0)
                continue;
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
                if (!string.Equals(owner.ImagePath, process.ImagePath, StringComparison.OrdinalIgnoreCase) ||
                    (network.CurrentLifetimes is { } current && !current.Contains(identity))) continue;
                readings.TryGetValue(identity, out var reading);
                receive += Valid(reading?.ReceiveBytesPerSecond);
                send += Valid(reading?.SendBytesPerSecond);
                observed = true;
            }

            if (!observed) continue;
            received[i] = Valid(receive);
            sent[i] = Valid(send);
        }

        AppendTraffic(text, Strings.ConnectionsReceived, received, moments);
        AppendTraffic(text, Strings.ConnectionsSent, sent, moments);
        text.AppendLine(Strings.RowHistoryTrafficTiming);
        if (incomplete) text.AppendLine(Strings.NetworkProcessMonitoringIncomplete);
        return text.ToString();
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
        IReadOnlyList<DateTimeOffset> times)
    {
        var (count, first, last, peak) = Summarize(values);
        var activity = first >= 0
            ? Strings.Format(Strings.RowHistoryTrafficActivity, Clock(times[first]), Clock(times[last]),
                TableMetricText.IoRate(values[peak]!.Value), Clock(times[peak]))
            : count > 0
                ? Strings.RowHistoryNoTraffic
                : Strings.Unavailable;
        text.AppendLine($"{label} · {activity} · {Coverage(count, values.Count)}");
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