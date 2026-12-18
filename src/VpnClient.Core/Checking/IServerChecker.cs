using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

public sealed record TcpCheckResult
{
    public bool Connected { get; init; }

    public int? LatencyMs { get; init; }

    public CheckFailureKind FailureKind { get; init; } = CheckFailureKind.None;

    public string? ErrorSanitized { get; init; }
}

public sealed record ProxyHttpCheckResult
{
    public bool IsHttp204 { get; init; }

    public int? LatencyMs { get; init; }

    public int? ConnectMs { get; init; }

    public int? FirstByteMs { get; init; }

    public int? HttpStatus { get; init; }

    public CheckFailureKind FailureKind { get; init; } = CheckFailureKind.None;

    public string? ErrorSanitized { get; init; }
}

public sealed record SpeedCheckResult
{
    public bool Success { get; init; }

    public double? SpeedKbps { get; init; }

    public CheckFailureKind FailureKind { get; init; } = CheckFailureKind.None;

    public string? ErrorSanitized { get; init; }

    public static SpeedCheckResult Failed(CheckFailureKind kind, string? error = null) => new()
    {
        Success = false,
        FailureKind = kind,
        ErrorSanitized = error,
    };
}

public interface ITcpHandshakeChecker
{
    Task<TcpCheckResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default);
}

public interface IProxyHttpChecker
{
    Task<ProxyHttpCheckResult> CheckHttp204Async(
        Uri verificationUrl,
        Uri? proxyUri,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<ProxyHttpCheckResult> CheckDirectHttp204Async(
        Uri verificationUrl,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<SpeedCheckResult> CheckDownloadSpeedAsync(
        Uri downloadUrl,
        Uri? proxyUri,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<SpeedCheckResult> CheckUploadSpeedAsync(
        Uri uploadUrl,
        Uri? proxyUri,
        int bytes,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public interface IServerChecker
{
    Task<CheckResult> CheckAsync(ServerConfig server, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CheckResult>> CheckManyAsync(
        IEnumerable<ServerConfig> servers,
        CancellationToken cancellationToken = default);
}
