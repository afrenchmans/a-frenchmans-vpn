using System.Text.Json;
using VpnClient.Contracts;
using VpnClient.Core.Models;
using VpnClient.Core.SingBox;

namespace VpnClient.Tests.SingBox;

public sealed class SingBoxConfigRendererTests
{
    private const string WireGuardKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    [Fact]
    public void RendersVlessVmessTrojanShadowsocksAndWireGuard()
    {
        var samples = new List<ServerConfig>
        {
            Server(ServerProtocol.VLess, new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["security"] = "tls", ["encryption"] = "none" }),
            Server(ServerProtocol.VMess, new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["tls"] = "tls", ["security"] = "aes-128-gcm" }),
            Server(ServerProtocol.Trojan, new() { ["password"] = "secret", ["security"] = "tls" }),
            Server(ServerProtocol.Shadowsocks, new() { ["method"] = "aes-256-gcm", ["password"] = "secret" }),
            Server(ServerProtocol.WireGuard, new() { ["private_key"] = WireGuardKey, ["public_key"] = WireGuardKey, ["local_address"] = "10.0.0.2/32" }),
        };

        var expectedTypes = new[] { "vless", "vmess", "trojan", "shadowsocks", "wireguard" };
        for (var index = 0; index < samples.Count; index++)
        {
            using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(samples[index]));
            var root = document.RootElement;
            if (samples[index].Protocol == ServerProtocol.WireGuard)
            {
                var endpoint = Assert.Single(root.GetProperty("endpoints").EnumerateArray());
                Assert.Equal(expectedTypes[index], endpoint.GetProperty("type").GetString());
                Assert.Equal("proxy", endpoint.GetProperty("tag").GetString());
                Assert.DoesNotContain(root.GetProperty("outbounds").EnumerateArray(), static outbound => outbound.GetProperty("tag").GetString() == "proxy");
            }
            else
            {
                var proxy = root.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
                Assert.Equal(expectedTypes[index], proxy.GetProperty("type").GetString());
            }
        }
    }

    [Fact]
    public void RendersVlessRealityWsTransportAndTlsParameters()
    {
        var server = Server(ServerProtocol.VLess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["encryption"] = "none",
            ["security"] = "reality",
            ["network"] = "ws",
            ["path"] = "/ws",
            ["host_header"] = "cdn.example",
            ["sni"] = "example.com",
            ["fingerprint"] = "chrome",
            ["public_key"] = "ul8AVhBVXLYBdm5HAPwxcS6oIukYQA-rYdFOg9sdvA8",
            ["short_id"] = "abcd",
            ["flow"] = "xtls-rprx-vision",
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server));
        var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
        var tls = proxy.GetProperty("tls");
        Assert.True(tls.GetProperty("enabled").GetBoolean());
        Assert.Equal("example.com", tls.GetProperty("server_name").GetString());
        Assert.Equal("chrome", tls.GetProperty("utls").GetProperty("fingerprint").GetString());
        Assert.True(tls.GetProperty("reality").GetProperty("enabled").GetBoolean());
        Assert.Equal("ul8AVhBVXLYBdm5HAPwxcS6oIukYQA-rYdFOg9sdvA8", tls.GetProperty("reality").GetProperty("public_key").GetString());
        Assert.Equal("abcd", tls.GetProperty("reality").GetProperty("short_id").GetString());
        var transport = proxy.GetProperty("transport");
        Assert.Equal("ws", transport.GetProperty("type").GetString());
        Assert.Equal("/ws", transport.GetProperty("path").GetString());
        Assert.Equal("cdn.example", transport.GetProperty("headers").GetProperty("Host").GetString());
    }

    [Fact]
    public void ProbeModeDoesNotBindOutboundToAutoDetectedInterface()
    {
        var server = Server(ServerProtocol.VLess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["encryption"] = "none",
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.RenderProbe(server, 1080));
        var root = document.RootElement;
        var inbound = Assert.Single(root.GetProperty("inbounds").EnumerateArray());
        Assert.Equal("mixed", inbound.GetProperty("type").GetString());
        Assert.Equal(1080, inbound.GetProperty("listen_port").GetInt32());
        var route = root.GetProperty("route");
        Assert.Equal("proxy", route.GetProperty("final").GetString());
        Assert.False(route.GetProperty("auto_detect_interface").GetBoolean());
    }

    [Fact]
    public void TunModeUsesWintunRoutesRemoteDnsBlocksIpv6AndLanBypass()
    {
        var server = Server(ServerProtocol.VLess, new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["encryption"] = "none" });
        var rendered = SingBoxConfigRenderer.Render(server, new SingBoxRenderOptions
        {
            Mode = VpnConnectionMode.Tunnel,
            AdapterName = "VpnClientTest",
            BlockIpv6 = true,
            LanBypass = true,
            StrictRoute = true,
            DnsLeakProtection = true,
        });

        using var document = JsonDocument.Parse(rendered);
        var root = document.RootElement;
        var inbound = Assert.Single(root.GetProperty("inbounds").EnumerateArray());
        Assert.Equal("tun", inbound.GetProperty("type").GetString());
        Assert.Equal("VpnClientTest", inbound.GetProperty("interface_name").GetString());
        Assert.True(inbound.GetProperty("auto_route").GetBoolean());
        Assert.True(inbound.GetProperty("strict_route").GetBoolean());
        var excluded = inbound.GetProperty("route_exclude_address").EnumerateArray().Select(static value => value.GetString()!).ToList();
        Assert.Contains("192.168.0.0/16", excluded);
        Assert.Contains("10.0.0.0/8", excluded);

        var route = root.GetProperty("route");
        Assert.Equal("proxy", route.GetProperty("final").GetString());
        Assert.True(route.GetProperty("auto_detect_interface").GetBoolean());
        Assert.Equal("local-dns", route.GetProperty("default_domain_resolver").GetString());
        var rules = route.GetProperty("rules").EnumerateArray().ToList();
        Assert.Contains(rules, static rule => rule.TryGetProperty("ip_version", out var ipVersion) && ipVersion.GetInt32() == 6 && rule.GetProperty("outbound").GetString() == "block");
        Assert.Contains(rules, static rule => rule.TryGetProperty("ip_is_private", out var ipIsPrivate) && ipIsPrivate.GetBoolean() && rule.GetProperty("outbound").GetString() == "direct");

        var dns = root.GetProperty("dns");
        Assert.Equal("remote-dns", dns.GetProperty("final").GetString());
        Assert.Equal("3s", dns.GetProperty("timeout").GetString());
        Assert.Equal("ipv4_only", dns.GetProperty("strategy").GetString());
        var dnsServers = dns.GetProperty("servers").EnumerateArray().ToList();
        Assert.Equal(
            ["local-dns", "remote-dns", "remote-dns-2", "remote-dns-3"],
            dnsServers.Select(static server => server.GetProperty("tag").GetString()).ToArray());
        var remote = dnsServers.Single(static server => server.GetProperty("tag").GetString() == "remote-dns");
        Assert.Equal("https", remote.GetProperty("type").GetString());
        Assert.Equal("proxy", remote.GetProperty("detour").GetString());
        Assert.Equal("/dns-query", remote.GetProperty("path").GetString());
        Assert.Equal("cloudflare-dns.com", remote.GetProperty("tls").GetProperty("server_name").GetString());

        var dnsRules = dns.GetProperty("rules").EnumerateArray().ToList();
        var evaluatedTags = dnsRules
            .Where(static rule => rule.GetProperty("action").GetString() == "evaluate")
            .Select(static rule => (server: rule.GetProperty("server").GetString(), tag: rule.GetProperty("tag").GetString()))
            .ToList();
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], evaluatedTags.Select(static item => item.server).ToArray());
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], evaluatedTags.Select(static item => item.tag).ToArray());
        Assert.DoesNotContain(dnsRules, static rule => rule.TryGetProperty("speculative", out _));
        var respondRules = dnsRules
            .Where(static rule => rule.GetProperty("action").GetString() == "respond")
            .ToList();
        Assert.Equal(6, respondRules.Count);
        foreach (var tag in new[] { "remote-dns", "remote-dns-2", "remote-dns-3" })
        {
            Assert.Contains(respondRules, rule => rule.GetProperty("match_response").GetString() == tag
                && rule.GetProperty("response_rcode").GetString() == "NOERROR"
                && rule.GetProperty("race").GetBoolean());
            Assert.Contains(respondRules, rule => rule.GetProperty("match_response").GetString() == tag
                && rule.GetProperty("response_rcode").GetString() == "NXDOMAIN"
                && rule.GetProperty("race").GetBoolean());
        }
    }

    [Fact]
    public void TunnelModeWithVerificationProxyForcesLoopbackTrafficThroughVpn()
    {
        var server = Server(ServerProtocol.VLess, new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["encryption"] = "none" });
        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server, new SingBoxRenderOptions
        {
            Mode = VpnConnectionMode.Tunnel,
            VerificationProxyPort = 2081,
        }));

        var inbounds = document.RootElement.GetProperty("inbounds").EnumerateArray().ToList();
        Assert.Equal(2, inbounds.Count);
        var verification = inbounds.Single(static inbound => inbound.GetProperty("tag").GetString() == "verify-in");
        Assert.Equal("mixed", verification.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", verification.GetProperty("listen").GetString());
        Assert.Equal(2081, verification.GetProperty("listen_port").GetInt32());

        var firstRule = document.RootElement.GetProperty("route").GetProperty("rules").EnumerateArray().First();
        Assert.Equal("proxy", firstRule.GetProperty("outbound").GetString());
        Assert.Equal("verify-in", firstRule.GetProperty("inbound").EnumerateArray().Single().GetString());
    }

    [Fact]
    public void SystemProxyModeUsesLoopbackMixedInbound()
    {
        var server = Server(ServerProtocol.Trojan, new() { ["password"] = "secret" });
        var rendered = SingBoxConfigRenderer.Render(server, new SingBoxRenderOptions { Mode = VpnConnectionMode.SystemProxy, LocalProxyPort = 2080 });
        using var document = JsonDocument.Parse(rendered);
        var inbound = Assert.Single(document.RootElement.GetProperty("inbounds").EnumerateArray());
        Assert.Equal("mixed", inbound.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", inbound.GetProperty("listen").GetString());
        Assert.Equal(2080, inbound.GetProperty("listen_port").GetInt32());
    }

    [Theory]
    [InlineData("xhttp")]
    [InlineData("splithttp")]
    public void RejectsXhttpTransportsExplicitly(string network)
    {
        var server = Server(ServerProtocol.VMess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["network"] = network,
        });

        var error = Assert.Throws<NotSupportedException>(() => SingBoxConfigRenderer.Render(server));
        Assert.Contains(network, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RawNetworkMapsToTcpWithoutTransport()
    {
        var server = Server(ServerProtocol.VMess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["network"] = "raw",
            ["tls"] = "tls",
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server));
        var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
        Assert.False(proxy.TryGetProperty("transport", out _));
        Assert.False(proxy.TryGetProperty("network", out _));
    }

    [Fact]
    public void UdpNetworkIsPreservedForVmess()
    {
        var server = Server(ServerProtocol.VMess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["network"] = "udp",
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server));
        var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
        Assert.Equal("udp", proxy.GetProperty("network").GetString());
        Assert.False(proxy.TryGetProperty("transport", out _));
    }

    [Theory]
    [InlineData("unsafe", "chrome")]
    [InlineData("golang", "chrome")]
    [InlineData("Chrome", "chrome")]
    [InlineData("Randomized", "randomized")]
    [InlineData("QQ", "qq")]
    [InlineData("360", "360")]
    public void FingerprintIsNormalizedOrFallsBackToChrome(string fingerprint, string expected)
    {
        var server = Server(ServerProtocol.VLess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["encryption"] = "none",
            ["security"] = "tls",
            ["fingerprint"] = fingerprint,
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server));
        var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
        var utls = proxy.GetProperty("tls").GetProperty("utls");
        Assert.True(utls.GetProperty("enabled").GetBoolean());
        Assert.Equal(expected, utls.GetProperty("fingerprint").GetString());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("disabled")]
    [InlineData("off")]
    public void DisabledFingerprintOmitsUtls(string fingerprint)
    {
        var server = Server(ServerProtocol.VLess, new()
        {
            ["uuid"] = "11111111-1111-4111-8111-111111111111",
            ["encryption"] = "none",
            ["security"] = "tls",
            ["fingerprint"] = fingerprint,
        });

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server));
        var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray().Single(static outbound => outbound.GetProperty("tag").GetString() == "proxy");
        Assert.False(proxy.GetProperty("tls").TryGetProperty("utls", out _));
    }

    [Fact]
    public void RejectsUnsupportedTransportAndMissingSecretsWithoutEchoingRawLinks()
    {
        var unsupported = Server(ServerProtocol.VLess, new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["network"] = "mkcp", ["encryption"] = "none" });
        var missing = Server(ServerProtocol.Trojan, []);

        var unsupportedError = Assert.Throws<NotSupportedException>(() => SingBoxConfigRenderer.Render(unsupported));
        var missingError = Assert.Throws<ArgumentException>(() => SingBoxConfigRenderer.Render(missing));
        Assert.DoesNotContain("vless://", unsupportedError.Message);
        Assert.DoesNotContain("trojan://", missingError.Message);
    }

    private static ServerConfig Server(ServerProtocol protocol, Dictionary<string, string> parameters) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Protocol = protocol,
        Host = protocol == ServerProtocol.WireGuard ? "wg.example.com" : "example.com",
        Port = protocol == ServerProtocol.WireGuard ? 51820 : 443,
        DisplayName = protocol.ToString(),
        Parameters = parameters,
    };
}
