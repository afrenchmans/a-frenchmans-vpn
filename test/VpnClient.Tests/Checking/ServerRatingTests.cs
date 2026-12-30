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
    public void SingleLuckyCheckRanksBelowConsistentHistory()
    {
        var lucky = CreateServer("lucky");
        var stable = CreateServer("stable");
        var now = DateTimeOffset.UtcNow;
        var luckyRating = ServerRatingCalculator.Calculate(
            lucky,
            [Success("lucky", now, 10, 100_000, 50_000)]);
        var stableHistory = Enumerable.Range(0, 5)
            .Select(index => Success("stable", now.AddMinutes(-index), 200, 5_000, 2_500))
            .ToList();
        var stableRating = ServerRatingCalculator.Calculate(stable, stableHistory);

        Assert.Equal(1, luckyRating.SampleCount);
        Assert.True(luckyRating.Confidence < stableRating.Confidence);
        Assert.True(stableRating.Score > luckyRating.Score);
    }

    [Fact]
    public void StaleSuccessIsFlaggedAndDemotedAgainstFreshEquivalent()
    {
        var fresh = CreateServer("fresh");
        var stale = CreateServer("stale");
        var now = DateTimeOffset.UtcNow;
        var freshHistory = Enumerable.Range(0, 5)
            .Select(index => Success("fresh", now.AddMinutes(-index), 100, 10_000, 5_000))
            .ToList();
        var staleHistory = Enumerable.Range(0, 5)
            .Select(index => Success("stale", now.AddHours(-3).AddMinutes(-index), 100, 10_000, 5_000))
            .ToList();

        var freshRating = ServerRatingCalculator.Calculate(fresh, freshHistory);
        var staleRating = ServerRatingCalculator.Calculate(stale, staleHistory);

        Assert.False(freshRating.IsStale);
        Assert.True(staleRating.IsStale);
        Assert.True(staleRating.Freshness < freshRating.Freshness);
        Assert.True(freshRating.Score > staleRating.Score);
    }

    [Fact]
    public void FreshnessFallsToHalfAtHalfLife()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var freshHistory = Enumerable.Range(0, 5)
            .Select(index => Success("a", now.AddMinutes(-index), 100, 10_000, 5_000))
            .ToList();
        var halfLifeHistory = Enumerable.Range(0, 5)
            .Select(index => Success("a", now.AddHours(-6).AddMinutes(-index), 100, 10_000, 5_000))
            .ToList();
        var options = new ServerRatingOptions { MaxCheckAge = TimeSpan.FromHours(24) };

        var freshRating = ServerRatingCalculator.Calculate(server, freshHistory, options);
        var halfLifeRating = ServerRatingCalculator.Calculate(server, halfLifeHistory, options);

        Assert.True(freshRating.Freshness > 0.99);
        Assert.InRange(halfLifeRating.Freshness, 0.47, 0.53);
        Assert.False(halfLifeRating.IsStale);
        Assert.True(freshRating.Score > halfLifeRating.Score);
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
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { RecencyDecay = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { RecencyDecay = 1.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { JitterToleranceMs = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { ConsecutiveFailureMultiplier = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { ConsecutiveFailureMultiplier = 1.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { ConfidenceFloor = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { ConfidenceFloor = 1.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { FreshnessFloor = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { FreshnessFloor = 1.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { FreshnessHalfLife = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerRatingOptions { MaxCheckAge = TimeSpan.Zero }.Validate());
    }

    [Fact]
    public void LatestFailureMakesServerUnreachableAndDemotesStability()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var healthy = Enumerable.Range(0, 6)
            .Select(index => Success("a", now.AddMinutes(-index), 80, 10_000, 5_000))
            .ToList();
        var failedLatest = healthy.Skip(1).Append(Failure("a", now)).ToList();

        var healthyRating = ServerRatingCalculator.Calculate(server, healthy);
        var failedRating = ServerRatingCalculator.Calculate(server, failedLatest);

        Assert.True(healthyRating.LatestCheckSucceeded);
        Assert.True(healthyRating.IsReachable);
        Assert.False(failedRating.LatestCheckSucceeded);
        Assert.False(failedRating.IsReachable);
        Assert.Equal(1, failedRating.ConsecutiveFailures);
        Assert.Equal(5, failedRating.RecentSuccesses);
        Assert.True(healthyRating.StabilityScore > failedRating.StabilityScore);
        Assert.True(healthyRating.Score > failedRating.Score);
    }

    [Fact]
    public void RecentFailureIsPenalizedMoreThanOlderFailure()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var recentFailure = Enumerable.Range(1, 7)
            .Select(index => Success("a", now.AddMinutes(-index), 80, 10_000, 5_000))
            .Append(Failure("a", now))
            .ToList();
        var olderFailure = Enumerable.Range(0, 7)
            .Select(index => Success("a", now.AddMinutes(-index), 80, 10_000, 5_000))
            .Append(Failure("a", now.AddMinutes(-7)))
            .ToList();

        var recentRating = ServerRatingCalculator.Calculate(server, recentFailure);
        var olderRating = ServerRatingCalculator.Calculate(server, olderFailure);

        Assert.Equal(recentRating.RecentSuccesses, olderRating.RecentSuccesses);
        Assert.Equal(1, recentRating.ConsecutiveFailures);
        Assert.Equal(0, olderRating.ConsecutiveFailures);
        Assert.True(olderRating.StabilityScore > recentRating.StabilityScore);
    }

    [Fact]
    public void ProbeFailuresAndJitterReduceStabilityScore()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var clean = Enumerable.Range(0, 5)
            .Select(index => Success("a", now.AddMinutes(-index), 100, 10_000, 5_000) with
            {
                ProbeCount = 3,
                ProbeSuccessCount = 3,
                JitterMs = 10,
            })
            .ToList();
        var flaky = clean
            .Select(static result => result with { ProbeSuccessCount = 2, JitterMs = 250 })
            .ToList();

        var cleanRating = ServerRatingCalculator.Calculate(server, clean);
        var flakyRating = ServerRatingCalculator.Calculate(server, flaky);

        Assert.Equal(10, cleanRating.JitterMs);
        Assert.Equal(250, flakyRating.JitterMs);
        Assert.True(cleanRating.ProbeSuccessRate > flakyRating.ProbeSuccessRate);
        Assert.True(cleanRating.StabilityScore > flakyRating.StabilityScore);
        Assert.True(cleanRating.Score > flakyRating.Score);
    }

    [Fact]
    public void MissingSpeedRenormalizesWeightsWhileMeasuredSlowSpeedDemotesServer()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var noSpeed = Enumerable.Range(0, 5)
            .Select(index => Success("a", now.AddMinutes(-index), 50, 0, 0) with
            {
                DownloadKbps = null,
                UploadKbps = null,
            })
            .ToList();
        var slow = noSpeed
            .Select(static result => result with { DownloadKbps = 50, UploadKbps = 25 })
            .ToList();
        var fast = noSpeed
            .Select(static result => result with { DownloadKbps = 20_000, UploadKbps = 10_000 })
            .ToList();

        var noSpeedRating = ServerRatingCalculator.Calculate(server, noSpeed);
        var slowRating = ServerRatingCalculator.Calculate(server, slow);
        var fastRating = ServerRatingCalculator.Calculate(server, fast);

        Assert.Null(noSpeedRating.DownloadKbps);
        Assert.Equal(0, noSpeedRating.SpeedScore);
        Assert.True(noSpeedRating.Score > 0);
        Assert.True(noSpeedRating.Score > slowRating.Score);
        Assert.True(fastRating.Score > noSpeedRating.Score);
    }

    [Fact]
    public void CachedSpeedCopiesCountAsOneMeasurementInRating()
    {
        var server = CreateServer("a");
        var now = DateTimeOffset.UtcNow;
        var oldMeasuredAt = now.AddHours(-13);
        var freshMeasuredAt = now.AddMinutes(-10);
        var history = new List<CheckResult>();
        for (var index = 0; index < 10; index++)
        {
            history.Add(Success("a", now.AddMinutes(-20 - index), 50, 500, 100) with
            {
                SpeedMeasuredAt = oldMeasuredAt,
            });
        }

        for (var index = 0; index < 3; index++)
        {
            history.Add(Success("a", now.AddMinutes(-1 - index), 50, 20_000, 10_000) with
            {
                SpeedMeasuredAt = freshMeasuredAt,
            });
        }

        var rating = ServerRatingCalculator.Calculate(server, history);

        Assert.True(rating.DownloadKbps > 5_000);
        Assert.True(rating.UploadKbps > 2_000);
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
