using System.Windows;
using MonCore.Monitoring;

namespace WinMon.Controls;

internal partial class FlightRecorderWindow
{
    private void ShowSelectedProbe(MonitorSample? sample)
    {
        SelectedProbe.Visibility = Visibility.Collapsed;
        if (sample is null || SelectedMetric != CaptureMetric.Network) return;

        var moment = CpuGraph.Moment(sample);
        for (var index = _index; index >= 0; index--)
        {
            var candidate = _samples[index];
            if (candidate.IsGap || moment - CpuGraph.Moment(candidate) > 5) break;
            if (candidate.Resources.NetworkProbe is null) continue;
            SelectedProbe.Text = ProbeText(candidate);
            SelectedProbe.Visibility = Visibility.Visible;
            break;
        }
    }

    private static string ProbeText(MonitorSample sample)
    {
        var probe = sample.Resources.NetworkProbe!;
        var outcome = probe.Outcome switch
        {
            NetworkProbeOutcome.Reply => Strings.Format(Strings.NetworkProbeMilliseconds, probe.RoundTripMilliseconds),
            NetworkProbeOutcome.Timeout => Strings.NetworkProbeTimedOut,
            _ => Strings.Unavailable
        };
        return Strings.Format(Strings.NetworkProbeObservation, probe.Target, outcome, sample.Timestamp.ToLocalTime());
    }

    private void ShowTrendProbes(NetworkProbeMinute[]? probes)
    {
        TrendProbeDetails.Visibility = probes is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        TrendProbeSummary.Text = probes is null
            ? ""
            : string.Join(Environment.NewLine, probes.Select(probe =>
                Strings.Format(Strings.NetworkProbeMinuteSummary, probe.Target,
                    probe.AverageRoundTripMilliseconds is { } average
                        ? Strings.Format(Strings.NetworkProbeMilliseconds, average)
                        : Strings.Unavailable,
                    probe.PeakRoundTripMilliseconds is { } peak
                        ? Strings.Format(Strings.NetworkProbeMilliseconds, peak)
                        : Strings.Unavailable,
                    probe.Replies, probe.Timeouts, probe.Unavailable)));
    }
}