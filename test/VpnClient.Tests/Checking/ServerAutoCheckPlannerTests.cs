using VpnClient.Core.Checking;
using VpnClient.Core.Models;

namespace VpnClient.Tests.Checking;

public sealed class ServerAutoCheckPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SelectsNeverCheckedThenDueSuccessesThenDueFailures()
    {
        var servers = new[]
        {
            CreateServer("recent-success", Now.AddMinutes(-10), Now.AddMinutes(-10)),
            CreateServer("recent-failure", Now.AddMinutes(-10), Now.AddMinutes(-30)),
            CreateServer("stale-success", Now.AddMinutes(-40), Now.AddMinutes(-40)),
            CreateServer("stale-failure", Now.AddMinutes(-121), Now.AddMinutes(-180)),
            CreateServer("never-b", displayName: "b"),
            CreateServer("never-a", displayName: "a"),
            CreateServer("disabled-never", isEnabled: false),
        };

        var selected = ServerAutoCheckPlanner.SelectDueServers(servers, Now, new ServerAutoCheckOptions());

        Assert.Equal(
            ["never-a", "never-b", "stale-success", "stale-failure"],
            selected.Select(static server => server.Id));
    }

    [Fact]
    public void DueWorkingServersAreRecheckedBeforeOlderFailedServers()
    {
        var servers = new[]
        {
            CreateServer("failure-two-days", Now.AddDays(-2), null),
            CreateServer("failure-three-days", Now.AddDays(-3), null),
            CreateServer("success-45m", Now.AddHours(-1).AddMinutes(15), Now.AddHours(-1).AddMinutes(15)),
            CreateServer("success-31m", Now.AddMinutes(-31), Now.AddMinutes(-31)),
        };

        var selected = ServerAutoCheckPlanner.SelectDueServers(
            servers,
            Now,
            new ServerAutoCheckOptions { MaxChecksPerCycle = 2 });

        Assert.Equal(["success-45m", "success-31m"], selected.Select(static server => server.Id));
    }

    [Fact]
    public void FailedServersFillTheRemainingCycleBudgetWhenWorkingServersAreFresh()
    {
        var servers = new[]
        {
            CreateServer("failure-newer", Now.AddHours(-3), Now.AddHours(-5)),
            CreateServer("failure-older", Now.AddHours(-4), Now.AddHours(-5)),
            CreateServer("success-fresh", Now.AddMinutes(-5), Now.AddMinutes(-5)),
            CreateServer("success-due", Now.AddMinutes(-40), Now.AddMinutes(-40)),
        };

        var selected = ServerAutoCheckPlanner.SelectDueServers(
            servers,
            Now,
            new ServerAutoCheckOptions { MaxChecksPerCycle = 2 });

        Assert.Equal(["success-due", "failure-older"], selected.Select(static server => server.Id));
    }

    [Fact]
    public void SuccessAndFailureIntervalsAreAppliedFromTheLastCheckOutcome()
    {
        var options = new ServerAutoCheckOptions
        {
            SuccessRecheckInterval = TimeSpan.FromMinutes(30),
            FailureRecheckInterval = TimeSpan.FromMinutes(120),
        };

        Assert.True(ServerAutoCheckPlanner.IsDue(CreateServer("success-boundary", Now.AddMinutes(-30), Now.AddMinutes(-30)), Now, options));
        Assert.False(ServerAutoCheckPlanner.IsDue(CreateServer("success-recent", Now.AddMinutes(-29), Now.AddMinutes(-29)), Now, options));
        Assert.True(ServerAutoCheckPlanner.IsDue(CreateServer("failure-boundary", Now.AddMinutes(-120), Now.AddMinutes(-180)), Now, options));
        Assert.False(ServerAutoCheckPlanner.IsDue(CreateServer("failure-recent", Now.AddMinutes(-119), Now.AddMinutes(-180)), Now, options));
        Assert.True(ServerAutoCheckPlanner.IsDue(CreateServer("never-checked"), Now, options));
    }

    [Fact]
    public void FailureAfterEarlierSuccessUsesFailureInterval()
    {
        var server = CreateServer("failed", Now.AddMinutes(-60), Now.AddMinutes(-240));

        Assert.False(ServerAutoCheckPlanner.IsDue(server, Now, new ServerAutoCheckOptions()));
        Assert.True(ServerAutoCheckPlanner.IsDue(server, Now.AddMinutes(61), new ServerAutoCheckOptions()));
    }

    [Fact]
    public void CycleLimitKeepsTheLeastRecentlyCheckedServers()
    {
        var servers = new[]
        {
            CreateServer("three-hours", Now.AddHours(-3), Now.AddHours(-3)),
            CreateServer("five-hours", Now.AddHours(-5), Now.AddHours(-5)),
            CreateServer("four-hours", Now.AddHours(-4), Now.AddHours(-4)),
        };

        var selected = ServerAutoCheckPlanner.SelectDueServers(
            servers,
            Now,
            new ServerAutoCheckOptions { MaxChecksPerCycle = 2 });

        Assert.Equal(["five-hours", "four-hours"], selected.Select(static server => server.Id));
    }

    [Fact]
    public void InvalidOptionsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { StartupDelay = TimeSpan.FromSeconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { PollInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { SuccessRecheckInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { FailureRecheckInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { BatchSize = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { BatchDelay = TimeSpan.FromSeconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerAutoCheckOptions { MaxChecksPerCycle = 0 }.Validate());
    }

    private static ServerConfig CreateServer(
        string id,
        DateTimeOffset? lastCheckedAt = null,
        DateTimeOffset? lastSuccessAt = null,
        string? displayName = null,
        bool isEnabled = true) => new()
        {
            Id = id,
            Protocol = ServerProtocol.VLess,
            Host = id + ".example.com",
            Port = 443,
            DisplayName = displayName ?? id,
            LastCheckedAt = lastCheckedAt,
            LastSuccessAt = lastSuccessAt,
            IsEnabled = isEnabled,
            Parameters = [],
        };
}
