using System.Text;
using System.Text.Json;
using VpnClient.Core.Models;
using VpnClient.Core.Parsing;

namespace VpnClient.Tests.Parsing;

public sealed class SubscriptionParserTests
{
    private const string Vless = "vless://11111111-1111-4111-8111-111111111111@example.com:443?encryption=none&security=tls#One";
    private const string VlessDuplicate = "vless://11111111-1111-4111-8111-111111111111@example.com:443?encryption=none&security=tls#Duplicate";
    private const string Trojan = "trojan://password@trojan.example.com:443?security=tls#Two";
    private const string WireGuardKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    [Fact]
    public void PlainSubscriptionParsesDeduplicatesAndReportsInvalidLines()
    {
        var content = string.Join('\n', Vless, VlessDuplicate, Trojan, "not-a-server");

        var result = SubscriptionParser.Parse(content, "source");

        Assert.Equal(2, result.Servers.Count);
        Assert.Contains(result.Servers, static s => s.Protocol == ServerProtocol.VLess);
        Assert.Contains(result.Servers, static s => s.Protocol == ServerProtocol.Trojan);
        Assert.NotEmpty(result.Errors);
        var vless = result.Servers.Single(static s => s.Protocol == ServerProtocol.VLess);
        Assert.Single(vless.Sources, static source => source == "source");
    }

    [Fact]
    public void Base64SubscriptionIsDecoded()
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\n', Vless, Trojan)));

        var result = SubscriptionParser.Parse(encoded);

        Assert.Equal(SubscriptionFormat.Base64ShareLinks, result.Format);
        Assert.Equal(2, result.Servers.Count);
    }

    [Fact]
    public void Base64UrlsafeAndUnpaddedPayloadIsDecoded()
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(Vless)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var result = SubscriptionParser.Parse(encoded);

        var server = Assert.Single(result.Servers);
        Assert.Equal("example.com", server.Host);
    }

    [Fact]
    public void JsonSubscriptionCollectsSupportedLinksRecursively()
    {
        var json = JsonSerializer.Serialize(new
        {
            servers = new object[]
            {
                new { name = "one", link = Vless },
                new { name = "two", url = Trojan },
                new { name = "duplicate", config = VlessDuplicate },
            },
            extra = "https://example.com/subscription",
        });

        var result = SubscriptionParser.Parse(json, "json-source", "json-id");

        Assert.Equal(SubscriptionFormat.JsonLinks, result.Format);
        Assert.Equal(2, result.Servers.Count);
        Assert.All(result.Servers, static server => Assert.Equal("json-source", server.Source));
    }

    [Fact]
    public void WireGuardSubscriptionIsParsed()
    {
        var content = $$"""
            [Interface]
            PrivateKey = {{WireGuardKey}}
            Address = 10.0.0.2/32

            [Peer]
            PublicKey = {{WireGuardKey}}
            Endpoint = wg.example.com:51820
            AllowedIPs = 0.0.0.0/0
            """;

        var result = SubscriptionParser.Parse(content, "wireguard-file");

        var server = Assert.Single(result.Servers);
        Assert.Equal(ServerProtocol.WireGuard, server.Protocol);
    }

    [Fact]
    public void MalformedJsonAndUnknownLinesAreRejectedWithoutRawEcho()
    {
        var secret = "vless://secret-not-printed";
        var malformedJson = SubscriptionParser.Parse("{ \"servers\": [\"vless://bad\" ], ", secret);
        var unknown = SubscriptionParser.Parse("garbage-" + secret);

        Assert.False(malformedJson.IsSuccess);
        Assert.False(unknown.IsSuccess);
        Assert.All(malformedJson.Errors.Concat(unknown.Errors), error =>
        {
            Assert.DoesNotContain("secret-not-printed", error.Message);
            Assert.DoesNotContain(secret, error.Message);
        });
    }
}
