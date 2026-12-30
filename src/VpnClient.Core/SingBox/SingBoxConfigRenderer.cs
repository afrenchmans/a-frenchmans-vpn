using System.Net;
using System.Text.Json;
using VpnClient.Contracts;
using VpnClient.Core.Models;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Core.SingBox;

public sealed record SingBoxRenderOptions
{
    public VpnConnectionMode Mode { get; init; } = VpnConnectionMode.Tunnel;

    public string AdapterName { get; init; } = "VpnClient";

    public int TunMtu { get; init; } = 1500;

    public int LocalProxyPort { get; init; } = 2080;

    public string LocalProxyListen { get; init; } = "127.0.0.1";

    // When set in TUN mode, a loopback-only mixed inbound is added so the service can verify
    // the outbound through sing-box itself without relying on TUN route timing.
    public int? VerificationProxyPort { get; init; }

    public bool BlockIpv6 { get; init; } = true;

    public bool IncludeIpv6Address { get; init; }

    public bool LanBypass { get; init; } = true;

    public bool StrictRoute { get; init; } = true;

    public bool AutoRoute { get; init; } = true;

    public bool DnsLeakProtection { get; init; } = true;

    public DnsOptions Dns { get; init; } = new();

    public RouteOptions Routes { get; init; } = new();

    public SplitTunnelingOptions SplitTunneling { get; init; } = new();

    public int? ClashApiPort { get; init; }

    public string? ClashApiSecret { get; init; }
}

public static class SingBoxConfigRenderer
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private static readonly string[] VerificationInboundTags = ["verify-in"];
    private static readonly HashSet<string> SupportedFingerprints = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "firefox",
        "edge",
        "safari",
        "360",
        "qq",
        "ios",
        "android",
        "random",
        "randomized",
    };

    public static string Render(ServerConfig server, SingBoxRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        var settings = options ?? new SingBoxRenderOptions();
        Validate(server, settings);

        var blockIpv6 = settings.BlockIpv6;
        var splitTunneling = settings.SplitTunneling;
        if (splitTunneling.Enabled)
        {
            SplitTunnelingRenderer.Validate(splitTunneling.Profile);
        }

        var effectiveLanBypass = splitTunneling.Enabled && splitTunneling.Profile.Enabled ? splitTunneling.Profile.LanBypass : settings.LanBypass;
        var routeOptions = settings.Routes with
        {
            BlockIpv6 = blockIpv6,
            LanBypass = effectiveLanBypass,
            StrictRoute = settings.StrictRoute,
            AutoRoute = settings.AutoRoute,
        };
        var dnsOptions = settings.Dns with { BlockIpv6 = blockIpv6, LanBypass = effectiveLanBypass };

        var proxyOutbounds = new List<Dictionary<string, object?>>();
        var endpoints = new List<Dictionary<string, object?>>();
        if (server.Protocol == ServerProtocol.WireGuard)
        {
            endpoints.Add(RenderWireGuard(server));
        }
        else
        {
            proxyOutbounds.Add(RenderProxyOutbound(server));
        }

        proxyOutbounds.Add(new Dictionary<string, object?> { ["type"] = "direct", ["tag"] = "direct" });
        proxyOutbounds.Add(new Dictionary<string, object?> { ["type"] = "block", ["tag"] = "block" });

        var inbound = settings.Mode == VpnConnectionMode.SystemProxy
            ? CreateMixedInbound(settings)
            : CreateTunInbound(settings, routeOptions);
        var inbounds = new List<Dictionary<string, object?>> { inbound };
        var hasVerificationInbound = settings.Mode == VpnConnectionMode.Tunnel
            && settings.VerificationProxyPort is int verificationPort
            && verificationPort > 0;
        if (hasVerificationInbound)
        {
            inbounds.Add(new Dictionary<string, object?>
            {
                ["type"] = "mixed",
                ["tag"] = "verify-in",
                ["listen"] = settings.LocalProxyListen,
                ["listen_port"] = settings.VerificationProxyPort,
            });
        }

        var dns = DnsManager.CreateDns(dnsOptions);
        SplitTunnelingRenderer.ApplyDns(dns, splitTunneling);
        var route = RouteManager.CreateRoute(routeOptions);
        SplitTunnelingRenderer.ApplyRoute(route, splitTunneling);
        if (hasVerificationInbound && route["rules"] is List<Dictionary<string, object?>> routeRules)
        {
            // Verification must use the VPN outbound even when split tunneling sends other traffic direct.
            routeRules.Insert(0, new Dictionary<string, object?>
            {
                ["inbound"] = VerificationInboundTags,
                ["outbound"] = "proxy",
            });
        }

        var config = new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?> { ["level"] = "warn", ["timestamp"] = true },
            ["dns"] = dns,
            ["inbounds"] = inbounds,
            ["outbounds"] = proxyOutbounds,
            ["endpoints"] = endpoints,
            ["route"] = route,
        };

        if (settings.ClashApiPort is not null)
        {
            config["experimental"] = new Dictionary<string, object?>
            {
                ["clash_api"] = new Dictionary<string, object?>
                {
                    ["external_controller"] = $"127.0.0.1:{settings.ClashApiPort}",
                    ["secret"] = settings.ClashApiSecret ?? string.Empty,
                    ["default_mode"] = "rule",
                },
            };
        }

        return JsonSerializer.Serialize(config, SerializerOptions);
    }

    public static string RenderProbe(ServerConfig server, int localProxyPort)
    {
        var rendered = Render(server, new SingBoxRenderOptions
        {
            Mode = VpnConnectionMode.SystemProxy,
            LocalProxyPort = localProxyPort,
            BlockIpv6 = false,
            LanBypass = false,
            StrictRoute = false,
            AutoRoute = false,
            DnsLeakProtection = true,
            // Probes have no TUN adapter, so there is nothing to route around. Binding the
            // probe's outbound socket to the auto-detected interface breaks checks when another
            // virtual adapter (for example Cloudflare WARP) is present, while normal OS routing
            // still sends the connection to the VPN server.
            Routes = new RouteOptions { AutoDetectInterface = false },
        });
        return rendered;
    }

    private static Dictionary<string, object?> CreateTunInbound(SingBoxRenderOptions settings, RouteOptions routeOptions)
    {
        var address = new List<string> { "172.19.0.1/30" };
        if (settings.IncludeIpv6Address && !settings.BlockIpv6)
        {
            address.Add("fdfe:dcba:9876::1/126");
        }

        var inbound = new Dictionary<string, object?>
        {
            ["type"] = "tun",
            ["tag"] = "tun-in",
            ["interface_name"] = settings.AdapterName,
            ["address"] = address,
            ["mtu"] = settings.TunMtu,
            ["auto_route"] = routeOptions.AutoRoute,
            ["strict_route"] = settings.StrictRoute || settings.DnsLeakProtection,
            ["stack"] = "mixed",
        };

        var exclusions = routeOptions.RouteExcludeAddresses.ToList();
        if (routeOptions.LanBypass)
        {
            exclusions.AddRange(RouteManager.PrivateAddressRanges);
        }

        if (exclusions.Count > 0)
        {
            inbound["route_exclude_address"] = exclusions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        return inbound;
    }

    private static Dictionary<string, object?> CreateMixedInbound(SingBoxRenderOptions settings)
    {
        return new Dictionary<string, object?>
        {
            ["type"] = "mixed",
            ["tag"] = "mixed-in",
            ["listen"] = settings.LocalProxyListen,
            ["listen_port"] = settings.LocalProxyPort,
        };
    }

    private static Dictionary<string, object?> RenderProxyOutbound(ServerConfig server)
    {
        var p = server.Parameters;
        var output = new Dictionary<string, object?>
        {
            ["tag"] = "proxy",
            ["server"] = server.Host,
            ["server_port"] = server.Port,
        };

        switch (server.Protocol)
        {
            case ServerProtocol.VLess:
                output["type"] = "vless";
                output["uuid"] = Required(server, "uuid", "id");
                if (Param(p, "encryption") is { Length: > 0 } encryption && !encryption.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException("VLESS encryption other than none is not supported.");
                }

                if (Param(p, "flow") is { Length: > 0 } flow)
                {
                    output["flow"] = flow;
                }

                AddNetwork(output, p, defaultNetwork: "tcp");
                AddTls(output, server, p, Param(p, "security") ?? Param(p, "tls") ?? "none");
                break;

            case ServerProtocol.VMess:
                output["type"] = "vmess";
                output["uuid"] = Required(server, "uuid", "id");
                output["security"] = Param(p, "security", "cipher", "scy") ?? "auto";
                output["alter_id"] = ParseInt(Param(p, "alter_id", "aid"), fallback: 0);
                AddNetwork(output, p, defaultNetwork: "tcp");
                AddTls(output, server, p, Param(p, "tls", "security_tls", "transport_security") ?? "none");
                break;

            case ServerProtocol.Trojan:
                output["type"] = "trojan";
                output["password"] = Required(server, "password");
                AddNetwork(output, p, defaultNetwork: "tcp");
                AddTls(output, server, p, Param(p, "security") ?? "tls");
                break;

            case ServerProtocol.Shadowsocks:
                output["type"] = "shadowsocks";
                output["method"] = Required(server, "method", "cipher");
                output["password"] = Required(server, "password");
                if (Param(p, "network") is { Length: > 0 } network)
                {
                    output["network"] = NormalizeShadowsocksNetwork(network);
                }

                if (Param(p, "plugin") is { Length: > 0 } plugin)
                {
                    output["plugin"] = plugin;
                    output["plugin_opts"] = Param(p, "plugin_options", "plugin_opts", "plugin-options") ?? string.Empty;
                }

                if (IsTrue(Param(p, "udp_over_tcp", "uot", "udp-over-tcp")))
                {
                    output["udp_over_tcp"] = true;
                }

                break;

            default:
                throw new NotSupportedException("Unsupported proxy protocol.");
        }

        return output;
    }

    private static Dictionary<string, object?> RenderWireGuard(ServerConfig server)
    {
        var p = server.Parameters;
        var localAddresses = SplitList(Param(p, "local_address", "local_addresses", "address") ?? "10.0.0.2/32");
        var peer = new Dictionary<string, object?>
        {
            ["address"] = server.Host,
            ["port"] = server.Port,
            ["public_key"] = Required(server, "public_key"),
            ["allowed_ips"] = SplitList(Param(p, "allowed_ips", "allowedIPs") ?? "0.0.0.0/0,::/0"),
        };

        if (Param(p, "pre_shared_key", "preshared_key", "presharedkey") is { Length: > 0 } preSharedKey)
        {
            peer["pre_shared_key"] = preSharedKey;
        }

        if (Param(p, "keepalive", "persistent_keepalive") is { Length: > 0 } keepalive)
        {
            peer["persistent_keepalive_interval"] = ParseInt(keepalive, fallback: 0);
        }

        if (Param(p, "reserved") is { Length: > 0 } reserved)
        {
            var bytes = reserved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(static value => int.TryParse(value, out var number) ? number : -1)
                .ToList();
            if (bytes.Count > 0 && bytes.All(static value => value is >= 0 and <= 255))
            {
                peer["reserved"] = bytes;
            }
        }

        var output = new Dictionary<string, object?>
        {
            ["type"] = "wireguard",
            ["tag"] = "proxy",
            ["address"] = localAddresses,
            ["private_key"] = Required(server, "private_key"),
            ["peers"] = new List<Dictionary<string, object?>> { peer },
        };
        if (Param(p, "mtu") is { Length: > 0 } mtu)
        {
            output["mtu"] = ParseInt(mtu, fallback: 1420);
        }

        return output;
    }

    private static void AddNetwork(Dictionary<string, object?> output, Dictionary<string, string> p, string defaultNetwork)
    {
        var rawNetwork = (Param(p, "network", "net", "type") ?? defaultNetwork).Trim().ToLowerInvariant();
        var network = rawNetwork switch
        {
            "" or "none" or "tcp" or "raw" => "tcp",
            "ws" or "websocket" => "ws",
            "h2" or "http2" => "http",
            _ => rawNetwork,
        };

        if (network is "xhttp" or "splithttp" or "mkcp" or "kcp" or "domainsocket" or "ds")
        {
            throw new NotSupportedException($"Unsupported sing-box V2Ray transport: {network}.");
        }

        if (network == "udp")
        {
            output["network"] = "udp";
            return;
        }

        var transport = CreateTransport(network, p);
        if (transport is not null)
        {
            output["transport"] = transport;
        }
    }

    private static Dictionary<string, object?>? CreateTransport(string network, Dictionary<string, string> p)
    {
        if (network == "tcp")
        {
            return null;
        }

        var transport = new Dictionary<string, object?>();
        var path = Param(p, "path") ?? string.Empty;
        var host = Param(p, "host_header", "host", "authority") ?? string.Empty;
        switch (network)
        {
            case "ws":
                transport["type"] = "ws";
                transport["path"] = path;
                if (host.Length > 0)
                {
                    transport["headers"] = new Dictionary<string, string> { ["Host"] = host };
                }

                break;

            case "http":
                transport["type"] = "http";
                transport["path"] = path;
                if (host.Length > 0)
                {
                    transport["host"] = new List<string> { host };
                }

                break;

            case "httpupgrade":
                transport["type"] = "httpupgrade";
                transport["path"] = path;
                if (host.Length > 0)
                {
                    transport["host"] = host;
                }

                break;

            case "grpc":
                transport["type"] = "grpc";
                transport["service_name"] = Param(p, "service_name", "serviceName") ?? string.Empty;
                break;

            case "quic":
                transport["type"] = "quic";
                break;

            default:
                throw new NotSupportedException($"Unsupported V2Ray transport: {network}.");
        }

        return transport;
    }

    private static void AddTls(Dictionary<string, object?> output, ServerConfig server, Dictionary<string, string> p, string security)
    {
        var mode = security.Trim().ToLowerInvariant();
        if (mode is "" or "none" or "0" or "false" or "off")
        {
            return;
        }

        var tls = new Dictionary<string, object?> { ["enabled"] = true };
        var serverName = Param(p, "sni", "server_name", "servername", "peer", "host_header") ?? server.Host;
        if (!string.IsNullOrWhiteSpace(serverName))
        {
            tls["server_name"] = serverName;
        }

        if (IsTrue(Param(p, "allowInsecure", "allow_insecure", "insecure", "skip-cert-verify")) || server.RiskFlags.Contains(ServerRisk.InsecureCertificate))
        {
            tls["insecure"] = true;
        }

        if (SplitList(Param(p, "alpn") ?? string.Empty) is { Count: > 0 } alpn)
        {
            tls["alpn"] = alpn;
        }

        if (Param(p, "fingerprint", "fp") is { Length: > 0 } fingerprint
            && NormalizeFingerprint(fingerprint) is { Length: > 0 } normalizedFingerprint)
        {
            tls["utls"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["fingerprint"] = normalizedFingerprint,
            };
        }

        if (mode == "reality")
        {
            tls["reality"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["public_key"] = Required(server, "public_key", "pbk"),
                ["short_id"] = Param(p, "short_id", "sid") ?? string.Empty,
            };
        }
        else if (mode is not ("tls" or "xtls" or "1" or "true"))
        {
            throw new NotSupportedException($"Unsupported TLS security mode: {mode}.");
        }

        output["tls"] = tls;
    }

    private static string? NormalizeFingerprint(string fingerprint)
    {
        var normalized = fingerprint.Trim().ToLowerInvariant();
        if (normalized is "" or "none" or "disabled" or "off")
        {
            return null;
        }

        // Public subscriptions often contain uTLS names that sing-box rejects (for example
        // "unsafe" or "golang"). Fall back to sing-box's default chrome fingerprint instead
        // of failing to start the whole configuration.
        return SupportedFingerprints.Contains(normalized) ? normalized : "chrome";
    }

    private static string NormalizeShadowsocksNetwork(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "tcp" => "tcp",
            "udp" => "udp",
            "both" or "tcp_udp" or "tcp,udp" or "tcp+udp" or "" => "tcp_udp",
            _ => throw new NotSupportedException("Unsupported Shadowsocks network."),
        };
    }

    private static List<string> SplitList(string value)
    {
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static int ParseInt(string? value, int fallback)
    {
        return int.TryParse(value, out var number) ? number : fallback;
    }

    private static bool IsTrue(string? value)
    {
        return value is not null && (value.Equals("1", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    private static string Required(ServerConfig server, params string[] keys)
    {
        return Param(server.Parameters, keys) ?? throw new ArgumentException($"Missing required server parameter: {keys[0]}.", nameof(server));
    }

    private static string? Param(Dictionary<string, string> parameters, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (parameters.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static void Validate(ServerConfig server, SingBoxRenderOptions settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server.Host);
        if (server.Port is < 1 or > 65535)
        {
            throw new ArgumentException("Invalid server port.", nameof(server));
        }

        if (string.IsNullOrWhiteSpace(server.Id))
        {
            throw new ArgumentException("Server id is required.", nameof(server));
        }

        if (!IPAddress.TryParse(server.Host, out _) && !Uri.CheckHostName(server.Host).Equals(UriHostNameType.Dns))
        {
            // Sing-box also accepts domain names; Uri.CheckHostName(Dns) normally covers this. Keep validation permissive.
        }

        if (settings.TunMtu is < 576 or > 9000)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Invalid TUN MTU.");
        }

        if (settings.LocalProxyPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Invalid local proxy port.");
        }

        if (!string.IsNullOrWhiteSpace(settings.LocalProxyListen))
        {
            if (!IPAddress.TryParse(settings.LocalProxyListen, out var listenAddress))
            {
                throw new ArgumentException("Local proxy listen address must be an IP address.", nameof(settings));
            }

            if (!IPAddress.IsLoopback(listenAddress))
            {
                throw new ArgumentException("Local proxy listen address must be loopback.", nameof(settings));
            }
        }
    }
}
