using System.Globalization;
using System.IO;
using System.Windows;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    /// <summary>Recorded background traffic: both bar scales, the setup prompt, themes and German at minimum width.</summary>
    private async Task CaptureConnectionsBackgroundAsync(MainWindow fixture, ConnectionsView view, string output,
        CancellationToken cancellationToken)
    {
        var preferences = fixture.Preferences;
        var culture = Strings.Culture;
        try
        {
            fixture.Width = 1200;
            view.TrafficPeriod.SelectedIndex = 6;
            RequireConnectionsScenario(view.ShowsBackground && fixture.Preferences.ConnectionBackgroundHours == 24,
                "Choosing a background period must switch the view and save the choice.");
            fixture.SetBackgroundTrafficForFixture(BackgroundTrafficExample(24));
            view.BackgroundTraffic.Rows.SelectedItem = view.BackgroundTraffic.DisplayedRows[0];
            RequireConnectionsScenario(view.BackgroundTraffic.DisplayedRows[^1].IsOther &&
                                       view.SelectionName.Text == view.BackgroundTraffic.DisplayedRows[0].Name,
                "Other apps must come last and the action bar must follow the selected app.");
            foreach (var theme in new[] { "Light", "Dark" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme };
                fixture.ApplyTheme();
                await CaptureDiagnosticWindowAsync(fixture,
                    Path.Combine(output, $"connections-background-{theme.ToLowerInvariant()}.png"), cancellationToken);
            }

            view.TrafficPeriod.SelectedIndex = 7;
            fixture.SetBackgroundTrafficForFixture(BackgroundTrafficExample(168) with
            {
                Issue = "networkServiceUpdateRequired"
            });
            Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
            fixture.Width = fixture.MinWidth;
            await CaptureDiagnosticWindowAsync(fixture,
                Path.Combine(output, "connections-background-german-narrow.png"), cancellationToken);
            var period = view.TrafficPeriod.TransformToAncestor(view)
                .TransformBounds(new Rect(view.TrafficPeriod.RenderSize));
            RequireConnectionsScenario(period.Width > 0 && period.Right <= view.ActualWidth,
                "The period selector must fit at minimum width.");
            Strings.SetCulture(culture);

            fixture.SetBackgroundTrafficForFixture(new BackgroundTrafficFrame(168,
                new BackgroundAppTrafficResult(new AppTrafficPeriod([], 0, 0, 0, null, null),
                    DateTimeOffset.UtcNow.AddHours(-168), DateTimeOffset.UtcNow, false, 0, 0, 0),
                "backgroundCollectionNotInstalled"));
            fixture.Width = 1200;
            RequireConnectionsScenario(view.BackgroundTraffic.SetupButton.Visibility == Visibility.Visible &&
                                       view.BackgroundTraffic.DisplayedRows.Count == 0,
                "Missing background collection must offer its settings.");
            await CaptureDiagnosticWindowAsync(fixture, Path.Combine(output, "connections-background-setup.png"),
                cancellationToken);
        }
        finally
        {
            Strings.SetCulture(culture);
            view.TrafficPeriod.SelectedIndex = 1;
            fixture.Preferences = preferences;
            fixture.ApplyTheme();
            fixture.RefreshVisiblePresentation();
        }
    }

    private static BackgroundTrafficFrame BackgroundTrafficExample(int hours)
    {
        var now = DateTimeOffset.UtcNow;
        var end = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerHour, TimeSpan.Zero).AddHours(1);
        var since = end.AddHours(-hours);
        (string Path, string Name, double Receive, double Send, int Phase)[] apps =
        [
            (Environment.ProcessPath ?? @"C:\WinMon.exe", "WinMon.exe", 42e6, 3e6, 5),
            (@"C:\Program Files\Cloud Sync\sync.exe", "sync.exe", 9e6, 61e6, 11),
            (@"C:\Windows\System32\svchost.exe", "svchost.exe", 14e6, 1.2e6, 2),
            (AppTrafficArchive.OtherAppsKey, "", 2e6, 0.4e6, 8)
        ];
        // Six hours without power each day leave a gap, and apps are idle for part of the time.
        var recorded = Enumerable.Range(0, hours).Where(i => i % 24 is < 14 or >= 20).Select(i =>
            new AppTrafficHour(since.AddHours(i), Math.Min(3600, (now - since.AddHours(i)).TotalSeconds), i == 3,
                apps.Where(app => (i + app.Phase) % 9 < 6).Select(app =>
                {
                    var factor = 0.15 + Math.Abs(Math.Sin((i + app.Phase) * 0.7));
                    return new AppTrafficApp(app.Path, app.Name, (long)(app.Receive * factor), (long)(app.Send * factor));
                }).ToArray())).ToArray();
        var archive = AppTrafficArchive.Restore(new AppTrafficArchiveState(1, recorded),
            ProcessIdentityPolicy.Windows.Comparer);
        return new BackgroundTrafficFrame(hours,
            new BackgroundAppTrafficResult(archive.Query(since, now.AddTicks(1)), since, now, true, 1, 1, 0));
    }
}
