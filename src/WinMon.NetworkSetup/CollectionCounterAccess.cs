#if COLLECTION_SETUP
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace WinMon.NetworkSetup;

internal static class CollectionCounterAccess
{
    private static readonly SecurityIdentifier MonitorGroupSid = new("S-1-5-32-558");
    private const int AlreadyMember = 1378;
    private const int NotMember = 1377;

    // Service logons need membership to read PDH counters. Resolve the group by SID for localized Windows.
    internal static bool Grant()
    {
        var status = ChangeMembership(add: true);
        if (status == AlreadyMember) return false;
        if (status != 0) throw new Win32Exception(status);
        return true;
    }

    internal static void Revoke()
    {
        var status = ChangeMembership(add: false);
        if (status is not (0 or NotMember)) throw new Win32Exception(status);
    }

    private static unsafe int ChangeMembership(bool add)
    {
        var account = MonitorGroupSid.Translate(typeof(NTAccount)).Value;
        var group = account[(account.LastIndexOf('\\') + 1)..];
        var serviceSid = new byte[CollectionData.ServiceSid.BinaryLength];
        CollectionData.ServiceSid.GetBinaryForm(serviceSid, 0);
        fixed (byte* sid = serviceSid)
        {
            // LOCALGROUP_MEMBERS_INFO_0 contains a single pointer to the member SID.
            var member = (IntPtr)sid;
            return add
                ? NetLocalGroupAddMembers(null, group, 0, &member, 1)
                : NetLocalGroupDelMembers(null, group, 0, &member, 1);
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int NetLocalGroupAddMembers(string? server, string group, uint level,
        IntPtr* members, uint count);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int NetLocalGroupDelMembers(string? server, string group, uint level,
        IntPtr* members, uint count);
}
#endif
