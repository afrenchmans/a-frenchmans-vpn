using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;

namespace VpnClient.Tests.Checking;

public sealed class ConnectBestSelectorTests
{
    [Fact]
    public async Task SelectsBestWorkingServerWithScoreAndFailoverOrderAndAppliesFilters()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });

                var fastGermany = CreateServer("fast-de", ServerProtocol.VLess, "DE", favorite: true, sourceId: "public");
                var slowGermany = CreateServer("slow-de", ServerProtocol.VLess, "DE", favorite: true, sourceId: "public");
                var fastJapan = CreateServer("fast-jp", ServerProtocol.VLess, "JP", favorite: true, sourceId: "public");
                var trojanGermany = CreateServer("trojan-de", ServerProtocol.Trojan, "DE", favorite: true, sourceId: "public");
                var notFavorite = CreateServer("not-favorite", ServerProtocol.VLess, "DE", favorite: false, sourceId: "public");
                var disabled = CreateServer("disabled", ServerProtocol.VLess, "DE", favorite: true, sourceId: "public") with { IsEnabled = false };
                await servers.UpsertServersAsync([fastGermany, slowGermany, fastJapan, trojanGermany, notFavorite, disabled]);
                await servers.SetFavoriteAsync(fastGermany.Id, true);
                await servers.SetFavoriteAsync(slowGermany.Id, true);
                await servers.SetFavoriteAsync(fastJapan.Id, true);
                await servers.SetFavoriteAsync(trojanGermany.Id, true);

                var checker = new FakeChecker
                {
                    Latencies = new Dictionary<string, int>
                    {
                        [fastGermany.Id] = 30,
                        [slowGermany.Id] = 500,
                        [fastJapan.Id] = 1,
                        [trojanGermany.Id] = 1,
                        [notFavorite.Id] = 1,
                        [disabled.Id] = 1,
                    },
                };
                var selector = new ConnectBestSelector(servers, checks, checker);

                var result = await selector.FindBestAsync(new ConnectBestFilter
                {
                    Protocol = ServerProtocol.VLess,
                    Country = "de",
                    FavoritesOnly = true,
                    SourceId = "public",
                });

                Assert.NotNull(result.BestServer);
                Assert.Equal(fastGermany.Id, result.BestServer.Id);
                Assert.Equal(2, result.Ranked.Count);
                Assert.Equal(2, result.FailoverOrder.Count);
                Assert.Equal(fastGermany.Id, result.FailoverOrder[0].Server.Id);
                Assert.Equal(slowGermany.Id, result.FailoverOrder[1].Server.Id);
                Assert.All(result.Ranked, static item => Assert.True(item.Rating.RecentSuccesses > 0));
                Assert.All(result.LatestChecks, static check => Assert.True(check.Success));
                Assert.True(result.HasWorkingServer);
                Assert.DoesNotContain(result.Ranked, item => item.Server.Id == fastJapan.Id);
                Assert.DoesNotContain(result.Ranked, item => item.Server.Id == trojanGermany.Id);
                Assert.DoesNotContain(result.Ranked, item => item.Server.Id == notFavorite.Id);
                Assert.DoesNotContain(result.Ranked, item => item.Server.Id == disabled.Id);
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
    public async Task FailedServersAreRetainedForFailoverButCannotBeBestAndCanUseCachedChecks()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                var a = CreateServer("a", ServerProtocol.VLess, "DE", false, "manual");
                var b = CreateServer("b", ServerProtocol.VLess, "DE", false, "manual");
                await servers.UpsertServersAsync([a, b]);

                await checks.AddResultAsync(new CheckResult
                {
                    ServerId = a.Id,
                    CheckedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                    Success = true,
                    TcpConnected = true,
                    ProxyHttp204Connected = true,
                    LatencyMs = 50,
                });
                await checks.AddResultAsync(new CheckResult
                {
                    ServerId = b.Id,
                    CheckedAt = DateTimeOffset.UtcNow,
                    Success = false,
                    FailureKind = CheckFailureKind.Timeout,
                });

                var cachedSelector = new ConnectBestSelector(servers, checks, new FakeChecker { FailAll = true });
                var cached = await cachedSelector.FindBestAsync(checkServers: false);
                Assert.Equal(a.Id, cached.BestServer!.Id);
                Assert.Equal(2, cached.FailoverOrder.Count);
                Assert.Equal(a.Id, cached.FailoverOrder[0].Server.Id);
                Assert.Empty(cached.LatestChecks);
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
    public async Task LatestFailedServerWithOlderSuccessesCannotBeBestAndWorkingServerLeadsFailover()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                var failedLatest = CreateServer("failed-latest", ServerProtocol.VLess, "DE", false, "manual");
                var healthy = CreateServer("healthy", ServerProtocol.VLess, "DE", false, "manual");
                await servers.UpsertServersAsync([failedLatest, healthy]);
                var now = DateTimeOffset.UtcNow;
                for (var index = 1; index <= 5; index++)
                {
                    await checks.AddResultAsync(Success(failedLatest.Id, now.AddMinutes(-index - 10), 10, 50_000, 20_000));
                    await checks.AddResultAsync(Success(healthy.Id, now.AddMinutes(-index), 250, 1_500, 500));
                }

                await checks.AddResultAsync(new CheckResult
                {
                    ServerId = failedLatest.Id,
                    CheckedAt = now,
                    Success = false,
                    FailureKind = CheckFailureKind.Timeout,
                });

                var selector = new ConnectBestSelector(servers, checks, new FakeChecker { FailAll = true });
                var result = await selector.FindBestAsync(checkServers: false);

                var failedItem = result.Ranked.Single(item => item.Server.Id == failedLatest.Id);
                var healthyItem = result.Ranked.Single(item => item.Server.Id == healthy.Id);
                Assert.False(failedItem.Rating.IsReachable);
                Assert.True(healthyItem.Rating.IsReachable);
                Assert.True(failedItem.Rating.Score > healthyItem.Rating.Score);
                Assert.Equal(failedLatest.Id, result.Ranked[0].Server.Id);
                Assert.Equal(healthy.Id, result.BestServer!.Id);
                Assert.Equal(healthy.Id, result.FailoverOrder[0].Server.Id);
                Assert.Equal(failedLatest.Id, result.FailoverOrder[1].Server.Id);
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
    public async Task AllFreshChecksFailingCannotProduceBestButCandidatesRemainForDiagnosticRanking()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync(
                [
                    CreateServer("a", ServerProtocol.VLess, "DE", false, "manual"),
                    CreateServer("b", ServerProtocol.VLess, "DE", false, "manual"),
                ]);
                var selector = new ConnectBestSelector(servers, checks, new FakeChecker { FailAll = true });

                var result = await selector.FindBestAsync(checkServers: true);

                Assert.Null(result.BestServer);
                Assert.Equal(2, result.Ranked.Count);
                Assert.Equal(2, result.FailoverOrder.Count);
                Assert.Equal(0, result.Ranked.Sum(static item => item.Rating.RecentSuccesses));
                Assert.False(result.HasWorkingServer);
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
    public async Task LiveCheckProbesOnlyBoundedRankedCandidatesAndKeepsFailoverPool()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                var now = DateTimeOffset.UtcNow;
                var recent = CreateServer("recent", ServerProtocol.VLess, "DE", false, "manual") with
                {
                    LastSuccessAt = now.AddMinutes(-1),
                    LastCheckedAt = now.AddMinutes(-1),
                };
                var older = CreateServer("older", ServerProtocol.VLess, "DE", false, "manual") with
                {
                    LastSuccessAt = now.AddMinutes(-2),
                    LastCheckedAt = now.AddMinutes(-2),
                };
                var uncheckedServer = CreateServer("unchecked", ServerProtocol.VLess, "DE", false, "manual");
                await servers.UpsertServersAsync([older, uncheckedServer, recent]);

                var checker = new FakeChecker();
                var selector = new ConnectBestSelector(
                    servers,
                    checks,
                    checker,
                    new ServerRatingOptions { MaxServersToCheck = 2 });

                var result = await selector.FindBestAsync(checkServers: true);

                Assert.Equal(2, checker.CheckedIds.Count);
                Assert.Contains(recent.Id, checker.CheckedIds);
                Assert.Contains(older.Id, checker.CheckedIds);
                Assert.DoesNotContain(uncheckedServer.Id, checker.CheckedIds);
                Assert.Equal(3, result.Ranked.Count);
                Assert.Equal(3, result.FailoverOrder.Count);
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
    public async Task LiveCheckBudgetExpiryFallsBackToCachedHistoryInsteadOfHanging()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                var cached = CreateServer("cached", ServerProtocol.VLess, "DE", false, "manual");
                await servers.UpsertServersAsync([cached]);
                await checks.AddResultAsync(Success(cached.Id, DateTimeOffset.UtcNow.AddHours(-3), 120, 5_000, 2_000));

                var checker = new FakeChecker { HangUntilCancelled = true };
                var selector = new ConnectBestSelector(
                    servers,
                    checks,
                    checker,
                    new ServerRatingOptions { LiveCheckBudget = TimeSpan.FromMilliseconds(150) });

                var started = System.Diagnostics.Stopwatch.StartNew();
                var result = await selector.FindBestAsync(checkServers: true);

                Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), "Live check budget was not enforced.");
                Assert.Empty(result.LatestChecks);
                Assert.Equal(cached.Id, result.BestServer?.Id);
                Assert.True(result.UsedStaleData);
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
    public async Task StaleCachedSuccessIsUsedOnlyAsFallbackBehindFreshServers()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                var stale = CreateServer("stale", ServerProtocol.VLess, "DE", false, "manual");
                var fresh = CreateServer("fresh", ServerProtocol.VLess, "DE", false, "manual");
                await servers.UpsertServersAsync([stale, fresh]);
                var now = DateTimeOffset.UtcNow;
                await checks.AddResultAsync(Success(stale.Id, now.AddHours(-3), 10, 100_000, 50_000));
                await checks.AddResultAsync(Success(fresh.Id, now.AddHours(-3), 300, 2_000, 1_000));

                var selector = new ConnectBestSelector(servers, checks, new FakeChecker { FailAll = true });
                var staleOnly = await selector.FindBestAsync(checkServers: false);

                Assert.NotNull(staleOnly.BestServer);
                Assert.True(staleOnly.UsedStaleData);
                Assert.Equal(stale.Id, staleOnly.BestServer!.Id);

                await checks.AddResultAsync(Success(fresh.Id, now, 300, 2_000, 1_000));
                var withFresh = await selector.FindBestAsync(checkServers: false);

                Assert.NotNull(withFresh.BestServer);
                Assert.False(withFresh.UsedStaleData);
                Assert.Equal(fresh.Id, withFresh.BestServer!.Id);
                Assert.Equal(fresh.Id, withFresh.FailoverOrder[0].Server.Id);
                Assert.Equal(stale.Id, withFresh.FailoverOrder[1].Server.Id);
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
    public async Task EmptyAndFilteredCandidatesReturnEmptyResult()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "connect.db");
            var servers = new SqliteServerRepository(databasePath, new PassthroughSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await servers.InitializeAsync();
                await checks.InitializeAsync();
                var selector = new ConnectBestSelector(servers, checks, new FakeChecker());
                Assert.False((await selector.FindBestAsync()).HasWorkingServer);
                await servers.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await servers.UpsertServersAsync([CreateServer("a", ServerProtocol.VLess, "DE", false, "manual")]);
                var result = await selector.FindBestAsync(new ConnectBestFilter { Country = "JP" });
                Assert.Empty(result.Ranked);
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

    private static ServerConfig CreateServer(string id, ServerProtocol protocol, string country, bool favorite, string sourceId) => new()
    {
        Id = id,
        Protocol = protocol,
        Host = id + ".example.com",
        Port = 443,
        DisplayName = id,
        Country = country,
        SourceId = sourceId,
        Source = sourceId,
        IsFavorite = favorite,
        Parameters = [],
    };

    private static CheckResult Success(string id, DateTimeOffset checkedAt, int latency, double downloadKbps, double uploadKbps) => new()
    {
        ServerId = id,
        CheckedAt = checkedAt,
        TcpConnected = true,
        ProxyHttp204Connected = true,
        Success = true,
        TcpLatencyMs = latency,
        ProxyLatencyMs = latency,
        LatencyMs = latency,
        DownloadKbps = downloadKbps,
        UploadKbps = uploadKbps,
        HttpStatus = 204,
    };

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeChecker : IServerChecker
    {
        public Dictionary<string, int> Latencies { get; set; } = [];

        public List<string> CheckedIds { get; } = [];

        public bool FailAll { get; set; }

        public bool HangUntilCancelled { get; set; }

        public Task<CheckResult> CheckAsync(ServerConfig server, CancellationToken cancellationToken = default)
        {
            CheckedIds.Add(server.Id);
            var latency = Latencies.TryGetValue(server.Id, out var value) ? value : 100;
            var success = !FailAll;
            return Task.FromResult(new CheckResult
            {
                ServerId = server.Id,
                CheckedAt = DateTimeOffset.UtcNow,
                TcpConnected = success,
                ProxyHttp204Connected = success,
                Success = success,
                TcpLatencyMs = success ? latency : null,
                ProxyLatencyMs = success ? latency : null,
                LatencyMs = success ? latency : null,
                HttpStatus = success ? 204 : null,
                FailureKind = success ? CheckFailureKind.None : CheckFailureKind.Timeout,
            });
        }

        public async Task<IReadOnlyList<CheckResult>> CheckManyAsync(IEnumerable<ServerConfig> servers, CancellationToken cancellationToken = default)
        {
            if (HangUntilCancelled)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var results = new List<CheckResult>();
            foreach (var server in servers)
            {
                results.Add(await CheckAsync(server, cancellationToken));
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
