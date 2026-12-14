using System.Diagnostics;

namespace WinMon;

public partial class App
{
    internal static async Task<int> InstallCollectionServiceAsync(bool available,
        Func<string, CancellationToken, Task> apply)
    {
        if (!available) return 1;
        try
        {
            await apply("install", CancellationToken.None);
            return 0;
        }
        catch (Exception exception)
        {
            Trace.TraceError("Collection.InstallerSetupFailed: {0}", exception);
            return 1;
        }
    }
}
