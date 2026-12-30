using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;
using VpnClient.Service.Checking;

namespace VpnClient.Stage6.Tests;

public sealed class ServerAutoCheckServiceTests
{
    [Fact]
    public async Task ChecksOnlyDueServersPersistsResultsAndPublishesBatchEvents()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync(
                [
                    CreateServer("never"),
                    CreateServer("recent-success", DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(-5)),
                    CreateServer("stale-failure", DateTimeOffset.UtcNow.AddHours(-3), lastSuccessAt: null),
                ]);

                var checker = new RecordingChecker();
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    checker,
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions
                    {
                        BatchSize = 2,
                        BatchDelay = TimeSpan.Zero,
                        MaxChecksPerCycle = 10,
                    });
                var completedBatches = 0;
                IReadOnlyList<CheckResult>? batchResults = null;
                service.BatchCompleted += (_, results) =>
                {
                    completedBatches++;
                    batchResults = results;
                };

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(2, checkedCount);
                Assert.Equal(["never", "stale-failure"], checker.CheckedIds);
                Assert.Equal(1, completedBatches);
                Assert.NotNull(batchResults);
                Assert.Equal(["never", "stale-failure"], batchResults!.Select(static result => result.ServerId));
                var latest = await checks.GetLatestResultsAsync();
                Assert.Equal(2, latest.Count);
                Assert.All(latest, static result => Assert.True(result.Success));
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
    public async Task DoesNotStartBatchWhenTunnelIsAlreadyConnected()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync([CreateServer("never")]);

                var checker = new RecordingChecker();
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    checker,
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions { BatchDelay = TimeSpan.Zero });

                var checkedCount = await service.CheckDueServersAsync(() => false);

                Assert.Equal(0, checkedCount);
                Assert.Empty(checker.CheckedIds);
                Assert.Empty(await checks.GetLatestResultsAsync());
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
    public async Task AutomaticCheckIncludesManualSourceServersAndPersistsResults()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource
                {
                    Id = "manual",
                    Name = "Manual",
                    Url = "manual://local",
                    Enabled = false,
                    AutoUpdate = false,
                    IsUserAdded = true,
                });
                await servers.UpsertServersAsync([CreateServer("manual-fresh")]);

                var checker = new RecordingChecker();
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    checker,
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions { BatchDelay = TimeSpan.Zero });

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(1, checkedCount);
                Assert.Equal(["manual-fresh"], checker.CheckedIds);
                var updated = await servers.GetServerAsync("manual-fresh");
                Assert.NotNull(updated);
                Assert.NotNull(updated!.LastCheckedAt);
                Assert.NotNull(updated.LastSuccessAt);
                var latest = await checks.GetLatestResultsAsync();
                Assert.Single(latest);
                Assert.True(latest[0].Success);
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
    public async Task RemovesFailedServersWhileKeepingWorkingFavoritesAndManual()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync(
                [
                    CreateServer("working", sourceId: "public"),
                    CreateServer("failing-public", sourceId: "public"),
                    CreateServer("failing-favorite", sourceId: "public"),
                    CreateServer("failing-manual", sourceId: "manual"),
                ]);
                await servers.SetFavoriteAsync("failing-favorite", true);

                var checker = new RecordingChecker("failing-public", "failing-favorite", "failing-manual");
                var removedNotifications = new List<IReadOnlyList<string>>();
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    checker,
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions { BatchDelay = TimeSpan.Zero },
                    (ids, _) =>
                    {
                        removedNotifications.Add(ids);
                        return Task.CompletedTask;
                    });
                var batchResults = new List<CheckResult>();
                service.BatchCompleted += (_, results) => batchResults.AddRange(results);

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(4, checkedCount);
                var remaining = (await servers.ListServersAsync()).Select(static server => server.Id).ToHashSet();
                Assert.Contains("working", remaining);
                Assert.Contains("failing-favorite", remaining);
                Assert.Contains("failing-manual", remaining);
                Assert.DoesNotContain("failing-public", remaining);
                var removed = Assert.Single(removedNotifications);
                Assert.Equal(["failing-public"], removed);
                Assert.Equal(4, batchResults.Count);
                var latest = await checks.GetLatestResultsAsync();
                Assert.DoesNotContain("failing-public", latest.Select(static result => result.ServerId));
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
    public async Task FailedServerRemovalCanBeDisabled()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await servers.UpsertServersAsync([CreateServer("failing", sourceId: "public")]);

                var removalNotifications = 0;
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    new RecordingChecker("failing"),
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions { RemoveFailedServers = false, BatchDelay = TimeSpan.Zero },
                    (_, _) =>
                    {
                        removalNotifications++;
                        return Task.CompletedTask;
                    });

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(1, checkedCount);
                Assert.Equal(0, removalNotifications);
                var updated = await servers.GetServerAsync("failing");
                Assert.NotNull(updated);
                Assert.NotNull(updated!.LastFailureAt);
                var latest = await checks.GetLatestResultsAsync();
                Assert.Equal(["failing"], latest.Select(static result => result.ServerId));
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
    public async Task CanceledChecksAreNotRemoved()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await servers.UpsertServersAsync([CreateServer("canceled", sourceId: "public")]);

                var removals = new List<IReadOnlyList<string>>();
                var checker = new RecordingChecker(new Dictionary<string, CheckFailureKind>(StringComparer.OrdinalIgnoreCase)
                {
                    ["canceled"] = CheckFailureKind.Canceled,
                });
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    checker,
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions { BatchDelay = TimeSpan.Zero },
                    (ids, _) =>
                    {
                        removals.Add(ids);
                        return Task.CompletedTask;
                    });

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(1, checkedCount);
                Assert.Empty(removals);
                Assert.NotNull(await servers.GetServerAsync("canceled"));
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
    public async Task FailedFavoritesAndManualServersAreRemovedWhenKeepFlagsDisabled()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "auto-check.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync(
                [
                    CreateServer("failing-public", sourceId: "public"),
                    CreateServer("failing-favorite", sourceId: "public"),
                    CreateServer("failing-manual", sourceId: "manual"),
                ]);
                await servers.SetFavoriteAsync("failing-favorite", true);

                var removals = new List<IReadOnlyList<string>>();
                var service = new ServerAutoCheckService(
                    servers,
                    checks,
                    new RecordingChecker("failing-public", "failing-favorite", "failing-manual"),
                    new ServerCheckGate(),
                    new ServerAutoCheckOptions
                    {
                        KeepFavorites = false,
                        KeepManual = false,
                        BatchDelay = TimeSpan.Zero,
                    },
                    (ids, _) =>
                    {
                        removals.Add(ids);
                        return Task.CompletedTask;
                    });

                var checkedCount = await service.CheckDueServersAsync(() => true);

                Assert.Equal(3, checkedCount);
                Assert.Empty(await servers.ListServersAsync());
                var removed = Assert.Single(removals);
                Assert.Equal(3, removed.Count);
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
    public async Task CheckGateSerializesOverlappingBatches()
    {
        using var gate = new ServerCheckGate();
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = gate.RunAsync(async _ =>
        {
            firstStarted.SetResult(true);
            await releaseFirst.Task;
            return 1;
        });
        await firstStarted.Task;

        var second = gate.RunAsync(_ => Task.FromResult(2));
        Assert.False(second.IsCompleted);

        releaseFirst.SetResult(true);
        Assert.Equal(1, await first);
        Assert.Equal(2, await second);
    }

    private static ServerConfig CreateServer(
        string id,
        DateTimeOffset? lastCheckedAt = null,
        DateTimeOffset? lastSuccessAt = null,
        string sourceId = "manual")
    {
        return new ServerConfig
        {
            Id = id,
            Protocol = ServerProtocol.VLess,
            Host = id + ".example.com",
            Port = 443,
            DisplayName = id,
            SourceId = sourceId,
            Source = sourceId,
            LastCheckedAt = lastCheckedAt,
            LastSuccessAt = lastSuccessAt,
            Parameters = [],
        };
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class RecordingChecker : IServerChecker
    {
        private readonly IReadOnlyDictionary<string, CheckFailureKind> _failures;

        public RecordingChecker()
            : this(new Dictionary<string, CheckFailureKind>(StringComparer.OrdinalIgnoreCase))
        {
        }

        public RecordingChecker(params string[] failingIds)
            : this(failingIds.ToDictionary(
                static id => id,
                static _ => CheckFailureKind.Timeout,
                StringComparer.OrdinalIgnoreCase))
        {
        }

        public RecordingChecker(IReadOnlyDictionary<string, CheckFailureKind> failures)
        {
            _failures = failures;
        }

        public List<string> CheckedIds { get; } = [];

        public Task<CheckResult> CheckAsync(ServerConfig server, CancellationToken cancellationToken = default)
        {
            CheckedIds.Add(server.Id);
            if (_failures.TryGetValue(server.Id, out var failureKind))
            {
                return Task.FromResult(new CheckResult
                {
                    ServerId = server.Id,
                    CheckedAt = DateTimeOffset.UtcNow,
                    Success = false,
                    FailureKind = failureKind,
                    ErrorSanitized = "Server check failed.",
                });
            }

            return Task.FromResult(new CheckResult
            {
                ServerId = server.Id,
                CheckedAt = DateTimeOffset.UtcNow,
                TcpConnected = true,
                ProxyHttp204Connected = true,
                Success = true,
                TcpLatencyMs = 20,
                ProxyLatencyMs = 20,
                LatencyMs = 20,
                HttpStatus = 204,
            });
        }

        public async Task<IReadOnlyList<CheckResult>> CheckManyAsync(
            IEnumerable<ServerConfig> servers,
            CancellationToken cancellationToken = default)
        {
            var results = new List<CheckResult>();
            foreach (var server in servers)
            {
                results.Add(await CheckAsync(server, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }
    }

    private sealed class PassthroughSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string protectedText) => protectedText;
    }
}
