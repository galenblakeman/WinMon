namespace MonCore.Windows.Monitoring;

public static partial class BackgroundCollection
{
    public const string ServiceName = "WinMonCollection";
    public const string ServiceAccount = @"NT SERVICE\" + ServiceName;
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinMon.Collection");
    public static string ArchivePath => Path.Combine(DataDirectory, "resource-trends.json.gz");
    public static string WriterLockPath => Path.Combine(DataDirectory, "writer.lock");
    public static string HealthPath => Path.Combine(DataDirectory, "health.txt");
    public static string RecentHistoryPath => Path.Combine(DataDirectory, "recent-history.bin");

}
