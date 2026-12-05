using System;
using System.Collections.Generic;
using System.Linq;
using MonCore.Monitoring;

namespace WinMon.Monitoring;

internal sealed record StartupLoad(DateTimeOffset Since, DateTimeOffset Through, IReadOnlyList<AppUsage> Apps);

internal sealed class StartupLoadCapture(Func<IReadOnlyList<AppUsage>> readApps)
{
    internal StartupLoad? Snapshot { get; private set; }

    /// <summary>Freeze one bounded opening window; return a value only on the first completed observation.</summary>
    internal StartupLoad? Observe(DateTimeOffset since, DateTimeOffset through)
    {
        if (Snapshot is not null || through - since < TimeSpan.FromMinutes(2)) return null;
        return Snapshot = new StartupLoad(since, through, readApps().ToArray());
    }
}

internal static class StartupLoadMatcher
{
    /// <summary>Only an exact executable path can link a registration to sampled usage.</summary>
    internal static AppUsage? Match(StartupEntry entry, IReadOnlyList<AppUsage> apps)
    {
        var command = Environment.ExpandEnvironmentVariables(entry.Command).Trim();
        return apps.FirstOrDefault(app =>
        {
            if (string.IsNullOrWhiteSpace(app.ImagePath)) return false;
            var path = app.ImagePath;
            return command.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                   command.StartsWith('"' + path + '"' + ' ', StringComparison.OrdinalIgnoreCase) ||
                   command.Equals('"' + path + '"', StringComparison.OrdinalIgnoreCase) ||
                   command.StartsWith(path + ' ', StringComparison.OrdinalIgnoreCase);
        });
    }
}
