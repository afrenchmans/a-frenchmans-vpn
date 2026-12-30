using System.Globalization;
using Microsoft.Data.Sqlite;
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

                var firstSpeedAt = DateTimeOffset.UtcNow.AddHours(-5);
                var first = Success("a", DateTimeOffset.UtcNow.AddMinutes(-2), 120) with
                {
                    DownloadKbps = 1000,
                    UploadKbps = 400,
                    SpeedMeasuredAt = firstSpeedAt,
                    JitterMs = 12.5,
                    ProbeCount = 3,
                    ProbeSuccessCount = 3,
                };
                var secondSpeedAt = DateTimeOffset.UtcNow.AddHours(-1);
                var second = Success("a", DateTimeOffset.UtcNow.AddMinutes(-1), 80) with
                {
                    DownloadKbps = 2000,
                    UploadKbps = 700,
                    SpeedMeasuredAt = secondSpeedAt,
                    JitterMs = 18.25,
                    ProbeCount = 3,
                    ProbeSuccessCount = 2,
                };
                var failure = new CheckResult
                {
                    ServerId = "a",
                    CheckedAt = DateTimeOffset.UtcNow,
                    FailureKind = CheckFailureKind.Timeout,
                    ErrorSanitized = "Timed out vless://secret-not-printed@example.com",
                };
                var otherServer = Success("b", DateTimeOffset.UtcNow, 999) with
                {
                    DownloadKbps = 3000,
                    UploadKbps = 900,
                    JitterMs = 22.5,
                    ProbeCount = 3,
                    ProbeSuccessCount = 3,
                };

                await checkRepository.AddResultsAsync([first, second, failure, otherServer]);

                var history = await checkRepository.GetRecentResultsAsync("a", limit: 50);
                Assert.Equal(3, history.Count);
                Assert.Equal(failure.CheckedAt.ToUniversalTime(), history[0].CheckedAt.ToUniversalTime());
                Assert.Equal(2, history.Count(static result => result.Success));
                Assert.Equal(2000, history[1].DownloadKbps);
                Assert.Equal(700, history[1].UploadKbps);
                Assert.Equal(secondSpeedAt.ToUniversalTime(), history[1].SpeedMeasuredAt!.Value.ToUniversalTime());
                Assert.Equal(18.25, history[1].JitterMs);
                Assert.Equal(3, history[1].ProbeCount);
                Assert.Equal(2, history[1].ProbeSuccessCount);
                Assert.DoesNotContain(history, static result => (result.ErrorSanitized ?? string.Empty).Contains("secret-not-printed", StringComparison.OrdinalIgnoreCase));

                var latest = await checkRepository.GetLatestResultsAsync();
                var latestA = latest.Single(static result => result.ServerId == "a");
                Assert.False(latestA.Success);
                Assert.Equal(CheckFailureKind.Timeout, latestA.FailureKind);
                var latestB = latest.Single(static result => result.ServerId == "b");
                Assert.Equal(3000, latestB.DownloadKbps);
                Assert.Equal(900, latestB.UploadKbps);
                Assert.Equal(22.5, latestB.JitterMs);
                Assert.Equal(3, latestB.ProbeCount);
                Assert.Equal(3, latestB.ProbeSuccessCount);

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

    [Fact]
    public async Task RecentResultsForServersAreReturnedInOneBatchedReadWithPerServerLimit()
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
                await serverRepository.UpsertServersAsync([CreateServer("a"), CreateServer("b"), CreateServer("c")]);

                var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                await checkRepository.AddResultsAsync(
                [
                    Success("a", baseTime, 300),
                    Success("a", baseTime.AddMinutes(1), 200),
                    Success("a", baseTime.AddMinutes(2), 100),
                    Success("b", baseTime.AddMinutes(5), 150),
                    Success("c", baseTime.AddMinutes(6), 250),
                ]);

                var recent = await checkRepository.GetRecentResultsForServersAsync(["a", "b"], limit: 2);
                Assert.Equal(2, recent.Count);
                Assert.Equal([100, 200], recent["a"].Select(static result => result.LatencyMs).ToArray());
                Assert.Equal([150], recent["b"].Select(static result => result.LatencyMs).ToArray());
                Assert.DoesNotContain("c", recent.Keys, StringComparer.OrdinalIgnoreCase);

                var limited = await checkRepository.GetRecentResultsForServersAsync(["A", "b", "missing"], limit: 1);
                Assert.Equal(2, limited.Count);
                Assert.Equal(100, Assert.Single(limited["a"]).LatencyMs);
                Assert.Equal(150, Assert.Single(limited["b"]).LatencyMs);
                Assert.Empty(await checkRepository.GetRecentResultsForServersAsync([], limit: 10));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                    () => checkRepository.GetRecentResultsForServersAsync(["a"], limit: 0));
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
    public async Task FailedChecksNeverExposePingMetricsButKeepDiagnosticLatencies()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "failed-metrics.db");
            var serverRepository = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checkRepository = new SqliteServerCheckRepository(databasePath);
            try
            {
                await serverRepository.InitializeAsync();
                await checkRepository.InitializeAsync();
                await serverRepository.UpsertServersAsync([CreateServer("a")]);

                var failed = new CheckResult
                {
                    ServerId = "a",
                    CheckedAt = DateTimeOffset.UtcNow,
                    TcpConnected = true,
                    ProxyHttp204Connected = false,
                    Success = false,
                    TcpLatencyMs = 25,
                    ProxyLatencyMs = 120,
                    LatencyMs = 120,
                    ConnectMs = 15,
                    FirstByteMs = 110,
                    DownloadKbps = 1000,
                    UploadKbps = 500,
                    JitterMs = 12,
                    FailureKind = CheckFailureKind.Timeout,
                    ErrorSanitized = "probe timed out",
                };
                await checkRepository.AddResultAsync(failed);

                var latest = Assert.Single(await checkRepository.GetLatestResultsAsync());
                Assert.False(latest.Success);
                Assert.Null(latest.LatencyMs);
                Assert.Null(latest.ConnectMs);
                Assert.Null(latest.FirstByteMs);
                Assert.Null(latest.DownloadKbps);
                Assert.Null(latest.UploadKbps);
                Assert.Null(latest.JitterMs);
                Assert.Equal(25, latest.TcpLatencyMs);
                Assert.Equal(120, latest.ProxyLatencyMs);

                var history = Assert.Single(await checkRepository.GetRecentResultsAsync("a", 10));
                Assert.Null(history.LatencyMs);
                Assert.Null(history.JitterMs);
                Assert.Equal(25, history.TcpLatencyMs);
                Assert.Equal(120, history.ProxyLatencyMs);

                await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Pooling = false,
                }.ToString()))
                {
                    await connection.OpenAsync();
                    await using (var raw = connection.CreateCommand())
                    {
                        raw.CommandText = "SELECT latency_ms FROM checks WHERE server_id='a';";
                        Assert.Equal(DBNull.Value, await raw.ExecuteScalarAsync());
                    }

                    // Simulate a legacy row written by an older checker that stored the TCP ping on failure.
                    await using var legacy = connection.CreateCommand();
                    legacy.CommandText =
                        """
                        UPDATE checks SET latency_ms=77, jitter_ms=9 WHERE server_id='a';
                        UPDATE check_history SET latency_ms=77, jitter_ms=9 WHERE server_id='a';
                        """;
                    await legacy.ExecuteNonQueryAsync();
                }

                var legacyLatest = Assert.Single(await checkRepository.GetLatestResultsAsync());
                Assert.Null(legacyLatest.LatencyMs);
                Assert.Null(legacyLatest.JitterMs);
                Assert.Equal(25, legacyLatest.TcpLatencyMs);
                Assert.Equal(120, legacyLatest.ProxyLatencyMs);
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
    public async Task SuccessfulReachabilityCheckKeepsLatestSpeedSampleUntilFailure()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "speed-preserve.db");
            var serverRepository = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checkRepository = new SqliteServerCheckRepository(databasePath);
            try
            {
                await serverRepository.InitializeAsync();
                await checkRepository.InitializeAsync();
                await serverRepository.UpsertServersAsync([CreateServer("a")]);

                var measuredAt = DateTimeOffset.UtcNow.AddHours(-2);
                var measured = Success("a", DateTimeOffset.UtcNow.AddMinutes(-3), 100) with
                {
                    DownloadKbps = 12_500,
                    UploadKbps = 4_200,
                    SpeedMeasuredAt = measuredAt,
                };
                var reachabilityOnly = Success("a", DateTimeOffset.UtcNow.AddMinutes(-1), 95);
                await checkRepository.AddResultsAsync([measured, reachabilityOnly]);

                var latest = Assert.Single(await checkRepository.GetLatestResultsAsync());
                Assert.Equal(95, latest.LatencyMs);
                Assert.Equal(12_500, latest.DownloadKbps);
                Assert.Equal(4_200, latest.UploadKbps);
                Assert.Equal(measuredAt.ToUniversalTime(), latest.SpeedMeasuredAt!.Value.ToUniversalTime());

                var history = await checkRepository.GetRecentResultsAsync("a", 10);
                Assert.Equal(2, history.Count);
                Assert.Null(history[0].DownloadKbps);
                Assert.Equal(12_500, history[1].DownloadKbps);

                await checkRepository.AddResultAsync(new CheckResult
                {
                    ServerId = "a",
                    CheckedAt = DateTimeOffset.UtcNow,
                    Success = false,
                    FailureKind = CheckFailureKind.Timeout,
                    ErrorSanitized = "timed out",
                });
                var failedLatest = Assert.Single(await checkRepository.GetLatestResultsAsync());
                Assert.Null(failedLatest.DownloadKbps);
                Assert.Null(failedLatest.UploadKbps);
                Assert.Null(failedLatest.SpeedMeasuredAt);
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
    public async Task LegacySchemaWithoutProbeOrSpeedColumnsMigratesToVersion4AndReadsOldRows()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "legacy-checks.db");
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    """
                    CREATE TABLE checks (
                        server_id TEXT PRIMARY KEY,
                        checked_at TEXT NOT NULL,
                        tcp_connected INTEGER NOT NULL DEFAULT 0,
                        proxy_http204_connected INTEGER NOT NULL DEFAULT 0,
                        success INTEGER NOT NULL DEFAULT 0,
                        tcp_latency_ms INTEGER NULL,
                        proxy_latency_ms INTEGER NULL,
                        latency_ms INTEGER NULL,
                        connect_ms INTEGER NULL,
                        first_byte_ms INTEGER NULL,
                        download_kbps REAL NULL,
                        upload_kbps REAL NULL,
                        jitter_ms REAL NULL,
                        http_status INTEGER NULL,
                        failure_kind TEXT NOT NULL DEFAULT 'None',
                        error_sanitized TEXT NULL
                    );
                    CREATE TABLE check_history (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        server_id TEXT NOT NULL,
                        checked_at TEXT NOT NULL,
                        tcp_connected INTEGER NOT NULL DEFAULT 0,
                        proxy_http204_connected INTEGER NOT NULL DEFAULT 0,
                        success INTEGER NOT NULL DEFAULT 0,
                        tcp_latency_ms INTEGER NULL,
                        proxy_latency_ms INTEGER NULL,
                        latency_ms INTEGER NULL,
                        connect_ms INTEGER NULL,
                        first_byte_ms INTEGER NULL,
                        download_kbps REAL NULL,
                        upload_kbps REAL NULL,
                        jitter_ms REAL NULL,
                        http_status INTEGER NULL,
                        failure_kind TEXT NOT NULL DEFAULT 'None',
                        error_sanitized TEXT NULL
                    );
                    INSERT INTO checks (server_id, checked_at, success, latency_ms, jitter_ms, download_kbps)
                    VALUES ('legacy', '2025-01-01T00:00:00.0000000Z', 1, 80, 12.5, 1500.0);
                    INSERT INTO check_history (server_id, checked_at, success, latency_ms, jitter_ms, download_kbps)
                    VALUES ('legacy', '2025-01-01T00:00:00.0000000Z', 1, 80, 12.5, 1500.0);
                    PRAGMA user_version=2;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            using var repository = new SqliteServerCheckRepository(databasePath);
            await repository.InitializeAsync();

            var latestLegacy = Assert.Single(await repository.GetLatestResultsAsync());
            Assert.Equal("legacy", latestLegacy.ServerId);
            Assert.Equal(80, latestLegacy.LatencyMs);
            Assert.Equal(12.5, latestLegacy.JitterMs);
            Assert.Equal(1500, latestLegacy.DownloadKbps);
            Assert.Null(latestLegacy.SpeedMeasuredAt);
            Assert.Null(latestLegacy.ProbeCount);
            Assert.Null(latestLegacy.ProbeSuccessCount);

            var historyLegacy = Assert.Single(await repository.GetRecentResultsAsync("legacy", 10));
            Assert.Null(historyLegacy.SpeedMeasuredAt);
            Assert.Null(historyLegacy.ProbeCount);
            Assert.Null(historyLegacy.ProbeSuccessCount);

            await using var verify = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
            await verify.OpenAsync();
            await using var versionCommand = verify.CreateCommand();
            versionCommand.CommandText = "PRAGMA user_version;";
            Assert.Equal(4L, Convert.ToInt64(await versionCommand.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
            Assert.True(await HasColumnAsync(verify, "checks", "probe_count"));
            Assert.True(await HasColumnAsync(verify, "checks", "probe_success_count"));
            Assert.True(await HasColumnAsync(verify, "checks", "speed_measured_at"));
            Assert.True(await HasColumnAsync(verify, "check_history", "probe_count"));
            Assert.True(await HasColumnAsync(verify, "check_history", "probe_success_count"));
            Assert.True(await HasColumnAsync(verify, "check_history", "speed_measured_at"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<bool> HasColumnAsync(SqliteConnection connection, string table, string column)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(" + table + ");";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
