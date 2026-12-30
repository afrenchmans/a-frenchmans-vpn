namespace VpnClient.Core.Checking;

/// <summary>
/// Default HTTP 204 endpoints used to verify that a VPN server forwards traffic to
/// independent destinations rather than only a single allow-listed host. Every target
/// must answer; a server that passes one provider but drops other sites is treated as failed.
/// </summary>
public static class VerificationDefaults
{
    public static IReadOnlyList<Uri> Urls { get; } = Array.AsReadOnly<Uri>(
    [
        new Uri("https://www.gstatic.com/generate_204"),
        new Uri("https://cp.cloudflare.com/generate_204"),
        new Uri("https://www.youtube.com/generate_204"),
    ]);
}
