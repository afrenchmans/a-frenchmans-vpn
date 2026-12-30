using VpnClient.Core.Security;

namespace VpnClient.Core.Checking;

public enum CheckFailureKind
{
    None,
    Dns,
    TcpConnect,
    Timeout,
    ProxyUnavailable,
    UnexpectedStatus,
    RequestFailed,
    Tls,
    SpeedCheckFailed,
    Canceled,
    Unsupported,
}

public sealed record CheckResult
{
    public required string ServerId { get; init; }

    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.UtcNow;

    public bool TcpConnected { get; init; }

    public bool ProxyHttp204Connected { get; init; }

    public bool Success { get; init; }

    public int? TcpLatencyMs { get; init; }

    public int? ProxyLatencyMs { get; init; }

    public int? LatencyMs { get; init; }

    public int? ConnectMs { get; init; }

    public int? FirstByteMs { get; init; }

    public double? DownloadKbps { get; init; }

    public double? UploadKbps { get; init; }

    /// <summary>
    /// When the stored download/upload speed sample was actually measured. Null on legacy rows,
    /// where <see cref="CheckedAt"/> is used as a fallback, and on results without speed data.
    /// Kept when a fresh sample is reused so repeated checks do not extend its lifetime.
    /// </summary>
    public DateTimeOffset? SpeedMeasuredAt { get; init; }

    public double? JitterMs { get; init; }

    /// <summary>Number of HTTP verification probes attempted for this check, when measured.</summary>
    public int? ProbeCount { get; init; }

    /// <summary>Number of HTTP verification probes that completed with HTTP 204.</summary>
    public int? ProbeSuccessCount { get; init; }

    public int? HttpStatus { get; init; }

    public CheckFailureKind FailureKind { get; init; } = CheckFailureKind.None;

    public string? ErrorSanitized { get; init; }

    public static CheckResult Failed(string serverId, CheckFailureKind kind, string? error = null, bool tcpConnected = false)
    {
        return new CheckResult
        {
            ServerId = serverId,
            CheckedAt = DateTimeOffset.UtcNow,
            TcpConnected = tcpConnected,
            ProxyHttp204Connected = false,
            Success = false,
            FailureKind = kind,
            ErrorSanitized = error is null ? null : SensitiveDataSanitizer.Sanitize(error),
        };
    }

    /// <summary>
    /// Returns a result that never exposes user-facing quality metrics (ping, speed, jitter)
    /// for a check that did not actually succeed. Diagnostic TCP/proxy latency samples are kept.
    /// </summary>
    public CheckResult WithoutMetricsOnFailure()
    {
        if (Success)
        {
            return this;
        }

        return this with
        {
            LatencyMs = null,
            ConnectMs = null,
            FirstByteMs = null,
            DownloadKbps = null,
            UploadKbps = null,
            SpeedMeasuredAt = null,
            JitterMs = null,
        };
    }
}
