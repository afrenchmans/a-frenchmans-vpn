using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Service.Connection;

namespace VpnClient.Stage6.Tests;

public sealed class ServerSummaryProjectionTests
{
    private static readonly MethodInfo ToServerSummaryMethod = typeof(ConnectionManager).GetMethod(
        "ToServerSummary",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ToServerSummary method missing.");

    [Fact]
    public void FailedLatestCheckNeverExposesPingSpeedOrJitter()
    {
        var server = CreateServer() with { LastError = "timed out" };
        var failed = new CheckResult
        {
            ServerId = server.Id,
            CheckedAt = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero),
            Success = false,
            TcpConnected = true,
            TcpLatencyMs = 25,
            ProxyLatencyMs = 120,
            LatencyMs = 120,
            ConnectMs = 15,
            FirstByteMs = 110,
            DownloadKbps = 25_000,
            UploadKbps = 8_000,
            JitterMs = 14,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "timed out",
        };

        var summary = Summarize(server, failed);

        Assert.Null(summary.LatencyMs);
        Assert.Null(summary.DownloadKbps);
        Assert.Null(summary.UploadKbps);
        Assert.Null(summary.JitterMs);
        Assert.Equal("timed out", summary.LastError);
    }

    [Fact]
    public void SuccessfulLatestCheckExposesMetrics()
    {
        var server = CreateServer();
        var success = new CheckResult
        {
            ServerId = server.Id,
            CheckedAt = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero),
            Success = true,
            ProxyHttp204Connected = true,
            LatencyMs = 45,
            DownloadKbps = 25_000,
            UploadKbps = 8_000,
            JitterMs = 14,
        };

        var summary = Summarize(server, success);

        Assert.Equal(45, summary.LatencyMs);
        Assert.Equal(25_000, summary.DownloadKbps);
        Assert.Equal(8_000, summary.UploadKbps);
        Assert.Equal(14, summary.JitterMs);
    }

    private static ServerSummary Summarize(ServerConfig server, CheckResult? latestCheck)
    {
        return (ServerSummary)ToServerSummaryMethod.Invoke(null, [server, latestCheck])!;
    }

    private static ServerConfig CreateServer() => new()
    {
        Id = "a",
        Protocol = ServerProtocol.VLess,
        Host = "a.example.com",
        Port = 443,
        DisplayName = "A",
        LastCheckedAt = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero),
        LastSuccessAt = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero),
        Parameters = [],
    };
}
