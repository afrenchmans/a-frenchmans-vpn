using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;

namespace VpnClient.Tests.Persistence;

public sealed class SqliteServerCheckRepositoryTests
{
    [Fact]
    public async Task ChecksAndHistoryPersistLatestValuesServerFieldsAndCascade()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "checks.db");
            var serverRepository = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checkRepository = new SqliteServerCheckRepository(databasePath);
            try
            {
                await serverRepository.InitializeAsync();
                await checkRepository.InitializeAsync();
                await serverRepository.UpsertServersAsync([CreateServer("a"), CreateServer("b")]);

                var first = Success("a", DateTimeOffset.UtcNow.AddMinutes(-2), 120) with { DownloadKbps = 1000 };
                var second = Success("a", DateTimeOffset.UtcNow.AddMinutes(-1), 80) with { DownloadKbps = 2000 };
                var failure = new CheckResult
                {
                    ServerId = "a",
                    CheckedAt = DateTimeOffset.UtcNow,
                    FailureKind = CheckFailureKind.Timeout,
                    ErrorSanitized = "Timed out vless://secret-not-printed@example.com",
                };
                var otherServer = Success("b", DateTimeOffset.UtcNow, 999);

                await checkRepository.AddResultsAsync([first, second, failure, otherServer]);

                var history = await checkRepository.GetRecentResultsAsync("a", limit: 50);
                Assert.Equal(3, history.Count);
                Assert.Equal(failure.CheckedAt.ToUniversalTime(), history[0].CheckedAt.ToUniversalTime());
                Assert.Equal(2, history.Count(static result => result.Success));
                Assert.DoesNotContain(history, static result => (result.ErrorSanitized ?? string.Empty).Contains("secret-not-printed", StringComparison.OrdinalIgnoreCase));

                var latest = await checkRepository.GetLatestResultsAsync();
                var latestA = latest.Single(static result => result.ServerId == "a");
                Assert.False(latestA.Success);
                Assert.Equal(CheckFailureKind.Timeout, latestA.FailureKind);

                var servers = await serverRepository.ListServersAsync();
                var serverA = servers.Single(static server => server.Id == "a");
                Assert.NotNull(serverA.LastCheckedAt);
                Assert.NotNull(serverA.LastSuccessAt);
                Assert.NotNull(serverA.LastFailureAt);
                Assert.True(serverA.LastFailureAt.Value >= serverA.LastSuccessAt.Value);
                Assert.NotNull(serverA.LastError);

                Assert.True(await serverRepository.RemoveServerAsync("a"));
                history = await checkRepository.GetRecentResultsAsync("a", limit: 50);
                Assert.Empty(history);
                latest = await checkRepository.GetLatestResultsAsync();
                Assert.DoesNotContain(latest, static result => result.ServerId == "a");
            }
            finally
            {
                checkRepository.Dispose();
                serverRepository.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task HistoryCanBePrunedAndResultsForRemovedServersAreDiscarded()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "checks.db");
            var serverRepository = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checkRepository = new SqliteServerCheckRepository(databasePath);
            try
            {
                await serverRepository.InitializeAsync();
                await checkRepository.InitializeAsync();
                await serverRepository.UpsertServersAsync([CreateServer("a")]);

                await checkRepository.AddResultsAsync(
                [
                    Success("a", DateTimeOffset.UtcNow.AddDays(-10), 100),
                    Success("a", DateTimeOffset.UtcNow, 100),
                    Success("missing", DateTimeOffset.UtcNow, 100),
                ]);

                var recent = await checkRepository.GetRecentResultsAsync("a", 50);
                Assert.Equal(2, recent.Count);
                var removed = await checkRepository.PruneHistoryAsync(DateTimeOffset.UtcNow.AddDays(-1));
                Assert.Equal(1, removed);
                Assert.Single(await checkRepository.GetRecentResultsAsync("a", 50));
            }
            finally
            {
                checkRepository.Dispose();
                serverRepository.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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

    private static CheckResult Success(string id, DateTimeOffset checkedAt, int latency) => new()
    {
        ServerId = id,
        CheckedAt = checkedAt,
        TcpConnected = true,
        ProxyHttp204Connected = true,
        Success = true,
        TcpLatencyMs = latency,
        ProxyLatencyMs = latency,
        LatencyMs = latency,
        HttpStatus = 204,
    };

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class PassthroughSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string protectedText) => protectedText;
    }
}
