using System.Globalization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private static async Task VerifyFlightRecorderNavigationAsync(MainWindow fixture, FlightRecorderWindow recorder)
    {
        fixture.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();
        VerifyFlightRecorderEventEvidence(recorder);
        if (((GridView)recorder.Processes.View).Columns.Any(column =>
                column.Header is string header && header.Contains('{')))
            throw new InvalidOperationException(
                "Process column headings must not display unexpanded format placeholders.");
        if (fixture.OwnedWindows.OfType<FlightRecorderWindow>().Count() != 1 ||
            !ReferenceEquals(recorder.Selection,
                IncidentTimeline.Peak(fixture.Session.History.Samples, CaptureMetric.Cpu)))
            throw new InvalidOperationException("History must open one recorder and select the CPU peak.");
        recorder.Metric.SelectedIndex = 2;
        if (!ReferenceEquals(recorder.Selection,
                IncidentTimeline.Peak(fixture.Session.History.Samples, CaptureMetric.PrimaryDisk)))
            throw new InvalidOperationException("Changing the resource must select its peak.");
        recorder.Select(0);
        if (recorder.PreviousButton.IsEnabled || !recorder.NextButton.IsEnabled ||
            recorder.Changes.Text != Strings.FlightRecorderChangesUnavailable)
            throw new InvalidOperationException(
                "The first observation must not invent starts or allow stepping backward.");
        recorder.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!ReferenceEquals(recorder.Selection, fixture.Session.History.Samples[1]))
            throw new InvalidOperationException("Next must select the next recorded observation.");
        recorder.PeakButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void VerifyFlightRecorderEventEvidence(FlightRecorderWindow recorder)
    {
        if (recorder.Events.Items.Count == 0 || recorder.Graph.Markers.Count == 0 ||
            recorder.CrashSummaryGroups.Count != 2 || recorder.Crashes.Items.Count != 2 ||
            !recorder.EventCoverageTextValue.Contains("Application", StringComparison.Ordinal) ||
            !recorder.EventCoverageTextValue.Contains(Strings.FlightRecorderEventUnreadable,
                StringComparison.Ordinal) ||
            !recorder.EventCoverageTextValue.Contains(Strings.Format(Strings.FlightRecorderEventLimit, 2),
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "History events must use the synthetic reader, show coverage, and add timeline markers.");
    }

    private static MonitorSample VerifyFlightRecorderRefresh(MainWindow fixture, FlightRecorderWindow recorder)
    {
        var selectedBeforeRefresh = recorder.Selection;
        var coverageBeforeRefresh = recorder.Coverage.Text;
        var last = fixture.Session.History.Samples[^1];
        var incoming = last with
        {
            Timestamp = last.Timestamp.AddSeconds(1),
            MonotonicTimestamp = last.MonotonicTimestamp + Stopwatch.Frequency,
            TotalCpuPercent = 100,
            Resources = last.Resources with { DiskActivePercent = 100 },
            Processes = [.. last.Processes, new ProcessUsage(9000, 9000, "refresh-worker", 5)]
        };
        fixture.Session.Record(incoming, incoming);
        if (!ReferenceEquals(recorder.Selection, selectedBeforeRefresh) ||
            recorder.Coverage.Text != coverageBeforeRefresh)
            throw new InvalidOperationException("History must stay frozen until Refresh is requested.");
        recorder.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!ReferenceEquals(recorder.Selection, selectedBeforeRefresh) || recorder.Metric.SelectedIndex != 2 ||
            recorder.Coverage.Text == coverageBeforeRefresh ||
            fixture.OwnedWindows.OfType<FlightRecorderWindow>().Count() != 1)
            throw new InvalidOperationException(
                "Refresh must load current history in the same window and preserve the resource and retained selection.");
        recorder.PeakButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!ReferenceEquals(recorder.Selection, incoming) ||
            recorder.Processes.Items.Count != incoming.Processes.Count ||
            !recorder.Changes.Text.Contains("refresh-worker", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Refreshed peaks, contributors and lifecycle changes must use the latest observations.");
        if (recorder.ComparisonProcesses.Items.Count == 0 ||
            !recorder.ComparisonSummary.Text.Contains(Strings.FlightRecorderBefore, StringComparison.Ordinal) ||
            !recorder.ComparisonSummary.Text.Contains(Strings.FlightRecorderAfter, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "History comparison must show period averages and retained process changes.");
        return incoming;
    }

    private static async Task VerifyFlightRecorderIncidentAsync(FlightRecorderWindow recorder, MonitorSample incoming,
        string output)
    {
        var comparisonSamples = Enumerable.Range(0, 30)
            .Select(second => CreateFlightRecorderComparisonSample(incoming, second)).ToArray();
        recorder.Update(comparisonSamples);
        recorder.Select(15);
        var trafficOwner = new ProcessUsage(9200, 9200, "incident-download", 0)
            { ImagePath = @"C:\fixture\incident-download.exe" };
        var traffic = comparisonSamples.Select(sample => new ConnectionCapture(sample, null, [trafficOwner],
            new ProcessNetworkFrame(sample.MonotonicTimestamp, Stopwatch.Frequency,
                    ProcessNetworkQuality.Provisional, [
                        new(9200, 9200, 1000, 2000,
                            sample == comparisonSamples[15] ? 800_000 : 100_000, 20_000)
                    ])
                { Owners = [trafficOwner] })).ToArray();
        recorder.Update(comparisonSamples, traffic: traffic);
        recorder.Metric.SelectedIndex = 4;
        recorder.Select(15);
        var incidentPath = Path.Combine(output, "history-roundtrip.wmincident");
        var saveStarted = false;
        var saveFinished = false;
        recorder.SaveStarted += _ =>
        {
            saveStarted = true;
            if (recorder.SaveButton.IsEnabled || recorder.OpenButton.IsEnabled || recorder.RefreshButton.IsEnabled)
                throw new InvalidOperationException("Incident file controls must be disabled during save.");
        };
        recorder.SaveFinished += _ => saveFinished = true;
        await recorder.SaveRecordingAsync(incidentPath, 0);
        if (!saveStarted || !saveFinished)
            throw new InvalidOperationException(
                "Incident saves must participate in the owner's export shutdown tracking.");
        recorder.Update([]);
        await recorder.OpenRecordingAsync(incidentPath);
        VerifyReopenedIncident(recorder, comparisonSamples[15].Timestamp);
        await VerifyInvalidIncidentPreservesRecordingAsync(recorder, output);
        recorder.SelectEventForFixture(recorder.EventMappings.Single(item => item.ObservationIndex is null));
        if (!recorder.SelectedEvent.Text.Contains(Strings.FlightRecorderEventBetweenObservations,
                StringComparison.Ordinal))
            throw new InvalidOperationException("A between-observation event must keep its selected details visible.");
    }

    private static void VerifyReopenedIncident(FlightRecorderWindow recorder, DateTimeOffset expectedTimestamp)
    {
        var contributor = recorder.Processes.Items.Count > 0
            ? recorder.Processes.Items[0] as FlightRecorderWindow.ProcessContributor
            : null;
        if (recorder.Selection?.Timestamp != expectedTimestamp || recorder.Metric.SelectedIndex != 4 ||
            !recorder.Source.Text.Contains("history-roundtrip.wmincident", StringComparison.Ordinal) ||
            contributor?.Name != "incident-download" ||
            recorder.ComparisonProcesses.Items.Count == 0 || !recorder.SaveButton.IsEnabled)
            throw new InvalidOperationException(
                "Saved incidents must reopen at the selected network observation with actual traffic leaders and comparison data.");
    }

    private static async Task VerifyInvalidIncidentPreservesRecordingAsync(FlightRecorderWindow recorder, string output)
    {
        var loadedSelection = recorder.Selection;
        var loadedSource = recorder.Source.Text;
        var invalidPath = Path.Combine(output, "invalid.wmincident");
        File.WriteAllText(invalidPath, "invalid incident");
        try
        {
            await recorder.OpenRecordingAsync(invalidPath);
            throw new InvalidOperationException("Invalid incident input must be rejected.");
        }
        catch (InvalidDataException)
        {
        }

        if (!ReferenceEquals(recorder.Selection, loadedSelection) || recorder.Source.Text != loadedSource ||
            !recorder.SaveButton.IsEnabled || !recorder.OpenButton.IsEnabled || !recorder.RefreshButton.IsEnabled)
            throw new InvalidOperationException(
                "A failed open must preserve the displayed incident and restore its controls.");
    }

    private async Task CaptureFlightRecorderLayoutsAsync(MainWindow fixture, FlightRecorderWindow recorder,
        string output,
        CancellationToken cancellationToken)
    {
        recorder.ConfigureEventsSidebar(false, fixture.Preferences.HistoryEventsRatio);
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            WindowTheme.Apply(recorder);
            var saveDialog = new FlightRecorderSaveDialog(recorder.SelectedTime.Text) { Owner = recorder };
            try
            {
                saveDialog.Show();
                await CaptureGalleryWindowAsync(saveDialog,
                    Path.Combine(output, $"flight-recorder-save-{theme.ToLowerInvariant()}.png"), cancellationToken);
            }
            finally
            {
                saveDialog.Close();
            }

            foreach (var width in new[] { 1000d, 620d })
            {
                await CaptureRecorderLayoutAsync(recorder, output, theme, width, cancellationToken);
                await CaptureRecorderSidebarAsync(recorder, output, theme, width, cancellationToken);
                await CaptureRecorderMomentAsync(recorder, output, theme, width, cancellationToken);
                await CaptureRecorderTrendsAsync(recorder, output, theme, width, cancellationToken);
            }

            recorder.Width = 3000;
            recorder.Height = 760;
            recorder.HistoryMode.SelectedIndex = 1;
            recorder.TrendRange.SelectedIndex = 0;
            recorder.TrendMetric.SelectedIndex = 1;
            recorder.UpdateLayout();
            await CaptureGalleryVisualAsync(recorder,
                Path.Combine(output,
                    $"flight-recorder-trends-24-hour-wide-{theme.ToLowerInvariant()}-3000-content.png"), 1,
                cancellationToken);
            recorder.TrendMetric.SelectedIndex = 0;
            recorder.HistoryMode.SelectedIndex = 0;
        }
    }

    private async Task CaptureRecorderLayoutAsync(FlightRecorderWindow recorder, string output, string theme,
        double width, CancellationToken cancellationToken)
    {
        recorder.Width = width;
        recorder.Height = width == 620 ? 540 : 760;
        recorder.Crashes.SelectedIndex = 0;
        recorder.Events.SelectedIndex = 0;
        recorder.ComparisonProcesses.SelectedIndex = 0;
        recorder.UpdateLayout();
        var refreshHost = (FrameworkElement)recorder.RefreshButton.Parent;
        var refreshRight = recorder.RefreshButton.TranslatePoint(
            new Point(recorder.RefreshButton.ActualWidth, 0), refreshHost).X;
        if (recorder.ComparisonProcesses.ActualHeight < 40 || recorder.Events.ActualHeight < 40 ||
            recorder.Graph.ActualHeight < 100 ||
            recorder.Events.TranslatePoint(new Point(0, recorder.Events.ActualHeight), recorder.DetailPanels)
                .Y > recorder.DetailPanels.ActualHeight + 1 ||
            recorder.PeakButton.TranslatePoint(new Point(recorder.PeakButton.ActualWidth, 0), recorder).X >
            recorder.ActualWidth ||
            Math.Abs(refreshRight - refreshHost.ActualWidth) > 1 ||
            recorder.RefreshButton.TranslatePoint(new Point(), recorder).Y > 75)
        {
            await CaptureGalleryWindowAsync(recorder,
                Path.Combine(output, "flight-recorder-layout-failure.png"), cancellationToken);
            throw new InvalidOperationException(
                $"History controls and process list must remain usable at minimum size: list={recorder.ComparisonProcesses.ActualHeight}, events={recorder.Events.ActualHeight}, graph={recorder.Graph.ActualHeight}, rows={string.Join(',', ((Grid)recorder.Content).RowDefinitions.Select(row => row.ActualHeight))}.");
        }

        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output, $"flight-recorder-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        await CaptureHistorySidebarContentAsync(recorder,
            Path.Combine(output,
                $"flight-recorder-sidebar-expanded-{theme.ToLowerInvariant()}-{width:0}-content.png"),
            cancellationToken);
    }

    private async Task CaptureRecorderSidebarAsync(FlightRecorderWindow recorder, string output, string theme,
        double width, CancellationToken cancellationToken)
    {
        var selectedEvent = recorder.Events.SelectedItem;
        var selection = recorder.Selection;
        var expandedWidth = recorder.Views.ActualWidth;
        if (recorder.EventsSidebar.TranslatePoint(new Point(), recorder).X <=
            recorder.Views.TranslatePoint(new Point(), recorder).X)
            throw new InvalidOperationException("History events must be right of process details.");
        // Exercise focus recovery and UI Automation disclosure through the same button users invoke.
        recorder.Events.Focus();
        recorder.EventsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        recorder.UpdateLayout();
        var peer = UIElementAutomationPeer.CreatePeerForElement(recorder.EventsToggle)!;
        var disclosure = (IExpandCollapseProvider)peer.GetPattern(
            PatternInterface.ExpandCollapse);
        if (!recorder.EventsCollapsed || recorder.EventsBody.IsVisible || recorder.EventsDivider.IsVisible ||
            !recorder.EventsToggle.IsKeyboardFocused || recorder.Views.ActualWidth <= expandedWidth + 100 ||
            disclosure.ExpandCollapseState != ExpandCollapseState.Collapsed ||
            !ReferenceEquals(recorder.Selection, selection) ||
            !ReferenceEquals(recorder.Events.SelectedItem, selectedEvent))
            throw new InvalidOperationException(
                "Collapsing events must reclaim width, preserve selection and recover focus.");
        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output, $"flight-recorder-collapsed-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        await CaptureHistorySidebarContentAsync(recorder,
            Path.Combine(output,
                $"flight-recorder-sidebar-collapsed-{theme.ToLowerInvariant()}-{width:0}-content.png"),
            cancellationToken);
        disclosure.Expand();
        recorder.UpdateLayout();
        if (recorder.EventsCollapsed || !recorder.EventsBody.IsVisible ||
            Math.Abs(recorder.Views.ActualWidth - expandedWidth) > 1 ||
            !ReferenceEquals(recorder.Events.SelectedItem, selectedEvent))
            throw new InvalidOperationException("Expanding events must restore the pane width and selection.");
    }

    private async Task CaptureRecorderMomentAsync(FlightRecorderWindow recorder, string output, string theme,
        double width, CancellationToken cancellationToken)
    {
        recorder.Views.SelectedIndex = 1;
        recorder.Processes.SelectedIndex = 0;
        recorder.UpdateLayout();
        if (recorder.Processes.ActualHeight < 40)
            throw new InvalidOperationException(
                "Selected-moment contributors must remain available in their tab.");
        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output, $"flight-recorder-moment-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        ((ListViewItem)recorder.Processes.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output, $"flight-recorder-moment-focused-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        recorder.RefreshButton.Focus();
        recorder.Views.SelectedIndex = 0;
    }

    private async Task CaptureRecorderTrendsAsync(FlightRecorderWindow recorder, string output, string theme,
        double width, CancellationToken cancellationToken)
    {
        var trendNow = DateTimeOffset.UtcNow;
        var trendEnd = new DateTimeOffset(trendNow.UtcDateTime.AddTicks(
            -(trendNow.UtcDateTime.Ticks % TimeSpan.TicksPerMinute)));
        var trendBuckets = Enumerable.Range(0, ResourceTrendArchive.RetainedMinutes).Select(index =>
        {
            var value = 20 + index % 55;
            var minute = trendEnd.AddMinutes(index - ResourceTrendArchive.RetainedMinutes + 1);
            var peak = index % 721 == 0 || minute == trendEnd.AddMinutes(-1) ? 99 : value + 2;
            return new ResourceTrendBucket(minute,
                index is 3_600 or 7_200
                    ? new Dictionary<ResourceTrendMetric, ResourceTrendValue>()
                    : new Dictionary<ResourceTrendMetric, ResourceTrendValue>
                    {
                        [ResourceTrendMetric.Cpu] = new(value * 60, 60, value - 2, peak, "",
                                ResourceTrendBreak.None)
                            { PeakUtcTicks = minute.AddSeconds(9).UtcTicks },
                        [ResourceTrendMetric.MemoryBytes] = new((8 + index / 630d) * 1_073_741_824 * 60, 60,
                            0, 32d * 1_073_741_824, "", ResourceTrendBreak.None),
                        [ResourceTrendMetric.MemoryPercent] = new((25 + index / 201.6) * 60, 60, 0, 100, "",
                            ResourceTrendBreak.None),
                        [ResourceTrendMetric.CommitUtilizationPercent] =
                            new(76 * 60, 60, 65, 93, "", ResourceTrendBreak.None)
                                { PeakUtcTicks = minute.AddSeconds(20).UtcTicks },
                        [ResourceTrendMetric.PagingReadsPerSecond] =
                            new(14 * 60, 60, 0, 120, "", ResourceTrendBreak.None)
                                { PeakUtcTicks = minute.AddSeconds(32).UtcTicks },
                        [ResourceTrendMetric.Receive] = new(index * 100_000d, 60, index * 1_500, index * 1_800,
                            "Ethernet", ResourceTrendBreak.None),
                        [ResourceTrendMetric.Send] = new(index * 50_000d, 60, index * 700, index * 900,
                            "Ethernet", ResourceTrendBreak.None),
                        [ResourceTrendMetric.PrimaryDiskLatency] = new(180, 60, 1, index % 721 == 0 ? 45 : 6,
                                "C:", ResourceTrendBreak.None)
                            { DeviceLabel = "C:", PeakUtcTicks = minute.AddSeconds(9).UtcTicks }
                    })
            {
                NetworkProbes = index is 3600 or 7200
                    ? null
                    :
                    [
                        new("router.example", 4, index % 721 < 4 ? 1 : 0, 0, 24, 9),
                        new("remote.example", 3, index % 719 < 7 || minute == trendEnd.AddMinutes(-1) ? 1 : 0,
                            1, 204, 88)
                    ]
            };
        }).ToArray();
        var trend = new ResourceTrendArchiveState(3, trendEnd, trendBuckets);
        recorder.UpdateTrends(trend);
        recorder.HistoryMode.SelectedIndex = 1;
        recorder.TrendRange.SelectedIndex = 1;
        recorder.UpdateLayout();
        recorder.SelectTrendMinuteForFixture(trendEnd.AddMinutes(-1));
        if (recorder.TrendGraph.ActualHeight < 100 ||
            !recorder.TrendSelection.Text.Contains(99d.ToString("F1") + "%", StringComparison.Ordinal) ||
            recorder.TrendSelection.Text.Contains(Strings.FlightRecorderTrendNoReading,
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Longer trends must render its selected minute and preserve chart space.");
        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output, $"flight-recorder-trends-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        foreach (var (label, name) in new[]
                 {
                     (Strings.FlightRecorderTrendPhysicalMemory, "memory"),
                     (Strings.FlightRecorderTrendCommitUtilization, "commit"),
                     (Strings.DetailPagingReads, "paging"),
                     (Strings.Network, "network")
                 })
        {
            recorder.TrendMetric.SelectedItem = label;
            recorder.UpdateLayout();
            await CaptureGalleryWindowAsync(recorder,
                Path.Combine(output, $"flight-recorder-trends-{name}-{theme.ToLowerInvariant()}-{width:0}.png"),
                cancellationToken);
        }

        recorder.TrendMetric.SelectedItem =
            CaptureReportText.MetricName(CaptureMetric.PrimaryDiskLatency, new ResourceSample());
        recorder.UpdateLayout();
        if (!recorder.TrendSelection.Text.Contains(" ms", StringComparison.Ordinal))
            throw new InvalidOperationException("Disk response trend must show milliseconds.");
        VerifyMachineTrendCapture(recorder, theme, width);
        await CaptureGalleryWindowAsync(recorder,
            Path.Combine(output,
                $"flight-recorder-trends-disk-latency-{theme.ToLowerInvariant()}-{width:0}.png"),
            cancellationToken);
        recorder.TrendMetric.SelectedIndex = 0;
        var recorded = trendBuckets.Count(bucket => bucket.Values.Count > 0 && bucket.StartUtc < trendEnd &&
                                                    bucket.StartUtc.AddMinutes(1) > trendEnd.AddDays(-7));
        if (recorder.TrendExportBuckets().Length != recorded || !recorder.ExportTrends.IsEnabled)
            throw new InvalidOperationException("Longer trends must export every minute with readings.");
        if (width == 620) await CaptureGermanTrendsAsync(recorder, trend, output, theme, cancellationToken);
        recorder.HistoryMode.SelectedIndex = 0;
    }

    private async Task CaptureGermanTrendsAsync(FlightRecorderWindow recorder, ResourceTrendArchiveState trend,
        string output, string theme, CancellationToken cancellationToken)
    {
        var culture = Strings.Culture;
        try
        {
            Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
            recorder.UpdateTrends(trend);
            recorder.UpdateLayout();
            await CaptureGalleryWindowAsync(recorder,
                Path.Combine(output, $"flight-recorder-trends-{theme.ToLowerInvariant()}-620-de.png"),
                cancellationToken);
        }
        finally
        {
            Strings.SetCulture(culture);
            recorder.UpdateTrends(trend);
        }
    }

    private static void VerifyMachineTrendCapture(FlightRecorderWindow recorder, string theme, double width)
    {
        if (theme != "Light" || width != 620) return;
        recorder.ConfigureTrendSources(defaultToMachine: true);
        recorder.UpdateLayout();
        if (!recorder.ShowsMachineTrends || !recorder.TrendSource.IsVisible ||
            !recorder.TrendSelection.Text.Contains(" ms", StringComparison.Ordinal))
            throw new InvalidOperationException("History must render the selected machine trend.");
    }

    private async Task CaptureEmptyFlightRecorderAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var empty = new FlightRecorderWindow([]) { Owner = fixture };
        IReadOnlyList<MonitorSample> refreshSamples = [];
        empty.RefreshRequested += (_, _) => empty.Update(refreshSamples);
        try
        {
            empty.Show();
            VerifyEmptyRecorderNavigation(empty);
            await CaptureGalleryWindowAsync(empty, Path.Combine(output, "flight-recorder-empty.png"),
                cancellationToken);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme };
                fixture.ApplyTheme();
                WindowTheme.Apply(empty);
                await CaptureGalleryWindowAsync(empty,
                    Path.Combine(output, $"flight-recorder-empty-{theme.ToLowerInvariant()}.png"),
                    cancellationToken);
            }

            refreshSamples = [fixture.Session.History.Samples[^1]];
            empty.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ReferenceEquals(empty.Selection, refreshSamples[0]) || !empty.PeakButton.IsEnabled ||
                empty.Processes.Items.Count == 0)
                throw new InvalidOperationException("Refresh must populate an initially empty recorder.");
            var replacement = refreshSamples[0] with { Timestamp = refreshSamples[0].Timestamp.AddMinutes(1) };
            refreshSamples = [replacement];
            empty.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ReferenceEquals(empty.Selection, replacement))
                throw new InvalidOperationException(
                    "Refresh must select the current peak when the old observation expired.");
            refreshSamples = [];
            empty.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VerifyEmptyRecorderDetails(empty);
        }
        finally
        {
            empty.Close();
        }
    }

    private static void VerifyEmptyRecorderNavigation(FlightRecorderWindow recorder)
    {
        if (recorder.Selection is not null || recorder.PeakButton.IsEnabled || recorder.NextButton.IsEnabled ||
            recorder.PreviousButton.IsEnabled || recorder.Coverage.Text != Strings.FlightRecorderEmpty)
            throw new InvalidOperationException("Empty history needs an explanation and disabled navigation.");
        if (recorder.Crashes.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("An empty history must not show a crash summary.");
    }

    private static void VerifyEmptyRecorderDetails(FlightRecorderWindow recorder)
    {
        if (recorder.Selection is not null || recorder.Processes.Items.Count != 0 || recorder.Readings.Text.Length != 0 ||
            recorder.Changes.Text.Length != 0 || recorder.ComparisonSummary.Text.Length != 0 ||
            recorder.ComparisonProcesses.Items.Count != 0 ||
            recorder.PeakButton.IsEnabled || recorder.Coverage.Text != Strings.FlightRecorderEmpty)
            throw new InvalidOperationException(
                "Refreshing to empty history must clear previous readings, contributors and changes.");
    }

    private async Task CaptureLifecycleFlightRecorderAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var initial = fixture.Session.History.Samples[0];
        var idle = Enumerable.Range(0, 80)
            .Select(i => new ProcessUsage(8000 + i, 8000 + i, $"fixture-{i}", 0, (ulong)(100 + i))).ToArray();
        var before = initial with { Processes = [.. initial.Processes, .. idle], CompactedProcesses = 0 };
        var after = before with
        {
            Timestamp = before.Timestamp.AddSeconds(1),
            MonotonicTimestamp = before.MonotonicTimestamp + Stopwatch.Frequency,
            Processes = [.. initial.Processes, .. idle.Skip(1), new ProcessUsage(8100, 8100, "fixture-helper", 0, 1)]
        };
        var usage = new UsageHistory();
        usage.Add(before);
        usage.Add(after);
        MonitorSample[] retained = [ProcessRetention.Compact(before), ProcessRetention.Compact(after)];
        if (retained[1].CompactedProcesses == 0)
            throw new InvalidOperationException("The lifecycle fixture must omit idle processes from chart history.");
        var lifecycle = new FlightRecorderWindow(retained, IncidentTimeline.CaptureChanges(retained, usage))
            { Owner = fixture };
        try
        {
            lifecycle.Show();
            lifecycle.Select(1);
            if (!lifecycle.Changes.Text.Contains("fixture-0", StringComparison.Ordinal) ||
                !lifecycle.Changes.Text.Contains("fixture-helper", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Full Usage inventories must reveal starts/stops even when chart processes are compacted.");
            await CaptureGalleryWindowAsync(lifecycle, Path.Combine(output, "flight-recorder-process-changes.png"),
                cancellationToken);
        }
        finally
        {
            lifecycle.Close();
        }
    }

    private static MonitorSample CreateFlightRecorderComparisonSample(MonitorSample incoming, int second)
    {
        return incoming with
        {
            Timestamp = incoming.Timestamp.AddSeconds(second),
            MonotonicTimestamp = incoming.MonotonicTimestamp + second * Stopwatch.Frequency,
            TotalCpuPercent = second < 10 ? 10 : second < 20 ? 80 : 20,
            Resources = incoming.Resources with
            {
                DiskActivePercent = second < 10 ? 10 : second < 20 ? 90 : 15,
                LinkBitsPerSecond = 100_000_000,
                ReceiveBytesPerSecond = second < 10 ? 100_000 : second < 20 ? 800_000 : 120_000,
                SendBytesPerSecond = 20_000
            },
            Processes =
            [
                new ProcessUsage(9000, 9000, "comparison-worker", second < 10 ? 5 : second < 20 ? 70 : 10,
                    100_000_000, second < 10 ? 1_000_000 : second < 20 ? 12_000_000 : 2_000_000)
            ]
        };
    }
}
