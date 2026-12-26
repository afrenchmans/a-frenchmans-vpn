using VpnClient.Core.Checking;
using VpnClient.Core.Models;

namespace VpnClient.Tests.Checking;

public sealed class ConnectionFallbackPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SelectsOnlyRealVerifiedCandidatesAndPrefersSameCountryAndProtocol()
    {
        var failed = Server("failed", ServerProtocol.VLess, "US");
        var sameCountrySameProtocol = Server("us-vless", ServerProtocol.VLess, "US");
        var sameCountryOtherProtocol = Server("us-ss", ServerProtocol.Shadowsocks, "US");
        var otherCountrySameProtocol = Server("de-vless", ServerProtocol.VLess, "DE");
        var disabled = Server("disabled", ServerProtocol.VLess, "US", enabled: false);
        var failedCheck = Server("failed-check", ServerProtocol.VLess, "US");
        var notHttp204 = Server("not-204", ServerProtocol.VLess, "US");
        var fakeSuccess = Server("fake-success", ServerProtocol.VLess, "US");
        var missingCheck = Server("missing-check", ServerProtocol.VLess, "US");

        var checks = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["failed"] = Success("failed", Now.AddMinutes(-1), 50),
            ["us-vless"] = Success("us-vless", Now.AddMinutes(-10), 900),
            ["us-ss"] = Success("us-ss", Now.AddMinutes(-10), 100),
            ["de-vless"] = Success("de-vless", Now.AddMinutes(-10), 50),
            ["disabled"] = Success("disabled", Now.AddMinutes(-1), 10),
            ["failed-check"] = Failed("failed-check", Now.AddMinutes(-1)),
            ["not-204"] = new CheckResult
            {
                ServerId = "not-204",
                CheckedAt = Now.AddMinutes(-1),
                Success = true,
                ProxyHttp204Connected = true,
                HttpStatus = 200,
                LatencyMs = 10,
            },
            ["fake-success"] = new CheckResult
            {
                ServerId = "fake-success",
                CheckedAt = Now.AddMinutes(-1),
                Success = true,
                ProxyHttp204Connected = false,
                HttpStatus = 204,
                LatencyMs = 10,
            },
        };

        var result = ConnectionFallbackPlanner.SelectCandidates(
            failed,
            [failed, sameCountrySameProtocol, sameCountryOtherProtocol, otherCountrySameProtocol, disabled, failedCheck, notHttp204, fakeSuccess, missingCheck],
            checks,
            Now,
            maxCandidates: 10);

        Assert.Equal(["us-vless", "us-ss", "de-vless"], result.Select(static server => server.Id));
    }

    [Fact]
    public void FreshCandidatesBeatStaleOnesButStaleOnesRemainUsable()
    {
        var failed = Server("failed", ServerProtocol.VLess, "US");
        var stale = Server("stale", ServerProtocol.VLess, "DE");
        var fresh = Server("fresh", ServerProtocol.VLess, "DE");
        var checks = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["stale"] = Success("stale", Now.AddHours(-5), 20),
            ["fresh"] = Success("fresh", Now.AddHours(-1), 500),
        };

        var result = ConnectionFallbackPlanner.SelectCandidates(failed, [stale, fresh], checks, Now);

        Assert.Equal(["fresh", "stale"], result.Select(static server => server.Id));
    }

    [Fact]
    public void StaleCandidatesPreferRecentlyCheckedOverOlderLowLatency()
    {
        var failed = Server("failed", ServerProtocol.Shadowsocks, "US");
        var oldFast = Server("old-fast", ServerProtocol.Shadowsocks, "DE");
        var newSlow = Server("new-slow", ServerProtocol.Shadowsocks, "DE");
        var checks = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["old-fast"] = Success("old-fast", Now.AddHours(-8), 50),
            ["new-slow"] = Success("new-slow", Now.AddHours(-1), 1500),
        };

        var result = ConnectionFallbackPlanner.SelectCandidates(failed, [oldFast, newSlow], checks, Now);

        Assert.Equal(["new-slow", "old-fast"], result.Select(static server => server.Id));
    }

    [Fact]
    public void FreshOtherCountryBeatsStaleSameCountry()
    {
        var failed = Server("failed", ServerProtocol.VLess, "US");
        var staleSameCountry = Server("stale-us", ServerProtocol.VLess, "US");
        var freshOtherCountry = Server("fresh-de", ServerProtocol.VLess, "DE");
        var checks = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["stale-us"] = Success("stale-us", Now.AddHours(-6), 40),
            ["fresh-de"] = Success("fresh-de", Now.AddMinutes(-20), 300),
        };

        var result = ConnectionFallbackPlanner.SelectCandidates(failed, [staleSameCountry, freshOtherCountry], checks, Now);

        Assert.Equal(["fresh-de", "stale-us"], result.Select(static server => server.Id));
    }

    [Fact]
    public void RecentHistorySuccessIsKeptAsReserveButOldFailureAndStaleHistoryAreExcluded()
    {
        var failed = Server("failed", ServerProtocol.VLess, "US");
        var latestOk = Server("latest-ok", ServerProtocol.VLess, "US");
        var historyOnly = Server("history-only", ServerProtocol.Shadowsocks, "DE") with
        {
            LastSuccessAt = Now.AddHours(-1),
        };
        var staleHistory = Server("stale-history", ServerProtocol.VLess, "US") with
        {
            LastSuccessAt = Now.AddDays(-8),
        };
        var failedAfterSuccess = Server("failed-after", ServerProtocol.VLess, "US") with
        {
            LastSuccessAt = Now.AddHours(-30),
        };
        var checks = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["latest-ok"] = Success("latest-ok", Now.AddHours(-6), 50),
            ["failed-after"] = Failed("failed-after", Now.AddHours(-1)),
        };

        var result = ConnectionFallbackPlanner.SelectCandidates(
            failed,
            [failed, latestOk, historyOnly, staleHistory, failedAfterSuccess],
            checks,
            Now,
            maxCandidates: 10,
            historyWindow: TimeSpan.FromDays(7));

        Assert.Equal(["latest-ok", "history-only"], result.Select(static server => server.Id));
    }

    [Fact]
    public void LimitsNumberOfCandidatesAndValidatesArguments()
    {
        var failed = Server("failed", ServerProtocol.VLess, "US");
        var servers = Enumerable.Range(0, 6)
            .Select(index => Server($"s{index}", ServerProtocol.VLess, "DE"))
            .ToList();
        var checks = servers
            .Select((server, index) => (server, index))
            .ToDictionary(
                static item => item.server.Id,
                item => Success(item.server.Id, Now.AddMinutes(-item.index - 1), 100 + item.index),
                StringComparer.OrdinalIgnoreCase);

        var result = ConnectionFallbackPlanner.SelectCandidates(failed, servers, checks, Now, maxCandidates: 2);

        Assert.Equal(["s0", "s1"], result.Select(static server => server.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = ConnectionFallbackPlanner.SelectCandidates(failed, servers, checks, Now, maxCandidates: 0);
        });
    }

    private static ServerConfig Server(string id, ServerProtocol protocol, string country, bool enabled = true)
    {
        return new ServerConfig
        {
            Id = id,
            Protocol = protocol,
            Host = "192.0.2.1",
            Port = 443,
            DisplayName = id,
            Country = country,
            IsEnabled = enabled,
        };
    }

    private static CheckResult Success(string serverId, DateTimeOffset checkedAt, int latencyMs)
    {
        return new CheckResult
        {
            ServerId = serverId,
            CheckedAt = checkedAt,
            Success = true,
            ProxyHttp204Connected = true,
            HttpStatus = 204,
            LatencyMs = latencyMs,
        };
    }

    private static CheckResult Failed(string serverId, DateTimeOffset checkedAt)
    {
        return new CheckResult
        {
            ServerId = serverId,
            CheckedAt = checkedAt,
            Success = false,
            ProxyHttp204Connected = false,
            FailureKind = CheckFailureKind.Timeout,
        };
    }
}
