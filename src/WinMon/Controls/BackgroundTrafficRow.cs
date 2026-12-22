using System.ComponentModel;
using System.Text;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Controls;

/// <summary>One reading of the recorded background traffic, passed to the view whole.</summary>
/// <param name="Hours">The period the reading covers, ending with the current hour.</param>
/// <param name="Result">The recorded traffic, or null before the first read and after a failed one.</param>
/// <param name="Issue">Why nothing new can be recorded, as named by <see cref="BackgroundAppTraffic"/>.</param>
/// <param name="Names">Display names by executable path, for apps this session has seen.</param>
internal sealed record BackgroundTrafficFrame(
    int Hours,
    BackgroundAppTrafficResult? Result = null,
    string? Issue = null,
    bool Failed = false,
    IReadOnlyDictionary<string, string>? Names = null)
{
    /// <summary>Hours per bar: one, or six for the longest period.</summary>
    internal int BucketHours => Hours > 24 ? 6 : 1;

    /// <summary>The recorded part of the elapsed period, from 0 to 1.</summary>
    internal double Coverage => Result is { } result && result.UntilUtc > result.SinceUtc
        ? Math.Clamp(result.Period.ObservedSeconds / (result.UntilUtc - result.SinceUtc).TotalSeconds, 0, 1)
        : 0;
}

internal sealed class BackgroundTrafficRow : INotifyPropertyChanged
{
    private BackgroundTrafficRow(AppTrafficApp app, string name, IReadOnlyList<long?> bars, bool incomplete,
        decimal total, string busiest)
    {
        App = app;
        Name = name;
        Bars = bars;
        var prefix = incomplete ? "≈ " : "";
        Received = prefix + UsageText.Bytes(app.ReceivedBytes);
        Sent = prefix + UsageText.Bytes(app.SentBytes);
        Share = total > 0
            ? Strings.Format(Strings.PercentOneDecimal, 100m * Bytes(app) / total)
            : Strings.MissingReading;
        Busiest = busiest;
    }

    internal AppTrafficApp App { get; }
    internal bool IsOther => App.Key == AppTrafficArchive.OtherAppsKey;
    internal string Path => IsOther ? "" : App.Key;
    public string Name { get; }
    public string Detail => Path;
    public IReadOnlyList<long?> Bars { get; }
    public string Received { get; }
    public string Sent { get; }
    public string Share { get; }
    public string Busiest { get; }
    public string BarsToolTip => (Busiest.Length > 0 ? Busiest + Environment.NewLine : "") +
                                 Strings.BackgroundTrafficHistoryHelp;

    public string AccessibleName =>
        $"{Name}, {Strings.ConnectionsReceived}: {Received}, {Strings.ConnectionsSent}: {Sent}, {Strings.UsageShare}: {Share}";

    public BitmapSource? Icon { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal static decimal Bytes(AppTrafficApp app) => (decimal)app.ReceivedBytes + app.SentBytes;

    /// <summary>Every app in the frame, unsorted.</summary>
    internal static BackgroundTrafficRow[] Build(BackgroundTrafficFrame frame)
    {
        if (frame.Result is not { } result) return [];
        var period = result.Period;
        var comparer = ProcessIdentityPolicy.Windows.Comparer;
        var bucket = frame.BucketHours;
        var count = (frame.Hours + bucket - 1) / bucket;
        var recorded = new bool[count];
        var bars = period.Apps.ToDictionary(app => app.Key, _ => new long[count], comparer);
        foreach (var hour in period.Timeline)
        {
            var index = (int)Math.Floor((hour.StartUtc - result.SinceUtc).TotalHours) / bucket;
            if (index < 0 || index >= count) continue;
            recorded[index] = true;
            foreach (var app in hour.Apps)
                if (bars.TryGetValue(app.Key, out var values))
                    values[index] = (long)Math.Min(long.MaxValue, values[index] + Bytes(app));
        }

        var total = period.Apps.Sum(Bytes);
        return period.Apps.Select(app =>
        {
            var values = bars[app.Key];
            var peak = Array.IndexOf(values, values.Max());
            var busiest = values[peak] > 0
                ? Strings.Format(Strings.BackgroundTrafficBusiest,
                    result.SinceUtc.AddHours(peak * bucket).ToLocalTime(),
                    result.SinceUtc.AddHours((peak + 1) * bucket).ToLocalTime(), UsageText.Bytes(values[peak]))
                : "";
            return new BackgroundTrafficRow(app, DisplayName(app, frame.Names),
                values.Select((value, i) => recorded[i] ? value : (long?)null).ToArray(),
                period.IncompleteHours > 0, total, busiest);
        }).ToArray();
    }

    internal static string Volume(BackgroundTrafficFrame? frame)
    {
        if (frame?.Result is not { } result || result.Period.Hours == 0)
            return $"↓ {Strings.MissingReading} | ↑ {Strings.MissingReading}";
        var prefix = result.Period.IncompleteHours > 0 ? "≈ " : "";
        return $"↓ {prefix}{UsageText.Bytes(result.Period.Apps.Sum(app => (double)app.ReceivedBytes))} | " +
               $"↑ {prefix}{UsageText.Bytes(result.Period.Apps.Sum(app => (double)app.SentBytes))}";
    }

    private static string DisplayName(AppTrafficApp app, IReadOnlyDictionary<string, string>? names)
    {
        return app.Key == AppTrafficArchive.OtherAppsKey ? Strings.UsageOtherApps :
            names?.GetValueOrDefault(app.Key) is { Length: > 0 } name ? name :
            app.Name.Length > 0 ? app.Name : Strings.Unknown;
    }

    internal string Details(string period, string coverage)
    {
        var text = new StringBuilder();
        text.AppendLine(Name);
        if (!IsOther)
            text.AppendLine(
                $"{Strings.ProcessPathLabel}: {(Path.Length > 0 ? Path : Strings.ExecutablePathUnavailable)}");
        text.AppendLine($"{Strings.ConnectionsTrafficPeriod}: {period}");
        text.AppendLine($"{Strings.ConnectionsReceived}: {Received}");
        text.AppendLine($"{Strings.ConnectionsSent}: {Sent}");
        text.AppendLine($"{Strings.UsageShare}: {Share}");
        if (Busiest.Length > 0) text.AppendLine(Busiest);
        text.AppendLine();
        text.Append(coverage);
        return text.ToString();
    }

    internal void LoadIcon()
    {
        var task = ProcessIconProvider.GetForPathAsync(Path);
        if (task.IsCompletedSuccessfully) SetIcon(task.Result);
        else _ = SetWhenLoadedAsync();
        return;

        async Task SetWhenLoadedAsync() => SetIcon(await task);
    }

    private void SetIcon(BitmapSource icon)
    {
        Icon = icon;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }
}
