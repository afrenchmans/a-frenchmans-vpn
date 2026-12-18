namespace VpnClient.UI.Models;

/// <summary>
/// UI-контракт приложения, получаемого из IPC ListRunningApps / ListInstalledApps.
/// Соответствует VpnClient.Service.Apps.ApplicationInfo; ApplicationInfo живёт в Service,
/// поэтому UI читает его как JSON, а не ссылается на сборку сервиса.
/// </summary>
public sealed record ApplicationInfo
{
    public required string DisplayName { get; init; }

    public required string ProcessName { get; init; }

    public string? ExePath { get; init; }

    public string? IconPath { get; init; }

    public string? Publisher { get; init; }

    public bool IsRunning { get; init; }

    public bool IsInstalled { get; init; }

    public bool IsPackaged { get; init; }

    public string? PackageId { get; init; }

    public string? PackageFamilyName { get; init; }

    public string? PackageFullName { get; init; }

    public string? AppUserModelId { get; init; }

    public string? InstallLocation { get; init; }
}
