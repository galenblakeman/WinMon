namespace WinMon.Controls;

internal sealed record ThirdPartyLicense(string Name, string Version, string? License, string LicenseUrl)
{
    public string VersionAndLicense => $"{Version} · {License ?? Strings.PackageTerms}";
    public Uri LicenseUri => new(LicenseUrl);
    public string LinkText => License is null ? Strings.ViewTerms : Strings.ViewLicense;
    public string AccessibleLinkLabel => Strings.Format(
        License is null ? Strings.ViewTermsFor : Strings.ViewLicenseFor, Name);
}

// Versions match the packages resolved for the desktop and optional Windows sensor service.
// Review this list whenever either dependency graph or the bundled PawnIO modules change.
internal static class ThirdPartyLicenses
{
    private const string Mit = "https://licenses.nuget.org/MIT";
    private const string Mpl = "https://licenses.nuget.org/MPL-2.0";

    internal static IReadOnlyList<ThirdPartyLicense> Desktop { get; } =
    [
#if !WINMON_STORE
        new("Microsoft.Diagnostics.NETCore.Client", "0.2.510501", "MIT", Mit),
        new("Microsoft.Diagnostics.Tracing.TraceEvent", "3.2.8", "MIT", Mit),
        new("Microsoft.Extensions.DependencyInjection", "6.0.0", "MIT", Mit),
        new("Microsoft.Extensions.DependencyInjection.Abstractions", "6.0.0", "MIT", Mit),
        new("Microsoft.Extensions.Logging", "6.0.0", "MIT", Mit),
        new("Microsoft.Extensions.Logging.Abstractions", "6.0.0", "MIT", Mit),
        new("Microsoft.Extensions.Options", "6.0.0", "MIT", Mit),
        new("Microsoft.Extensions.Primitives", "6.0.0", "MIT", Mit),
        new("System.Reflection.TypeExtensions", "4.7.0", "MIT", Mit),
#endif
        new("System.Management", "10.0.15", "MIT", Mit),
    ];

#if !WINMON_STORE
    internal static IReadOnlyList<ThirdPartyLicense> SensorService { get; } =
    [
        new("BlackSharp.Core", "1.0.7", "MPL-2.0", Mpl),
        new("DiskInfoToolkit", "1.1.2", "MPL-2.0", Mpl),
        new("HidSharp", "2.6.4", "Apache-2.0", "https://www.nuget.org/packages/HidSharp/2.6.4/License"),
        new("LibreHardwareMonitorLib", "0.9.6", "MPL-2.0", Mpl),
        new("Mono.Posix.NETStandard", "1.0.0", null, "https://go.microsoft.com/fwlink/?linkid=869050"),
        new("PawnIO.Modules", "0.1.6", "LGPL-2.1", "https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html"),
        new("PawnIO installer", "2.2.0", null, "https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0"),
        new("RAMSPDToolkit-NDD", "1.4.2", "MPL-2.0", Mpl),
        new("System.CodeDom", "10.0.15", "MIT", Mit),
        new("System.Diagnostics.EventLog", "10.0.15", "MIT", Mit),
        new("System.IO.FileSystem.AccessControl", "5.0.0", "MIT", Mit),
        new("System.IO.Ports", "10.0.3", "MIT", Mit),
        new("System.ServiceProcess.ServiceController", "10.0.15", "MIT", Mit),
    ];
#endif
}
