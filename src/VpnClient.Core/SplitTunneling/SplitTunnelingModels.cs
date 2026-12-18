namespace VpnClient.Core.SplitTunneling;

public enum SplitTunnelMode
{
    OnlySelectedThroughVpn,
    AllThroughVpnExceptSelected,
}

public enum AppMatchType
{
    ProcessName,
    ProcessPath,
    ProcessPathRegex,
}

public enum DomainMatchType
{
    Domain,
    DomainSuffix,
    DomainKeyword,
    DomainRegex,
}

public sealed record AppMatch
{
    public AppMatchType Type { get; init; } = AppMatchType.ProcessName;

    public required string Value { get; init; }

    public string? DisplayName { get; init; }

    public static AppMatch ProcessName(string value, string? displayName = null) => new() { Type = AppMatchType.ProcessName, Value = value, DisplayName = displayName };

    public static AppMatch ProcessPath(string value, string? displayName = null) => new() { Type = AppMatchType.ProcessPath, Value = value, DisplayName = displayName };

    public static AppMatch ProcessPathRegex(string value, string? displayName = null) => new() { Type = AppMatchType.ProcessPathRegex, Value = value, DisplayName = displayName };
}

public sealed record AppRule
{
    public AppMatchType MatchType { get; init; } = AppMatchType.ProcessName;

    public required string Value { get; init; }

    public string? DisplayName { get; init; }

    public string? ExePath { get; init; }

    public string? Publisher { get; init; }

    public string? IconPath { get; init; }

    public bool IsPackaged { get; init; }

    public string? PackageId { get; init; }

    public string? PackageFamilyName { get; init; }

    public string? PackageFullName { get; init; }

    public string? AppUserModelId { get; init; }

    public List<AppMatch> HelperProcesses { get; init; } = [];

    public bool IncludeKnownHelpers { get; init; } = true;

    public AppMatch PrimaryMatch => new() { Type = MatchType, Value = Value, DisplayName = DisplayName };

    public static AppRule FromExecutable(string exePath, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var expanded = Environment.ExpandEnvironmentVariables(exePath.Trim().Trim('"'));
        var fullPath = Path.GetFullPath(expanded);
        return new AppRule
        {
            MatchType = AppMatchType.ProcessPath,
            Value = fullPath,
            DisplayName = displayName ?? Path.GetFileNameWithoutExtension(fullPath),
            ExePath = fullPath,
            IconPath = fullPath,
            HelperProcesses = [AppMatch.ProcessName(Path.GetFileName(fullPath))],
        };
    }

    public static AppRule FromProcessName(string processName, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        var name = processName.Trim();
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !name.Contains('\\') && !name.Contains('/'))
        {
            name += ".exe";
        }

        return new AppRule { MatchType = AppMatchType.ProcessName, Value = name, DisplayName = displayName ?? Path.GetFileNameWithoutExtension(name) };
    }

    public static AppRule FromPackagedApp(string displayName, string packageId, string packageFamilyName, string packageFullName, string? installLocation = null, string? appUserModelId = null)
    {
        var processNames = DiscoverPackagedProcessNames(installLocation);
        var helpers = processNames.Select(static name => AppMatch.ProcessName(name)).ToList();
        var primaryValue = processNames.FirstOrDefault() ?? packageId + ".exe";
        return new AppRule
        {
            MatchType = AppMatchType.ProcessName,
            Value = primaryValue,
            DisplayName = displayName,
            IsPackaged = true,
            PackageId = packageId,
            PackageFamilyName = packageFamilyName,
            PackageFullName = packageFullName,
            AppUserModelId = appUserModelId,
            HelperProcesses = helpers.Skip(1).ToList(),
            IncludeKnownHelpers = false,
        };
    }

    private static List<string> DiscoverPackagedProcessNames(string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
        {
            return [];
        }

        try
        {
            return Directory.GetFiles(installLocation, "*.exe", SearchOption.AllDirectories)
                .Select(Path.GetFileName)
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }
}

public sealed record DomainRule
{
    public DomainMatchType Type { get; init; } = DomainMatchType.Domain;

    public required string Value { get; init; }

    public static DomainRule Domain(string value) => new() { Type = DomainMatchType.Domain, Value = value };

    public static DomainRule Suffix(string value) => new() { Type = DomainMatchType.DomainSuffix, Value = value };

    public static DomainRule Keyword(string value) => new() { Type = DomainMatchType.DomainKeyword, Value = value };

    public static DomainRule Regex(string value) => new() { Type = DomainMatchType.DomainRegex, Value = value };
}

public sealed record SplitTunnelProfile
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public SplitTunnelMode Mode { get; init; } = SplitTunnelMode.AllThroughVpnExceptSelected;

    public List<AppRule> Apps { get; init; } = [];

    public List<DomainRule> Domains { get; init; } = [];

    public List<string> IpCidrs { get; init; } = [];

    public bool LanBypass { get; init; } = true;

    public bool IncludeKnownHelpers { get; init; } = true;

    public bool Enabled { get; init; } = true;

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public static class BuiltInSplitTunnelProfiles
{
    public static readonly SplitTunnelProfile AllThroughVpn = new()
    {
        Id = "all-through-vpn",
        Name = "Всё через VPN",
        Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
        LanBypass = true,
    };

    public static readonly SplitTunnelProfile OnlySelected = new()
    {
        Id = "only-selected",
        Name = "Только выбранные через VPN",
        Mode = SplitTunnelMode.OnlySelectedThroughVpn,
        LanBypass = true,
    };

    public static readonly SplitTunnelProfile BanksDirect = new()
    {
        Id = "banks-direct",
        Name = "Банки напрямую",
        Description = "Добавьте .exe банковских клиентов; профиль направит их мимо VPN.",
        Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
        LanBypass = true,
    };

    public static readonly SplitTunnelProfile BrowserOnly = new()
    {
        Id = "browser-only",
        Name = "Только браузер через VPN",
        Mode = SplitTunnelMode.OnlySelectedThroughVpn,
        LanBypass = true,
    };

    public static readonly SplitTunnelProfile AllExcept = new()
    {
        Id = "all-except",
        Name = "Всё через VPN, кроме выбранных",
        Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
        LanBypass = true,
    };

    public static readonly IReadOnlyList<SplitTunnelProfile> All = [AllThroughVpn, OnlySelected, BanksDirect, BrowserOnly, AllExcept];
}
