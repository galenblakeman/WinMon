using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static partial class AiProcessHistory
{
    private const int LifetimeLimit = 8;
    private const int GapLimit = 3;

    internal const string AnswerGuidance =
        "Report the requested process's retained observations and missing coverage. Keep different process lifetimes separate, " +
        "even when they share a PID. Missing process rows or measurements do not establish that the process was idle or absent. " +
        "For each metric, the fraction is the number of valid readings out of the lifetime's retained observations. " +
        "Describe process I/O as process-wide activity.";

    internal static AiSkillRequest Identify(string question)
    {
        var history = HistoryTarget().Match(question);
        var pids = Pid().Matches(question);
        if (pids.Count == 1 && (history.Success || AiQuestionRange.MentionsTime(question)) &&
            int.TryParse(pids[0].Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
            return new(AiDataSources.ProcessHistory, ProcessId: pid);
        if (pids.Count != 0) return default;

        var executable = history.Groups["exe"].Value;
        if (executable.Length == 0) executable = Doing().Match(question).Groups["exe"].Value;
        if (executable.Length == 0) executable = ExecutableHistory().Match(question).Groups["exe"].Value;
        return IsExecutable(executable) ? new(AiDataSources.ProcessHistory, Application: executable) : default;
    }

    internal static bool IsExecutable(string? text) => text is { Length: > 4 and <= 120 } &&
        text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !text.Any(character => char.IsControl(character) || character is '/' or '\\' or ':');

    /// <param name="matched">The samples already hold only the requested processes, which may have been found by display name.</param>
    internal static string Capture(AiSkillRequest request, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<MonitorSample> samples, Action<AiLead>? addLead = null, bool matched = false)
    {
        var window = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp <= end)
            .OrderBy(sample => sample.Timestamp).ToArray();
        var detailed = window.Where(sample => !sample.IsGap && !sample.ResourceOnly).ToArray();
        var target = request.ProcessId is { } pid ? Strings.Format(Strings.PID, pid) : request.Application!;
        var lines = new List<string>
        {
            $"{Strings.AiProcessHistory} · {AiSkillData.PublicName(target)}",
            Window(start, end)
        };
        AddCoverage(lines, detailed, window.Count(sample => sample.IsGap), start, end);

        var observations = detailed.SelectMany(sample => sample.Processes
            .Where(process => matched || Matches(request, process))
                .Select(process => new Observation(sample.Timestamp, process, sample.Resources.GpuId))).ToArray();
        lines.Add(Strings.Format(Strings.AiProcessHistoryObservationCount, observations.Select(row => row.At).Distinct().Count(),
            detailed.Length));
        var lifetimes = observations.Where(row => row.Process.CreationTicks > 0)
            .GroupBy(row => row.Process.Identity)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.First().At).ToArray();
        if (observations.Any(row => row.Process.CreationTicks <= 0))
            lines.Add(Strings.AiProcessHistoryUnverified);
        if (observations.Length == 0) lines.Add(Strings.CliNoMatches);
        else
        {
            var busiest = observations.MaxBy(row => row.Process.ObservedCpuPercent ?? 0)!;
            addLead?.Invoke(new(busiest.At, CaptureMetric.ApplicationCpu, busiest.Process.Name));
        }
        if (lifetimes.Length > LifetimeLimit)
            lines.Add(Strings.Format(Strings.ActivityTopCountFormat, LifetimeLimit));
        foreach (var lifetime in lifetimes.Take(LifetimeLimit))
        {
            var readings = lifetime.ToArray();
            var latest = readings[^1].Process;
            lines.Add("");
            lines.Add($"{AiSkillData.PublicName(latest.Name)} · {Strings.Format(Strings.PID, latest.ProcessId)}");
            if (latest.StartedAtUtc is { } started)
                lines.Add($"{Strings.ProcessStartedLabel} · {AiSkillData.Timestamp(started)}");
            lines.Add($"{AiSkillData.Timestamp(readings[0].At)} – {AiSkillData.Timestamp(readings[^1].At)}");
            AddMetric(lines, readings, Strings.CPU, process => Percent(process.ObservedCpuPercent), FormatPercent);
            AddMetric(lines, readings, Strings.GPU, process => Percent(process.GpuPercent), FormatPercent);
            // Each sample covers only the GPU selected then, so describe the one where the process held the most.
            AddMetric(lines, readings, Strings.GpuMemory, process => process.GpuMemoryBytes, UsageText.Bytes,
                readings.MaxBy(row => row.Process.GpuMemoryBytes)!.GpuId);
            AddMetric(lines, readings, Strings.ResidentMemory, process => process.WorkingSetBytes, UsageText.Bytes);
            AddMetric(lines, readings, Strings.ProcessPrivateMemoryLabel, process => process.PrivateBytes, UsageText.Bytes);
            AddMetric(lines, readings, Strings.Threads, process => process.ThreadCount,
                value => value.ToString("N1", CultureInfo.CurrentCulture));
            AddMetric(lines, readings, Strings.Handles, process => process.HandleCount,
                value => value.ToString("N1", CultureInfo.CurrentCulture));
            AddMetric(lines, readings, Strings.ReadWriteIO, process => process.IoBytesPerSecond,
                value => UsageText.Bytes(value) + "/s");
        }
        return string.Join("\n", lines);
    }

    private static void AddCoverage(List<string> lines, MonitorSample[] detailed, int gapSamples,
        DateTimeOffset start, DateTimeOffset end)
    {
        if (detailed.Length > 0)
            lines.Add(Strings.Format(Strings.AiHistoryCoverage, AiSkillData.Timestamp(detailed[0].Timestamp),
                AiSkillData.Timestamp(detailed[^1].Timestamp), detailed.Length, gapSamples));
        else
            lines.Add(Strings.AiHistoryNoReadings);

        var gaps = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        var coveredUntil = start;
        var intervals = detailed.Where(sample => sample.IntervalSeconds is > 0 and < double.PositiveInfinity)
            .Select(sample => (Start: sample.Timestamp.AddSeconds(
                -Math.Min((sample.Timestamp - start).TotalSeconds, sample.IntervalSeconds)), End: sample.Timestamp))
            .OrderBy(interval => interval.Start);
        foreach (var interval in intervals)
        {
            if (interval.Start > coveredUntil) gaps.Add((coveredUntil, interval.Start));
            if (interval.End > coveredUntil) coveredUntil = interval.End;
        }
        if (coveredUntil < end) gaps.Add((coveredUntil, end));
        if (gaps.Count > 0)
        {
            var uncovered = TimeSpan.FromTicks(gaps.Sum(gap => (gap.End - gap.Start).Ticks));
            lines.Add(Strings.Format(Strings.AiProcessHistoryGaps, gaps.Count, UsageText.Duration(uncovered)));
            foreach (var gap in gaps.OrderByDescending(gap => gap.End - gap.Start).Take(GapLimit))
                lines.Add($"{AiSkillData.Timestamp(gap.Start)} – {AiSkillData.Timestamp(gap.End)}");
        }
        if (detailed.Any(sample => sample.UnavailableProcesses > 0 || sample.CompactedProcesses > 0))
            lines.Add(Strings.AiProcessHistoryPartialInventory);
    }

    private static void AddMetric(List<string> lines, Observation[] observations, string label,
        Func<ProcessUsage, double?> read, Func<double, string> format, string? gpuId = null)
    {
        var values = observations.Where(row => gpuId is null || row.GpuId == gpuId).Select(row => (row.At, Value: read(row.Process)))
            .Where(row => row.Value is >= 0 and < double.PositiveInfinity).ToArray();
        if (values.Length == 0)
        {
            lines.Add($"{label} · {Strings.Unavailable}");
            return;
        }
        var peak = values.MaxBy(row => row.Value);
        var summary = Strings.Format(Strings.AiHistoryMetric, format(values.Average(row => row.Value!.Value)),
            format(peak.Value!.Value));
        lines.Add($"{label} · {summary} ({AiSkillData.Timestamp(peak.At)}) · {values.Length}/{observations.Length}");
    }

    private static bool Matches(AiSkillRequest request, ProcessUsage process) => process.ProcessId > 0 &&
        (request.ProcessId is { } pid ? process.ProcessId == pid :
            ProcessSearch.MatchesApplication(request.Application!, process.Name, Path.GetFileName(process.ImagePath) ?? ""));

    private static string Window(DateTimeOffset start, DateTimeOffset end) =>
        Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end));

    private static double? Percent(double? value) => value is >= 0 and <= 100 ? value : null;

    private static string FormatPercent(double value) => Strings.Format(Strings.PercentOneDecimal, value);

    private sealed record Observation(DateTimeOffset At, ProcessUsage Process, string GpuId);

    private const string Executable = @"(?<exe>[^""\\/:?!. \r\n][^""\\/:?!\r\n]{0,115}?\.exe)(?![\w.])";

    [GeneratedRegex(@"\bPID\s+(?<id>\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pid();

    [GeneratedRegex(@"\b(?:history|timeline)\s+(?:for|of)\s+(?:the\s+)?(?:process\s+)?(?:""?" + Executable + @"|PID\s+\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HistoryTarget();

    [GeneratedRegex(@"\b(?:what was|how was)\s+""?" + Executable + @"""?\s+(?:doing|behaving|performing)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Doing();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:show(?:\s+me)?\s+)?""?" + Executable +
        @"""?(?:['’]s)?\s+(?:process\s+)?(?:history|timeline)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExecutableHistory();
}
