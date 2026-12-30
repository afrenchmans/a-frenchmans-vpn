using VpnClient.Core.Checking;

namespace VpnClient.Tests.Checking;

public sealed class ServerProbeQualityTests
{
    [Fact]
    public void EmptyProbesFailWithTimeout()
    {
        var summary = ServerProbeQuality.Summarize([]);

        Assert.False(summary.Passed);
        Assert.Equal(0, summary.ProbeCount);
        Assert.Equal(CheckFailureKind.Timeout, summary.FailureKind);
        Assert.NotNull(summary.ErrorSanitized);
    }

    [Fact]
    public void StrictMajorityIsRequiredForEvenAndOddProbeCounts()
    {
        Assert.Equal(1, ServerProbeQuality.RequiredSuccesses(1));
        Assert.Equal(2, ServerProbeQuality.RequiredSuccesses(2));
        Assert.Equal(2, ServerProbeQuality.RequiredSuccesses(3));
        Assert.Equal(3, ServerProbeQuality.RequiredSuccesses(4));

        var even = ServerProbeQuality.Summarize([Probe(100), Failure()]);

        Assert.False(even.Passed);
        Assert.Equal(2, even.ProbeCount);
        Assert.Equal(1, even.ProbeSuccessCount);
        Assert.Equal(CheckFailureKind.Timeout, even.FailureKind);
        Assert.Equal(100, even.MedianLatencyMs);
        Assert.Null(even.JitterMs);
    }

    [Fact]
    public void CanStillPassStopsOnlyWhenQuorumIsMathematicallyImpossible()
    {
        Assert.False(ServerProbeQuality.CanStillPass(0, 0, 0));
        Assert.False(ServerProbeQuality.CanStillPass(3, -1, 0));
        Assert.False(ServerProbeQuality.CanStillPass(3, 0, 1));

        Assert.True(ServerProbeQuality.CanStillPass(3, 0, 0));
        Assert.True(ServerProbeQuality.CanStillPass(3, 1, 0));
        Assert.False(ServerProbeQuality.CanStillPass(3, 2, 0));
        Assert.True(ServerProbeQuality.CanStillPass(3, 2, 1));
        Assert.True(ServerProbeQuality.CanStillPass(3, 2, 2));
        Assert.False(ServerProbeQuality.CanStillPass(3, 3, 1));
        Assert.True(ServerProbeQuality.CanStillPass(3, 3, 2));
        Assert.True(ServerProbeQuality.CanStillPass(4, 2, 1));
        Assert.False(ServerProbeQuality.CanStillPass(4, 2, 0));
    }

    [Fact]
    public void MedianRoundsHalfAwayFromZeroAndJitterUsesConsecutiveSuccesses()
    {
        var summary = ServerProbeQuality.Summarize([Probe(101), Probe(100), Probe(102), Probe(100)]);

        Assert.True(summary.Passed);
        Assert.Equal(4, summary.ProbeCount);
        Assert.Equal(4, summary.ProbeSuccessCount);
        Assert.Equal(101, summary.MedianLatencyMs);
        Assert.Equal(5 / 3.0, summary.JitterMs!.Value, precision: 6);
        Assert.Equal(204, summary.HttpStatus);
        Assert.Null(summary.ErrorSanitized);
    }

    [Fact]
    public void FailedSummaryUsesLastFailureDetailsAndFallsBackWhenMissing()
    {
        var noMessage = ServerProbeQuality.Summarize(
        [
            new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.None, HttpStatus = 502 },
            Failure(),
            Failure(),
        ]);

        Assert.False(noMessage.Passed);
        Assert.Equal(CheckFailureKind.Timeout, noMessage.FailureKind);
        Assert.Equal("timeout", noMessage.ErrorSanitized);
        Assert.Equal(3, noMessage.ProbeCount);
        Assert.Equal(0, noMessage.ProbeSuccessCount);

        var fallback = ServerProbeQuality.Summarize(
        [
            new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.None, HttpStatus = 502 },
        ]);
        Assert.Equal(CheckFailureKind.UnexpectedStatus, fallback.FailureKind);
        Assert.Equal(502, fallback.HttpStatus);
        Assert.NotNull(fallback.ErrorSanitized);
    }

    [Fact]
    public void TargetSummaryPassesOnlyWhenEveryTargetPassesItsQuorum()
    {
        var first = new Uri("https://first.test/generate_204");
        var second = new Uri("https://second.test/generate_204");
        var passed = ServerProbeQuality.SummarizeTargets(
        [
            new ServerProbeTarget(first, [Probe(100), Probe(120)]),
            new ServerProbeTarget(second, [Probe(110), Probe(130)]),
        ]);

        Assert.True(passed.Passed);
        Assert.Equal(4, passed.ProbeCount);
        Assert.Equal(4, passed.ProbeSuccessCount);
        Assert.Equal(115, passed.MedianLatencyMs);
        Assert.Equal(20, passed.JitterMs);
        Assert.Equal(204, passed.HttpStatus);
        Assert.Null(passed.ErrorSanitized);

        var failed = ServerProbeQuality.SummarizeTargets(
        [
            new ServerProbeTarget(first, [Probe(100), Probe(120)]),
            new ServerProbeTarget(second, [Failure(), Failure()]),
        ]);

        Assert.False(failed.Passed);
        Assert.Equal(4, failed.ProbeCount);
        Assert.Equal(2, failed.ProbeSuccessCount);
        Assert.Equal(CheckFailureKind.Timeout, failed.FailureKind);
        Assert.Contains("second.test", failed.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timeout", failed.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TargetSummaryFailsWhenAnyConfiguredTargetHasNoProbes()
    {
        var first = new Uri("https://first.test/generate_204");
        var missing = new Uri("https://missing.test/generate_204");

        var summary = ServerProbeQuality.SummarizeTargets(
        [
            new ServerProbeTarget(first, [Probe(100)]),
            new ServerProbeTarget(missing, []),
        ]);

        Assert.False(summary.Passed);
        Assert.Equal(1, summary.ProbeCount);
        Assert.Equal(1, summary.ProbeSuccessCount);
        Assert.Equal(CheckFailureKind.Timeout, summary.FailureKind);
        Assert.Contains("missing.test", summary.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
    }

    private static ProxyHttpCheckResult Probe(int latencyMs) => new()
    {
        IsHttp204 = true,
        LatencyMs = latencyMs,
        HttpStatus = 204,
        FailureKind = CheckFailureKind.None,
    };

    private static ProxyHttpCheckResult Failure() => new()
    {
        IsHttp204 = false,
        FailureKind = CheckFailureKind.Timeout,
        ErrorSanitized = "timeout",
    };
}
