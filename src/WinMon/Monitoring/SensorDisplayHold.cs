using System.Diagnostics;
using MonCore.Windows.Monitoring;
using WinMon.Preferences;

namespace WinMon.Monitoring;

internal static class SensorDisplayHold
{
    internal const int MaximumMisses = 2;
    internal static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(8);

    internal static SensorSnapshot[] PreviousFanSamples(SensorSnapshot current, SensorSnapshot? previous,
        SensorSnapshot[]? earlier)
    {
        if (!CanShowFans(current) || previous is null || !CanShowFans(previous) ||
            previous.Generation != current.Generation)
            return [];

        // A CPU pass can be published before its fans and then revised. Revisions do not count as new misses.
        if (previous.Sequence == current.Sequence) return earlier ?? [];

        return earlier is [var older, ..] && current.Sequence - older.Sequence <= MaximumMisses
            ? [previous, older]
            : current.Sequence - previous.Sequence <= MaximumMisses ? [previous] : [];
    }

    internal static double? FanRpm(SensorSnapshot current, SensorSnapshot[] previous, FanChannelPreference? choice,
        long now)
    {
        if (!CanShowFans(current) || current.UpdatedAt > now) return null;
        var rpm = ReadFan(current, choice, now, out var found);
        if (found) return rpm;

        foreach (var snapshot in previous)
        {
            rpm = ReadFan(snapshot, choice, now, out found);
            if (found) return rpm;
        }

        return null;
    }

    private static bool CanShowFans(SensorSnapshot snapshot)
    {
        return snapshot.Quality is SensorServiceQuality.Complete or SensorServiceQuality.Partial;
    }

    private static double? ReadFan(SensorSnapshot snapshot, FanChannelPreference? choice, long now, out bool found)
    {
        if (!WithinHold(snapshot.UpdatedAt, now))
        {
            found = false;
            return null;
        }

        if (choice is null)
        {
            var cpu = snapshot.Fans?.FirstOrDefault(fan => fan.IsCpu);
            found = cpu is not null;
            return cpu?.Rpm;
        }

        if (choice.Source is not null) return ReadGpuFan(snapshot, choice, now, out found);

        found = false;
        double? rpm = null;
        foreach (var fan in snapshot.Fans ?? [])
        {
            if (!choice.Matches(null, fan.SensorId)) continue;
            if (found) return null;
            found = true;
            rpm = fan.Rpm;
        }

        return rpm;
    }

    private static double? ReadGpuFan(SensorSnapshot snapshot, FanChannelPreference choice, long now, out bool found)
    {
        found = false;
        if (snapshot.Sensors is not { } sensors) return null;

        double? rpm = null;
        for (var index = 0; index < sensors.Count; index++)
        {
            var sensor = sensors[index];
            if (sensor.Kind != HardwareSensorKind.GpuFan || !choice.Matches(sensor.Target, sensor.SensorId))
                continue;
            if (found) return null;
            found = true;
            rpm = WithinHold(sensor.LastReadAt, now) ? sensor.Value : null;
        }

        return rpm;
    }

    internal static bool WithinHold(long readAt, long now)
    {
        return readAt > 0 && readAt <= now && Stopwatch.GetElapsedTime(readAt, now) < MaximumAge;
    }
}
