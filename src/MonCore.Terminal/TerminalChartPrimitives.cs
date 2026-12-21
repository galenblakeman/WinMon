using MonCore.Monitoring;

namespace MonCore.Terminal;

/// <summary>Portable gauge and gap-aware sparkline rendering for monitoring terminals.</summary>
public static class TerminalChartPrimitives
{
    public const int HistorySeconds = 60;

    public static string Gauge(double? value, int width, bool unicode, string unavailable)
    {
        if (width <= 0) return "";
        if (value is not { } number || !double.IsFinite(number))
            return TerminalText.Fit(unavailable, width, unicode ? '…' : '.');
        var filled = (int)Math.Floor(Math.Clamp(number, 0, 100) / 100 * width);
        return new string(unicode ? '█' : '#', filled) + new string(unicode ? '░' : '-', width - filled);
    }

    public static string Sparkline(IReadOnlyList<MonitorSample> samples, IReadOnlyList<double?> values,
        double maximum, int width, bool unicode, double minimum = 0)
    {
        if (width <= 0) return "";
        var result = new char[width];
        Array.Fill(result, ' ');
        if (samples.Count == 0 || maximum <= minimum || !double.IsFinite(maximum)) return new string(result);
        CollectSparklineBuckets(samples, values, width, out var sums, out var counts, out var gaps);
        RenderSparkline(result, sums, counts, gaps, maximum, minimum, unicode);
        return new string(result);
    }

    private static void CollectSparklineBuckets(IReadOnlyList<MonitorSample> samples,
        IReadOnlyList<double?> values, int width, out double[] sums, out int[] counts, out bool[] gaps)
    {
        var end = ProcessRanking.Moment(samples[^1]);
        sums = new double[width];
        counts = new int[width];
        gaps = new bool[width];
        double? previous = null;
        var previousBucket = -1;
        for (var i = 0; i < samples.Count; i++)
        {
            var moment = ProcessRanking.Moment(samples[i]);
            if (moment < end - HistorySeconds || moment > end) continue;
            var bucket = Math.Min(width - 1, (int)((moment - end + HistorySeconds) / HistorySeconds * width));
            if (previous is { } prior && moment - prior > 2.5)
                for (var j = previousBucket + 1; j < bucket; j++)
                    gaps[j] = true;
            if (samples[i].IsGap || values[i] is not { } value || !double.IsFinite(value))
            {
                gaps[bucket] = true;
            }
            else
            {
                sums[bucket] += Math.Max(0, value);
                counts[bucket]++;
            }

            previous = moment;
            previousBucket = bucket;
        }
    }

    private static void RenderSparkline(char[] result, double[] sums, int[] counts, bool[] gaps,
        double maximum, double minimum, bool unicode)
    {
        for (var i = 0; i < result.Length; i++)
        {
            if (gaps[i] || counts[i] == 0) continue;
            var average = sums[i] / counts[i];
            var level = average == 0
                ? 0
                : (int)Math.Clamp(Math.Round((average - minimum) / (maximum - minimum) * 8), 1, 8);
            result[i] = (unicode ? "─▁▂▃▄▅▆▇█" : "_.:-=+*#@")[level];
        }
    }

}
