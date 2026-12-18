using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace VpnClient.Service.Ipc;

[SupportedOSPlatform("windows")]
public static class PipeClientVerifier
{
    private const int ErrorPipeLocal = 229;

    public static bool IsAuthorizedLocalClient(NamedPipeServerStream pipe, string[] allowedUserSids)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        ArgumentNullException.ThrowIfNull(allowedUserSids);

        if (!IsAuthorizedLocalConnected(pipe))
        {
            return false;
        }

        WindowsIdentity? clientIdentity = null;
        try
        {
            pipe.RunAsClient(() => clientIdentity = WindowsIdentity.GetCurrent());
        }
        catch
        {
            return false;
        }

        if (clientIdentity is null)
        {
            return false;
        }

        using (clientIdentity)
        {
            var clientSid = clientIdentity.User?.Value;
            if (string.IsNullOrEmpty(clientSid))
            {
                return false;
            }

            var principal = new WindowsPrincipal(clientIdentity);
            if (principal.IsInRole(WindowsBuiltInRole.Administrator) || IsLocalSystem(clientSid))
            {
                return true;
            }

            return allowedUserSids.Any(sid => string.Equals(sid.Trim(), clientSid, StringComparison.OrdinalIgnoreCase));
        }
    }

    // Used for an output-only event pipe where no client message can be read.
    // The kernel pipe DACL created by PipeSecurityFactory restricts which SIDs can connect.
    public static bool IsAuthorizedLocalConnected(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return IsLocalClient(pipe) && TryGetClientProcessId(pipe, out var processId) && processId != 0;
    }

    private static bool IsLocalSystem(string clientSid)
    {
        var localSystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null).Value;
        return string.Equals(clientSid, localSystemSid, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLocalClient(NamedPipeServerStream pipe)
    {
        const int size = 256;
        var name = new char[size];
        if (!GetNamedPipeClientComputerName(pipe.SafePipeHandle, name, size))
        {
            // ERROR_PIPE_LOCAL means the client and server are on the same machine.
            return Marshal.GetLastWin32Error() == ErrorPipeLocal;
        }

        var nullTerminator = Array.IndexOf(name, '\0');
        var length = nullTerminator < 0 ? name.Length : nullTerminator;
        var clientComputerName = new string(name, 0, length);
        return clientComputerName.Length == 0 || string.Equals(clientComputerName, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetClientProcessId(NamedPipeServerStream pipe, out uint processId)
    {
        return GetNamedPipeClientProcessId(pipe.SafePipeHandle, out processId);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientComputerName(SafePipeHandle pipe, [Out] char[] name, uint size);
}
