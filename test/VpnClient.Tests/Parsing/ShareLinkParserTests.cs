using System.Text;
using VpnClient.Core.Models;
using VpnClient.Core.Parsing;

namespace VpnClient.Tests.Parsing;

public sealed class ShareLinkParserTests
{
    private const string Uuid = "11111111-1111-4111-8111-111111111111";
    private const string WireGuardKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    [Fact]
    public void VLessParsesProtocolHostPortParamsCountryAndSource()
    {
        var link = $"vless://{Uuid}@example.com:443?encryption=none&security=reality&sni=www.example.com&fp=chrome&pbk=public&sid=abc&type=ws&path=%2Fws&host=cdn.example#%F0%9F%87%A9%F0%9F%87%AA%20Germany";

        var result = ShareLinkParser.Parse(link, "public-source", "source-1");

        Assert.True(result.IsSuccess, result.Error);
        var server = result.Server!;
        Assert.Equal(ServerProtocol.VLess, server.Protocol);
        Assert.Equal("example.com", server.Host);
        Assert.Equal(443, server.Port);
        Assert.Equal("DE", server.Country);
        Assert.Equal("🇩🇪 Germany", server.DisplayName);
        Assert.Equal("source-1", server.SourceId);
        Assert.Equal("public-source", server.Source);
        Assert.Equal(Uuid, server.Parameters["uuid"]);
        Assert.Equal("reality", server.Parameters["security"]);
        Assert.Equal("ws", server.Parameters["network"]);
        Assert.Equal("www.example.com", server.Parameters["sni"]);
        Assert.Equal("/ws", server.Parameters["path"]);
        Assert.Equal("cdn.example", server.Parameters["host_header"]);
        Assert.Equal("public", server.Parameters["public_key"]);
        Assert.Equal("abc", server.Parameters["short_id"]);
        Assert.DoesNotContain(server.RiskFlags, static risk => risk == ServerRisk.NoTls);
    }

    [Fact]
    public void VMessParsesBase64Json()
    {
        var json = """
            {
              "v":"2",
              "ps":"[JP] Tokyo",
              "add":"jp.example.com",
              "port":"443",
              "id":"11111111-1111-4111-8111-111111111111",
              "aid":"0",
              "scy":"aes-128-gcm",
              "net":"ws",
              "type":"none",
              "host":"cdn.example",
              "path":"/socket",
              "tls":"tls",
              "sni":"tls.example.com",
              "fp":"chrome"
            }
            """;
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        var result = ShareLinkParser.Parse("vmess://" + encoded, "source");

        Assert.True(result.IsSuccess, result.Error);
        var server = result.Server!;
        Assert.Equal(ServerProtocol.VMess, server.Protocol);
        Assert.Equal("jp.example.com", server.Host);
        Assert.Equal(443, server.Port);
        Assert.Equal("JP", server.Country);
        Assert.Equal("[JP] Tokyo", server.DisplayName);
        Assert.Equal(Uuid, server.Parameters["uuid"]);
        Assert.Equal("aes-128-gcm", server.Parameters["security"]);
        Assert.Equal("tls", server.Parameters["tls"]);
        Assert.Equal("ws", server.Parameters["network"]);
        Assert.Equal("/socket", server.Parameters["path"]);
    }

    [Fact]
    public void TrojanParsesPasswordTlsParamsAndDisplayName()
    {
        var link = "trojan://p%40ss%3Aword@trojan.example.com:443?security=tls&sni=tls.example.com&allowInsecure=1&type=ws&path=%2Fws#Trojan";

        var result = ShareLinkParser.Parse(link);

        Assert.True(result.IsSuccess, result.Error);
        var server = result.Server!;
        Assert.Equal(ServerProtocol.Trojan, server.Protocol);
        Assert.Equal("p@ss:word", server.Parameters["password"]);
        Assert.Equal("tls", server.Parameters["security"]);
        Assert.Equal("tls.example.com", server.Parameters["sni"]);
        Assert.Equal("/ws", server.Parameters["path"]);
        Assert.Equal("Trojan", server.DisplayName);
        Assert.Contains(ServerRisk.InsecureCertificate, server.RiskFlags);
    }

    [Fact]
    public void ShadowsocksParsesSip002AndLegacyForms()
    {
        var userInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:password")).TrimEnd('=');
        var sip002 = $"ss://{userInfo}@ss.example.com:8388?plugin=obfs-local%3Bobfs%3Dhttp#SS";
        var legacyBody = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:password@ss.example.com:8388"));
        var legacy = "ss://" + legacyBody + "#Legacy";

        var sip002Result = ShareLinkParser.Parse(sip002);
        var legacyResult = ShareLinkParser.Parse(legacy);

        Assert.True(sip002Result.IsSuccess, sip002Result.Error);
        Assert.True(legacyResult.IsSuccess, legacyResult.Error);
        Assert.Equal("aes-256-gcm", sip002Result.Server!.Parameters["method"]);
        Assert.Equal("password", sip002Result.Server.Parameters["password"]);
        Assert.Equal("ss.example.com", sip002Result.Server.Host);
        Assert.Equal(8388, sip002Result.Server.Port);
        Assert.Contains(ServerRisk.UnsupportedPlugin, sip002Result.Server.RiskFlags);
        Assert.Equal("obfs-local", sip002Result.Server.Parameters["plugin"]);
        Assert.Equal("obfs=http", sip002Result.Server.Parameters["plugin_options"]);
        Assert.Equal("aes-256-gcm", legacyResult.Server!.Parameters["method"]);
        Assert.Equal("password", legacyResult.Server.Parameters["password"]);
        Assert.Equal("ss.example.com", legacyResult.Server.Host);
        Assert.Equal(8388, legacyResult.Server.Port);
    }

    [Fact]
    public void WireGuardParsesInterfacePeersAndProtectsRequiredFields()
    {
        var content = $$"""
            [Interface]
            PrivateKey = {{WireGuardKey}}
            Address = 10.7.0.2/32, fd00::2/128
            DNS = 1.1.1.1
            MTU = 1420

            [Peer]
            PublicKey = {{WireGuardKey}}
            PresharedKey = {{WireGuardKey}}
            AllowedIPs = 0.0.0.0/0, ::/0
            Endpoint = wg.example.com:51820
            PersistentKeepalive = 25
            """;

        var servers = WireGuardParser.Parse(content, "wg-profile", "source");

        var server = Assert.Single(servers);
        Assert.Equal(ServerProtocol.WireGuard, server.Protocol);
        Assert.Equal("wg.example.com", server.Host);
        Assert.Equal(51820, server.Port);
        Assert.Equal(WireGuardKey, server.Parameters["private_key"]);
        Assert.Equal(WireGuardKey, server.Parameters["public_key"]);
        Assert.Equal(WireGuardKey, server.Parameters["pre_shared_key"]);
        Assert.Equal("10.7.0.2/32,fd00::2/128", server.Parameters["local_address"]);
        Assert.Equal("0.0.0.0/0,::/0", server.Parameters["allowed_ips"]);
        Assert.Equal("1.1.1.1", server.Parameters["dns"]);
    }

    [Fact]
    public void MalformedLinksAreRejectedWithoutEchoingSecrets()
    {
        var invalid = ShareLinkParser.Parse("vless://not-a-uuid@example.com:443#secret-name");
        var invalidPort = ShareLinkParser.Parse($"vless://{Uuid}@example.com:not-a-port");
        var invalidWireGuard = () => WireGuardParser.Parse("[Interface]\nPrivateKey = secret\n[Peer]\nPublicKey = x\nEndpoint = x:1");

        Assert.False(invalid.IsSuccess);
        Assert.False(invalidPort.IsSuccess);
        Assert.Throws<FormatException>(invalidWireGuard);
        Assert.DoesNotContain("secret", invalid.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
