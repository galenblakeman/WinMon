using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace MonCore.Windows.Monitoring;

/// <summary>Validates the administrator-protected installation and explicit pipe-user policy of a privileged service.</summary>
public static class ProtectedServicePolicy
{
    public static IReadOnlyCollection<string> LoadAllowedUsers(ProtectedServiceEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing service executable.");
        if (!string.Equals(Path.GetDirectoryName(executable), endpoint.InstallDirectory,
                StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(
                "Privileged service must run from its protected installation directory.");
        var programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        return WithCollector(endpoint,
            ReadInstallation(new DirectoryInfo(endpoint.InstallDirectory), programFiles, CheckProtected));
    }

    /// <summary>Background collection reads the sensor and network services under its fixed service SID.</summary>
    public static IReadOnlyCollection<string> WithCollector(ProtectedServiceEndpoint endpoint,
        IReadOnlyCollection<string> users)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(users);
        if (endpoint != ProtectedServiceEndpoints.Sensor && endpoint != ProtectedServiceEndpoints.Network) return users;
        return new HashSet<string>(users, StringComparer.Ordinal) { BackgroundCollection.ServiceSid };
    }

    public static IReadOnlyCollection<string> ReadInstallation(DirectoryInfo directory, string programFiles,
        Action<FileSystemInfo> checkProtected)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(programFiles);
        ArgumentNullException.ThrowIfNull(checkProtected);
        for (var current = directory; current is not null; current = current.Parent)
        {
            checkProtected(current);
            if (string.Equals(current.FullName, programFiles, StringComparison.OrdinalIgnoreCase)) break;
        }

        var pending = new Stack<DirectoryInfo>();
        pending.Push(directory);
        var entries = 0;
        while (pending.TryPop(out var current))
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                if (++entries > 4096) throw new InvalidDataException("Service installation contains too many entries.");
                checkProtected(entry);
                if (entry is DirectoryInfo child) pending.Push(child);
            }

        var path = Path.Combine(directory.FullName, "allowed-users.json");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 8192) throw new InvalidDataException("Invalid authorization policy size.");
        var users = JsonSerializer.Deserialize<string[]>(stream) ??
                    throw new InvalidDataException("Missing authorization policy.");
        return ValidateUsers(users);
    }

    public static IReadOnlyCollection<string> ValidateUsers(IEnumerable<string> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        var values = users.ToArray();
        if (values.Length is 0 or > 64) throw new InvalidDataException("Invalid number of provisioned users.");
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var user in values)
        {
            if (string.IsNullOrEmpty(user) || user.Length > 184)
                throw new InvalidDataException("Invalid provisioned SID.");
            var sid = new SecurityIdentifier(user);
            if (sid.Value != user || sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                sid.IsWellKnown(WellKnownSidType.AnonymousSid) ||
                sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid))
                throw new InvalidDataException("Authorization requires explicit account SIDs.");
            result.Add(sid.Value);
        }

        return result;
    }

    public static void ValidateProtection(FileSystemSecurity security)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (!TrustedWriter((SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier))!))
            throw new UnauthorizedAccessException("Service installation has an untrusted owner.");
        const FileSystemRights write = FileSystemRights.Write | FileSystemRights.Delete |
                                       FileSystemRights.DeleteSubdirectoriesAndFiles |
                                       FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & write) != 0 &&
                !TrustedWriter((SecurityIdentifier)rule.IdentityReference))
                throw new UnauthorizedAccessException("Service installation is writable by an untrusted account.");
    }

    public static void ValidateInstalledItem(FileSystemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        CheckProtected(item);
    }

    private static void CheckProtected(FileSystemInfo item)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Service installation cannot contain reparse points.");
        var security = item is DirectoryInfo directory
            ? (FileSystemSecurity)directory.GetAccessControl()
            : ((FileInfo)item).GetAccessControl();
        ValidateProtection(security);
    }

    private static bool TrustedWriter(SecurityIdentifier sid)
    {
        return sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
               sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
               sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    }
}