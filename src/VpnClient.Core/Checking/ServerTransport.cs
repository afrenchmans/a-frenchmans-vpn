using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

/// <summary>
/// Transport-level rules for server probes. WireGuard endpoints are UDP-only, so a
/// TCP handshake to the endpoint port is not a meaningful health signal and must not
/// decide whether the server works.
/// </summary>
public static class ServerTransport
{
    public static bool UsesTcpHandshake(ServerProtocol protocol) => protocol != ServerProtocol.WireGuard;
}
