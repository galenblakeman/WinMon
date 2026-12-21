namespace WinMon.Monitoring;

/// <summary>CPU-sensor service state; <see cref="NetworkSetupBroker.Sensor"/> runs its setup.</summary>
internal static class SensorSetupBroker
{
    internal static bool Supported => NetworkSetupBroker.Supported;
    internal static bool IsAvailable => NetworkSetupBroker.Sensor.HasAssets;

    /// <summary>The installed service predates this app, so setup would replace it with the bundled version.</summary>
    internal static bool ServiceOutdated => NetworkSetupBroker.Sensor.Outdated;

    internal static bool ServiceBelowUpdateMinimum => NetworkSetupBroker.Sensor.BelowUpdateMinimum;
}
