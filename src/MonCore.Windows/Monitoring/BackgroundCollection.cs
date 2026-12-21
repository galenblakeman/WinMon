using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MonCore.Windows.Monitoring;

public static partial class BackgroundCollection
{
    public const string ServiceName = "WinMonCollection";
    public const string ServiceAccount = @"NT SERVICE\" + ServiceName;
    // Windows derives this SID from the fixed service name, and only an administrator can register that service.
    public const string ServiceSid = "S-1-5-80-3664829891-3209951180-783559282-1858867247-265989227";
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinMon.Collection");
    public static string ArchivePath => Path.Combine(DataDirectory, "resource-trends.json.gz");
    public static string WriterLockPath => Path.Combine(DataDirectory, "writer.lock");
    public static string HealthPath => Path.Combine(DataDirectory, "health.txt");
    public static string RecentHistoryPath => Path.Combine(DataDirectory, "recent-history.bin");

    /// <summary>File name for one account's background app traffic; service and system accounts share one file.</summary>
    public static string AppTrafficFileName(string? ownerSid) =>
        "app-traffic-" + (IsUserAccount(ownerSid) ? ownerSid : "system") + ".json.gz";

    /// <summary>Interactive accounts get their own file; everything else counts as system traffic.</summary>
    public static bool IsUserAccount([NotNullWhen(true)] string? sid) =>
        sid is { Length: <= 184 } && UserSid().IsMatch(sid);

    /// <summary>Recognizes saved app traffic files and their temporary snapshots, so clearing removes both.</summary>
    public static bool IsAppTrafficFile(string name) => AppTrafficFile().IsMatch(name);

    [GeneratedRegex(@"^S-1-(?:5-21|12-1)(?:-[0-9]{1,10}){1,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex UserSid();

    [GeneratedRegex(@"^app-traffic-(?:system|S-1-(?:5-21|12-1)(?:-[0-9]{1,10}){1,15})\.json\.gz(?:\.[0-9a-f]{32}\.tmp)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AppTrafficFile();
}
