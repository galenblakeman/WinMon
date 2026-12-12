#if COLLECTION_SETUP
using System.Security.AccessControl;
using System.Security.Principal;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal static class CollectionData
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");
    private const FileSystemRights WriteRights = FileSystemRights.Write | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.TakeOwnership |
        FileSystemRights.ChangePermissions;
    // Windows derives this SID from the fixed WinMonCollection service name. Name lookup
    // requires an installed service, but retained history must also be clearable after deletion.
    internal static readonly SecurityIdentifier ServiceSid =
        new("S-1-5-80-3664829891-3209951180-783559282-1858867247-265989227");

    internal static Action Provision(IReadOnlyCollection<string> users)
    {
        var directory = new DirectoryInfo(BackgroundCollection.DataDirectory);
        RejectReparse(directory.Parent!);
        var sid = ServiceSid;
        var security = CreateAccess(sid, users);
        return ProvisionAccess(directory.Exists, () => ValidateDirectory(directory, sid),
            () => directory.Create(security), () => ReplaceAccess(directory, security), () => Provision([]));
    }

    internal static DirectorySecurity CreateAccess(SecurityIdentifier sid, IReadOnlyCollection<string> users)
    {
        var security = new DirectorySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(true, false);
        foreach (var principal in new[] { Administrators, System })
            Grant(security, principal, FileSystemRights.FullControl);
        Grant(security, sid, FileSystemRights.Modify);
        Grant(security, OwnerRights, FileSystemRights.ReadPermissions);
        foreach (var user in users)
            Grant(security, new SecurityIdentifier(user), FileSystemRights.ReadAndExecute);
        return security;
    }

    internal static Action ProvisionAccess(bool exists, Action validate, Action create,
        Func<Action> replace, Action reset)
    {
        if (!exists)
        {
            create();
            validate();
            return reset;
        }

        validate();
        return replace();
    }

    private static Action ReplaceAccess(DirectoryInfo directory, DirectorySecurity security)
    {
        var previous = directory.GetAccessControl(AccessControlSections.Access);
        directory.SetAccessControl(security);
        return () =>
        {
            var restore = new DirectorySecurity();
            restore.SetSecurityDescriptorSddlForm(previous.GetSecurityDescriptorSddlForm(AccessControlSections.Access),
                AccessControlSections.Access);
            directory.SetAccessControl(restore);
        };
    }

    private static void Grant(DirectorySecurity security, SecurityIdentifier sid, FileSystemRights rights)
    {
        security.AddAccessRule(new FileSystemAccessRule(sid, rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
            AccessControlType.Allow));
    }

    internal static void Clear()
    {
        var directory = new DirectoryInfo(BackgroundCollection.DataDirectory);
        Clear(directory, () => ValidateDirectory(directory, ServiceSid));
    }

    internal static void Clear(DirectoryInfo directory, Action validate)
    {
        try { _ = File.GetAttributes(directory.FullName); }
        catch (DirectoryNotFoundException) { return; }
        catch (FileNotFoundException) { return; }
        validate();
        using var writer = new FileStream(Path.Combine(directory.FullName, "writer.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        foreach (var file in directory.EnumerateFiles())
            if (IsHistoryFile(file.Name)) file.Delete();
    }

    private static bool IsHistoryFile(string name) =>
        name.Equals("resource-trends.json.gz", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("health.txt", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("recent-history.bin", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("health.txt.tmp", StringComparison.OrdinalIgnoreCase) ||
        IsTemporarySnapshot(name, "resource-trends.json.gz.") ||
        IsTemporarySnapshot(name, ".recent-history.bin.");

    private static bool IsTemporarySnapshot(string name, string prefix)
    {
        return name.Length == prefix.Length + 32 + 4 &&
               name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
               Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _);
    }

    private static void RejectReparse(FileSystemInfo item)
    {
        // ACL-based creation does not invalidate metadata cached by the earlier Exists check.
        item.Refresh();
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Unexpected collection data path.");
    }

    private static void ValidateDirectory(DirectoryInfo directory, SecurityIdentifier sid) =>
        ValidateDirectory(directory, sid, static item => item is DirectoryInfo folder
            ? folder.GetAccessControl() : ((FileInfo)item).GetAccessControl());

    internal static void ValidateDirectory(DirectoryInfo directory, SecurityIdentifier sid,
        Func<FileSystemInfo, FileSystemSecurity> readAccess)
    {
        RejectReparse(directory);
        ValidateSecurity(readAccess(directory), sid, false);
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            RejectReparse(entry);
            if (entry is not FileInfo file)
                throw new UnauthorizedAccessException("Unexpected collection data directory.");
            ValidateSecurity(readAccess(file), sid, true);
        }
    }

    internal static void ValidateSecurity(FileSystemSecurity security, SecurityIdentifier sid, bool file)
    {
        var owner = (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier))!;
        if (!IsTrustedOwner(owner, sid, file))
            throw new UnauthorizedAccessException("Untrusted collection data owner.");

        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (AllowsWrite(rule) && !IsTrustedWriter(rule.IdentityReference, sid))
                throw new UnauthorizedAccessException("Untrusted collection data writer.");
    }

    private static bool IsTrustedOwner(SecurityIdentifier owner, SecurityIdentifier sid, bool file) =>
        IsSystemPrincipal(owner) || (file && owner == sid);

    private static bool IsTrustedWriter(IdentityReference writer, SecurityIdentifier sid) =>
        IsSystemPrincipal(writer) || writer == sid;

    private static bool IsSystemPrincipal(IdentityReference identity) =>
        identity == Administrators || identity == System;

    private static bool AllowsWrite(FileSystemAccessRule rule) =>
        rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & WriteRights) != 0;
}
#endif
