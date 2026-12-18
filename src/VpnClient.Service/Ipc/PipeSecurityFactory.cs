using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VpnClient.Service.Ipc;

[SupportedOSPlatform("windows")]
public static class PipeSecurityFactory
{
    public static PipeSecurity CreateRestricted(IEnumerable<string> allowedUserSids)
    {
        ArgumentNullException.ThrowIfNull(allowedUserSids);
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        AddFullControl(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null));
        AddFullControl(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null));

        var currentServiceSid = WindowsIdentity.GetCurrent().User;
        if (currentServiceSid is not null)
        {
            AddFullControl(security, currentServiceSid);
            security.SetOwner(currentServiceSid);
            security.SetGroup(currentServiceSid);
        }

        var rights = PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize;
        foreach (var sidText in allowedUserSids)
        {
            if (string.IsNullOrWhiteSpace(sidText))
            {
                continue;
            }

            try
            {
                var sid = new SecurityIdentifier(sidText.Trim());
                security.AddAccessRule(new PipeAccessRule(sid, rights, AccessControlType.Allow));
            }
            catch (ArgumentException)
            {
                // Invalid installer-provided SIDs are ignored, never replaced with broad access.
            }
        }

        return security;
    }

    private static void AddFullControl(PipeSecurity security, SecurityIdentifier sid)
    {
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
    }
}
