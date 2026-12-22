using System.ComponentModel;
using System.Runtime.InteropServices;
using static MonCore.Windows.Monitoring.ServiceControlNative;

namespace MonCore.Windows.Monitoring;

/// <summary>When Windows starts a service.</summary>
public enum ServiceStartupMode
{
    Automatic,
    AutomaticDelayed,
    Manual,
    Disabled
}

/// <summary>A service's configured startup type, and whether a Windows trigger can also start it.</summary>
public readonly record struct ServiceStartup(ServiceStartupMode Mode, bool Triggered);

/// <summary>Reads the configured startup type of named services. Query access only; nothing is changed.</summary>
public static class WindowsServiceStartup
{
    // QueryServiceConfig never needs more than 8 KB.
    private const int BufferBytes = 8192;
    private const uint ScManagerConnect = 1, ServiceQueryConfig = 1;
    private const uint DelayedAutoStartInfo = 3, TriggerInfo = 8;

    /// <summary>Services that cannot be read are left out, so the caller can tell them from a known type.</summary>
    public static IReadOnlyDictionary<string, ServiceStartup> Read(IEnumerable<string> names,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var result = new Dictionary<string, ServiceStartup>(StringComparer.OrdinalIgnoreCase);
        using var manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var buffer = Marshal.AllocHGlobal(BufferBytes);
        try
        {
            foreach (var name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var service = OpenServiceW(manager, name, ServiceQueryConfig);
                if (!service.IsInvalid && ReadOne(service, buffer) is { } startup) result[name] = startup;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    private static ServiceStartup? ReadOne(Handle service, nint buffer)
    {
        if (!QueryServiceConfig(service, buffer, BufferBytes, out _)) return null;
        var start = Marshal.PtrToStructure<QueryServiceConfigData>(buffer).StartType;
        // The first field of both optional records is a 32-bit flag or count. Older services may have neither.
        var delayed = QueryServiceConfig2W(service, DelayedAutoStartInfo, buffer, BufferBytes, out _) &&
                      Marshal.ReadInt32(buffer) != 0;
        var triggered = QueryServiceConfig2W(service, TriggerInfo, buffer, BufferBytes, out _) &&
                        Marshal.ReadInt32(buffer) != 0;
        return Classify(start, delayed, triggered);
    }

    internal static ServiceStartup? Classify(uint startType, bool delayed, bool triggered)
    {
        return startType switch
        {
            2 => new ServiceStartup(delayed ? ServiceStartupMode.AutomaticDelayed : ServiceStartupMode.Automatic,
                triggered),
            3 => new ServiceStartup(ServiceStartupMode.Manual, triggered),
            // A disabled service ignores its triggers.
            4 => new ServiceStartup(ServiceStartupMode.Disabled, false),
            _ => null
        };
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig2W(Handle service, uint level, nint buffer, uint size,
        out uint needed);
}
