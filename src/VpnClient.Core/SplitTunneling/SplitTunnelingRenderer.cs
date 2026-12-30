using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpnClient.Contracts;

namespace VpnClient.Core.SplitTunneling;

public sealed record SplitTunnelingOptions
{
    public bool Enabled { get; init; }

    public SplitTunnelProfile Profile { get; init; } = BuiltInSplitTunnelProfiles.AllExcept;

    public string? RuleSetDirectory { get; init; }

    public bool PreferExternalRuleSets { get; init; } = true;

    public ServiceRoutingOptions ServiceRouting { get; init; } = new();
}

public sealed record SplitTunnelRuleSets
{
    public required string AppsJson { get; init; }

    public required string DomainsJson { get; init; }

    public required string IpsJson { get; init; }

    public const string AppsFileName = "split-tunnel-apps.json";

    public const string DomainsFileName = "split-tunnel-domains.json";

    public const string IpsFileName = "split-tunnel-ips.json";

    public const string AppsTag = "split-tunnel-apps";

    public const string DomainsTag = "split-tunnel-domains";

    public const string IpsTag = "split-tunnel-ips";
}

public sealed record SplitTunnelRenderInfo
{
    public bool Enabled { get; init; }

    public SplitTunnelMode Mode { get; init; }

    public string FinalOutbound { get; init; } = "proxy";

    public string MatchOutbound { get; init; } = "proxy";

    public bool FindProcess { get; init; }

    public bool HasApps { get; init; }

    public bool HasDomains { get; init; }

    public bool HasIps { get; init; }

    public bool ExternalRuleSets { get; init; }
}

public static class SplitTunnelingRenderer
{
    private static readonly JsonSerializerOptions RuleSetJsonOptions = new() { WriteIndented = true };

    public static SplitTunnelRuleSets BuildRuleSets(SplitTunnelProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var appMatches = CollectAppMatches(profile);
        var appRule = new Dictionary<string, object?>();
        var processNames = appMatches.Where(static match => match.Type == AppMatchType.ProcessName).Select(static match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var processPaths = appMatches.Where(static match => match.Type == AppMatchType.ProcessPath).Select(match => NormalizeWindowsPath(match.Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var processRegexes = appMatches.Where(static match => match.Type == AppMatchType.ProcessPathRegex).Select(static match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (processNames.Count > 0)
        {
            appRule["process_name"] = processNames;
        }

        if (processPaths.Count > 0)
        {
            appRule["process_path"] = processPaths;
        }

        if (processRegexes.Count > 0)
        {
            appRule["process_path_regex"] = processRegexes;
        }

        List<Dictionary<string, object?>> appsRules = appMatches.Count == 0 ? new() : [appRule];
        var domainRules = BuildDomainRules(profile.Domains);
        var ipCidrs = NormalizeIpCidrs(profile.IpCidrs);
        List<Dictionary<string, object?>> ipRules = ipCidrs.Count == 0 ? new() : [new Dictionary<string, object?> { ["ip_cidr"] = ipCidrs }];

        return new SplitTunnelRuleSets
        {
            AppsJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["version"] = 1, ["rules"] = appsRules }, RuleSetJsonOptions),
            DomainsJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["version"] = 1, ["rules"] = domainRules }, RuleSetJsonOptions),
            IpsJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["version"] = 1, ["rules"] = ipRules }, RuleSetJsonOptions),
        };
    }

    public static List<AppMatch> CollectAppMatches(SplitTunnelProfile profile)
    {
        var result = new List<AppMatch>();
        foreach (var app in profile.Apps)
        {
            if (string.IsNullOrWhiteSpace(app.Value))
            {
                continue;
            }

            result.Add(app.PrimaryMatch);
            result.AddRange(app.HelperProcesses.Where(static match => !string.IsNullOrWhiteSpace(match.Value)));
            if (app.IncludeKnownHelpers && profile.IncludeKnownHelpers)
            {
                result.AddRange(AppHelperCatalog.FindHelpers(app));
            }

            // A full-path rule also gets process-name matching for renamed/shortcut launches when requested.
            if (app.MatchType == AppMatchType.ProcessPath && !string.IsNullOrWhiteSpace(app.Value))
            {
                var fileName = Path.GetFileName(app.Value.Trim());
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    result.Add(AppMatch.ProcessName(fileName));
                }
            }
        }

        return result
            .GroupBy(static match => (match.Type, match.Value.ToUpperInvariant()))
            .Select(static group => group.First())
            .ToList();
    }

    public static SplitTunnelRenderInfo ApplyRoute(Dictionary<string, object?> route, SplitTunnelingOptions options)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(options);
        var profile = options.Profile;
        var profileActive = options.Enabled && profile.Enabled;
        var serviceCategories = ServiceRoutingCatalog.Resolve(options.ServiceRouting);
        if (!profileActive && serviceCategories.Count == 0)
        {
            return new SplitTunnelRenderInfo { Enabled = false };
        }

        var onlySelected = profile.Mode == SplitTunnelMode.OnlySelectedThroughVpn;
        var matchOutbound = onlySelected ? "proxy" : "direct";
        var finalOutbound = onlySelected ? "direct" : "proxy";
        if (profileActive)
        {
            route["final"] = finalOutbound;
        }
        else
        {
            finalOutbound = route.TryGetValue("final", out var rawFinal) && rawFinal is string existingFinal
                ? existingFinal
                : "proxy";
        }

        var existingRules = route.TryGetValue("rules", out var rawRules) && rawRules is List<Dictionary<string, object?>> list ? list : [];
        var ipv6Rules = existingRules.Where(static rule => rule.TryGetValue("ip_version", out var value) && value is int version && version == 6).ToList();
        var otherRules = existingRules.Where(static rule => !rule.TryGetValue("ip_version", out var value) || value is not int version || version != 6).ToList();
        var lanRules = otherRules.Where(IsPrivateRule).ToList();
        var nonPrivateRules = otherRules.Where(static rule => !IsPrivateRule(rule)).ToList();
        var appMatches = profileActive ? CollectAppMatches(profile) : [];
        var hasApps = appMatches.Count > 0;
        var domainRules = profileActive ? BuildDomainRules(profile.Domains) : [];
        var hasDomains = domainRules.Count > 0;
        var ipCidrs = profileActive ? NormalizeIpCidrs(profile.IpCidrs) : [];
        var hasIps = ipCidrs.Count > 0;
        var external = profileActive && options.PreferExternalRuleSets && !string.IsNullOrWhiteSpace(options.RuleSetDirectory);
        var appsTag = SplitTunnelRuleSets.AppsTag;
        var domainsTag = SplitTunnelRuleSets.DomainsTag;
        var ipsTag = SplitTunnelRuleSets.IpsTag;

        var inserted = new List<Dictionary<string, object?>>();
        var hasServiceApps = false;
        var hasServiceDomains = false;
        foreach (var (definition, mode) in serviceCategories)
        {
            var target = mode == ServiceRoutingMode.ThroughVpn ? "proxy" : "direct";
            if (definition.ProcessNames.Count > 0)
            {
                inserted.Add(new Dictionary<string, object?>
                {
                    ["process_name"] = definition.ProcessNames.ToList(),
                    ["outbound"] = target,
                });
                hasServiceApps = true;
            }

            if (definition.Domains.Count > 0)
            {
                // sing-box domain_suffix matches both the apex domain and its subdomains.
                inserted.Add(new Dictionary<string, object?>
                {
                    ["domain_suffix"] = definition.Domains.ToList(),
                    ["outbound"] = target,
                });
                hasServiceDomains = true;
            }
        }

        // Process matching is only required when a process rule is actually rendered; domain-only
        // service overrides (for example YouTube) must not force sing-box to inspect every process.
        var usesProcessRules = (profileActive && hasApps) || hasServiceApps;
        if (usesProcessRules)
        {
            route["find_process"] = true;
        }

        if (profileActive)
        {
            if (external || hasApps)
            {
                inserted.Add(external
                    ? RuleSetRule(appsTag, matchOutbound)
                    : ConditionRule(AppConditions(appMatches), matchOutbound));
            }

            if (external || hasDomains)
            {
                inserted.Add(external
                    ? RuleSetRule(domainsTag, matchOutbound)
                    : ConditionRule(DomainConditions(profile.Domains), matchOutbound));
            }

            if (external || hasIps)
            {
                inserted.Add(external
                    ? RuleSetRule(ipsTag, matchOutbound)
                    : new Dictionary<string, object?> { ["ip_cidr"] = ipCidrs, ["outbound"] = matchOutbound });
            }
        }

        route["rules"] = ipv6Rules.Concat(lanRules).Concat(inserted).Concat(nonPrivateRules).ToList();

        if (external)
        {
            var ruleSetDirectory = options.RuleSetDirectory!;
            var references = route.TryGetValue("rule_set", out var rawRuleSets) && rawRuleSets is List<Dictionary<string, object?>> existing ? existing : [];
            references.Add(LocalRuleSet(appsTag, Path.Combine(ruleSetDirectory, SplitTunnelRuleSets.AppsFileName)));
            references.Add(LocalRuleSet(domainsTag, Path.Combine(ruleSetDirectory, SplitTunnelRuleSets.DomainsFileName)));
            references.Add(LocalRuleSet(ipsTag, Path.Combine(ruleSetDirectory, SplitTunnelRuleSets.IpsFileName)));

            route["rule_set"] = references;
        }

        return new SplitTunnelRenderInfo
        {
            Enabled = true,
            Mode = profile.Mode,
            FinalOutbound = finalOutbound,
            MatchOutbound = matchOutbound,
            FindProcess = route.TryGetValue("find_process", out var rawFindProcess) && rawFindProcess is true,
            HasApps = hasApps || hasServiceApps,
            HasDomains = hasDomains || hasServiceDomains,
            HasIps = hasIps,
            ExternalRuleSets = external,
        };
    }

    public static void ApplyDns(Dictionary<string, object?> dns, SplitTunnelingOptions options)
    {
        ArgumentNullException.ThrowIfNull(dns);
        ArgumentNullException.ThrowIfNull(options);
        var profile = options.Profile;
        var profileActive = options.Enabled && profile.Enabled;
        var serviceCategories = ServiceRoutingCatalog.Resolve(options.ServiceRouting);
        if (!profileActive && serviceCategories.Count == 0)
        {
            return;
        }

        var onlySelected = profile.Mode == SplitTunnelMode.OnlySelectedThroughVpn;
        var matchDns = onlySelected ? "remote-dns" : "local-dns";
        var finalDns = onlySelected ? "local-dns" : "remote-dns";
        var appMatches = profileActive ? CollectAppMatches(profile) : [];
        var domainRules = profileActive ? BuildDomainRules(profile.Domains) : [];
        var hasDomains = domainRules.Count > 0;
        var external = profileActive && options.PreferExternalRuleSets && !string.IsNullOrWhiteSpace(options.RuleSetDirectory);
        var rules = dns.TryGetValue("rules", out var rawRules) && rawRules is List<Dictionary<string, object?>> list ? list : [];
        var inserted = new List<Dictionary<string, object?>>();

        foreach (var (definition, mode) in serviceCategories)
        {
            var server = mode == ServiceRoutingMode.ThroughVpn ? "remote-dns" : "local-dns";
            if (definition.ProcessNames.Count > 0)
            {
                inserted.Add(new Dictionary<string, object?>
                {
                    ["process_name"] = definition.ProcessNames.ToList(),
                    ["server"] = server,
                });
            }

            if (definition.Domains.Count > 0)
            {
                inserted.Add(new Dictionary<string, object?>
                {
                    ["domain_suffix"] = definition.Domains.ToList(),
                    ["server"] = server,
                });
            }
        }

        if (profileActive)
        {
            if (external || appMatches.Count > 0)
            {
                inserted.Add(external
                    ? RuleSetDnsRule(SplitTunnelRuleSets.AppsTag, matchDns)
                    : ConditionRule(AppConditions(appMatches), matchDns, serverKey: true));
            }

            if (external || hasDomains)
            {
                inserted.Add(external
                    ? RuleSetDnsRule(SplitTunnelRuleSets.DomainsTag, matchDns)
                    : ConditionRule(DomainConditions(profile.Domains), matchDns, serverKey: true));
            }

            dns["final"] = finalDns;
        }

        var privateRules = rules.Where(IsPrivateDnsRule).ToList();
        var remainingRules = rules.Where(static rule => !IsPrivateDnsRule(rule)).ToList();
        dns["rules"] = privateRules.Concat(inserted).Concat(remainingRules).ToList();
    }

    public static string StructuralSignature(SplitTunnelingOptions options)
    {
        var profile = options.Profile;
        return string.Join('|',
            options.Enabled,
            profile.Enabled,
            profile.Mode,
            profile.Id,
            profile.LanBypass,
            profile.IncludeKnownHelpers,
            options.PreferExternalRuleSets,
            options.RuleSetDirectory ?? string.Empty,
            options.ServiceRouting.Ai,
            options.ServiceRouting.YouTube,
            options.ServiceRouting.Telegram);
    }

    public static string RuleSetContentSignature(SplitTunnelProfile profile)
    {
        var sets = BuildRuleSets(profile);
        return sets.AppsJson + sets.DomainsJson + sets.IpsJson;
    }

    private static Dictionary<string, object?> RuleSetRule(string tag, string outbound) => new() { ["rule_set"] = tag, ["outbound"] = outbound };

    private static Dictionary<string, object?> RuleSetDnsRule(string tag, string server) => new() { ["rule_set"] = tag, ["server"] = server };

    private static Dictionary<string, object?> LocalRuleSet(string tag, string path) => new() { ["type"] = "local", ["tag"] = tag, ["format"] = "source", ["path"] = path };

    private static Dictionary<string, object?> ConditionRule(Dictionary<string, object?> conditions, string target, bool serverKey = false)
    {
        var rule = new Dictionary<string, object?>(conditions);
        rule[serverKey ? "server" : "outbound"] = target;
        return rule;
    }

    private static Dictionary<string, object?> AppConditions(List<AppMatch> matches)
    {
        var conditions = new Dictionary<string, object?>();
        var processNames = matches.Where(static match => match.Type == AppMatchType.ProcessName).Select(static match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var processPaths = matches.Where(static match => match.Type == AppMatchType.ProcessPath).Select(match => NormalizeWindowsPath(match.Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var processRegexes = matches.Where(static match => match.Type == AppMatchType.ProcessPathRegex).Select(static match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (processNames.Count > 0)
        {
            conditions["process_name"] = processNames;
        }

        if (processPaths.Count > 0)
        {
            conditions["process_path"] = processPaths;
        }

        if (processRegexes.Count > 0)
        {
            conditions["process_path_regex"] = processRegexes;
        }

        return conditions;
    }

    private static Dictionary<string, object?> DomainConditions(List<DomainRule> domains)
    {
        var conditions = new Dictionary<string, object?>();
        AddDomainValues(conditions, domains, DomainMatchType.Domain, "domain");
        AddDomainValues(conditions, domains, DomainMatchType.DomainSuffix, "domain_suffix");
        AddDomainValues(conditions, domains, DomainMatchType.DomainKeyword, "domain_keyword");
        AddDomainValues(conditions, domains, DomainMatchType.DomainRegex, "domain_regex");
        return conditions;
    }

    private static List<Dictionary<string, object?>> BuildDomainRules(List<DomainRule> domains)
    {
        var result = new List<Dictionary<string, object?>>();
        if (domains.Any(static domain => domain.Type == DomainMatchType.Domain || domain.Type == DomainMatchType.DomainSuffix || domain.Type == DomainMatchType.DomainKeyword || domain.Type == DomainMatchType.DomainRegex))
        {
            // Sing-box groups all domain conditions in one OR group; split into separate rules to keep matching simple and safe.
            AddDomainRule(result, domains, DomainMatchType.Domain, "domain");
            AddDomainRule(result, domains, DomainMatchType.DomainSuffix, "domain_suffix");
            AddDomainRule(result, domains, DomainMatchType.DomainKeyword, "domain_keyword");
            AddDomainRule(result, domains, DomainMatchType.DomainRegex, "domain_regex");
        }

        return result;
    }

    private static void AddDomainRule(List<Dictionary<string, object?>> result, List<DomainRule> domains, DomainMatchType type, string key)
    {
        var values = domains.Where(domain => domain.Type == type && !string.IsNullOrWhiteSpace(domain.Value)).Select(domain => NormalizeDomainValue(domain.Value, type)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (values.Count > 0)
        {
            result.Add(new Dictionary<string, object?> { [key] = values });
        }
    }

    private static void AddDomainValues(Dictionary<string, object?> conditions, List<DomainRule> domains, DomainMatchType type, string key)
    {
        var values = domains.Where(domain => domain.Type == type && !string.IsNullOrWhiteSpace(domain.Value)).Select(domain => NormalizeDomainValue(domain.Value, type)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (values.Count > 0)
        {
            conditions[key] = values;
        }
    }

    private static string NormalizeDomainValue(string value, DomainMatchType type)
    {
        var trimmed = value.Trim();
        if (type == DomainMatchType.Domain)
        {
            return trimmed.TrimEnd('.').ToLowerInvariant();
        }

        if (type == DomainMatchType.DomainSuffix)
        {
            var suffix = trimmed.TrimEnd('.').ToLowerInvariant();
            return suffix; // sing-box accepts suffix with or without leading dot.
        }

        return trimmed;
    }

    private static List<string> NormalizeIpCidrs(IEnumerable<string> values)
    {
        var result = new List<string>();
        foreach (var value in values.Where(static value => !string.IsNullOrWhiteSpace(value)))
        {
            var trimmed = value.Trim();
            if (!TryNormalizeCidr(trimmed, out var normalized))
            {
                throw new FormatException("Invalid IP CIDR rule: " + trimmed);
            }

            result.Add(normalized);
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TryNormalizeCidr(string value, out string normalized)
    {
        normalized = value;
        if (IPNetwork.TryParse(value, out var network))
        {
            normalized = network.ToString();
            return true;
        }

        if (IPAddress.TryParse(value, out var address))
        {
            normalized = address + "/" + (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        return false;
    }

    private static bool IsPrivateDnsRule(Dictionary<string, object?> rule)
    {
        return rule.TryGetValue("ip_is_private", out var value) && value is bool privateValue && privateValue;
    }

    private static bool IsPrivateRule(Dictionary<string, object?> rule)
    {
        return rule.TryGetValue("ip_is_private", out var value) && value is bool privateValue && privateValue;
    }

    private static string NormalizeWindowsPath(string value)
    {
        var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return value;
        }
    }

    public static void Validate(SplitTunnelProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Name);
        foreach (var app in profile.Apps)
        {
            if (string.IsNullOrWhiteSpace(app.Value))
            {
                throw new ArgumentException("App rule value is required.");
            }

            if (app.Value.Contains('\0'))
            {
                throw new ArgumentException("App rule contains NUL.");
            }

            if (app.MatchType == AppMatchType.ProcessPathRegex)
            {
                _ = new Regex(app.Value, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            }

            foreach (var helper in app.HelperProcesses)
            {
                if (string.IsNullOrWhiteSpace(helper.Value))
                {
                    throw new ArgumentException("Helper process value is required.");
                }
            }
        }

        foreach (var domain in profile.Domains.Where(static domain => !string.IsNullOrWhiteSpace(domain.Value)))
        {
            if (domain.Type == DomainMatchType.DomainRegex)
            {
                _ = new Regex(domain.Value, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            }
        }

        // Validate IP rules eagerly.
        _ = NormalizeIpCidrs(profile.IpCidrs);
    }
}
