using VpnClient.Core.Models;

namespace VpnClient.Core.Parsing;

public sealed record ShareLinkParseResult
{
    public ServerConfig? Server { get; init; }

    public string? Error { get; init; }

    public bool IsSuccess => Server is not null;

    public static ShareLinkParseResult Ok(ServerConfig server) => new() { Server = server };

    public static ShareLinkParseResult Fail(string error) => new() { Error = error };
}

public enum SubscriptionFormat
{
    Empty,
    ShareLinks,
    Base64ShareLinks,
    JsonLinks,
    WireGuard,
    Mixed,
}

public sealed record SubscriptionParseError
{
    public int? LineNumber { get; init; }

    public required string Message { get; init; }
}

public sealed record SubscriptionParseResult
{
    public List<ServerConfig> Servers { get; init; } = [];

    public List<SubscriptionParseError> Errors { get; init; } = [];

    public SubscriptionFormat Format { get; init; } = SubscriptionFormat.Empty;

    public bool IsSuccess => Servers.Count > 0;
}
