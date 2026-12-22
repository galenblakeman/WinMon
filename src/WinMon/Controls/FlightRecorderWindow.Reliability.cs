using System.ComponentModel;
using System.Globalization;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Controls;

internal partial class FlightRecorderWindow
{
    private CancellationTokenSource? _reliabilityRead;

    /// <summary>Reads the Windows logs for one period on a worker thread. Without it the tab says they are unavailable.</summary>
    internal Func<DateTimeOffset, DateTimeOffset, CancellationToken, ReliabilityEventResult>? ReliabilityReader
    {
        get;
        set;
    }

    internal sealed record ReliabilityRow(ReliabilityKind Kind, string Title, string Time, string Detail)
    {
        public string Label => string.Join(" · ", new[] { Title, Time, Detail }.Where(text => text.Length > 0));
    }

    private async void OnReliabilityRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryMode?.SelectedIndex == 3) await RefreshReliabilityAsync();
    }

    private async Task RefreshReliabilityAsync()
    {
        CancelReliabilityRead();
        ReliabilityList.ItemsSource = null;
        ReliabilityCoverage.Text = "";
        ReliabilityStatus.Text = Strings.FlightRecorderEventReading;
        using var cancellation = new CancellationTokenSource();
        _reliabilityRead = cancellation;
        var token = cancellation.Token;
        var end = DateTimeOffset.UtcNow;
        var start = end.AddDays(ReliabilityRange.SelectedIndex == 1 ? -30 : -7);
        try
        {
            if (ReliabilityReader is not { } read)
            {
                ReliabilityStatus.Text = Strings.ReliabilityUnavailable;
                return;
            }

            var (rows, result) = await Task.Run(() =>
            {
                var events = read(start, end, token);
                return (ReliabilityHistory.Build(events.Application.Events.Concat(events.System.Events), start, end),
                    events);
            }, token);
            if (cancellation.IsCancellationRequested) return;
            ShowReliability(rows, result, start);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
                                       or UnauthorizedAccessException)
        {
            if (!cancellation.IsCancellationRequested) ReliabilityStatus.Text = Strings.ReliabilityUnavailable;
        }
        finally
        {
            if (ReferenceEquals(_reliabilityRead, cancellation)) _reliabilityRead = null;
        }
    }

    private void ShowReliability(IReadOnlyList<ReliabilityEntry> entries, ReliabilityEventResult result,
        DateTimeOffset start)
    {
        ReliabilityList.ItemsSource = entries.Select(ReliabilityText).ToArray();
        ReliabilityStatus.Text = entries.Count == 0
            ? Strings.ReliabilityNone
            : Strings.Format(Strings.ReliabilitySummary, Count(ReliabilityKind.AppCrash),
                Count(ReliabilityKind.AppHang), Count(ReliabilityKind.UnexpectedShutdown),
                Count(ReliabilityKind.DiskError) + Count(ReliabilityKind.FileSystemError));
        ReliabilityCoverage.Text = ReliabilityCoverageText(result, start);

        int Count(ReliabilityKind kind) => entries.Count(entry => entry.Kind == kind);
    }

    /// <summary>States every way in which the logs fall short of the period, or that they cover all of it.</summary>
    internal static string ReliabilityCoverageText(ReliabilityEventResult result, DateTimeOffset start)
    {
        var gaps = new[] { result.Application, result.System }.SelectMany(log => LogGaps(log, start)).ToArray();
        return gaps.Length == 0 ? Strings.ReliabilityCovered : string.Join(Environment.NewLine, gaps);
    }

    private static IEnumerable<string> LogGaps(WindowsLogEventResult log, DateTimeOffset start)
    {
        var name = log.Coverage.Log;
        if (log.LimitReached)
            yield return Strings.Format(Strings.ReliabilityLogLimited, name, log.Events.Count);
        else if (log.Coverage.Status == IncidentEventCoverageStatus.TimedOut)
            yield return Strings.Format(Strings.ReliabilityLogTimedOut, name);
        else if (log.Coverage.Status != IncidentEventCoverageStatus.Complete)
            yield return Strings.Format(Strings.ReliabilityLogUnreadable, name);
        else if (log.OldestRetainedEvent is null)
            yield return Strings.Format(Strings.ReliabilityLogEmpty, name);
        if (log.OldestRetainedEvent is { } oldest && oldest > start)
            yield return Strings.Format(Strings.ReliabilityLogStartsLater, name, oldest.ToLocalTime());
    }

    private static ReliabilityRow ReliabilityText(ReliabilityEntry entry)
    {
        var item = entry.Event;
        var kind = entry.Kind switch
        {
            ReliabilityKind.AppCrash => Strings.ReliabilityAppCrash,
            ReliabilityKind.AppHang => Strings.ReliabilityAppHang,
            ReliabilityKind.UnexpectedShutdown => Strings.ReliabilityShutdown,
            ReliabilityKind.DiskError => Strings.ReliabilityDisk,
            _ => Strings.ReliabilityFileSystem
        };
        var time = item.Timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        if (entry.Kind is not (ReliabilityKind.AppCrash or ReliabilityKind.AppHang))
        {
            var message = item.Message.Length > 0 ? item.Message : $"{item.Provider} {item.EventId}";
            return new ReliabilityRow(entry.Kind, kind, time, entry.Kind == ReliabilityKind.UnexpectedShutdown
                ? Strings.ReliabilityRestartTime + " · " + message
                : message);
        }

        // Fields that failed validation are not shown, but the failure still counts.
        if (item.CrashSignature is not { } signature)
            return new ReliabilityRow(entry.Kind, kind + " · " + Strings.ReliabilityUnknownApp, time, "");
        var detail = signature.ApplicationVersion;
        if (signature.Module is { } module)
        {
            var named = CrashExceptionText.Name(signature.ExceptionCode);
            var code = CrashGroups.Hex(signature.ExceptionCode) + (named is null ? "" : $" ({named})");
            detail = string.Join(" · ", detail, module, code);
        }

        return new ReliabilityRow(entry.Kind, kind + " · " + signature.Application, time, detail);
    }

    private void CancelReliabilityRead() => _reliabilityRead?.Cancel();
}
