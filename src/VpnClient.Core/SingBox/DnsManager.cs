using System.Net;

namespace VpnClient.Core.SingBox;

public enum DnsEncryptionMode
{
    DoH,
    DoT,
    Udp, // Explicitly less secure; DoH is recommended.
}

public sealed record DnsOptions
{
    public DnsEncryptionMode Encryption { get; init; } = DnsEncryptionMode.DoH;

    public string DohUrl { get; init; } = "https://1.1.1.1/dns-query";

    public string? DohServerName { get; init; } = "cloudflare-dns.com";

    public string DotServer { get; init; } = "1.1.1.1";

    public string UdpServer { get; init; } = "1.1.1.1";

    public string DnsStrategy { get; init; } = "prefer_ipv4";

    public bool BlockIpv6 { get; init; } = true;

    public bool LanBypass { get; init; } = true;

    public bool DnsLeakProtection { get; init; } = true;
}

public static class DnsManager
{
    public static Dictionary<string, object?> CreateDns(DnsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var remote = options.Encryption switch
        {
            DnsEncryptionMode.DoH => CreateDohServer(options),
            DnsEncryptionMode.DoT => new Dictionary<string, object?>
            {
                ["type"] = "tls",
                ["tag"] = "remote-dns",
                ["server"] = options.DotServer,
                ["server_port"] = 853,
                ["detour"] = "proxy",
                ["tls"] = new Dictionary<string, object?>
                {
                    ["enabled"] = true,
                    ["server_name"] = options.DotServer,
                },
            },
            DnsEncryptionMode.Udp => new Dictionary<string, object?>
            {
                ["type"] = "udp",
                ["tag"] = "remote-dns",
                ["server"] = options.UdpServer,
                ["detour"] = "proxy",
            },
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };

        var servers = new List<Dictionary<string, object?>>
        {
            new() { ["type"] = "local", ["tag"] = "local-dns" },
            remote,
        };
        var rules = new List<Dictionary<string, object?>>();

        return new Dictionary<string, object?>
        {
            ["servers"] = servers,
            ["rules"] = rules,
            ["final"] = "remote-dns",
            ["strategy"] = options.BlockIpv6 ? "ipv4_only" : options.DnsStrategy,
            ["reverse_mapping"] = false,
        };
    }

    public static Dictionary<string, object?> CreateDohServer(DnsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Uri.TryCreate(options.DohUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("DoH URL must be an absolute HTTPS URL.", nameof(options));
        }

        var serverName = options.DohServerName;
        if (string.IsNullOrWhiteSpace(serverName))
        {
            serverName = IPAddress.TryParse(uri.Host, out _) ? null : uri.Host;
        }

        var tls = new Dictionary<string, object?> { ["enabled"] = true };
        if (!string.IsNullOrWhiteSpace(serverName))
        {
            tls["server_name"] = serverName;
        }

        return new Dictionary<string, object?>
        {
            ["type"] = "https",
            ["tag"] = "remote-dns",
            ["server"] = uri.Host,
            ["server_port"] = uri.Port,
            ["path"] = string.IsNullOrEmpty(uri.AbsolutePath) ? "/dns-query" : uri.AbsolutePath + uri.Query,
            ["detour"] = "proxy",
            ["tls"] = tls,
        };
    }
}
