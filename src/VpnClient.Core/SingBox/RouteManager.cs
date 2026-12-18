namespace VpnClient.Core.SingBox;

public sealed record RouteOptions
{
    public bool LanBypass { get; init; } = true;

    public bool BlockIpv6 { get; init; } = true;

    public bool StrictRoute { get; init; } = true;

    public bool AutoRoute { get; init; } = true;

    public bool AutoDetectInterface { get; init; } = true;

    public string? OriginalInterfaceName { get; init; }

    public List<string> RouteExcludeAddresses { get; init; } = [];
}

public static class RouteManager
{
    public static readonly string[] PrivateAddressRanges =
    [
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "169.254.0.0/16",
        "127.0.0.0/8",
        "::1/128",
        "fc00::/7",
        "fe80::/10",
    ];

    public static List<Dictionary<string, object?>> CreateRules(RouteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var rules = new List<Dictionary<string, object?>>();

        if (options.BlockIpv6)
        {
            rules.Add(new Dictionary<string, object?>
            {
                ["ip_version"] = 6,
                ["outbound"] = "block",
            });
        }

        if (options.LanBypass)
        {
            rules.Add(new Dictionary<string, object?>
            {
                ["ip_is_private"] = true,
                ["outbound"] = "direct",
            });
        }

        return rules;
    }

    public static List<string> CreateRouteExcludeAddresses(RouteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var exclusions = new List<string>(options.RouteExcludeAddresses);
        if (options.LanBypass)
        {
            exclusions.AddRange(PrivateAddressRanges);
        }

        return exclusions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static Dictionary<string, object?> CreateRoute(RouteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var route = new Dictionary<string, object?>
        {
            ["rules"] = CreateRules(options),
            ["final"] = "proxy",
            ["auto_detect_interface"] = options.AutoDetectInterface,
            ["find_process"] = false, // Stage 4 replaces this with per-app matchers.
            ["default_domain_resolver"] = "local-dns",
        };

        return route;
    }
}
