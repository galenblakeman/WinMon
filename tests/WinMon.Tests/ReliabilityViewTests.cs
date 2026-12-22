using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ReliabilityViewTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void CoverageNamesEachGap()
    {
        var full = Log("Application", IncidentEventCoverageStatus.Complete, oldest: Start.AddDays(-1));
        Assert.Multiple(() =>
        {
            Assert.That(Text(full, full), Is.EqualTo(Strings.ReliabilityCovered));
            Assert.That(Text(full, Log("System", IncidentEventCoverageStatus.Complete, oldest: Start.AddDays(2))),
                Is.EqualTo(Strings.Format(Strings.ReliabilityLogStartsLater, "System",
                    Start.AddDays(2).ToLocalTime())));
            Assert.That(Text(Log("Application", IncidentEventCoverageStatus.TimedOut), full),
                Is.EqualTo(Strings.Format(Strings.ReliabilityLogTimedOut, "Application")));
            Assert.That(Text(Log("Application", IncidentEventCoverageStatus.Unreadable), full),
                Is.EqualTo(Strings.Format(Strings.ReliabilityLogUnreadable, "Application")));
            Assert.That(Text(full, Log("System", IncidentEventCoverageStatus.Complete)),
                Is.EqualTo(Strings.Format(Strings.ReliabilityLogEmpty, "System")));
            Assert.That(Text(full with { LimitReached = true }, full),
                Is.EqualTo(Strings.Format(Strings.ReliabilityLogLimited, "Application", 0)));
        });

        static string Text(WindowsLogEventResult application, WindowsLogEventResult system) =>
            FlightRecorderWindow.ReliabilityCoverageText(new(application, system), Start);
    }

    [Test]
    public void TabReadsTheChosenPeriodAndKeepsCrashesWithRejectedFields()
    {
        var spans = new List<int>();
        var window = new FlightRecorderWindow([])
        {
            ShowActivated = false,
            ReliabilityReader = (start, end, _) =>
            {
                spans.Add((int)Math.Round((end - start).TotalDays));
                return new(new([new(end.AddHours(-1), "Application Error", 1000, IncidentEventLevel.Error, "")],
                        new("Application", IncidentEventCoverageStatus.Complete), false, start),
                    Log("System", IncidentEventCoverageStatus.Complete, start));
            }
        };
        try
        {
            Show(window);
            Assert.That(spans, Is.Empty, "The logs are read only when the tab opens.");
            window.HistoryMode.SelectedIndex = 3;
            WaitForRows(window);
            Assert.That(window.ReliabilityList.Items.Cast<FlightRecorderWindow.ReliabilityRow>().Single().Title,
                Does.Contain(Strings.ReliabilityUnknownApp));
            Assert.That(window.ReliabilityCoverage.Text, Is.EqualTo(Strings.ReliabilityCovered));
            window.ReliabilityRange.SelectedIndex = 1;
            WaitForRows(window);
            Assert.That(spans, Is.EqualTo(new[] { 7, 30 }));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ReaderFailureIsNotShownAsNoProblems()
    {
        var window = new FlightRecorderWindow([])
        {
            ShowActivated = false,
            ReliabilityReader = (_, _, _) => throw new InvalidOperationException()
        };
        try
        {
            Show(window);
            window.HistoryMode.SelectedIndex = 3;
            WaitUntil(() => window.ReliabilityStatus.Text != Strings.FlightRecorderEventReading);
            Assert.That(window.ReliabilityStatus.Text, Is.EqualTo(Strings.ReliabilityUnavailable));
        }
        finally
        {
            window.Close();
        }
    }

    private static WindowsLogEventResult Log(string name, IncidentEventCoverageStatus status,
        DateTimeOffset? oldest = null) => new([], new(name, status), false, oldest);

    private static void Show(FlightRecorderWindow window)
    {
        window.Resources["Surface"] = Brushes.Black;
        window.Resources["Text"] = Brushes.White;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        window.Show();
    }

    private static void WaitForRows(FlightRecorderWindow window) =>
        WaitUntil(() => window.ReliabilityList.Items.Count > 0);

    private static void WaitUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        Assert.That(done(), Is.True);
    }
}
