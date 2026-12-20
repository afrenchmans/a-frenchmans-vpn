using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class ServerItemViewModelTests
{
    [Fact]
    public void FromSummaryExposesPersistedMetricsAndClearsStaleErrorForNewerCheck()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: false, error: "old failure"));
        previous.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = t0,
            Success = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "old failure",
        });

        var newer = ServerItemViewModel.FromSummary(CreateSummary(t0.AddMinutes(5), success: true), previous);

        Assert.Equal(45, newer.LatencyMs);
        Assert.Equal(25_000, newer.DownloadKbps);
        Assert.Equal(8_000, newer.UploadKbps);
        Assert.Equal(14, newer.JitterMs);
        Assert.Null(newer.LastError);
        Assert.True(newer.IsWorking);
        Assert.False(newer.IsFailed);
        Assert.Contains("±14 ms", newer.PingText, StringComparison.Ordinal);
        Assert.Equal('↓', newer.SpeedText[0]);
    }

    [Fact]
    public void ApplyCheckStoresQualityMetricsAndKeepsOlderSuccessOnFailure()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var item = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        var checkedAt = t0.AddMinutes(5);

        item.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = checkedAt,
            Success = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "timed out",
            JitterMs = 40.5,
        });

        Assert.Equal(checkedAt, item.LastCheckedAt);
        Assert.True(item.IsFailed);
        Assert.Equal("timed out", item.LastError);
        Assert.Equal(40.5, item.JitterMs);
        Assert.Null(item.DownloadKbps);
        Assert.Single(item.History);
    }

    [Fact]
    public void SuccessfulReachabilityCheckKeepsPreviousQualityMetrics()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        var checkedAt = t0.AddMinutes(30);

        previous.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = checkedAt,
            Success = true,
            ProxyHttp204Connected = true,
            LatencyMs = 30,
            ProbeCount = 1,
            ProbeSuccessCount = 1,
        });

        Assert.Equal(30, previous.LatencyMs);
        Assert.Equal(25_000, previous.DownloadKbps);
        Assert.Equal(8_000, previous.UploadKbps);
        Assert.Equal(14, previous.JitterMs);

        var newerSummary = CreateSummary(checkedAt.AddMinutes(30), success: true) with
        {
            LatencyMs = 28,
            DownloadKbps = null,
            UploadKbps = null,
            JitterMs = null,
        };
        var refreshed = ServerItemViewModel.FromSummary(newerSummary, previous);

        Assert.Equal(28, refreshed.LatencyMs);
        Assert.Equal(25_000, refreshed.DownloadKbps);
        Assert.Equal(8_000, refreshed.UploadKbps);
        Assert.Equal(14, refreshed.JitterMs);
    }

    private static ServerSummary CreateSummary(DateTimeOffset checkedAt, bool success, string? error = null) => new()
    {
        Id = "a",
        Protocol = "VLess",
        Host = "a.example.com",
        Port = 443,
        DisplayName = "A",
        LatencyMs = success ? 45 : null,
        DownloadKbps = success ? 25_000 : null,
        UploadKbps = success ? 8_000 : null,
        JitterMs = success ? 14 : null,
        LastCheckedAt = checkedAt,
        LastSuccessAt = success ? checkedAt : checkedAt.AddMinutes(-1),
        LastError = error,
    };
}
