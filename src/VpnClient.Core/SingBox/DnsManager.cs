using System.Net;

namespace VpnClient.Core.SingBox;

public enum DnsEncryptionMode
{
    DoH,
    DoT,
    Udp, // Explicitly less secure; DoH is recommended.
}

public sealed record DohEndpoint
{
    public string Url { get; init; } = string.Empty;

    public string? ServerName { get; init; }
}

public sealed record DnsOptions
{
    public DnsEncryptionMode Encryption { get; init; } = DnsEncryptionMode.DoH;

    public string DohUrl { get; init; } = "https://1.1.1.1/dns-query";

    public string? DohServerName { get; init; } = "cloudflare-dns.com";

    // Queried in parallel with DohUrl so a single stalled DoH connection cannot fail the lookup.
    public IReadOnlyList<DohEndpoint> DohFallbacks { get; init; } = DnsManager.DefaultDohFallbacks;

    // Short per-query timeout recycles dead pooled DoH connections quickly; then the final
    // fallback retries over a fresh connection within the OS resolver's patience.
    public string QueryTimeout { get; init; } = "3s";

    public string DotServer { get; init; } = "1.1.1.1";

    public string UdpServer { get; init; } = "1.1.1.1";

    public string DnsStrategy { get; init; } = "prefer_ipv4";

    public bool BlockIpv6 { get; init; } = true;

    public bool LanBypass { get; init; } = true;

    public bool DnsLeakProtection { get; init; } = true;
}

public static class DnsManager
{
    public static IReadOnlyList<DohEndpoint> DefaultDohFallbacks { get; } =
    [
        new DohEndpoint { Url = "https://8.8.8.8/dns-query", ServerName = "dns.google" },
        new DohEndpoint { Url = "https://9.9.9.9/dns-query", ServerName = "dns.quad9.net" },
    ];

    public static Dictionary<string, object?> CreateDns(DnsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var remoteServers = new List<Dictionary<string, object?>>();
        var rules = new List<Dictionary<string, object?>>();
        switch (options.Encryption)
        {
            case DnsEncryptionMode.DoH:
                AddDohServers(options, remoteServers);
                if (remoteServers.Count > 1)
                {
                    rules = CreateDohRaceRules(remoteServers);
                }

                break;

            case DnsEncryptionMode.DoT:
                remoteServers.Add(new Dictionary<string, object?>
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
                });
                break;

            case DnsEncryptionMode.Udp:
                remoteServers.Add(new Dictionary<string, object?>
                {
                    ["type"] = "udp",
                    ["tag"] = "remote-dns",
                    ["server"] = options.UdpServer,
                    ["detour"] = "proxy",
                });
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(options));
        }

        var servers = new List<Dictionary<string, object?>>
        {
            new() { ["type"] = "local", ["tag"] = "local-dns" },
        };
        servers.AddRange(remoteServers);

        return new Dictionary<string, object?>
        {
            ["servers"] = servers,
            ["rules"] = rules,
            ["final"] = "remote-dns",
            ["timeout"] = options.QueryTimeout,
            ["strategy"] = options.BlockIpv6 ? "ipv4_only" : options.DnsStrategy,
            ["reverse_mapping"] = false,
        };
    }

    public static Dictionary<string, object?> CreateDohServer(DnsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CreateDohServer(options.DohUrl, options.DohServerName, "remote-dns");
    }

    private static void AddDohServers(DnsOptions options, List<Dictionary<string, object?>> servers)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primary = CreateDohServer(options.DohUrl, options.DohServerName, "remote-dns");
        servers.Add(primary);
        if (TryBuildDohKey(options.DohUrl, options.DohServerName, out var primaryKey))
        {
            seen.Add(primaryKey);
        }

        var index = 2;
        foreach (var fallback in options.DohFallbacks)
        {
            if (fallback is null
                || !Uri.TryCreate(fallback.Url, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !TryBuildDohKey(fallback.Url, fallback.ServerName, out var key)
                || !seen.Add(key))
            {
                continue;
            }

            servers.Add(CreateDohServer(uri, fallback.ServerName, $"remote-dns-{index}"));
            index++;
        }
    }

    private static bool TryBuildDohKey(string url, string? serverName, out string key)
    {
        key = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var effectiveServerName = ResolveServerName(uri, serverName) ?? string.Empty;
        key = $"{uri.Scheme}://{uri.Host}:{uri.Port}{uri.PathAndQuery}|{effectiveServerName}";
        return true;
    }

    private static string? ResolveServerName(Uri uri, string? serverName)
    {
        if (!string.IsNullOrWhiteSpace(serverName))
        {
            return serverName;
        }

        return IPAddress.TryParse(uri.Host, out _) ? null : uri.Host;
    }

    private static Dictionary<string, object?> CreateDohServer(string url, string? serverNameOption, string tag)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("DoH URL must be an absolute HTTPS URL.", nameof(url));
        }

        return CreateDohServer(uri, serverNameOption, tag);
    }

    private static Dictionary<string, object?> CreateDohServer(Uri uri, string? serverNameOption, string tag)
    {
        var serverName = ResolveServerName(uri, serverNameOption);
        var tls = new Dictionary<string, object?> { ["enabled"] = true };
        if (!string.IsNullOrWhiteSpace(serverName))
        {
            tls["server_name"] = serverName;
        }

        return new Dictionary<string, object?>
        {
            ["type"] = "https",
            ["tag"] = tag,
            ["server"] = uri.Host,
            ["server_port"] = uri.Port,
            ["path"] = string.IsNullOrEmpty(uri.AbsolutePath) ? "/dns-query" : uri.AbsolutePath + uri.Query,
            ["detour"] = "proxy",
            ["tls"] = tls,
        };
    }

    private static List<Dictionary<string, object?>> CreateDohRaceRules(List<Dictionary<string, object?>> remoteServers)
    {
        // sing-box resets a DoH transport when one request hits its deadline, which also
        // cancels other in-flight requests on that transport. Racing independent providers
        // keeps a stalled provider from taking DNS down while still using encrypted remote DNS.
        // All evaluate rules precede the race rules, so sing-box launches every provider
        // before any response-based rule consumes the results. `speculative` is only needed
        // on evaluate rules that follow a race rule and would otherwise be ignored by the
        // legacy walker (sing-box warns that it has no effect there).
        var tags = remoteServers.Select(static server => (string)server["tag"]!).ToList();
        var rules = new List<Dictionary<string, object?>>(tags.Count * 3);
        foreach (var tag in tags)
        {
            rules.Add(new Dictionary<string, object?>
            {
                ["action"] = "evaluate",
                ["server"] = tag,
                ["tag"] = tag,
            });
        }

        foreach (var tag in tags)
        {
            rules.Add(new Dictionary<string, object?>
            {
                ["action"] = "respond",
                ["match_response"] = tag,
                ["response_rcode"] = "NOERROR",
                ["race"] = true,
            });
            rules.Add(new Dictionary<string, object?>
            {
                ["action"] = "respond",
                ["match_response"] = tag,
                ["response_rcode"] = "NXDOMAIN",
                ["race"] = true,
            });
        }

        return rules;
    }
}
