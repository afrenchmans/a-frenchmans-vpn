using VpnClient.Core.Checking;

namespace VpnClient.Tests.Checking;

public sealed class ServerSpeedCheckPolicyTests
{
    [Fact]
    public void RecentPositiveSpeedSamplesAreReused()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new[]
        {
            CreateResult(now.AddHours(-1), success: true, downloadKbps: 25_000, uploadKbps: null),
            CreateResult(now.AddHours(-2), success: true, downloadKbps: 24_000, uploadKbps: 8_000),
        };

        Assert.Equal(25_000, ServerSpeedCheckPolicy.GetFreshDownloadKbps(history, now, TimeSpan.FromHours(12)));
        Assert.Equal(8_000, ServerSpeedCheckPolicy.GetFreshUploadKbps(history, now, TimeSpan.FromHours(12)));
        Assert.True(ServerSpeedCheckPolicy.HasFreshDownload(history, now, TimeSpan.FromHours(12)));
        Assert.True(ServerSpeedCheckPolicy.HasFreshUpload(history, now, TimeSpan.FromHours(12)));
    }

    [Fact]
    public void OldFailedOrMissingSpeedSamplesDoNotPreventMeasurement()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new[]
        {
            CreateResult(now.AddHours(-13), success: true, downloadKbps: 25_000, uploadKbps: 8_000),
            CreateResult(now.AddMinutes(-10), success: true, downloadKbps: null, uploadKbps: 0),
            CreateResult(now.AddMinutes(-5), success: false, downloadKbps: 30_000, uploadKbps: 9_000),
        };

        Assert.Null(ServerSpeedCheckPolicy.GetFreshDownloadKbps(history, now, TimeSpan.FromHours(12)));
        Assert.Null(ServerSpeedCheckPolicy.GetFreshUploadKbps(history, now, TimeSpan.FromHours(12)));
        Assert.False(ServerSpeedCheckPolicy.HasFreshDownload(history, now, TimeSpan.FromHours(12)));
        Assert.False(ServerSpeedCheckPolicy.HasFreshUpload(history, now, TimeSpan.FromHours(12)));
    }

    [Fact]
    public void SpeedMeasuredAtKeepsReusedCopiesFromExtendingFreshness()
    {
        var now = DateTimeOffset.UtcNow;
        var staleCopy = CreateResult(now.AddMinutes(-5), success: true, downloadKbps: 25_000, uploadKbps: 9_000) with
        {
            SpeedMeasuredAt = now.AddHours(-13),
        };
        var freshCopy = CreateResult(now.AddMinutes(-5), success: true, downloadKbps: 25_000, uploadKbps: 9_000) with
        {
            SpeedMeasuredAt = now.AddHours(-11),
        };

        Assert.False(ServerSpeedCheckPolicy.HasFreshDownload([staleCopy], now, TimeSpan.FromHours(12)));
        Assert.False(ServerSpeedCheckPolicy.HasFreshUpload([staleCopy], now, TimeSpan.FromHours(12)));
        var fresh = ServerSpeedCheckPolicy.GetFreshDownloadSample([freshCopy], now, TimeSpan.FromHours(12));
        Assert.NotNull(fresh);
        Assert.Equal(25_000, fresh!.Value.Kbps);
        Assert.Equal(now.AddHours(-11), fresh.Value.MeasuredAt);
    }

    [Fact]
    public void RejectsNonPositiveRefreshInterval()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ServerSpeedCheckPolicy.HasFreshDownload([], DateTimeOffset.UtcNow, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ServerSpeedCheckPolicy.HasFreshUpload([], DateTimeOffset.UtcNow, TimeSpan.FromSeconds(-1)));
    }

    private static CheckResult CreateResult(
        DateTimeOffset checkedAt,
        bool success,
        double? downloadKbps,
        double? uploadKbps) => new()
        {
            ServerId = "a",
            CheckedAt = checkedAt,
            TcpConnected = success,
            ProxyHttp204Connected = success,
            Success = success,
            DownloadKbps = downloadKbps,
            UploadKbps = uploadKbps,
        };
}
