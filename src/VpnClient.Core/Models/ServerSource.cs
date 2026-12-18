namespace VpnClient.Core.Models;

public enum ServerSourceType
{
    Auto,
    PlainText,
    Base64,
    Json,
    WireGuard,
}

public sealed record ServerSource
{
    public required string Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public required string Url { get; init; }

    public ServerSourceType Type { get; init; } = ServerSourceType.Auto;

    public bool Enabled { get; init; } = true;

    public bool AutoUpdate { get; init; } = true;

    public int UpdateIntervalMinutes { get; init; } = 60;

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastFetchAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public string? LastError { get; init; }

    public bool IsUserAdded { get; init; }
}
