using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WinMon.Monitoring;

/// <summary>Extracts signed setup assets into a new directory accessible only to the caller, SYSTEM, and administrators.</summary>
internal static class SetupPackageExtraction
{
    internal static void Extract(Assembly assembly, IReadOnlyList<(string Resource, string File)> assets, string root,
        string missingAssetMessage, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new UnauthorizedAccessException("Missing requester identity.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var allowed in new[]
                 {
                     sid, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
                 })
            security.AddAccessRule(new FileSystemAccessRule(allowed, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        FileSystemAclExtensions.CreateDirectory(security, root);

        foreach (var asset in assets)
        {
            token.ThrowIfCancellationRequested();
            using var source = assembly.GetManifestResourceStream(asset.Resource)
                               ?? throw new InvalidDataException(missingAssetMessage);
            using var destination = new FileStream(Path.Combine(root, asset.File), FileMode.CreateNew, FileAccess.Write,
                FileShare.None);
            source.CopyTo(destination);
        }
    }
}
