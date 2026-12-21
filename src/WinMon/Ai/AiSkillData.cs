using System.Globalization;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiSkillData
{
    private const int Top = 5;

    internal static string? LivePerformance(MonitorSample? sample, DateTimeOffset now, bool viewPaused,
        AiSkillMetric metric, Action<AiLead>? addLead = null)
    {
        if (sample is null || !AiCurrentReadings.IsFresh(sample, now)) return null;
        var readings = AiCurrentReadings.Capture(sample, now, viewPaused);
        var sort = metric switch
        {
            AiSkillMetric.Memory => ProcessSort.Memory,
            AiSkillMetric.Io => ProcessSort.Io,
            AiSkillMetric.Gpu => ProcessSort.Gpu,
            AiSkillMetric.Threads => ProcessSort.Threads,
            AiSkillMetric.Handles => ProcessSort.Handles,
            _ => ProcessSort.Cpu
        };
        var processes = UsageLedger.IsValid(sample)
            ? ProcessRanking.Rank([sample], sort: sort).Processes
            : [];
        if (readings is null && processes.Count == 0) return null;
        var lines = new List<string>
        {
            Strings.AiLivePerformance,
            readings?.ToDisplayText() ?? Strings.Format(Strings.AiReadingsAt, Timestamp(sample.Timestamp))
        };
        if (processes.Count == 0) return string.Join("\n", lines);
        addLead?.Invoke(new(null, sort == ProcessSort.Cpu ? CaptureMetric.ApplicationCpu : null, processes[0].Name));
        var label = metric switch
        {
            AiSkillMetric.Memory => Strings.ResidentMemory,
            AiSkillMetric.Io => Strings.ReadWriteIO,
            AiSkillMetric.Gpu => Strings.GPU,
            AiSkillMetric.Threads => Strings.Threads,
            AiSkillMetric.Handles => Strings.Handles,
            _ => Strings.CPU
        };
        lines.Add($"{Strings.ProcessesTab} · {Strings.Format(Strings.ActivityTopCountFormat, Top)} · " +
                  Strings.Format(Strings.RankedByMetric, label));
        lines.AddRange(processes.Take(Top).Select(process =>
        {
            var name = string.IsNullOrWhiteSpace(process.AppName) ? process.Name : process.AppName;
            var value = metric switch
            {
                AiSkillMetric.Memory => process.WorkingSetBytes is { } bytes ? UsageText.Bytes(bytes) : Strings.MissingReading,
                AiSkillMetric.Io => process.IoBytesPerSecond is { } rate ? UsageText.Bytes(rate) + "/s" : Strings.MissingReading,
                AiSkillMetric.Gpu => Percent(process.GpuPercent),
                AiSkillMetric.Threads => process.ThreadCount?.ToString("N0", CultureInfo.CurrentCulture) ?? Strings.MissingReading,
                AiSkillMetric.Handles => process.HandleCount?.ToString("N0", CultureInfo.CurrentCulture) ?? Strings.MissingReading,
                _ => Percent(process.ObservedCpuPercent)
            };
            return $"{PublicName(name)} · {label}: {value}";
        }));
        return string.Join("\n", lines);
    }

    internal static string? AppUsage(UsageLedger ledger, DateTimeOffset? latest, UsageArchive? archive,
        DateTimeOffset now, AiSkillMetric metric, AiUsagePeriod period, string? application = null, DateOnly? usageDate = null,
        Action<AiReplyChart>? addChart = null, Action<AiLead>? addLead = null)
    {
        if (metric == AiSkillMetric.Memory) return null;
        IReadOnlyList<AppUsage> apps;
        string coverage;
        if (period == AiUsagePeriod.Session && usageDate is null)
        {
            apps = ledger.Apps;
            coverage = latest is { } observed && observed >= ledger.Since
                ? $"{Strings.UsageSessionScope} · {Timestamp(ledger.Since)} – {Timestamp(observed)}"
                : Strings.Format(Strings.UsageReportSince, ledger.Since.ToLocalTime().DateTime);
        }
        else
        {
            if (archive is null) return null;
            var today = archive.CalendarDate(now);
            var (oldest, newest) = archive.RetainedDates;
            if (usageDate is { } day && (oldest is null || day < oldest || day > newest || day > today) ||
                period == AiUsagePeriod.CalendarDate && usageDate is null)
                return null;
            var (first, last) = usageDate is { } date ? (date, date) : CalendarRange(today, period);
            var (window, observedSeconds) = archive.Query(first, last);
            if (observedSeconds <= 0) return null;
            apps = window.Apps;
            coverage = Strings.Format(Strings.UsageArchivePeriodNote,
                first.ToDateTime(TimeOnly.MinValue), last.ToDateTime(TimeOnly.MinValue)) + "\n" +
                Strings.Format(Strings.UsageArchiveObserved, observedSeconds) + $" ({archive.TimeZoneId})";
        }

        return FormatAppUsage(apps, coverage, metric, application, addChart, addLead);
    }

    internal static string? RecentAppUsage(UsageHistory history, DateTimeOffset now, AiSkillMetric metric,
        string? application = null, RollingUsageArchive? archive = null, Action<AiReplyChart>? addChart = null,
        int minutes = 24 * 60, Action<AiLead>? addLead = null)
    {
        if (metric == AiSkillMetric.Memory) return null;
        archive?.Capture(history, now);
        var window = archive?.Query(now, minutes);
        var end = archive is null ? now : RollingUsageArchive.CompletedMinuteEnd(now);
        var start = end.AddMinutes(-minutes);
        window ??= history.QueryRecordedWindow(start, end);
        if (window is null) return null;
        var requested = RecentUsageCoverage(start, end, window.ObservedSeconds);
        var recorded = Strings.Format(Strings.HistoryCoverageLine, Strings.AiAppUsage,
            UsageText.Duration(window.Latest - window.Since), $"{Timestamp(window.Since)} – {Timestamp(window.Latest)}");
        var coverage = window.Complete ? $"{recorded}\n{requested}" : $"{recorded}\n{requested}\n{Strings.UsagePeriodPartial}";
        return FormatAppUsage(window.Apps, coverage, metric, application, addChart, addLead);
    }

    internal static string RecentUsageCoverage(DateTimeOffset start, DateTimeOffset end, double observedSeconds) =>
        $"{Strings.Format(Strings.AiHistoryWindow, Timestamp(start), Timestamp(end))}\n" +
        AiHistorySkill.FormatDurationCoverage(end - start, Math.Max(0, (end - start).TotalSeconds - observedSeconds));

    private static string? FormatAppUsage(IReadOnlyList<AppUsage> apps, string coverage, AiSkillMetric metric,
        string? application, Action<AiReplyChart>? addChart, Action<AiLead>? addLead)
    {
        var sort = metric switch
        {
            AiSkillMetric.Io => UsageSort.Io,
            AiSkillMetric.Gpu => UsageSort.GpuTime,
            _ => UsageSort.CpuTime
        };
        // The overflow row combines unrelated executables and cannot identify any one app.
        var observedApps = apps.Where(app => app.Key != UsageLedger.OtherAppsKey && (application is not null
            ? MatchesApplication(application, app.Name, UsageText.DisplayName(app))
            : metric switch
        {
            AiSkillMetric.Io => app.IoBytes > 0,
            AiSkillMetric.Gpu => app.GpuSeconds > 0,
            _ => app.CpuTicks > 0
        })).ToArray();
        var ranked = UsageQuery.Select(observedApps, (int)sort, "", false, Top, UsageText.DisplayName);
        if (ranked.Count == 0)
            return application is null ? null : $"{Strings.AiAppUsage}\n{coverage}\n{Strings.AiUsageUnavailable}";
        addLead?.Invoke(new(null, sort == UsageSort.CpuTime ? CaptureMetric.ApplicationCpu : null, ranked[0].Name));
        if (addChart is not null)
        {
            var chartMetric = metric switch
            {
                AiSkillMetric.Io => AiChartMetric.AppIo,
                AiSkillMetric.Gpu => AiChartMetric.AppGpuTime,
                _ => AiChartMetric.AppCpuTime
            };
            var points = ranked.Select(app => new AiChartPoint(metric switch
            {
                AiSkillMetric.Io => app.IoBytes,
                AiSkillMetric.Gpu => app.GpuSeconds ?? double.NaN,
                _ => (double)app.CpuTicks / TimeSpan.TicksPerSecond
            }, Label: PublicName(UsageText.DisplayName(app))))
                .Where(point => double.IsFinite(point.Value) && point.Value >= 0).ToArray();
            if (points.Length > 0) addChart(new(chartMetric, coverage, points));
        }
        var label = metric switch
        {
            AiSkillMetric.Io => Strings.IO,
            AiSkillMetric.Gpu => Strings.UsageGpuTime,
            _ => Strings.UsageCpuTime
        };
        var lines = new List<string> { Strings.AiAppUsage, coverage };
        if (application is null || observedApps.Length > Top)
            lines.Add($"{Strings.Format(Strings.ActivityTopCountFormat, Top)} · {Strings.Format(Strings.RankedByMetric, label)}");
        lines.AddRange(ranked.Select(app =>
        {
            var value = metric switch
            {
                AiSkillMetric.Io => UsageText.Bytes(app.IoBytes),
                AiSkillMetric.Gpu => app.GpuSeconds is { } seconds
                    ? UsageText.Duration(TimeSpan.FromSeconds(seconds)) : Strings.Unavailable,
                _ => UsageText.CpuTime(app.CpuTicks)
            };
            return $"{PublicName(UsageText.DisplayName(app))} · {label}: {value}";
        }));
        return string.Join("\n", lines);
    }

    private static (DateOnly First, DateOnly Last) CalendarRange(DateOnly today, AiUsagePeriod period) => period switch
    {
        AiUsagePeriod.Today => (today, today),
        AiUsagePeriod.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
        AiUsagePeriod.ThisWeek => (today.AddDays(-((7 + (int)today.DayOfWeek -
            (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek) % 7)), today),
        AiUsagePeriod.LastSevenDays => (today.AddDays(-6), today),
        _ => throw new ArgumentOutOfRangeException(nameof(period))
    };

    internal static string Timestamp(DateTimeOffset at) =>
        at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    private static string Percent(double? value) =>
        value is { } percent ? Strings.Format(Strings.PercentOneDecimal, percent) : Strings.MissingReading;
    internal static string PublicName(string name) =>
        string.Concat(name.Select(character => char.IsControl(character) ? ' ' : character));

    internal static bool MatchesApplication(string application, params string[] names)
    {
        static string Normalize(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4] : name;

        var query = Normalize(application.Trim().Trim('"', '\'', '“', '”'));
        return query.Length > 0 && names.Any(name =>
            Normalize(name.Trim()).Equals(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Running processes for one PID, or for a name matched like Processes search.</summary>
    internal static ProcessUsage[] MatchProcesses(string? application, int? processId, IReadOnlyList<ProcessUsage> processes)
    {
        if (processId is { } pid) return processes.Where(process => process.ProcessId == pid).ToArray();
        if (string.IsNullOrWhiteSpace(application)) return [];
        var query = application.Length > 4 && application.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? application[..^4] : application;
        return ProcessSearch.Filter(processes, query).Where(process => process.ProcessId > 0).ToArray();
    }
}
