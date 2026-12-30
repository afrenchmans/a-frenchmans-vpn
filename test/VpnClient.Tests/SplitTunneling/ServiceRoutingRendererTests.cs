using VpnClient.Contracts;
using VpnClient.Core.SplitTunneling;
using static VpnClient.Tests.SplitTunneling.SplitTunnelingTestHelpers;

namespace VpnClient.Tests.SplitTunneling;

public sealed class ServiceRoutingRendererTests
{
    [Fact]
    public void ServiceRoutingRulesApplyEvenWhenSplitTunnelingAndProfileAreDisabled()
    {
        var profile = new SplitTunnelProfile
        {
            Id = "test",
            Name = "Test",
            Enabled = false,
            Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
            LanBypass = true,
            Apps = [AppRule.FromProcessName("chrome")],
            Domains = [DomainRule.Domain("bank.example")],
        };
        var options = new SplitTunnelingOptions
        {
            Enabled = false,
            Profile = profile,
            PreferExternalRuleSets = true,
            RuleSetDirectory = @"C:\VpnClientRules",
            ServiceRouting = new ServiceRoutingOptions
            {
                Ai = ServiceRoutingMode.ThroughVpn,
                YouTube = ServiceRoutingMode.Direct,
                Telegram = ServiceRoutingMode.ThroughVpn,
            },
        };

        var root = RenderServer(options);
        var route = root.GetProperty("route");
        Assert.Equal("proxy", route.GetProperty("final").GetString());
        Assert.True(route.GetProperty("find_process").GetBoolean());
        Assert.False(route.TryGetProperty("rule_set", out _));

        var routeRules = route.GetProperty("rules").EnumerateArray().ToList();
        var ipv6Index = routeRules.FindIndex(static rule => rule.TryGetProperty("ip_version", out var value) && value.GetInt32() == 6);
        var lanIndex = FindPrivateRuleIndex(routeRules);
        var aiProcessIndex = FindRuleIndex(routeRules, "process_name", "ChatGPT.exe");
        var aiDomainsIndex = FindRuleIndex(routeRules, "domain_suffix", "openai.com");
        var youtubeIndex = FindRuleIndex(routeRules, "domain_suffix", "youtube.com");
        var telegramProcessIndex = FindRuleIndex(routeRules, "process_name", "Telegram.exe");
        var telegramDomainsIndex = FindRuleIndex(routeRules, "domain_suffix", "telegram.org");
        Assert.True(ipv6Index >= 0);
        Assert.True(lanIndex > ipv6Index);
        Assert.True(aiProcessIndex > lanIndex);
        Assert.True(aiDomainsIndex > aiProcessIndex);
        Assert.True(youtubeIndex > aiDomainsIndex);
        Assert.True(telegramProcessIndex > youtubeIndex);
        Assert.True(telegramDomainsIndex > telegramProcessIndex);
        Assert.Equal(aiProcessIndex + 1, aiDomainsIndex);
        Assert.Equal(aiDomainsIndex + 1, youtubeIndex);
        Assert.Equal(youtubeIndex + 1, telegramProcessIndex);
        Assert.Equal(telegramProcessIndex + 1, telegramDomainsIndex);
        Assert.Equal("proxy", routeRules[aiProcessIndex].GetProperty("outbound").GetString());
        Assert.Equal("proxy", routeRules[aiDomainsIndex].GetProperty("outbound").GetString());
        Assert.Equal("direct", routeRules[youtubeIndex].GetProperty("outbound").GetString());
        Assert.Equal("proxy", routeRules[telegramProcessIndex].GetProperty("outbound").GetString());
        Assert.Equal("proxy", routeRules[telegramDomainsIndex].GetProperty("outbound").GetString());
        Assert.DoesNotContain(routeRules, static rule => rule.TryGetProperty("rule_set", out _));
        Assert.DoesNotContain(routeRules, static rule => rule.TryGetProperty("process_name", out var value)
            && value.EnumerateArray().Any(static item => item.GetString() == "chrome"));

        var dns = root.GetProperty("dns");
        Assert.Equal("remote-dns", dns.GetProperty("final").GetString());
        var dnsRules = dns.GetProperty("rules").EnumerateArray().ToList();
        var aiDnsProcessIndex = FindRuleIndex(dnsRules, "process_name", "ChatGPT.exe");
        var aiDnsDomainsIndex = FindRuleIndex(dnsRules, "domain_suffix", "openai.com");
        var youtubeDnsIndex = FindRuleIndex(dnsRules, "domain_suffix", "youtube.com");
        var telegramDnsProcessIndex = FindRuleIndex(dnsRules, "process_name", "Telegram.exe");
        var telegramDnsDomainsIndex = FindRuleIndex(dnsRules, "domain_suffix", "telegram.org");
        var firstEvaluateIndex = dnsRules.FindIndex(static rule => rule.TryGetProperty("action", out var action) && action.GetString() == "evaluate");
        Assert.True(firstEvaluateIndex > telegramDnsDomainsIndex);
        Assert.Equal("remote-dns", dnsRules[aiDnsProcessIndex].GetProperty("server").GetString());
        Assert.Equal("remote-dns", dnsRules[aiDnsDomainsIndex].GetProperty("server").GetString());
        Assert.Equal("local-dns", dnsRules[youtubeDnsIndex].GetProperty("server").GetString());
        Assert.Equal("remote-dns", dnsRules[telegramDnsProcessIndex].GetProperty("server").GetString());
        Assert.Equal("remote-dns", dnsRules[telegramDnsDomainsIndex].GetProperty("server").GetString());
        Assert.Contains("googlevideo.com", dnsRules[youtubeDnsIndex].GetProperty("domain_suffix").EnumerateArray().Select(static item => item.GetString()));
        Assert.Contains("t.me", dnsRules[telegramDnsDomainsIndex].GetProperty("domain_suffix").EnumerateArray().Select(static item => item.GetString()));
        Assert.DoesNotContain(dnsRules, static rule => rule.TryGetProperty("rule_set", out _));
    }

    [Fact]
    public void ServiceRoutingRulesComeAfterIpv6AndLanAndBeforeActiveProfileRules()
    {
        var profile = new SplitTunnelProfile
        {
            Id = "test",
            Name = "Test",
            Enabled = true,
            Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
            LanBypass = true,
            Apps = [AppRule.FromProcessName("chrome")],
            Domains = [DomainRule.Domain("bank.example")],
            IpCidrs = ["203.0.113.0/24"],
        };
        var options = new SplitTunnelingOptions
        {
            Enabled = true,
            Profile = profile,
            PreferExternalRuleSets = true,
            RuleSetDirectory = @"C:\VpnClientRules",
            ServiceRouting = new ServiceRoutingOptions
            {
                Ai = ServiceRoutingMode.Direct,
                YouTube = ServiceRoutingMode.ThroughVpn,
                Telegram = ServiceRoutingMode.Direct,
            },
        };

        var root = RenderServer(options);
        var route = root.GetProperty("route");
        Assert.Equal("proxy", route.GetProperty("final").GetString());
        var routeRules = route.GetProperty("rules").EnumerateArray().ToList();
        var ipv6Index = routeRules.FindIndex(static rule => rule.TryGetProperty("ip_version", out var value) && value.GetInt32() == 6);
        var lanIndex = FindPrivateRuleIndex(routeRules);
        var aiDomainsIndex = FindRuleIndex(routeRules, "domain_suffix", "openai.com");
        var youtubeIndex = FindRuleIndex(routeRules, "domain_suffix", "youtube.com");
        var telegramDomainsIndex = FindRuleIndex(routeRules, "domain_suffix", "telegram.org");
        var appsRuleSetIndex = FindRuleSetIndex(routeRules, SplitTunnelRuleSets.AppsTag);
        var domainsRuleSetIndex = FindRuleSetIndex(routeRules, SplitTunnelRuleSets.DomainsTag);
        var ipsRuleSetIndex = FindRuleSetIndex(routeRules, SplitTunnelRuleSets.IpsTag);
        Assert.True(ipv6Index >= 0);
        Assert.True(lanIndex > ipv6Index);
        Assert.True(aiDomainsIndex > lanIndex);
        Assert.True(youtubeIndex > aiDomainsIndex);
        Assert.True(telegramDomainsIndex > youtubeIndex);
        Assert.True(appsRuleSetIndex > telegramDomainsIndex);
        Assert.True(domainsRuleSetIndex > appsRuleSetIndex);
        Assert.True(ipsRuleSetIndex > domainsRuleSetIndex);
        Assert.Equal("direct", routeRules[aiDomainsIndex].GetProperty("outbound").GetString());
        Assert.Equal("proxy", routeRules[youtubeIndex].GetProperty("outbound").GetString());
        Assert.Equal("direct", routeRules[telegramDomainsIndex].GetProperty("outbound").GetString());
        Assert.Equal("direct", routeRules[appsRuleSetIndex].GetProperty("outbound").GetString());

        var dns = root.GetProperty("dns");
        Assert.Equal("remote-dns", dns.GetProperty("final").GetString());
        var dnsRules = dns.GetProperty("rules").EnumerateArray().ToList();
        var aiDnsIndex = FindRuleIndex(dnsRules, "domain_suffix", "openai.com");
        var youtubeDnsIndex = FindRuleIndex(dnsRules, "domain_suffix", "youtube.com");
        var telegramDnsIndex = FindRuleIndex(dnsRules, "domain_suffix", "telegram.org");
        var appsDnsRuleSetIndex = FindRuleSetIndex(dnsRules, SplitTunnelRuleSets.AppsTag);
        var domainsDnsRuleSetIndex = FindRuleSetIndex(dnsRules, SplitTunnelRuleSets.DomainsTag);
        var firstEvaluateIndex = dnsRules.FindIndex(static rule => rule.TryGetProperty("action", out var action) && action.GetString() == "evaluate");
        Assert.True(aiDnsIndex >= 0);
        Assert.True(youtubeDnsIndex > aiDnsIndex);
        Assert.True(telegramDnsIndex > youtubeDnsIndex);
        Assert.True(appsDnsRuleSetIndex > telegramDnsIndex);
        Assert.True(domainsDnsRuleSetIndex > appsDnsRuleSetIndex);
        Assert.True(firstEvaluateIndex > domainsDnsRuleSetIndex);
        Assert.Equal("local-dns", dnsRules[aiDnsIndex].GetProperty("server").GetString());
        Assert.Equal("remote-dns", dnsRules[youtubeDnsIndex].GetProperty("server").GetString());
        Assert.Equal("local-dns", dnsRules[telegramDnsIndex].GetProperty("server").GetString());
        Assert.Equal("local-dns", dnsRules[appsDnsRuleSetIndex].GetProperty("server").GetString());
    }

    [Fact]
    public void DefaultModesAddNoServiceRulesEvenWhenProfileIsDisabled()
    {
        var profile = new SplitTunnelProfile { Id = "test", Name = "Test", Enabled = false };
        var root = RenderServer(new SplitTunnelingOptions { Enabled = false, Profile = profile });
        var route = root.GetProperty("route");
        Assert.False(route.GetProperty("find_process").GetBoolean());
        Assert.DoesNotContain(route.GetProperty("rules").EnumerateArray(), static rule => rule.TryGetProperty("domain_suffix", out _));
        var dns = root.GetProperty("dns");
        Assert.DoesNotContain(dns.GetProperty("rules").EnumerateArray(), static rule => rule.TryGetProperty("domain_suffix", out _));
    }

    [Fact]
    public void DomainOnlyServiceRoutingDoesNotEnableFindProcess()
    {
        var profile = new SplitTunnelProfile { Id = "test", Name = "Test", Enabled = false };
        var root = RenderServer(new SplitTunnelingOptions
        {
            Enabled = false,
            Profile = profile,
            ServiceRouting = new ServiceRoutingOptions { YouTube = ServiceRoutingMode.Direct },
        });

        var route = root.GetProperty("route");
        Assert.False(route.GetProperty("find_process").GetBoolean());
        var routeRules = route.GetProperty("rules").EnumerateArray().ToList();
        var youtubeIndex = FindRuleIndex(routeRules, "domain_suffix", "youtube.com");
        Assert.True(youtubeIndex >= 0);
        Assert.Equal("direct", routeRules[youtubeIndex].GetProperty("outbound").GetString());

        var dnsRules = root.GetProperty("dns").GetProperty("rules").EnumerateArray().ToList();
        var youtubeDnsIndex = FindRuleIndex(dnsRules, "domain_suffix", "youtube.com");
        Assert.True(youtubeDnsIndex >= 0);
        Assert.Equal("local-dns", dnsRules[youtubeDnsIndex].GetProperty("server").GetString());
    }

    [Fact]
    public void ProcessServiceRoutingEnablesFindProcess()
    {
        var profile = new SplitTunnelProfile { Id = "test", Name = "Test", Enabled = false };
        var root = RenderServer(new SplitTunnelingOptions
        {
            Enabled = false,
            Profile = profile,
            ServiceRouting = new ServiceRoutingOptions { Telegram = ServiceRoutingMode.ThroughVpn },
        });

        Assert.True(root.GetProperty("route").GetProperty("find_process").GetBoolean());
    }

    [Fact]
    public void ProfileWithoutProcessRulesKeepsFindProcessDisabled()
    {
        var profile = new SplitTunnelProfile
        {
            Id = "test",
            Name = "Test",
            Enabled = true,
            Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
            Domains = [DomainRule.Domain("bank.example")],
        };

        var root = RenderServer(new SplitTunnelingOptions { Enabled = true, Profile = profile });
        var route = root.GetProperty("route");
        Assert.False(route.GetProperty("find_process").GetBoolean());
        Assert.Contains(route.GetProperty("rules").EnumerateArray(), static rule => rule.TryGetProperty("domain", out _));
    }

    [Fact]
    public void StructuralSignatureTracksEveryServiceRoutingMode()
    {
        var profile = new SplitTunnelProfile { Id = "test", Name = "Test", Enabled = false };
        var baseline = new SplitTunnelingOptions { Enabled = false, Profile = profile };
        var baselineSignature = SplitTunnelingRenderer.StructuralSignature(baseline);
        Assert.NotEqual(baselineSignature, SplitTunnelingRenderer.StructuralSignature(baseline with
        {
            ServiceRouting = baseline.ServiceRouting with { Ai = ServiceRoutingMode.ThroughVpn },
        }));
        Assert.NotEqual(baselineSignature, SplitTunnelingRenderer.StructuralSignature(baseline with
        {
            ServiceRouting = baseline.ServiceRouting with { YouTube = ServiceRoutingMode.Direct },
        }));
        Assert.NotEqual(baselineSignature, SplitTunnelingRenderer.StructuralSignature(baseline with
        {
            ServiceRouting = baseline.ServiceRouting with { Telegram = ServiceRoutingMode.ThroughVpn },
        }));
        Assert.Equal(baselineSignature, SplitTunnelingRenderer.StructuralSignature(baseline with
        {
            ServiceRouting = new ServiceRoutingOptions(),
        }));
    }

    [Fact]
    public void CatalogCoversAiYouTubeAndTelegramAndRejectsUnknownModes()
    {
        Assert.Contains("openai.com", ServiceRoutingCatalog.Ai.Domains);
        Assert.Contains("chatgpt.com", ServiceRoutingCatalog.Ai.Domains);
        Assert.Contains("anthropic.com", ServiceRoutingCatalog.Ai.Domains);
        Assert.Contains("claude.ai", ServiceRoutingCatalog.Ai.Domains);
        Assert.Contains("gemini.google.com", ServiceRoutingCatalog.Ai.Domains);
        Assert.Contains("ChatGPT.exe", ServiceRoutingCatalog.Ai.ProcessNames);
        Assert.Contains("youtube.com", ServiceRoutingCatalog.YouTube.Domains);
        Assert.Contains("googlevideo.com", ServiceRoutingCatalog.YouTube.Domains);
        Assert.Contains("youtu.be", ServiceRoutingCatalog.YouTube.Domains);
        Assert.Contains("telegram.org", ServiceRoutingCatalog.Telegram.Domains);
        Assert.Contains("t.me", ServiceRoutingCatalog.Telegram.Domains);
        Assert.Contains("Telegram.exe", ServiceRoutingCatalog.Telegram.ProcessNames);

        var resolved = ServiceRoutingCatalog.Resolve(new ServiceRoutingOptions
        {
            Ai = ServiceRoutingMode.Direct,
            YouTube = ServiceRoutingMode.Default,
            Telegram = ServiceRoutingMode.ThroughVpn,
        });
        Assert.Equal(2, resolved.Count);
        Assert.Contains(resolved, static item => item.Definition.Category == ServiceCategory.Ai && item.Mode == ServiceRoutingMode.Direct);
        Assert.Contains(resolved, static item => item.Definition.Category == ServiceCategory.Telegram && item.Mode == ServiceRoutingMode.ThroughVpn);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ServiceRoutingCatalog.Resolve(new ServiceRoutingOptions { YouTube = (ServiceRoutingMode)99 }));
    }

}
