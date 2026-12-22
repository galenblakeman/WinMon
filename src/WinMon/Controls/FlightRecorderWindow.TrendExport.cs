using System.Globalization;
using System.Security;
using System.Windows;
using Microsoft.Win32;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

internal partial class FlightRecorderWindow
{
    private bool _exportingTrends;

    /// <summary>The retained minutes in the selected source and range. Minutes without readings are not included.</summary>
    internal ResourceTrendBucket[] TrendExportBuckets()
    {
        if (_trends is not { } trends) return [];
        var start = trends.EndUtc - SelectedTrendRange;
        return trends.Buckets.Where(bucket => bucket.StartUtc < trends.EndUtc &&
                                              bucket.StartUtc.AddMinutes(1) > start && bucket.Values.Count > 0)
            .ToArray();
    }

    // WPF requires a void event handler; file errors are shown in the dialog below.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    private async void OnExportTrends(object sender, RoutedEventArgs e)
    {
        if (_exportingTrends) return;
        // Copy the frozen buckets first: a refresh may replace the snapshot while the save dialog is open.
        var buckets = TrendExportBuckets();
        if (buckets.Length == 0)
        {
            MessageDialog.ShowNotice(this, Strings.ExportNoData, Strings.ExportCsv);
            return;
        }

        var sensors = _temperatureChartsEnabled;
        var days = TrendRange.SelectedIndex == 1 ? "7d" : "24h";
        var save = new SaveFileDialog
        {
            Title = Strings.SaveCsv, Filter = Strings.ExportCsvFilter, DefaultExt = ".csv",
            AddExtension = true, OverwritePrompt = true,
            FileName = $"winmon-trends-{days}-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv"
        };
        _exportingTrends = true;
        ExportTrends.IsEnabled = false;
        try
        {
            if (CsvExportOperations.ShowSave(save, this) != true || _closed) return;
            var path = save.FileName;
            var write = Task.Run(() => CsvExport.WriteTrends(path, buckets, sensors));
            SaveStarted?.Invoke(write);
            try
            {
                await write;
            }
            finally
            {
                SaveFinished?.Invoke(write);
            }

            if (!_closed) MessageDialog.ShowNotice(this, Strings.Format(Strings.ExportSaved, path), Strings.ExportCsv);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or SecurityException)
        {
            if (!_closed)
                MessageDialog.ShowNotice(this, Strings.Format(Strings.ExportFailed, ex.Message), Strings.ExportCsv);
        }
        finally
        {
            _exportingTrends = false;
            if (!_closed) UpdateTrendPresentation();
        }
    }
}
