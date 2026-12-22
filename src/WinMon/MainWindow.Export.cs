using System.Security;
using System.Windows;
using Microsoft.Win32;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    internal static readonly HashSet<Task> ExportWrites = [];

    private static async Task WhenExportsFinishAsync()
    {
        while (ExportWrites.Where(write => !write.IsCompleted).ToArray() is { Length: > 0 } running)
            await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing |
                                                       ConfigureAwaitOptions.ContinueOnCapturedContext);
    }

    // WPF requires a void event handler; file errors are shown in the dialog below.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;
        var choice = CsvExportOperations.Choose(InitialCsvExportKind(),
            SelectedSample is null && UsageView.ShowsSession ? null : UsageText.PeriodNote(CurrentUsageFrame()),
            this);
        if (choice is null || IsClosing) return;

        try
        {
            var save = new SaveFileDialog
            {
                Title = Strings.SaveCsv, Filter = Strings.ExportCsvFilter, DefaultExt = ".csv",
                AddExtension = true, OverwritePrompt = true, FileName = choice.FileName
            };
            if (CsvExportOperations.ShowSave(save, this) != true || IsClosing) return;

            var writeSnapshot = PrepareCsvWrite(choice, save.FileName);
            if (writeSnapshot is null)
            {
                MessageDialog.ShowNotice(this, Strings.ExportNoData, Strings.ExportCsv);
                return;
            }

            var write = Task.Run(writeSnapshot);
            ExportWrites.Add(write);
            try
            {
                await write;
                if (!IsClosing)
                    MessageDialog.ShowNotice(this, Strings.Format(Strings.ExportSaved, save.FileName),
                        Strings.ExportCsv);
            }
            finally
            {
                ExportWrites.Remove(write);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or SecurityException)
        {
            if (!IsClosing)
                MessageDialog.ShowNotice(this, Strings.Format(Strings.ExportFailed, ex.Message),
                    Strings.ExportCsv);
        }
    }

    private CsvExportKind InitialCsvExportKind()
    {
        return CompactMode ? CsvExportKind.ResourceHistory :
            UsageTab.IsChecked == true ? CsvExportKind.UsageTotals :
            ServicesTab.IsChecked == true ? CsvExportKind.Services :
            ConnectionsTab.IsChecked == true ? CsvExportKind.Connections :
            ProcessesTab.IsChecked == true ? CsvExportKind.ProcessSamples : CsvExportKind.ResourceHistory;
    }

    private Action? PrepareCsvWrite(CsvExportChoice choice, string path)
    {
        // Capture immutable snapshots on the UI thread, then write without blocking sampling or painting.
        var kind = choice.Kind;
        var samples = kind is CsvExportKind.ResourceHistory or CsvExportKind.ProcessSamples
            ? CsvExport.SelectSamples(Session.History.Samples,
                choice.ChartRange ? _preferences.EffectiveChartRange : null)
            : Array.Empty<MonitorSample>();
        var ledger = Session.Usage;
        var usageFrame = CurrentUsageFrame();
        var scopedUsage = SelectedSample is not null || !UsageView.ShowsSession;
        var period = CsvUsagePeriod(kind, scopedUsage, usageFrame);
        var apps = kind == CsvExportKind.UsageTotals ? ledger.Apps.ToArray() : [];
        var (since, busyTicks, notAttributedTicks) =
            (ledger.Since, ledger.MachineBusyTicks, ledger.NotAttributedCpuTicks);
        var start = CsvRangeStart(choice.ChartRange);
        var services = kind == CsvExportKind.Services
            ? Session.Services.Frames.Where(frame => ProcessRanking.Moment(frame.Sample) >= start).ToArray()
            : [];
        var connections = kind is CsvExportKind.Connections or CsvExportKind.NetworkTraffic
            ? Session.Connections.Captures.Where(capture => ProcessRanking.Moment(capture.Sample) >= start).ToArray()
            : [];
        if (!CsvHasData(kind, samples.Count, services.Length, connections.Length, scopedUsage, period))
            return null;
        return () => CsvExportOperations.Write(path, kind, samples, apps, since, busyTicks,
            notAttributedTicks, services, connections, period);
    }

    private static UsagePeriod? CsvUsagePeriod(CsvExportKind kind, bool scoped, UsageFrame usage)
    {
        return kind == CsvExportKind.UsageTotals && scoped && usage.Available && usage.Latest is { } latest
            ? new UsagePeriod(usage.Apps, usage.MachineBusyTicks, usage.NotAttributedTicks, usage.Since, latest,
                    usage.Complete)
                { Archived = usage.Archived, ActivityOnly = usage.Rolling }
            : null;
    }

    private double CsvRangeStart(bool chartRange)
    {
        return chartRange && Session.History.Samples.Count > 0
            ? ProcessRanking.Moment(Session.History.Samples[^1]) - _preferences.EffectiveChartRange
            : double.NegativeInfinity;
    }

    private static bool CsvHasData(CsvExportKind kind, int samples, int services, int connections,
        bool scopedUsage, UsagePeriod? period)
    {
        return kind switch
        {
            CsvExportKind.Services => services > 0,
            CsvExportKind.Connections or CsvExportKind.NetworkTraffic => connections > 0,
            CsvExportKind.UsageTotals => !scopedUsage || period is not null,
            _ => samples > 0
        };
    }
}