using System.Text;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Parsing;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;

namespace VpnClient.Tests.Persistence;

public sealed class SqliteServerRepositoryTests
{
    [Fact]
    public async Task ServersArePersistedDeduplicatedMergedFilteredAndSecretsAreProtected()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "vpn.db");
            var secretProtector = new TestSecretProtector();
            const string sourceId = "source-1";
            var server = ShareLinkParser.Parse(
                "vless://11111111-1111-4111-8111-111111111111@example.com:443?encryption=none&security=tls&sni=tls.example.com#Germany",
                "Public source",
                sourceId).Server!;
            server = server with { Country = "DE", CountryName = "Germany", RawLink = server.RawLink };

            await using var disposal = new AsyncDisposable(() => ValueTask.CompletedTask);
            var repository = new SqliteServerRepository(databasePath, secretProtector);
            try
            {
                await repository.InitializeAsync();
                await repository.UpsertSourceAsync(new ServerSource
                {
                    Id = sourceId,
                    Name = "Public source",
                    Url = "https://example.com/subscription?token=source-secret",
                    Enabled = true,
                    AutoUpdate = true,
                });

                await repository.UpsertServersAsync([server]);
                await repository.UpsertServersAsync([server with
                {
                    DisplayName = string.Empty,
                    LastSeenAt = DateTimeOffset.UtcNow,
                    Sources = ["Public source"],
                }]);
                await repository.SetFavoriteAsync(server.Id, true);

                var loaded = await repository.GetServerAsync(server.Id);
                Assert.NotNull(loaded);
                Assert.Equal(server.Id, loaded.Id);
                Assert.True(loaded.IsFavorite);
                Assert.Equal(server.Parameters["uuid"], loaded.Parameters["uuid"]);
                Assert.Equal(server.RawLink, loaded.RawLink);
                Assert.Equal(server.Parameters["sni"], loaded.Parameters["sni"]);
                Assert.Single(await repository.ListServersAsync(new ServerFilter { Protocol = ServerProtocol.VLess }));
                Assert.Single(await repository.ListServersAsync(new ServerFilter { FavoritesOnly = true }));
                Assert.Single(await repository.ListServersAsync(new ServerFilter { Country = "de" }));
                Assert.Empty(await repository.ListServersAsync(new ServerFilter { Country = "JP" }));

                var sources = await repository.ListSourcesAsync();
                var loadedSource = Assert.Single(sources);
                Assert.Equal("https://example.com/subscription?token=source-secret", loadedSource.Url);

                var sourceIds = await repository.ListServersAsync();
                Assert.Single(sourceIds);
            }
            finally
            {
                repository.Dispose();
            }

            var rawDatabase = File.ReadAllText(databasePath);
            var secrets = new[]
            {
                "11111111-1111-4111-8111-111111111111",
                "source-secret",
                server.RawLink ?? string.Empty,
            };
            foreach (var secret in secrets.Where(static value => !string.IsNullOrEmpty(value)))
            {
                Assert.DoesNotContain(secret, rawDatabase, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveStaleKeepsFavoritesManualAndRecentEntries()
    {
        var directory = CreateTempDirectory();
        try
        {
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                await repository.InitializeAsync();
                await repository.UpsertSourceAsync(new ServerSource { Id = "source", Name = "Source", Url = "https://example.com" });

                var old = CreateServer("a", sourceId: "source") with { LastSeenAt = DateTimeOffset.UtcNow.AddDays(-10) };
                var oldFavorite = CreateServer("b", sourceId: "source") with { LastSeenAt = DateTimeOffset.UtcNow.AddDays(-10), IsFavorite = true };
                var recent = CreateServer("c", sourceId: "source") with { LastSeenAt = DateTimeOffset.UtcNow };
                var manual = CreateServer("d", sourceId: null) with { LastSeenAt = DateTimeOffset.UtcNow.AddDays(-10) };

                // Favorite preservation reads persisted flag; set it after inserting.
                await repository.UpsertServersAsync([old, oldFavorite, recent, manual]);
                await repository.SetFavoriteAsync(oldFavorite.Id, true);

                var removed = await repository.RemoveStaleAsync(DateTimeOffset.UtcNow.AddDays(-1));
                var remaining = await repository.ListServersAsync();
                var remainingIds = remaining.Select(static server => server.Id).ToHashSet();

                Assert.Equal(1, removed);
                Assert.DoesNotContain(old.Id, remainingIds);
                Assert.Contains(oldFavorite.Id, remainingIds);
                Assert.Contains(recent.Id, remainingIds);
                Assert.Contains(manual.Id, remainingIds);
            }
            finally
            {
                repository.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveServersRespectsKeepFlagsAndCascadesCheckHistory()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "vpn.db");
            var repository = new SqliteServerRepository(databasePath, new TestSecretProtector());
            var checks = new SqliteServerCheckRepository(databasePath);
            try
            {
                await repository.InitializeAsync();
                await checks.InitializeAsync();
                await repository.UpsertSourceAsync(new ServerSource { Id = "public", Name = "Public", Url = "https://example.com/public" });
                await repository.UpsertSourceAsync(new ServerSource { Id = "manual", Name = "Manual", Url = "manual://local" });
                await repository.UpsertServersAsync(
                [
                    CreateServer("public-plain", "public"),
                    CreateServer("public-favorite", "public"),
                    CreateServer("manual-server", "manual"),
                    CreateServer("orphan-server", null),
                ]);
                await repository.SetFavoriteAsync("public-favorite", true);
                foreach (var id in new[] { "public-plain", "public-favorite", "manual-server", "orphan-server" })
                {
                    await checks.AddResultAsync(new CheckResult
                    {
                        ServerId = id,
                        CheckedAt = DateTimeOffset.UtcNow,
                        Success = false,
                        FailureKind = CheckFailureKind.Timeout,
                        ErrorSanitized = "timed out",
                    });
                }

                var removed = await repository.RemoveServersAsync(
                    ["public-plain", "public-favorite", "manual-server", "orphan-server", "missing"],
                    keepFavorites: true,
                    keepManual: true);

                Assert.Equal(["public-plain"], removed);
                var remaining = (await repository.ListServersAsync()).Select(static server => server.Id).ToHashSet();
                Assert.Equal(3, remaining.Count);
                Assert.Contains("public-favorite", remaining);
                Assert.Contains("manual-server", remaining);
                Assert.Contains("orphan-server", remaining);
                Assert.Empty(await checks.GetRecentResultsAsync("public-plain"));
                Assert.DoesNotContain(
                    "public-plain",
                    (await checks.GetLatestResultsAsync()).Select(static result => result.ServerId));

                var removedRest = await repository.RemoveServersAsync(
                    ["public-favorite", "manual-server", "orphan-server"],
                    keepFavorites: false,
                    keepManual: false);

                Assert.Equal(3, removedRest.Count);
                Assert.Empty(await repository.ListServersAsync());
                Assert.Empty(await repository.RemoveServersAsync([]));
            }
            finally
            {
                checks.Dispose();
                repository.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SourcesCanBeRemovedWithoutDeletingServersAndOperationsHonorCancellation()
    {
        var directory = CreateTempDirectory();
        try
        {
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                await repository.InitializeAsync();
                await repository.UpsertSourceAsync(new ServerSource { Id = "source", Name = "Source", Url = "https://example.com" });
                await repository.UpsertServersAsync([CreateServer("a", "source")]);

                Assert.True(await repository.RemoveSourceAsync("source"));
                var server = Assert.Single(await repository.ListServersAsync());
                Assert.Null(server.SourceId);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    repository.ListServersAsync(cancellationToken: new CancellationToken(canceled: true)));
            }
            finally
            {
                repository.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ServerConfig CreateServer(string id, string? sourceId)
    {
        return new ServerConfig
        {
            Id = id,
            Protocol = ServerProtocol.VLess,
            Host = id + ".example.com",
            Port = 443,
            DisplayName = id,
            SourceId = sourceId,
            Parameters = new Dictionary<string, string> { ["uuid"] = "11111111-1111-4111-8111-111111111111" },
            AddedAt = DateTimeOffset.UtcNow,
            FirstSeenAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
        };
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class TestSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext)
        {
            return "protected:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        }

        public string Unprotect(string protectedText)
        {
            const string prefix = "protected:";
            Assert.StartsWith(prefix, protectedText);
            return Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[prefix.Length..]));
        }
    }

    private sealed class AsyncDisposable(Func<ValueTask> dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => dispose();
    }
}
