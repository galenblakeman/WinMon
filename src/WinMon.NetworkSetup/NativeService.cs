using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

/// <summary>All SCM mutations are restricted to the fixed, verified WinMon service configuration.</summary>
internal static partial class NativeService
{
    private const uint AllAccess = 0xF01FF;

#if COLLECTION_SETUP
    private const string Account = MonCore.Windows.Monitoring.BackgroundCollection.ServiceAccount;
    internal sealed record ServiceState(bool Exists, bool WasRunning, byte[]? SecurityDescriptor, uint StartType = 3);
#else
    private const string Account = "LocalSystem";
    internal sealed record ServiceState(bool Exists, bool WasRunning, byte[]? SecurityDescriptor);
#endif

    internal static bool ConfigurationMatches(uint serviceType, uint startType, string? account, string? binaryPath)
    {
        return serviceType == 0x10 &&
#if COLLECTION_SETUP
               startType is 2 or 3 or 4 &&
#else
               startType == 3 &&
#endif
               string.Equals(account, Account, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(binaryPath, $"\"{SetupPaths.ServiceExecutable}\"", StringComparison.OrdinalIgnoreCase);
    }

    internal static ServiceState CaptureState()
    {
        using var scm = Manager();
        using var service = OpenOwned(scm);
        return service is null ? new(false, false, null) : ReadOwnedState(service);
    }

    private static ServiceState ReadOwnedState(SafeScHandle service)
    {
        return new(true, WasRunning(Status(service).State), QuerySecurity(service)
#if COLLECTION_SETUP
            , ReadExactConfiguration(service)
#endif
        );
    }

    internal static bool WasRunning(uint state)
    {
        return state switch
        {
            1 => false,
            4 => true,
            _ => throw new InvalidOperationException("Service is changing state; retry setup after it settles.")
        };
    }

    internal static void EnsureOwnedOrAbsent()
    {
        using var scm = Manager();
        using var service = OpenOwned(scm);
    }

    internal static void StopOwnedIfRunning(CancellationToken token)
    {
        using var scm = Manager();
        using var service = OpenOwned(scm);
        if (service is not null) Stop(service, token);
    }

    internal static void CreateOrUpdateOwned(IReadOnlyCollection<string> users)
    {
        using var scm = Manager(true);
        using var existing = OpenOwned(scm);
        if (existing is null) CreateOwned(scm, users);
        else ApplyServicePermissions(existing, users);
    }

    private static void CreateOwned(SafeScHandle scm, IReadOnlyCollection<string> users)
    {
        using var created = CreateService(scm, SetupPaths.ServiceName, SetupPaths.ServiceName,
            AllAccess, 0x10, 3, 1, $"\"{SetupPaths.ServiceExecutable}\"", null, IntPtr.Zero, null, Account, null);
        if (created.IsInvalid) Throw();
        try
        {
            SetAdministratorsOwner(created);
            ApplyServicePermissions(created, users);
#if COLLECTION_SETUP
            ConfigureRecovery(created);
#endif
        }
        catch
        {
            DeleteNewService(scm, created);
            throw;
        }
    }

    private static void ApplyServicePermissions(SafeScHandle service, IReadOnlyCollection<string> users)
    {
        SetSecurity(service, Descriptor(users));
        ValidateSecurity(QuerySecurity(service));
    }

    private static void SetAdministratorsOwner(SafeScHandle service)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var owner = new byte[administrators.BinaryLength];
        administrators.GetBinaryForm(owner, 0);
        var error = SetOwner(service, 2, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (error != 0) throw new Win32Exception((int)error);
    }

    private static void DeleteNewService(SafeScHandle scm, SafeScHandle created)
    {
        if (!DeleteService(created)) Throw();
        // SCM deletion completes only after this handle closes.
        created.Dispose();
        WaitRemoved(scm, CancellationToken.None);
    }

    internal static byte[] Descriptor(IReadOnlyCollection<string> users)
    {
        if (users.Count is 0 or > AuthorizationPolicy.MaximumUsers)
            throw new InvalidDataException("Invalid service users.");
        var sddl = "D:P(A;;0xF01FF;;;SY)(A;;0xF01FF;;;BA)" +
                   string.Concat(users.Select(sid => $"(A;;0x15;;;{AuthorizationPolicy.ValidateSid(sid)})"));
#if !COLLECTION_SETUP
        // Background collection opens the Sensor and Network services by its fixed service SID, like a provisioned user.
        if (!users.Contains(BackgroundCollection.ServiceSid, StringComparer.OrdinalIgnoreCase))
            sddl += $"(A;;0x15;;;{BackgroundCollection.ServiceSid})";
#endif
        var descriptor = new RawSecurityDescriptor(sddl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    internal static void StartAndVerify(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var scm = Manager();
        using var service = OpenOwned(scm) ?? throw new InvalidOperationException("Service is missing.");
        RequestStart(service);
        Wait(service, 4, token);
    }

    private static void RequestStart(SafeScHandle service)
    {
        if (!StartService(service, 0, IntPtr.Zero))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1056) throw new Win32Exception(error);
        }
    }

    internal static void Restore(ServiceState state, CancellationToken token)
    {
        if (!state.Exists)
        {
            StopAndDeleteOwned(token);
            return;
        }

        RestorePermissions(state.SecurityDescriptor);
#if COLLECTION_SETUP
        SetStartType(state.StartType);
#endif
        if (state.WasRunning) StartAndVerify(token);
        else StopOwnedIfRunning(token);
    }

    private static void RestorePermissions(byte[]? descriptor)
    {
        using var scm = Manager();
        using var service = OpenOwned(scm) ??
                            throw new InvalidOperationException("Original service disappeared during setup.");
        if (descriptor is null) throw new InvalidDataException("Missing original service permissions.");
        SetSecurity(service, descriptor);
    }

    internal static void StopAndDeleteOwned(CancellationToken token)
    {
        using var scm = Manager();
        using (var service = OpenOwned(scm))
        {
            if (service is null) return;
            Stop(service, token);
            if (!DeleteService(service)) Throw();
        }

        WaitRemoved(scm, token);
    }

    internal static void WaitRemoved(SafeScHandle scm, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            using var service = OpenService(scm, SetupPaths.ServiceName, 1);
            if (service.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                if (error == 1060) return;
                if (error != 1072) throw new Win32Exception(error);
            }

            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(20))
                throw new TimeoutException("Service deletion is pending another open handle.");
            Thread.Sleep(50);
        }
    }

    private static SafeScHandle Manager(bool create = false)
    {
        var handle = OpenScManager(null, null, create ? 3u : 1u);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        Throw();
        throw new InvalidOperationException();
    }

    private static SafeScHandle? OpenOwned(SafeScHandle scm)
    {
        var service = OpenService(scm, SetupPaths.ServiceName, AllAccess);
        if (service.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            service.Dispose();
            if (error == 1060) return null;
            throw new Win32Exception(error);
        }

        try
        {
            EnsureExactConfiguration(service);
            ValidateSecurity(QuerySecurity(service));
            return service;
        }
        catch
        {
            service.Dispose();
            throw;
        }
    }

    internal static void EnsureExactConfiguration(SafeScHandle service)
    {
        _ = ReadExactConfiguration(service);
    }

    internal static uint ReadExactConfiguration(SafeScHandle service) =>
        ReadCheckedConfiguration((IntPtr buffer, uint size, out uint needed) =>
            QueryServiceConfig(service, buffer, size, out needed));

    internal delegate bool ConfigurationQuery(IntPtr buffer, uint size, out uint needed);

    internal static uint ReadCheckedConfiguration(ConfigurationQuery query)
    {
        query(IntPtr.Zero, 0, out var bytes);
        if (bytes is 0 or > 8192) throw new InvalidDataException("Invalid service configuration size.");
        var memory = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (!query(memory, bytes, out _)) Throw();
            return ValidateConfiguration(Marshal.PtrToStructure<QueryServiceConfigData>(memory));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static uint ValidateConfiguration(QueryServiceConfigData config)
    {
        if (!ConfigurationMatches(config.ServiceType, config.StartType,
                Marshal.PtrToStringUni(config.ServiceStartName), Marshal.PtrToStringUni(config.BinaryPathName)) ||
            HasDependencies(config.Dependencies))
            throw new UnauthorizedAccessException("Service name belongs to a different configuration.");
        return config.StartType;
    }

    private static bool HasDependencies(IntPtr dependencies) =>
        dependencies != IntPtr.Zero && Marshal.ReadInt16(dependencies) != 0;

#if COLLECTION_SETUP
    internal static void SetAutomatic(bool enabled) => SetStartType(enabled ? 2u : 4u);

    private static void SetStartType(uint type)
    {
        using var scm = Manager();
        using var service = OpenOwned(scm) ?? throw new InvalidOperationException("Service is missing.");
        if (!ChangeServiceConfig(service, uint.MaxValue, type, uint.MaxValue, null, null, IntPtr.Zero,
                null, null, null, null)) Throw();
    }

    private static unsafe void ConfigureRecovery(SafeScHandle service)
    {
        // Two delayed restarts, then leave the service stopped until repaired.
        var actions = stackalloc uint[] { 1, 15_000, 1, 60_000, 0, 0 };
        var recovery = new FailureActions(86_400, IntPtr.Zero, IntPtr.Zero, 3, (IntPtr)actions);
        if (!ChangeServiceConfig2(service, 2, (IntPtr)(&recovery))) Throw();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FailureActions(uint ResetPeriod, IntPtr RebootMessage, IntPtr Command,
        uint Count, IntPtr Actions);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(SafeScHandle service, uint type, uint start, uint error,
        string? path, string? loadGroup, IntPtr tag, string? dependencies, string? account, string? password,
        string? displayName);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2(SafeScHandle service, uint level, IntPtr info);
#endif

    internal static ServiceStatusProcess Status(SafeScHandle service)
    {
        if (!QueryServiceStatusEx(service, 0, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(),
                out _)) Throw();
        return status;
    }

    internal static void Stop(SafeScHandle service, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var status = WaitForStoppableState(service, token);
        if (status.State == 1) return;
        // SCM's Stopped notification precedes process teardown. Pin the process while
        // its PID is valid so repair cannot swap files that are still mapped into it.
        using var process = OpenProcessForExit(status.ProcessId);
        RequestStop(service);
        Wait(service, 1, token);
        WaitForProcessExit(process, TimeSpan.FromSeconds(20), token);
    }

    private static ServiceStatusProcess WaitForStoppableState(SafeScHandle service, CancellationToken token)
    {
        var status = Status(service);
        var started = Stopwatch.GetTimestamp();
        // A process in a pending state can have an invalid PID. Wait for usable status before pinning it.
        while (status.State is 2 or 3)
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(20))
                throw new TimeoutException("Service did not settle before stopping.");
            if (token.WaitHandle.WaitOne(50)) token.ThrowIfCancellationRequested();
            status = Status(service);
        }

        ValidateStoppableState(status.State);
        return status;
    }

    internal static void ValidateStoppableState(uint state)
    {
        if (state is not (1 or >= 4 and <= 7))
            throw new InvalidOperationException("Service is changing state; retry setup after it settles.");
    }

    private static void RequestStop(SafeScHandle service)
    {
        if (!ControlService(service, 1, out _))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1062) throw new Win32Exception(error);
        }
    }

    internal static SafeProcessHandle OpenProcessForExit(uint processId)
        => OpenProcessForExitWithRetry(processId, static id =>
        {
            var handle = OpenProcess(0x100000, 0, id);
            return (handle, Marshal.GetLastPInvokeError());
        }, ProcessWaitPrivilege.Enable);

    internal static SafeProcessHandle OpenProcessForExitWithRetry(uint processId,
        Func<uint, (SafeProcessHandle Handle, int Error)> open, Func<IDisposable> enablePrivilege)
    {
        if (processId == 0) throw new InvalidOperationException("Service process ID is unavailable.");
        // SYNCHRONIZE only: setup observes exit and never terminates the process.
        var (process, error) = open(processId);
        if (!process.IsInvalid) return process;
        process.Dispose();
        if (error != 5) throw new Win32Exception(error);

        // A service account's process DACL can deny even an elevated administrator.
        // Enable only the existing privilege, only for this handle acquisition.
        SafeProcessHandle? retried = null;
        try
        {
            using (enablePrivilege())
            {
                (retried, error) = open(processId);
                if (retried.IsInvalid) throw new Win32Exception(error);
            }
            return retried;
        }
        catch
        {
            retried?.Dispose();
            throw;
        }
    }

    internal static void WaitForProcessExit(SafeProcessHandle process, TimeSpan timeout, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var result = WaitForSingleObject(process, 0);
            if (result == 0) return;
            if (result == uint.MaxValue) Throw();
            if (result != 258) throw new InvalidOperationException("Unexpected process wait result.");
            if (Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("Stopped service process did not exit; its files may still be in use.");
            if (token.WaitHandle.WaitOne(50)) token.ThrowIfCancellationRequested();
        }
    }

    internal static void Wait(SafeScHandle service, uint target, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var status = Status(service);
            if (status.State == target) return;
            if (target == 4 && status.State == 1)
                throw new Win32Exception((int)(status.Win32Exit == 0 ? 1067 : status.Win32Exit));
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(20))
                throw new TimeoutException("Service did not reach the expected state.");
            Thread.Sleep(50);
        }
    }

    internal static byte[] QuerySecurity(SafeScHandle service)
    {
        QueryServiceObjectSecurity(service, 5, null, 0, out var bytes);
        if (bytes is 0 or > 64 * 1024) throw new InvalidDataException("Invalid service permissions size.");
        var result = new byte[bytes];
        if (!QueryServiceObjectSecurity(service, 5, result, bytes, out _)) Throw();
        return result;
    }

    internal static void ValidateSecurity(byte[] bytes)
    {
        var descriptor = new RawSecurityDescriptor(bytes, 0);
        if (descriptor.Owner is null || !TrustedPrincipal(descriptor.Owner) || descriptor.DiscretionaryAcl is null)
            throw new UnauthorizedAccessException("Untrusted service security owner or DACL.");
        foreach (var entry in descriptor.DiscretionaryAcl)
        {
            if (entry is not CommonAce ace || ace.IsCallback)
                throw new UnauthorizedAccessException("Unsupported service permission.");
            if (ace.AceQualifier == AceQualifier.AccessAllowed && !TrustedPrincipal(ace.SecurityIdentifier) &&
                (ace.AccessMask & ~0x15) != 0)
                throw new UnauthorizedAccessException("An untrusted account can control the service.");
        }
    }

    private static bool TrustedPrincipal(SecurityIdentifier sid)
    {
        return sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
               sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
    }

    internal static void SetSecurity(SafeScHandle service, byte[] descriptor)
    {
        var security = new RawSecurityDescriptor(descriptor, 0);
        var acl = security.DiscretionaryAcl ?? throw new InvalidDataException("Missing service DACL.");
        var bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        var protection = security.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected)
            ? 0x80000000u
            : 0x20000000u;
        var error = SetSecurityInfo(service, 2, 4 | protection, IntPtr.Zero, IntPtr.Zero, bytes, IntPtr.Zero);
        if (error != 0) throw new Win32Exception((int)error);
    }

    private static void Throw()
    {
        throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, int inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern SafeScHandle OpenScManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern SafeScHandle OpenService(SafeScHandle manager, string name, uint access);

    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeScHandle CreateService(SafeScHandle manager, string name, string displayName, uint access,
        uint type, uint start, uint error, string path, string? group, IntPtr tag, string? dependencies, string account,
        string? password);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartService(SafeScHandle service, uint count, IntPtr arguments);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteService(SafeScHandle service);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(SafeScHandle service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig(SafeScHandle service, IntPtr buffer, uint size, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(SafeScHandle service, int level, out ServiceStatusProcess status,
        uint size, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceObjectSecurity(SafeScHandle service, uint info, [Out] byte[]? descriptor,
        uint size, out uint needed);

    [DllImport("advapi32.dll")]
    private static extern uint SetSecurityInfo(SafeScHandle service, int type, uint info, IntPtr owner, IntPtr group,
        byte[] dacl, IntPtr sacl);

    [DllImport("advapi32.dll", EntryPoint = "SetSecurityInfo")]
    private static extern uint SetOwner(SafeScHandle service, int type, uint info, byte[] owner, IntPtr group,
        IntPtr dacl, IntPtr sacl);
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceStatusProcess
{
    internal uint Type, State, Controls, Win32Exit, SpecificExit, CheckPoint, WaitHint, ProcessId, ServiceFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct QueryServiceConfigData
{
    internal uint ServiceType, StartType, ErrorControl;
    internal IntPtr BinaryPathName, LoadOrderGroup;
    internal uint TagId;
    internal IntPtr Dependencies, ServiceStartName, DisplayName;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceStatus
{
    internal uint Type, State, Controls, Win32Exit, SpecificExit, CheckPoint, WaitHint;
}

internal sealed class SafeScHandle : SafeHandle
{
    internal SafeScHandle() : base(IntPtr.Zero, true)
    {
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        return CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
