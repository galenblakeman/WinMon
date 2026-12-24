using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiFindsSavedIncidentsByRecordedDateAndMetric()
    {
        var at = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        SaveAiIncident(_directory, "private-name", at, CaptureMetric.Cpu, 87);
        SaveAiIncident(_directory, "gpu", at.AddHours(1), CaptureMetric.Gpu, 54);
        SaveAiIncident(_directory, "next-day", at.AddDays(1), CaptureMetric.Cpu, 45);
        File.WriteAllText(Path.Combine(_directory, "broken.wmincident"), "private contents");

        const string prompt = "Find saved CPU incidents yesterday";
        var request = AiDataIntent.IdentifyRequests(prompt).Single();
        var query = AiQuestionRange.Resolve(request, prompt, at.AddDays(1), TimeZoneInfo.Utc)?.SavedIncidents;
        Assert.That(query, Is.Not.Null);
        var result = AiSavedIncidents.Read(_directory, query!, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.That(result.HasData, Is.True);
        Assert.That(result.Text, Does.Contain("2026-12-18 12:00:00").And.Contain("87.0%")
            .And.Contain(Strings.Format(Strings.AiIncidentUnreadable, 1))
            .And.Not.Contain("54.0%").And.Not.Contain("45.0%").And.Not.Contain("private"));
    }

    [TestCase("CPU", CaptureMetric.Cpu, CaptureMetric.ApplicationCpu)]
    [TestCase("memory", CaptureMetric.Memory, CaptureMetric.ServiceMemory)]
    [TestCase("memory commit", CaptureMetric.Memory, CaptureMetric.CommitUtilizationPercent)]
    [TestCase("paging reads", CaptureMetric.Memory, CaptureMetric.PagingReadsPerSecond)]
    [TestCase("network", CaptureMetric.Network, CaptureMetric.ApplicationNetwork)]
    public void AskAiFindsSavedIncidentsByTheirActualTrigger(string resource, CaptureMetric savedMetric, CaptureMetric trigger)
    {
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var matching = SaveAiIncident(_directory, "matches", at, savedMetric, 87, triggerMetric: trigger);
        var unrelated = SaveAiIncident(_directory, "unrelated", at.AddMinutes(1), CaptureMetric.CpuTemperature, 80);
        var query = AiSavedIncidents.Resolve($"Find saved {resource} incidents", at.AddHours(1), TimeZoneInfo.Utc);
        Assert.That(query, Is.Not.Null);
        var search = AiSavedIncidents.Read(_directory, query!.Value.SavedIncidents!, TimeZoneInfo.Utc, default);
        Assert.That(search.Text, Does.Contain(AiSavedIncidents.IdFor(new(matching, File.GetLastWriteTimeUtc(matching))))
            .And.Not.Contain(AiSavedIncidents.IdFor(new(unrelated, File.GetLastWriteTimeUtc(unrelated)))));
    }

    [Test]
    public void AskAiInspectsOnlyRequestedIncidentPage()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "private-timeline.wmincident");
        var observations = Enumerable.Range(0, 17).Select(i =>
            new IncidentObservation(new MonitorSample(at.AddSeconds(i), i + 20, [], 0), null, [], null, null)).ToArray();
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations, CaptureMetric.Cpu, 12).Save(path);
        var id = AiSavedIncidents.IdFor(new(path, File.GetLastWriteTimeUtc(path)));
        var prompt = $"Inspect incident #{id} page 2";
        Assert.That(AiDataIntent.Identify(prompt).Sources, Is.EqualTo(AiDataSources.SavedIncidents));
        var query = AiSavedIncidents.Resolve(prompt, DateTimeOffset.UtcNow, TimeZoneInfo.Utc)!.Value.SavedIncidents!;
        var result = AiSavedIncidents.Read(_directory, query, TimeZoneInfo.Utc, default);
        Assert.That(result.HasData, Is.True);
        Assert.That(result.Text, Does.Contain("16–17 / 17").And.Contain("35.0%").And.Contain("36.0%")
            .And.Not.Contain("20.0%").And.Not.Contain("private-timeline"));
        Assert.That(AiSavedIncidents.Read(_directory, query with { DetailPage = 3 }, TimeZoneInfo.Utc, default).HasData, Is.False);
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiComparesLatestMatchingSavedIncidentsOnlyAfterCloudApproval()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var old = SaveAiIncident(_directory, "old-private", at.AddMinutes(-10), CaptureMetric.Cpu, 11);
        SaveAiIncident(_directory, "new-private", at.AddMinutes(10), CaptureMetric.Cpu, 91);
        SaveAiIncident(_directory, "middle-private", at, CaptureMetric.Cpu, 52);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(1));
        SaveAiIncident(_directory, "gpu-private", at.AddMinutes(15), CaptureMetric.Gpu, 99);

        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var descriptor = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) visible.TrySetResult();
        };
        descriptor.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            var pending = window.AskAi.AskAiAsync("Compare the last two saved CPU incidents", new AiClient(http, http), _ => "key");
            TestDispatcher.Run(() => Task.WhenAny(visible.Task, pending));
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
            Assert.That(handler.Payloads, Is.Empty);
            var preview = panel.ReadingValues.Text;
            Assert.That(preview, Does.Contain("52.0%").And.Contain("91.0%")
                .And.Contain(Strings.FlightRecorderDuring).And.Contain(Strings.Format(Strings.AiIncidentCoverage, 1, 1, 0))
                .And.Not.Contain("11.0%").And.Not.Contain("99.0%").And.Not.Contain("private"));
            Assert.That(preview.IndexOf("52.0%", StringComparison.Ordinal), Is.LessThan(preview.IndexOf("91.0%", StringComparison.Ordinal)));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestDispatcher.Run(() => pending);
            Assert.That(handler.Payloads.Single(), Does.Contain("91.0%").And.Not.Contain("private"));
            Assert.That(panel.Lines[^1].WinMonData, Is.EqualTo(preview));
        }
        finally
        {
            descriptor.RemoveValueChanged(panel.ReadingPreview, observe);
        }
    }

    [TestCase("“Analyze incident #F021BB58”")]
    [TestCase("Analyze incident #F021BB58“")]
    [TestCase("‘Analyze incident #F021BB58.’")]
    [TestCase("“Analyze incident #F021BB58”.")]
    public void AskAiResolvesQuotedIncidentAnalysis(string prompt)
    {
        var request = AiDataIntent.IdentifyRequests(prompt).Single();
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.SavedIncidents));
        var query = AiQuestionRange.Resolve(request, prompt, DateTimeOffset.UtcNow, TimeZoneInfo.Utc)?.SavedIncidents;
        Assert.That(query?.AnalysisId, Is.EqualTo("F021BB58"));
    }

    [TestCase("")]
    [TestCase("”")]
    [SetCulture("en-US")]
    public void AskAiAnalyzesOnlyTheRequestedIncidentAfterCloudApproval(string trailingQuote)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var path = SaveAiIncident(_directory, "private-name", at, CaptureMetric.Cpu, 87);
        SaveAiIncident(_directory, "unrelated", at.AddMinutes(10), CaptureMetric.Cpu, 99);
        var id = AiSavedIncidents.IdFor(new(path, File.GetLastWriteTimeUtc(path)));
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var descriptor = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) visible.TrySetResult();
        };
        descriptor.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            var pending = window.AskAi.AskAiAsync($"Analyze incident #{id}{trailingQuote}", client, _ => "key");
            TestDispatcher.Run(() => Task.WhenAny(visible.Task, pending));
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
            Assert.That(panel.ReadingValues.Text, Does.Contain($"#{id}").And.Contain("87.0%")
                .And.Contain(Strings.FlightRecorderEvents).And.Contain(Strings.AiNetworkReliability)
                .And.Not.Contain("99.0%").And.Not.Contain("private-name"));
            Assert.That(handler.Payloads, Is.Empty);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestDispatcher.Run(() => pending);
            Assert.That(handler.Payloads.Single(), Does.Contain("87.0%").And.Not.Contain("private-name"));

            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
            TestDispatcher.Run(() => window.AskAi.AskAiAsync($"Analyze incident #{id}", client, UnexpectedProviderKey));
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiIncidentSelectionUnavailable));
            Assert.That(handler.Payloads, Has.Count.EqualTo(1));
        }
        finally
        {
            descriptor.RemoveValueChanged(panel.ReadingPreview, observe);
        }
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiUsesTheChosenMetricForExactlyTwoSavedIncidents()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        SaveAiIncident(_directory, "first-private", at, CaptureMetric.Cpu, 87, committed: 63);
        SaveAiIncident(_directory, "second-private", at, CaptureMetric.Gpu, 54, committed: 76);
        SaveAiIncident(_directory, "unrelated-private", at.AddMinutes(10), CaptureMetric.Cpu, 99, committed: 98);
        var search = AiSavedIncidents.Read(_directory, new(5, false, "", null), TimeZoneInfo.Utc, CancellationToken.None).Text;
        var first = FindIncidentId("87.0%");
        var second = FindIncidentId("54.0%");
        var pair = new AiIncidentPair(first[1..], second[1..]);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);

        TestDispatcher.Run(() => window.AskAi.AskAiAsync($"Compare incident {first} and {second}", client, _ => "key"));
        Assert.That(handler.Payloads, Is.Empty);
        var choice = panel.Lines[^1].Text;
        Assert.That(choice, Does.Contain(Strings.AiIncidentDifferentMetrics).And.Contain(first).And.Contain(second)
            .And.Contain(Strings.Format(Strings.AiIncidentCommonMetrics, "cpu, memory commit")).And.Not.Contain("99.0%"));

        var conversation = window.AskAi.ConversationForFixture;
        var stored = JsonSerializer.Serialize(conversation.Select(AiSavedMessage.From).ToArray());
        var restored = JsonSerializer.Deserialize<AiSavedMessage[]>(stored)!.Select(message => message.Restore()).ToArray();
        Assert.That(restored[^1].IncidentMetricChoice, Is.EqualTo(pair).Or.EqualTo(new AiIncidentPair(pair.Second, pair.First)));
        Assert.That(JsonSerializer.Serialize(restored[^1]), Does.Not.Contain("IncidentMetricChoice"));
        window.AskAi.ConversationForFixture = restored;

        TestDispatcher.Run(() => window.AskAi.AskAiAsync("Use GPU", client, UnexpectedProviderKey));
        Assert.That(handler.Payloads, Is.Empty);
        Assert.That(panel.Lines[^1].Text,
            Does.Contain(Strings.AiIncidentMetricUnavailable)
                .And.Contain(Strings.Format(Strings.AiIncidentCommonMetrics, "cpu, memory commit")));

        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var descriptor = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) visible.TrySetResult();
        };
        descriptor.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            var pending = window.AskAi.AskAiAsync("Use memory commit", client, _ => "key");
            TestDispatcher.Run(() => Task.WhenAny(visible.Task, pending));
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
            Assert.That(handler.Payloads, Is.Empty);
            var preview = panel.ReadingValues.Text;
            Assert.That(preview, Does.Contain(Strings.FlightRecorderTrendCommitUtilization)
                .And.Contain("Average 63.0%").And.Contain("Average 76.0%").And.Contain(first).And.Contain(second)
                .And.Not.Contain("98.0%").And.Not.Contain("private"));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestDispatcher.Run(() => pending);
            Assert.That(handler.Payloads.Single(), Does.Contain("76.0%").And.Not.Contain("private"));
        }
        finally
        {
            descriptor.RemoveValueChanged(panel.ReadingPreview, observe);
        }

        string FindIncidentId(string value) => search.Split('\n')
            .Single(line => line.StartsWith('#') && line.Contains(value, StringComparison.Ordinal)).Split(' ')[0];
    }

    [TestCase("Find saved incidents today", "2026-12-18")]
    [TestCase("Find saved incidents from yesterday", "2026-12-17")]
    [TestCase("List incidents on 2026-12-10", "2026-12-10")]
    [TestCase("List incidents on 2026-12-19", null)]
    [TestCase("List incidents on 2026-13-40", null)]
    [TestCase("List incidents page 0", null)]
    [TestCase("List incidents page 999", null)]
    public void AskAiIncidentSearchAcceptsOnlyPastDaysAndRealPages(string prompt, string? day)
    {
        // 02:00 UTC on December 19 is still December 18 in this zone.
        var zone = TimeZoneInfo.CreateCustomTimeZone("Incident fixture", TimeSpan.FromHours(-6), "Fixture", "Fixture");
        var query = AiSavedIncidents.Resolve(prompt, new(2026, 12, 19, 2, 0, 0, TimeSpan.Zero), zone)?.SavedIncidents;
        Assert.That(query?.Day?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(day));
        Assert.That(query is null, Is.EqualTo(day is null));
    }

    [Test]
    public void AskAiReportsAnUnavailableIncidentFolder()
    {
        Directory.CreateDirectory(_directory);
        var file = Path.Combine(_directory, "not-a-folder");
        File.WriteAllText(file, "");
        Assert.That(AiSavedIncidents.Read(file, new(5, false, "", null), TimeZoneInfo.Utc, default),
            Is.EqualTo(new AiSavedIncidentReadout(Strings.SavedIncidentsFolderUnavailable, false)));
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiStopsReadingSavedIncidentsWrittenBeforeAFullPage()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        SaveAiIncident(_directory, "first", at, CaptureMetric.Cpu, 87);
        SaveAiIncident(_directory, "second", at.AddMinutes(1), CaptureMetric.Cpu, 54);
        var older = Path.Combine(_directory, "older.wmincident");
        File.WriteAllText(older, "unreadable");
        File.SetLastWriteTimeUtc(older, at.UtcDateTime.AddHours(-1));

        var result = AiSavedIncidents.Read(_directory, new(2, false, "", null), TimeZoneInfo.Utc, default);

        Assert.That(result.Text, Does.Contain("87.0%").And.Contain("54.0%")
            .And.Not.Contain(Strings.Format(Strings.AiIncidentUnreadable, 1)));
    }

    [Test]
    public void AskAiSpecificIncidentComparisonRejectsStaleOrDuplicateIds()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var firstPath = SaveAiIncident(_directory, "first", at, CaptureMetric.Cpu, 87);
        SaveAiIncident(_directory, "second", at.AddMinutes(1), CaptureMetric.Gpu, 54);
        var list = AiSavedIncidents.Read(_directory, new(5, false, "", null), TimeZoneInfo.Utc, CancellationToken.None);
        var ids = list.Text.Split('\n').Where(line => line.StartsWith('#')).Select(line => line.Split(' ')[0]).ToArray();
        Assert.That(AiSavedIncidents.Resolve($"Compare incident {ids[0]} and {ids[0]} using CPU", at, TimeZoneInfo.Utc), Is.Null);
        var range = AiSavedIncidents.Resolve($"Compare incident {ids[0]} and {ids[1]} using CPU", at, TimeZoneInfo.Utc);
        Assert.That(range?.SavedIncidents?.ComparisonMetric, Is.EqualTo(CaptureMetric.Cpu));
        File.SetLastWriteTimeUtc(firstPath, DateTime.UtcNow.AddMinutes(10));
        var stale = AiSavedIncidents.Read(_directory, range!.Value.SavedIncidents!, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.That(stale, Is.EqualTo(new AiSavedIncidentReadout(Strings.AiIncidentSelectionUnavailable, false)));
    }

    [Test]
    public void AskAiCanFindAndCompareIncidentsBeyondTheFirstSearchPage()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        for (var index = 0; index < 7; index++)
            SaveAiIncident(_directory, $"capture-{index}", at.AddMinutes(index), CaptureMetric.Cpu, 41 + index);

        var range = AiSavedIncidents.Resolve("Find saved incidents page 2", at.AddHours(1), TimeZoneInfo.Utc);
        Assert.That(range?.SavedIncidents?.Page, Is.EqualTo(2));
        var search = AiSavedIncidents.Read(_directory, range!.Value.SavedIncidents!, TimeZoneInfo.Utc, CancellationToken.None);
        var ids = search.Text.Split('\n').Where(line => line.StartsWith('#')).Select(line => line.Split(' ')[0]).ToArray();
        Assert.That(ids, Has.Length.EqualTo(2));
        var comparison = AiSavedIncidents.Resolve($"Compare {ids[0]} with {ids[1]} using CPU", at.AddHours(1), TimeZoneInfo.Utc);
        Assert.That(comparison, Is.Not.Null);
        var summary = AiSavedIncidents.Read(_directory, comparison!.Value.SavedIncidents!, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.That(summary.HasData, Is.True);
        Assert.That(summary.Text, Does.Contain("41.0%").And.Contain("42.0%").And.Not.Contain("47.0%"));
    }

    private static string SaveAiIncident(string folder, string name, DateTimeOffset at, CaptureMetric metric, double value,
        ulong? committed = null, CaptureMetric? triggerMetric = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".wmincident");
        var sample = new MonitorSample(at, value, [], 0)
        {
            Resources = new()
            {
                GpuPercent = metric == CaptureMetric.Gpu ? value : null, CommittedBytes = committed,
                CommitLimitBytes = committed is null ? null : 100UL
            }
        };
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(sample, null, [], null, null)], metric, 0)
        {
            Trigger = new IncidentTrigger(triggerMetric ?? metric, 10, 1, value, "", null, null)
        }.Save(path);
        return path;
    }
}
