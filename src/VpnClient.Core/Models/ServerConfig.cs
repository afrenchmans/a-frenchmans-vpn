namespace VpnClient.Core.Models;

public enum ServerProtocol
{
    VLess,
    VMess,
    Trojan,
    Shadowsocks,
    WireGuard,
}

public enum ServerRisk
{
    NoTls,
    InsecureCertificate,
    WeakCipher,
    Unencrypted,
    UnknownSource,
    UnsupportedPlugin,
    Malformed,
    PublicServer,
}

public sealed record ServerConfig
{
    public required string Id { get; init; }

    public required ServerProtocol Protocol { get; init; }

    public required string Host { get; init; }

    public required int Port { get; init; }

    public string DisplayName { get; init; } = string.Empty;

    public string? Country { get; init; }

    public string? CountryName { get; init; }

    public string? SourceId { get; init; }

    public string? Source { get; init; }

    public string? RawLink { get; init; }

    public Dictionary<string, string> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public List<ServerRisk> RiskFlags { get; init; } = [];

    public List<string> Tags { get; init; } = [];

    public List<string> Sources { get; init; } = [];

    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset FirstSeenAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset LastSeenAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastCheckedAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public DateTimeOffset? LastFailureAt { get; init; }

    public string? LastError { get; init; }

    public bool IsFavorite { get; init; }

    public bool IsEnabled { get; init; } = true;
}
