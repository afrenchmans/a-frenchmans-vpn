using VpnClient.Core.Checking;
using VpnClient.Core.Models;

namespace VpnClient.Tests.Checking;

public sealed class ServerRatingTests
{
    [Fact]
    public void CalculatesLatencySpeedStabilityHistoryAndPercentiles()
    {
        var server = CreateServer("a");
        var history = new List<CheckResult>();
        for (var index = 0; index < 10; index++)
        {
            history.Add(Success("a", DateTimeOffset.UtcNow.AddMinutes(-10 + index), 100 + index * 10, 10_000 + index * 1000, 5_000));
        }

        history.Add(Failure("a", DateTimeOffset.UtcNow.AddMinutes(-1)));
        history.Add(Failure("a", DateTimeOffset.UtcNow));

        var rating = ServerRatingCalculator.Calculate(server, history);

        Assert.Equal(12, rating.SampleCount);
        Assert.Equal(10, rating.RecentSuccesses);
        Assert.Equal(2, rating.RecentFailures);
        Assert.Equal(2, rating.ConsecutiveFailures);
        Assert.Equal(10.0 / 12.0, rating.SuccessRate, precision: 4);
        Assert.InRange(rating.P50LatencyMs!.Value, 100, 200);
        Assert.InRange(rating.P90LatencyMs!.Value, 150, 200);
        Assert.True(rating.JitterMs > 0);
        Assert.True(rating.DownloadKbps > 10_000);
        Assert.Equal(5_000, rating.UploadKbps);
        Assert.True(rating.Score > 0);
        Assert.True(rating.LatencyScore > 0);
        Assert.True(rating.SpeedScore > 0);
        Assert.True(rating.StabilityScore > 0);
    }

    [Fact]
    public void FasterLowerLatencyStableEncryptedServerRanksHigher()
    {
        var good = CreateServer("good");
        var poor = CreateServer("poor") with { RiskFlags = [ServerRisk.NoTls, ServerRisk.InsecureCertificate] };
        var history = new List<CheckResult>();
        for (var index = 0; index < 5; index++)
        {
            history.Add(Success("good", DateTimeOffset.UtcNow.AddMinutes(-index), 50, 20_000, 10_000));
            history.Add(Success("poor", DateTimeOffset.UtcNow.AddMinutes(-index), 800, 500, 100));
        }

        var goodRating = ServerRatingCalculator.Calculate(good, history.Where(static check => check.ServerId == "good"));
        var poorRating = ServerRatingCalculator.Calculate(poor, history.Where(static check => check.ServerId == "poor"));

        Assert.True(goodRating.Score > poorRating.Score);
        Assert.True(goodRating.LatencyScore > poorRating.LatencyScore);
        Assert.True(goodRating.SpeedScore > poorRating.SpeedScore);
        Assert.True(poorRating.RiskPenalty > goodRating.RiskPenalty);
    }

    [Fact]
    public void NoChecksAndOnlyFailuresScoreZeroAndRecentWindowIsBounded()
    {
        var server = CreateServer("a");
        Assert.Equal(0, ServerRatingCalculator.Calculate(server, []).Score);
        Assert.Equal(0, ServerRatingCalculator.Calculate(server, [Failure("a", DateTimeOffset.UtcNow)]).Score);

        var oldSuccess = Success("a", DateTimeOffset.UtcNow.AddDays(-1), 10, 100_000, 100_000);
        var recentFailures = Enumerable.Range(0, 20)
            .Select(index => Failure("a", DateTimeOffset.UtcNow.AddMinutes(index)))
            .ToList();
        var rating = ServerRatingCalculator.Calculate(server, recentFailures.Concat([oldSuccess]), new ServerRatingOptions { HistoryWindow = 20 });
        Assert.Equal(20, rating.SampleCount);
        Assert.Equal(0, rating.RecentSuccesses);
        Assert.Equal(0, rating.Score);
    }

    [Fact]
    public void RatingValidationRejectsInvalidWeightsAndRanges()
    {
        var server = CreateServer("a");
        Assert.Throws<ArgumentException>(() => ServerRatingCalculator.Calculate(server, [], new ServerRatingOptions
        {
            Weights = new RatingWeights { Latency = 1, Speed = 1, Stability = 1 },
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServerRatingCalculator.Calculate(server, [], new ServerRatingOptions { HistoryWindow = 0 }));
    }

    private static ServerConfig CreateServer(string id) => new()
    {
        Id = id,
        Protocol = ServerProtocol.VLess,
        Host = id + ".example.com",
        Port = 443,
        DisplayName = id,
        Parameters = [],
    };

    private static CheckResult Success(string id, DateTimeOffset checkedAt, int latency, double download, double upload) => new()
    {
        ServerId = id,
        CheckedAt = checkedAt,
        TcpConnected = true,
        ProxyHttp204Connected = true,
        Success = true,
        TcpLatencyMs = latency,
        ProxyLatencyMs = latency,
        LatencyMs = latency,
        DownloadKbps = download,
        UploadKbps = upload,
        HttpStatus = 204,
    };

    private static CheckResult Failure(string id, DateTimeOffset checkedAt) => new()
    {
        ServerId = id,
        CheckedAt = checkedAt,
        Success = false,
        FailureKind = CheckFailureKind.Timeout,
    };
}
