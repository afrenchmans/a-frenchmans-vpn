using VpnClient.Core.Checking;

namespace VpnClient.Tests.Checking;

public sealed class CheckResultTests
{
    [Fact]
    public void WithoutMetricsOnFailureClearsQualityMetricsButKeepsDiagnostics()
    {
        var result = new CheckResult
        {
            ServerId = "s",
            Success = false,
            TcpConnected = true,
            TcpLatencyMs = 25,
            ProxyLatencyMs = 120,
            ProxyHttp204Connected = false,
            LatencyMs = 120,
            ConnectMs = 15,
            FirstByteMs = 110,
            DownloadKbps = 1000,
            UploadKbps = 500,
            JitterMs = 12,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "failed",
        };

        var normalized = result.WithoutMetricsOnFailure();

        Assert.False(normalized.Success);
        Assert.Null(normalized.LatencyMs);
        Assert.Null(normalized.ConnectMs);
        Assert.Null(normalized.FirstByteMs);
        Assert.Null(normalized.DownloadKbps);
        Assert.Null(normalized.UploadKbps);
        Assert.Null(normalized.JitterMs);
        Assert.Equal(25, normalized.TcpLatencyMs);
        Assert.Equal(120, normalized.ProxyLatencyMs);
        Assert.Equal(CheckFailureKind.Timeout, normalized.FailureKind);
        Assert.Equal("failed", normalized.ErrorSanitized);
    }

    [Fact]
    public void WithoutMetricsOnFailureKeepsMetricsForSuccessfulResult()
    {
        var result = new CheckResult
        {
            ServerId = "s",
            Success = true,
            ProxyHttp204Connected = true,
            TcpLatencyMs = 25,
            ProxyLatencyMs = 120,
            LatencyMs = 120,
            ConnectMs = 15,
            FirstByteMs = 110,
            DownloadKbps = 1000,
            UploadKbps = 500,
            JitterMs = 12,
        };

        Assert.Same(result, result.WithoutMetricsOnFailure());
    }
}
