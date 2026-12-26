using VpnClient.Core.SingBox;

namespace VpnClient.Tests.SingBox;

public sealed class DnsManagerTests
{
    [Fact]
    public void DefaultDohConfigRacesThreeIndependentProviders()
    {
        var dns = DnsManager.CreateDns(new DnsOptions());

        Assert.Equal("remote-dns", dns["final"]);
        Assert.Equal("3s", dns["timeout"]);
        Assert.Equal("ipv4_only", dns["strategy"]);
        Assert.Equal(false, dns["reverse_mapping"]);

        var servers = Assert.IsType<List<Dictionary<string, object?>>>(dns["servers"]);
        Assert.Equal(4, servers.Count);
        Assert.Equal("local", servers[0]["type"]);
        Assert.Equal("local-dns", servers[0]["tag"]);

        var remoteServers = servers.Skip(1).ToList();
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], remoteServers.Select(static server => (string)server["tag"]!).ToArray());
        AssertDohServer(remoteServers[0], "1.1.1.1", 443, "/dns-query", "cloudflare-dns.com");
        AssertDohServer(remoteServers[1], "8.8.8.8", 443, "/dns-query", "dns.google");
        AssertDohServer(remoteServers[2], "9.9.9.9", 443, "/dns-query", "dns.quad9.net");

        var rules = Assert.IsType<List<Dictionary<string, object?>>>(dns["rules"]);
        Assert.Equal(9, rules.Count);

        var evaluateRules = rules.Where(static rule => (string?)rule["action"] == "evaluate").ToList();
        var respondRules = rules.Where(static rule => (string?)rule["action"] == "respond").ToList();
        Assert.Equal(3, evaluateRules.Count);
        Assert.Equal(6, respondRules.Count);
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], evaluateRules.Select(static rule => (string)rule["server"]!).ToArray());
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], evaluateRules.Select(static rule => (string)rule["tag"]!).ToArray());
        Assert.DoesNotContain(rules, static rule => rule.ContainsKey("speculative"));

        foreach (var tag in new[] { "remote-dns", "remote-dns-2", "remote-dns-3" })
        {
            Assert.Contains(respondRules, rule =>
                (string?)rule["match_response"] == tag
                && (string?)rule["response_rcode"] == "NOERROR"
                && rule.TryGetValue("race", out var race)
                && race is true);
            Assert.Contains(respondRules, rule =>
                (string?)rule["match_response"] == tag
                && (string?)rule["response_rcode"] == "NXDOMAIN"
                && rule.TryGetValue("race", out var race)
                && race is true);
        }

        var lastEvaluateIndex = rules.FindLastIndex(static rule => (string?)rule["action"] == "evaluate");
        var firstRespondIndex = rules.FindIndex(static rule => (string?)rule["action"] == "respond");
        Assert.True(lastEvaluateIndex < firstRespondIndex);
    }

    [Fact]
    public void SingleDohProviderDoesNotEmitRaceRules()
    {
        var dns = DnsManager.CreateDns(new DnsOptions { DohFallbacks = [] });

        var servers = Assert.IsType<List<Dictionary<string, object?>>>(dns["servers"]);
        Assert.Equal(2, servers.Count);
        Assert.Equal("remote-dns", servers[1]["tag"]);
        Assert.Empty(Assert.IsType<List<Dictionary<string, object?>>>(dns["rules"]));
        Assert.Equal("remote-dns", dns["final"]);
    }

    [Fact]
    public void InvalidAndDuplicateFallbacksAreIgnored()
    {
        var dns = DnsManager.CreateDns(new DnsOptions
        {
            DohFallbacks =
            [
                new DohEndpoint { Url = "https://1.1.1.1/dns-query", ServerName = "cloudflare-dns.com" },
                new DohEndpoint { Url = "https://1.1.1.1:443/dns-query", ServerName = "cloudflare-dns.com" },
                new DohEndpoint { Url = "http://8.8.8.8/dns-query", ServerName = "dns.google" },
                new DohEndpoint { Url = "not-a-url" },
                new DohEndpoint { Url = "https://backup.example/dns-query" },
            ],
        });

        var servers = Assert.IsType<List<Dictionary<string, object?>>>(dns["servers"]);
        Assert.Equal(3, servers.Count);
        Assert.Equal("remote-dns-2", servers[2]["tag"]);
        AssertDohServer(servers[2], "backup.example", 443, "/dns-query", "backup.example");

        var rules = Assert.IsType<List<Dictionary<string, object?>>>(dns["rules"]);
        Assert.Equal(6, rules.Count);
        Assert.DoesNotContain(rules, static rule =>
            rule.TryGetValue("match_response", out var tag) && tag is "remote-dns-3");
    }

    [Fact]
    public void DohServerPreservesPathQueryPortAndDerivedServerName()
    {
        var dns = DnsManager.CreateDns(new DnsOptions
        {
            DohUrl = "https://dns.example:8443/custom/query?token=abc",
            DohServerName = null,
            DohFallbacks = [],
        });

        var server = Assert.IsType<List<Dictionary<string, object?>>>(dns["servers"])[1];
        AssertDohServer(server, "dns.example", 8443, "/custom/query?token=abc", "dns.example");

        var ipDns = DnsManager.CreateDns(new DnsOptions
        {
            DohUrl = "https://192.0.2.10/dns-query",
            DohServerName = null,
            DohFallbacks = [],
        });
        var ipServer = Assert.IsType<List<Dictionary<string, object?>>>(ipDns["servers"])[1];
        var ipTls = Assert.IsType<Dictionary<string, object?>>(ipServer["tls"]);
        Assert.False(ipTls.ContainsKey("server_name"));
    }

    [Theory]
    [InlineData(DnsEncryptionMode.DoT, "tls")]
    [InlineData(DnsEncryptionMode.Udp, "udp")]
    public void NonDohModesUseSingleRemoteServerWithoutRaceRules(DnsEncryptionMode mode, string expectedType)
    {
        var dns = DnsManager.CreateDns(new DnsOptions
        {
            Encryption = mode,
            QueryTimeout = "5s",
            BlockIpv6 = false,
            DnsStrategy = "prefer_ipv4",
        });

        var servers = Assert.IsType<List<Dictionary<string, object?>>>(dns["servers"]);
        Assert.Equal(2, servers.Count);
        Assert.Equal(expectedType, servers[1]["type"]);
        Assert.Equal("remote-dns", servers[1]["tag"]);
        Assert.Equal("proxy", servers[1]["detour"]);
        Assert.Empty(Assert.IsType<List<Dictionary<string, object?>>>(dns["rules"]));
        Assert.Equal("remote-dns", dns["final"]);
        Assert.Equal("5s", dns["timeout"]);
        Assert.Equal("prefer_ipv4", dns["strategy"]);
    }

    [Fact]
    public void InvalidPrimaryDohUrlIsRejected()
    {
        Assert.Throws<ArgumentException>(() => DnsManager.CreateDns(new DnsOptions { DohUrl = "http://1.1.1.1/dns-query" }));
    }

    private static void AssertDohServer(Dictionary<string, object?> server, string host, int port, string path, string expectedServerName)
    {
        Assert.Equal("https", server["type"]);
        Assert.Equal(host, server["server"]);
        Assert.Equal(port, server["server_port"]);
        Assert.Equal(path, server["path"]);
        Assert.Equal("proxy", server["detour"]);
        var tls = Assert.IsType<Dictionary<string, object?>>(server["tls"]);
        Assert.True(Assert.IsType<bool>(tls["enabled"]));
        Assert.Equal(expectedServerName, tls["server_name"]);
    }
}
