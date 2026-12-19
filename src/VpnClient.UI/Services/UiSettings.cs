namespace VpnClient.UI.Services;

/// <summary>
/// Локальные per-user настройки UI. Секреты, конфигурации серверов и правила VPN
/// здесь не хранятся: они живут в защищённой БД сервиса.
/// </summary>
public sealed class UiSettings
{
    public string Language { get; set; } = LocalizationService.Russian;

    public string Theme { get; set; } = ThemeSystem;

    public bool CloseToTray { get; set; } = true;

    public bool Autostart { get; set; }

    public bool Notifications { get; set; } = true;

    public VpnClient.Contracts.VpnConnectionMode ConnectionMode { get; set; } = VpnClient.Contracts.VpnConnectionMode.Tunnel;

    public string? ActiveServerId { get; set; }

    public bool KillSwitchRequested { get; set; }

    // Параметры render-опций. Применяются только если сервис поддерживает runtime-команду
    // или используются из конфигурации сервиса; в Stage 5 UI лишь отображает/сохраняет значения.
    public bool BlockIpv6 { get; set; } = true;

    public bool IncludeIpv6Address { get; set; }

    public bool LanBypass { get; set; } = true;

    public bool DnsLeakProtection { get; set; } = true;

    public bool DnsStrict { get; set; } = true;

    public ConnectBestPreferences ConnectBest { get; set; } = new();

    public const string ThemeSystem = "System";
    public const string ThemeLight = "Light";
    public const string ThemeDark = "Dark";
}

public sealed class ConnectBestPreferences
{
    public string? Protocol { get; set; }

    public string? Country { get; set; }

    public bool FavoritesOnly { get; set; }

    public string? SourceId { get; set; }

    public bool CheckServers { get; set; } = true;
}
