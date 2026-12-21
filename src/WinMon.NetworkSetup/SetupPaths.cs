using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal static class SetupPaths
{
    // Each signed helper is compiled for exactly one service; every identity value derives from this choice.
#if COLLECTION_SETUP
    internal static readonly ProtectedServiceEndpoint Endpoint = ProtectedServiceEndpoints.Collection;
    internal static readonly ProtectedSetupPackageDescriptor Package = ProtectedServiceEndpoints.CollectionPackage;
    internal const string DisplayName = "WinMon Background Collection";
    internal const string LockFileName = ".collection-setup.lock";
#elif SENSOR_SETUP
    internal static readonly ProtectedServiceEndpoint Endpoint = ProtectedServiceEndpoints.Sensor;
    internal static readonly ProtectedSetupPackageDescriptor Package = ProtectedServiceEndpoints.SensorPackage;
    internal const string DisplayName = "WinMon CPU Temperature Service";
    internal const string LockFileName = ".sensor-setup.lock";
#else
    internal static readonly ProtectedServiceEndpoint Endpoint = ProtectedServiceEndpoints.Network;
    internal static readonly ProtectedSetupPackageDescriptor Package = ProtectedServiceEndpoints.NetworkPackage;
    internal const string DisplayName = "WinMon Network Monitoring Service";
    internal const string LockFileName = ".network-setup.lock";
#endif
    internal const string PolicyFileName = "allowed-users.json";

    internal static string ServiceName => Endpoint.ServiceName;
    internal static string ServiceExecutableName => Endpoint.ServiceExecutableName;
    internal static string SetupExecutableName => Endpoint.SetupExecutableName;
    internal static string InstallDirectory => Endpoint.InstallDirectory;
    internal static string ServiceExecutable => Endpoint.InstalledServiceExecutable;
    internal static string InstalledSetupExecutable => Endpoint.InstalledSetupExecutable;
    internal static string UninstallKey => @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Endpoint.ServiceName;
    internal static string SiblingPrefix => $".{Endpoint.InstallDirectoryName}-";

    internal static string RequireOwnDirectory()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing setup executable.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(executable)) ??
                        throw new InvalidOperationException("Missing setup directory.");
        if (Path.IsPathFullyQualified(directory) is false || IsReparsePoint(directory))
            throw new UnauthorizedAccessException("Untrusted setup directory.");
        return directory;
    }

    internal static void RequireInstalledHelper()
    {
        var executable = Path.GetFullPath(Environment.ProcessPath ??
                                          throw new InvalidOperationException("Missing setup executable."));
        if (!string.Equals(executable, InstalledSetupExecutable, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Removal must use the installed setup component.");
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
