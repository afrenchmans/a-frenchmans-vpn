using System.Text.Json;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Tests.SplitTunneling;

public sealed class SplitTunnelingRendererTests
{
    [Fact]
    public void OnlySelectedRoutesMatchingAppsDomainsIpsToVpnAndFinalDirect()
    {
        var profile = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        profile.Apps.Add(AppRule.FromProcessName("chrome"));
        profile.Domains.Add(DomainRule.Suffix(".example.com"));
        profile.IpCidrs.Add("1.1.1.1/32");
        var route = RenderRoute(profile);
        var dns = RenderDns(profile);

        Assert.Equal("direct", route.GetProperty("final").GetString());
        Assert.True(route.GetProperty("find_process").GetBoolean());
        var rules = route.GetProperty("rules").EnumerateArray().ToList();
        var appRule = FindRuleSet(rules, SplitTunnelRuleSets.AppsTag);
        var domainRule = FindRuleSet(rules, SplitTunnelRuleSets.DomainsTag);
        var ipRule = FindRuleSet(rules, SplitTunnelRuleSets.IpsTag);
        Assert.Equal("proxy", appRule.GetProperty("outbound").GetString());
        Assert.Equal("proxy", domainRule.GetProperty("outbound").GetString());
        Assert.Equal("proxy", ipRule.GetProperty("outbound").GetString());
        Assert.Contains(rules, static rule => rule.TryGetProperty("ip_is_private", out var value) && value.GetBoolean() && rule.GetProperty("outbound").GetString() == "direct");
        Assert.Equal("local-dns", dns.GetProperty("final").GetString());
        var dnsRules = dns.GetProperty("rules").EnumerateArray().ToList();
        Assert.Contains(dnsRules, static rule => HasRuleSet(rule, SplitTunnelRuleSets.AppsTag) && rule.GetProperty("server").GetString() == "remote-dns");
    }

    [Fact]
    public void AllExceptRoutesMatchingAppsDomainsIpsDirectAndFinalVpn()
    {
        var profile = Profile(SplitTunnelMode.AllThroughVpnExceptSelected);
        profile.Apps.Add(AppRule.FromExecutable(@"C:\Banking\BankClient.exe"));
        profile.Domains.Add(DomainRule.Domain("bank.example"));
        profile.IpCidrs.Add("192.168.50.0/24"); // private but app-owned explicit IP + LAN ordering tested separately
        var route = RenderRoute(profile);
        var dns = RenderDns(profile);

        Assert.Equal("proxy", route.GetProperty("final").GetString());
        var rules = route.GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal("direct", FindRuleSet(rules, SplitTunnelRuleSets.AppsTag).GetProperty("outbound").GetString());
        Assert.Equal("direct", FindRuleSet(rules, SplitTunnelRuleSets.DomainsTag).GetProperty("outbound").GetString());
        Assert.Equal("direct", FindRuleSet(rules, SplitTunnelRuleSets.IpsTag).GetProperty("outbound").GetString());
        Assert.Equal("remote-dns", dns.GetProperty("final").GetString());
        var appDns = dns.GetProperty("rules").EnumerateArray().Single(rule => HasRuleSet(rule, SplitTunnelRuleSets.AppsTag));
        Assert.Equal("local-dns", appDns.GetProperty("server").GetString());
    }

    [Fact]
    public void DohRaceRulesRemainAfterSplitTunnelingRulesAreInserted()
    {
        var onlySelected = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        onlySelected.Apps.Add(AppRule.FromProcessName("chrome"));
        onlySelected.Domains.Add(DomainRule.Domain("bank.example"));
        var directFinalDns = RenderDns(onlySelected);
        Assert.Equal("local-dns", directFinalDns.GetProperty("final").GetString());
        AssertRaceRulesAfterSplitRules(directFinalDns);

        var allExcept = Profile(SplitTunnelMode.AllThroughVpnExceptSelected);
        allExcept.Apps.Add(AppRule.FromProcessName("chrome"));
        var vpnFinalDns = RenderDns(allExcept);
        Assert.Equal("remote-dns", vpnFinalDns.GetProperty("final").GetString());
        AssertRaceRulesAfterSplitRules(vpnFinalDns);
    }

    private static void AssertRaceRulesAfterSplitRules(JsonElement dns)
    {
        var serverTags = dns.GetProperty("servers").EnumerateArray()
            .Select(static server => server.GetProperty("tag").GetString())
            .ToHashSet(StringComparer.Ordinal);
        var rules = dns.GetProperty("rules").EnumerateArray().ToList();
        var splitRuleIndexes = rules
            .Select(static (rule, index) => (rule, index))
            .Where(static item => item.rule.TryGetProperty("rule_set", out var ruleSet) && ruleSet.GetString() == SplitTunnelRuleSets.AppsTag)
            .Select(static item => item.index)
            .ToList();
        var evaluateIndexes = rules
            .Select(static (rule, index) => (rule, index))
            .Where(static item => item.rule.TryGetProperty("action", out var action) && action.GetString() == "evaluate")
            .Select(static item => item.index)
            .ToList();
        Assert.Equal(3, evaluateIndexes.Count);
        Assert.Contains(splitRuleIndexes, static index => index >= 0);
        Assert.All(splitRuleIndexes, splitIndex => Assert.All(evaluateIndexes, evaluateIndex => Assert.True(splitIndex < evaluateIndex)));

        var evaluateTags = rules
            .Where(static rule => rule.TryGetProperty("action", out var action) && action.GetString() == "evaluate")
            .Select(static rule => rule.GetProperty("tag").GetString())
            .ToList();
        Assert.Equal(["remote-dns", "remote-dns-2", "remote-dns-3"], evaluateTags);
        Assert.All(evaluateTags, tag => Assert.Contains(tag, serverTags));

        var respondRules = rules
            .Where(static rule => rule.TryGetProperty("action", out var action) && action.GetString() == "respond")
            .ToList();
        Assert.Equal(6, respondRules.Count);
        Assert.All(respondRules, rule => Assert.True(rule.GetProperty("race").GetBoolean()));
        Assert.All(respondRules, rule => Assert.Contains(rule.GetProperty("match_response").GetString(), serverTags));
    }

    [Fact]
    public void FullPathProcessNameHelpersUwpAndRegexRulesAreRendered()
    {
        var profile = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        profile.Apps.Add(AppRule.FromExecutable(@"C:\Program Files\MyApp\MyApp.exe", "MyApp"));
        profile.Apps.Add(new AppRule { MatchType = AppMatchType.ProcessPathRegex, Value = @"C:\\Tools\\.*\.exe" });
        var packaged = AppRule.FromPackagedApp("Store App", "PackageId", "PackageFamily_publisher", "PackageFull", @"C:\Program Files\WindowsApps\PackageFull");
        profile.Apps.Add(packaged);

        var ruleSets = SplitTunnelingRenderer.BuildRuleSets(profile);
        using var appsDocument = JsonDocument.Parse(ruleSets.AppsJson);
        var rule = appsDocument.RootElement.GetProperty("rules").EnumerateArray().Single();
        var processNames = rule.GetProperty("process_name").EnumerateArray().Select(static value => value.GetString()!).ToList();
        var processPaths = rule.GetProperty("process_path").EnumerateArray().Select(static value => value.GetString()!).ToList();
        var regexes = rule.GetProperty("process_path_regex").EnumerateArray().Select(static value => value.GetString()!).ToList();
        Assert.Contains("MyApp.exe", processNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("chrome.exe", processNames, StringComparer.OrdinalIgnoreCase); // unrelated helpers never leak
        Assert.Contains(@"C:\Program Files\MyApp\MyApp.exe", processPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(regexes, static regex => regex.Contains("Tools", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void KnownBrowserHelpersAreAppSpecificNotGlobal()
    {
        var profile = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        profile.Apps.Add(AppRule.FromProcessName("chrome"));
        var names = SplitTunnelingRenderer.CollectAppMatches(profile).Where(static match => match.Type == AppMatchType.ProcessName).Select(static match => match.Value).ToList();
        Assert.Contains("chrome_crashpad_handler.exe", names, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("firefox.exe", names, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("discord.exe", names, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("steam.exe", names, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void LanBypassPrivateAndIpv6RulesComeBeforeExternalRuleSetsAndCannotBeDisabledByAppMatch()
    {
        var profile = Profile(SplitTunnelMode.OnlySelectedThroughVpn) with { LanBypass = true };
        profile.Apps.Add(AppRule.FromProcessName("chrome"));
        var route = RenderRoute(profile, blockIpv6: true);
        var rules = route.GetProperty("rules").EnumerateArray().ToList();
        var appIndex = IndexOfRuleSet(rules, SplitTunnelRuleSets.AppsTag);
        var lanIndex = IndexOfPrivateRule(rules);
        var ipv6Index = rules.FindIndex(static rule => rule.TryGetProperty("ip_version", out var value) && value.GetInt32() == 6);
        Assert.True(ipv6Index >= 0);
        Assert.True(appIndex >= 0);
        Assert.True(lanIndex < appIndex); // LAN exception is checked before app/domain/IP matching.
        Assert.True(ipv6Index < appIndex); // IPv6 block remains first.
    }

    [Fact]
    public void DomainRulesAndValidation()
    {
        var profile = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        profile.Domains.AddRange([DomainRule.Domain("Bank.Example."), DomainRule.Suffix(".Example.COM"), DomainRule.Keyword("CDN"), DomainRule.Regex("^api\\..+")]);
        var rules = JsonDocument.Parse(SplitTunnelingRenderer.BuildRuleSets(profile).DomainsJson).RootElement.GetProperty("rules").EnumerateArray().ToList();
        Assert.Contains(rules, static rule => rule.TryGetProperty("domain", out var value) && value.EnumerateArray().Any(static item => item.GetString() == "bank.example"));
        Assert.Contains(rules, static rule => rule.TryGetProperty("domain_suffix", out var value) && value.EnumerateArray().Any(static item => item.GetString() == ".example.com"));
        SplitTunnelingRenderer.Validate(profile);

        var invalid = Profile(SplitTunnelMode.OnlySelectedThroughVpn);
        invalid.IpCidrs.Add("not-a-cidr");
        Assert.Throws<FormatException>(() => SplitTunnelingRenderer.Validate(invalid));
    }

    private static SplitTunnelProfile Profile(SplitTunnelMode mode) => new() { Id = "test", Name = "Test", Mode = mode };

    private static JsonElement RenderRoute(SplitTunnelProfile profile, bool blockIpv6 = true)
    {
        var route = new Dictionary<string, object?>
        {
            ["rules"] = new List<Dictionary<string, object?>>(),
            ["final"] = "proxy",
            ["auto_detect_interface"] = true,
        };
        // Build actual route from renderer output instead of testing helper in isolation.
        _ = route;
        var rendered = Render(profile, blockIpv6);
        return rendered.GetProperty("route");
    }

    private static JsonElement RenderDns(SplitTunnelProfile profile)
    {
        return Render(profile, blockIpv6: true).GetProperty("dns");
    }

    private static JsonDocument RenderDocument(SplitTunnelProfile profile) => JsonDocument.Parse(Render(profile, blockIpv6: true).GetRawText());

    private static JsonElement Render(SplitTunnelProfile profile, bool blockIpv6)
    {
        // Use SingBoxConfigRenderer for complete ordering + route + DNS output.
        var server = new VpnClient.Core.Models.ServerConfig
        {
            Id = "a",
            Protocol = VpnClient.Core.Models.ServerProtocol.VLess,
            Host = "example.com",
            Port = 443,
            DisplayName = "a",
            Parameters = new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["encryption"] = "none" },
        };
        var json = VpnClient.Core.SingBox.SingBoxConfigRenderer.Render(server, new VpnClient.Core.SingBox.SingBoxRenderOptions
        {
            BlockIpv6 = blockIpv6,
            SplitTunneling = new SplitTunnelingOptions { Enabled = true, Profile = profile, RuleSetDirectory = @"C:\VpnClientRules", PreferExternalRuleSets = true },
        });
        var document = JsonDocument.Parse(json);
        // Keep document root cloned so disposal doesn't invalidate returned element.
        return document.RootElement.Clone();
    }

    private static JsonElement FindRuleSet(List<JsonElement> rules, string tag) => rules.Single(rule => HasRuleSet(rule, tag));

    private static bool HasRuleSet(JsonElement rule, string tag)
    {
        if (!rule.TryGetProperty("rule_set", out var value))
        {
            return false;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString() == tag
            : value.EnumerateArray().Any(item => item.GetString() == tag);
    }

    private static int IndexOfRuleSet(List<JsonElement> rules, string tag) => rules.FindIndex(rule => HasRuleSet(rule, tag));

    private static int IndexOfPrivateRule(List<JsonElement> rules) => rules.FindIndex(static rule => rule.TryGetProperty("ip_is_private", out var value) && value.GetBoolean());
}
