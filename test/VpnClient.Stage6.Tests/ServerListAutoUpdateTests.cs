using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class ServerListAutoUpdateTests
{
    [Fact]
    public void ApplyBackgroundChecksSinksFailedServerAndRaisesWorkingServerWithoutScrolling()
    {
        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var alpha = CreateServer("alpha", t0, success: true, latencyMs: 80);
        var beta = CreateServer("beta", t0, success: true, latencyMs: 20);
        var gamma = CreateServer("gamma", checkedAt: null, success: null, latencyMs: null);
        servers.Servers.Add(alpha);
        servers.Servers.Add(gamma);
        servers.Servers.Add(beta);

        // Any filter change populates FilteredServers from Servers using the default order.
        servers.SortField = ServerSortField.Name;
        servers.SortField = ServerSortField.Default;
        Assert.Equal(["beta", "alpha", "gamma"], servers.FilteredServers.Select(static item => item.Id));

        servers.SelectedServer = alpha;
        var scrollCount = 0;
        var reorderEvents = new List<string>();
        servers.ScrollToServerRequested += (_, _) => scrollCount++;
        servers.BackgroundReorderStarting += (_, _) => reorderEvents.Add("starting");
        servers.BackgroundReorderCompleted += (_, _) => reorderEvents.Add("completed");

        servers.ApplyBackgroundChecks(
        [
            new CheckResult
            {
                ServerId = "alpha",
                CheckedAt = t0.AddMinutes(5),
                Success = false,
                FailureKind = CheckFailureKind.Timeout,
                ErrorSanitized = "HTTP verification timed out.",
            },
            new CheckResult
            {
                ServerId = "gamma",
                CheckedAt = t0.AddMinutes(5),
                Success = true,
                ProxyHttp204Connected = true,
                HttpStatus = 204,
                ProbeCount = 2,
                ProbeSuccessCount = 2,
                LatencyMs = 30,
                TcpConnected = true,
                TcpLatencyMs = 10,
            },
        ]);

        Assert.Equal(["beta", "gamma", "alpha"], servers.FilteredServers.Select(static item => item.Id));
        Assert.True(alpha.IsFailed);
        Assert.True(gamma.IsWorking);
        Assert.Equal(30, gamma.LatencyMs);
        Assert.Same(alpha, servers.SelectedServer);
        Assert.Equal(0, scrollCount);
        Assert.Equal(["starting", "completed"], reorderEvents);
        Assert.False(servers.IsBusy);
        Assert.True(servers.WasLocallyUpdatedRecently(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void RemoveServersDropsRowsKeepsSurvivingSelectionAndFallsBackToNextRow()
    {
        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var alpha = CreateServer("alpha", t0, success: true, latencyMs: 80);
        var beta = CreateServer("beta", t0, success: true, latencyMs: 20);
        var gamma = CreateServer("gamma", checkedAt: null, success: null, latencyMs: null);
        servers.Servers.Add(alpha);
        servers.Servers.Add(gamma);
        servers.Servers.Add(beta);
        servers.SortField = ServerSortField.Name;
        servers.SortField = ServerSortField.Default;
        Assert.Equal(["beta", "alpha", "gamma"], servers.FilteredServers.Select(static item => item.Id));

        servers.SelectedServer = beta;
        var refreshed = 0;
        servers.ServersRefreshed += (_, _) => refreshed++;

        servers.RemoveServers(["alpha", "missing"]);

        Assert.Equal(["gamma", "beta"], servers.Servers.Select(static item => item.Id));
        Assert.Equal(["beta", "gamma"], servers.FilteredServers.Select(static item => item.Id));
        Assert.Same(beta, servers.SelectedServer);
        Assert.Equal(1, refreshed);
        Assert.True(servers.WasLocallyUpdatedRecently(TimeSpan.FromSeconds(5)));

        servers.RemoveServers([beta.Id]);

        Assert.Equal(["gamma"], servers.Servers.Select(static item => item.Id));
        Assert.Equal(["gamma"], servers.FilteredServers.Select(static item => item.Id));
        Assert.Same(gamma, servers.SelectedServer);
        Assert.Equal(2, refreshed);
    }

    private static ServerItemViewModel CreateServer(
        string id,
        DateTimeOffset? checkedAt,
        bool? success,
        int? latencyMs) =>
        ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = id,
            Protocol = nameof(ServerProtocol.VLess),
            Host = id + ".example.com",
            Port = 443,
            DisplayName = id,
            Country = "DE",
            Source = "public",
            IsEnabled = true,
            LastCheckedAt = checkedAt,
            LastSuccessAt = checkedAt is not null && success == true ? checkedAt : null,
            LastError = checkedAt is not null && success == false ? "timeout" : null,
            LatencyMs = latencyMs,
        });
}
