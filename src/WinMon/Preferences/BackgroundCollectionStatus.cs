using WinMon.Monitoring;

namespace WinMon.Preferences;

internal readonly record struct BackgroundCollectionStatus(
    BackgroundCollectionController.State Service, DateTimeOffset? LastSample, bool CheckpointFailed, bool Fresh)
{
    internal bool Collecting => Service.Enabled && (Service.Starting || Service.Running && Fresh);

    internal string Indicator => Collecting ? Strings.SettingsOn
        : Service.Enabled || Service.Inaccessible ? Strings.Unavailable : Strings.SettingsOff;

    internal string Description
    {
        get
        {
            if (Service.Inaccessible) return Strings.BackgroundCollectionNeedsAttention;
            if (!Service.Enabled) return Strings.SettingsOff;
            if (Service.Starting) return Strings.BackgroundCollectionStarting;
            if (!Collecting) return Strings.BackgroundCollectionNeedsAttention;
            return CheckpointFailed ? Strings.ResourceTrendsSaveError : Strings.SettingsOn;
        }
    }

    internal string Reading => LastSample is { } time && time != DateTimeOffset.MinValue
        ? Strings.Format(Strings.BackgroundCollectionLastReading, time.ToLocalTime().ToString("g")) : "";

    internal bool CanRepair(bool busy, Func<bool> updateAvailable) => !busy &&
        (Service.Inaccessible || Service.Enabled && (!Collecting || CheckpointFailed || updateAvailable()));

    internal static bool FollowService(bool firstRead, bool reset, bool? checkedValue, bool previousEnabled) =>
        firstRead || reset || checkedValue == previousEnabled;

    internal static async Task<BackgroundCollectionStatus> ReadAsync(
        Func<Task<BackgroundCollectionController.State>> readService,
        Func<Task<(DateTimeOffset LastSample, bool CheckpointFailed)?>> readHealth, TimeProvider clock)
    {
        var service = await readService().ConfigureAwait(false);
        if (!service.Exists) return new(service, null, false, false);
        return FromHealth(service, await readHealth().ConfigureAwait(false), clock.GetUtcNow());
    }

    private static BackgroundCollectionStatus FromHealth(BackgroundCollectionController.State service,
        (DateTimeOffset LastSample, bool CheckpointFailed)? health, DateTimeOffset now)
    {
        if (health is not { } reading) return new(service, null, false, false);
        return new(service, reading.LastSample, reading.CheckpointFailed,
            BackgroundCollectionController.IsFresh(reading.LastSample, TimeSpan.FromSeconds(20), now));
    }
}
