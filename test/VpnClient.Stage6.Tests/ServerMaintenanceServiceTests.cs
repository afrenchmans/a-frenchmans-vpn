using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;
using VpnClient.Service;

namespace VpnClient.Stage6.Tests;

public sealed class ServerMaintenanceServiceTests
{
    [Fact]
    public async Task PrunesOldChecksAndRemovesStaleSourceServersWhileKeepingFavoritesAndManual()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "maintenance.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });

                var now = DateTimeOffset.UtcNow;
                var stalePublic = CreateServer("stale-public", "public", now.AddDays(-30));
                var staleFavorite = CreateServer("stale-favorite", "public", now.AddDays(-30));
                var staleManual = CreateServer("stale-manual", "manual", now.AddDays(-30));
                var freshPublic = CreateServer("fresh-public", "public", now);
                await servers.UpsertServersAsync([stalePublic, staleFavorite, staleManual, freshPublic]);
                await servers.SetFavoriteAsync(staleFavorite.Id, true);

                await checks.AddResultAsync(Success(freshPublic.Id, now.AddDays(-40), 100));
                await checks.AddResultAsync(Success(freshPublic.Id, now.AddDays(-1), 120));

                var service = new ServerMaintenanceService(
                    servers,
                    checks,
                    new ServerMaintenanceOptions
                    {
                        CheckHistoryRetention = TimeSpan.FromDays(30),
                        ServerRetention = TimeSpan.FromDays(14),
                        KeepFavorites = true,
                        KeepManual = true,
                    },
                    NullLogger<ServerMaintenanceService>.Instance);

                var result = await service.RunOnceAsync();

                Assert.Equal(1, result.PrunedChecks);
                Assert.Equal(1, result.RemovedServers);
                Assert.Null(await servers.GetServerAsync(stalePublic.Id));
                Assert.NotNull(await servers.GetServerAsync(staleFavorite.Id));
                Assert.NotNull(await servers.GetServerAsync(staleManual.Id));
                Assert.NotNull(await servers.GetServerAsync(freshPublic.Id));

                var remainingHistory = await checks.GetRecentResultsAsync(freshPublic.Id, 10);
                Assert.Single(remainingHistory);
                Assert.Equal(now.AddDays(-1).Date, remainingHistory[0].CheckedAt.Date);
            }
            finally
            {
                checks.Dispose();
                servers.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void OptionsValidateRejectsNonPositiveRetentionAndInterval()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerMaintenanceOptions { StartupDelay = TimeSpan.FromSeconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerMaintenanceOptions { Interval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerMaintenanceOptions { CheckHistoryRetention = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerMaintenanceOptions { ServerRetention = TimeSpan.Zero }.Validate());
        new ServerMaintenanceOptions().Validate();
    }

    private static ServerConfig CreateServer(string id, string sourceId, DateTimeOffset lastSeenAt) => new()
    {
        Id = id,
        Protocol = ServerProtocol.VLess,
        Host = id + ".example.com",
        Port = 443,
        DisplayName = id,
        SourceId = sourceId,
        Source = sourceId,
        LastSeenAt = lastSeenAt,
        Parameters = [],
    };

    private static CheckResult Success(string serverId, DateTimeOffset checkedAt, int latencyMs) => new()
    {
        ServerId = serverId,
        CheckedAt = checkedAt,
        TcpConnected = true,
        ProxyHttp204Connected = true,
        Success = true,
        TcpLatencyMs = latencyMs,
        ProxyLatencyMs = latencyMs,
        LatencyMs = latencyMs,
        HttpStatus = 204,
    };

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class PassthroughSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string protectedText) => protectedText;
    }
}
