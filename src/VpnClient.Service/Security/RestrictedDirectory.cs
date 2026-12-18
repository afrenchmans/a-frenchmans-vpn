using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VpnClient.Service.Security;

[SupportedOSPlatform("windows")]
public static class RestrictedDirectory
{
    public static void CreateRestricted(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        directory.Create();

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var propagation = PropagationFlags.None;

        AddRule(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null), inheritance, propagation);
        AddRule(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null), inheritance, propagation);

        var currentServiceSid = WindowsIdentity.GetCurrent().User;
        if (currentServiceSid is not null)
        {
            AddRule(security, currentServiceSid, inheritance, propagation);
        }

        directory.SetAccessControl(security);
    }

    private static void AddRule(DirectorySecurity security, SecurityIdentifier sid, InheritanceFlags inheritance, PropagationFlags propagation)
    {
        security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inheritance, propagation, AccessControlType.Allow));
    }
}
