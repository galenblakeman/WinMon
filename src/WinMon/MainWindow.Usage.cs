using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    // The rolling archive changes once a minute; summing 24 hours of it on every tick would be wasted work.
    private (DateTimeOffset End, DateTimeOffset? Sampled, int Hours, RollingUsageArchive Source, object? Language,
        UsageFrame Frame)? _rollingUsageFrame;

    private void InitializeUsage()
    {
        Session.LiveSampleRecorded += RecordDailyUsage;
        UsageView.GetArchiveToday = () =>
            _usageArchive?.CalendarDate(UsageArchiveClock.GetUtcNow()).ToDateTime(TimeOnly.MinValue)
            ?? DateTime.Today;
        UsageView.PeriodChanged += RefreshPresentation;
        UsageView.SettingsChanged += settings => _preferences = _preferences with
        {
            UsageSortColumn = (int)settings.Sort, UsageAppsOnly = settings.AppsOnly
        };
        UsageView.CopyRequested += CopyProcessDetails;
        UsageView.PropertiesRequested += (name, details) =>
        {
            var app = UsageView.SelectedApp;
            Action? popOut = app is null || app.Key == UsageLedger.OtherAppsKey ? null : () =>
                OpenPopOutMonitor(PopOutTarget.ForApp(app.Key, UsageText.DisplayName(app), app.Name));
            new ServicePropertiesWindow(name, details, CopyProcessDetails, popOut) { Owner = this }.ShowDialog();
        };
        UsageView.ResetRequested += ResetUsage;
        UsageView.CanShowInProcesses = app => app.Running > 0 || LastActiveSample(app) is not null;
        UsageView.ShowInProcessesRequested += ShowUsageInProcesses;
    }

    private static UsageListSettings UsageSettings(MonitorPreferences preferences)
    {
        return new UsageListSettings(preferences.TopProcessCount, (UsageSort)preferences.UsageSortColumn,
            preferences.UsageAppsOnly);
    }

    private void RefreshUsage()
    {
        // The compact strip hides the Usage tab as well.
        if (UsageTab.IsChecked != true || CompactMode) return;
        UsageView.RefreshArchiveCalendar();
        var frame = CurrentUsageFrame();
        var apps = frame.Apps;
        UpdateActivityPair(UsageView.UsageCounts, UsageView.UsageTotalValue, UsageView.UsageActiveValue,
            frame.Available ? (uint)apps.Count : null,
            frame.Available && !frame.Archived ? (uint)apps.Count(app => app.Running > 0) : null,
            Strings.ActivityTotal, Strings.ActivityActive, ref _usageCounts);
        UsageView.Update(frame);
    }

    internal UsageFrame CurrentUsageFrame()
    {
        if (SelectedSample is null && UsageView.RollingHours > 0)
            return RollingUsageFrame(UsageView.RollingHours);
        if (SelectedSample is null && UsageView.ArchiveDays > 0)
            return ArchivedUsageFrame();
        if (SelectedSample is { } selected)
        {
            var period = Session.History.Samples.Contains(selected)
                ? Session.UsageHistory.Query(selected, _preferences.EffectiveChartRange)
                : null;
            return period is null
                ? new UsageFrame([], 0, 0, selected.Timestamp, selected.Timestamp, true, false, false)
                : new UsageFrame(period.Apps, period.MachineBusyTicks, period.NotAttributedTicks,
                    period.Since, period.Latest, true, period.Complete);
        }

        var ledger = Session.Usage;
        return new UsageFrame(ledger.Apps, ledger.MachineBusyTicks, ledger.NotAttributedCpuTicks,
            ledger.Since, (Session.LatestFull ?? Session.Latest)?.Timestamp, false)
        {
            GrowingProcesses = _memoryGrowth.Growers.Count
        };
    }

    private UsageFrame ArchivedUsageFrame()
    {
        var last = DateOnly.FromDateTime(UsageView.ArchiveDate);
        var result = _usageArchive?.Query(last.AddDays(1 - UsageView.ArchiveDays), last);
        var period = result?.Period;
        return new UsageFrame(period?.Apps ?? [], period?.MachineBusyTicks ?? 0, period?.NotAttributedTicks ?? 0,
            period?.Since ?? DateTimeOffset.Now, period?.Latest, true, false, _usageArchive is not null)
        {
            Archived = true,
            Notice = _usageArchiveError || _usageArchiveWrite.IsFaulted
                ? Strings.UsageArchiveError
                : Strings.Format(Strings.UsageArchiveObserved, result?.ObservedSeconds ?? 0) + " (" +
                  _usageArchive?.TimeZoneId + ")"
        };
    }

    private UsageFrame RollingUsageFrame(int hours)
    {
        var now = UsageArchiveClock.GetUtcNow();
        var end = RollingUsageArchive.CompletedMinuteEnd(now);
        // A minute is saved once a sample lands after it, which can be a tick later than the clock reaches its end.
        DateTimeOffset? sampled = Session.Latest is { } latest
            ? RollingUsageArchive.CompletedMinuteEnd(latest.Timestamp) : null;
        if (_rollingUsageFrame is { } cached && cached.End == end && cached.Sampled == sampled &&
            cached.Hours == hours && ReferenceEquals(cached.Source, _rollingUsage) &&
            Equals(cached.Language, Strings.Culture)) return cached.Frame;

        _rollingUsage.Capture(Session.UsageHistory, now);
        var period = _rollingUsage.Query(now, hours * 60);
        var start = end.AddHours(-hours);
        var frame = new UsageFrame(period is null ? [] : DescribeRollingApps(period.Apps, start), 0, 0,
            period?.Since ?? start, period?.Latest ?? end, true, false, period is not null)
        {
            Archived = true, Rolling = true,
            Notice = !_rollingUsageWritable || _usageArchiveError
                ? Strings.UsageArchiveError
                : period is null
                    ? Strings.Format(Strings.UsageRollingUnavailable, hours)
                    : Strings.Format(Strings.UsageRollingNote, hours, end.ToLocalTime().DateTime,
                        Math.Floor(period.ObservedSeconds / 60))
        };
        _rollingUsageFrame = (end, sampled, hours, _rollingUsage, Strings.Culture, frame);
        return frame;
    }

    /// <summary>Saved minutes hold names and amounts; the daily archive knows the same executables' details.</summary>
    private AppUsage[] DescribeRollingApps(IReadOnlyList<AppUsage> apps, DateTimeOffset start)
    {
        var comparer = ProcessIdentityPolicy.Windows.Comparer;
        var daily = _usageArchive?.Query(_usageArchive.CalendarDate(start),
            _usageArchive.CalendarDate(UsageArchiveClock.GetUtcNow())).Period.Apps ?? Session.Usage.Apps;
        var known = daily.ToDictionary(app => app.Key, comparer);
        return apps.Select(app =>
        {
            // The key is the executable path whenever Windows allowed reading it, and the process name otherwise.
            var path = Path.IsPathFullyQualified(app.Key) ? app.Key : "";
            return known.TryGetValue(app.Key, out var details)
                ? app with
                {
                    ImagePath = path, Publisher = details.Publisher, IsApp = details.IsApp,
                    LastActive = details.LastActive is { } active && active.Timestamp >= start ? active : null
                }
                : app with { ImagePath = path };
        }).ToArray();
    }

    private void ResetUsage()
    {
        if (SelectedSample is not null || !UsageView.ShowsSession) return;
        if (!MessageDialog.Confirm(this, Strings.UsageResetConfirm, Strings.UsageResetTotals,
                Strings.UsageResetTotals)) return;
        Session.Usage.Reset(DateTimeOffset.Now);
        RefreshPresentation();
    }

    /// <summary>The exact sample an exited app was last active in, while it is still in history.</summary>
    private MonitorSample? LastActiveSample(AppUsage app)
    {
        if (app.LastActive is not { } key) return null;
        var samples = Session.History.Samples;
        for (var i = samples.Count - 1; i >= 0; i--)
            if (key.Matches(samples[i]))
                return samples[i];
        return null;
    }

    /// <summary>
    /// Select the app's executable group in Processes by identity, not by search text: live while it runs,
    /// otherwise Capture at the sample it was last active in.
    /// </summary>
    internal void ShowUsageInProcesses(AppUsage app)
    {
        var moment = app.Running > 0 ? SelectedSample : LastActiveSample(app);
        if (app.Running == 0 && moment is null)
        {
            // The sample can expire between opening the menu and choosing the item.
            MessageDialog.ShowNotice(this, Strings.UsageNotInHistory, Strings.UsageShowInProcesses);
            return;
        }

        SelectedSample = moment;
        ProcessesTab.IsChecked = true;
        RefreshPresentation();
        Processes.ShowGroup(new ProcessUsage(0, 0, app.Name, 0)
            { ImagePath = app.ImagePath, AppName = app.AppName, Publisher = app.Publisher });
        RefreshPresentation();
    }
}
