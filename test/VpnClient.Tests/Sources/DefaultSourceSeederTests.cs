using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;
using VpnClient.Core.Sources;

namespace VpnClient.Tests.Sources;

public sealed class DefaultSourceSeederTests
{
    [Fact]
    public void CatalogContainsUniqueHttpsSources()
    {
        var sources = DefaultSourceCatalog.FreePublicSources;

        Assert.NotEmpty(sources);
        Assert.Equal(sources.Count, sources.Select(static source => source.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(sources.Count, sources.Select(static source => source.Url).Distinct(StringComparer.Ordinal).Count());
        Assert.All(DefaultSourceCatalog.LegacyFreePublicSourceIds, id => Assert.Contains(sources, source => source.Id == id));
        Assert.All(sources, static source =>
        {
            Assert.True(Uri.TryCreate(source.Url, UriKind.Absolute, out var uri));
            Assert.Equal(Uri.UriSchemeHttps, uri!.Scheme);
            Assert.Contains("Free public", source.Name, StringComparison.Ordinal);
            Assert.True(source.UpdateIntervalMinutes >= 60);
        });
    }

    [Fact]
    public void CatalogStartsWithIgareckRussiaCollection()
    {
        var firstTwo = DefaultSourceCatalog.FreePublicSources.Take(2).ToArray();

        Assert.Collection(
            firstTwo,
            first =>
            {
                Assert.Equal("builtin-free-igareck-ru-vless", first.Id);
                Assert.Equal("https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt", first.Url);
            },
            second =>
            {
                Assert.Equal("builtin-free-igareck-ru-all", second.Id);
                Assert.Equal("https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_SS+All_RUS.txt", second.Url);
            });
    }

    [Fact]
    public async Task SeedsFreePublicSourcesOnceAndKeepsThemRemovedAfterUserDeletes()
    {
        var directory = CreateTempDirectory();
        try
        {
            var markerPath = Path.Combine(directory, "default-sources-seeded");
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                var seeder = new DefaultSourceSeeder(repository, markerPath: markerPath);

                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count, await seeder.SeedAsync());
                var sources = await repository.ListSourcesAsync();
                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count, sources.Count);
                Assert.All(sources, static source =>
                {
                    Assert.True(source.Enabled);
                    Assert.True(source.AutoUpdate);
                    Assert.False(source.IsUserAdded);
                    Assert.StartsWith("https://", source.Url, StringComparison.Ordinal);
                    Assert.Contains("Free public", source.Name, StringComparison.Ordinal);
                });

                Assert.Equal(0, await seeder.SeedAsync());
                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count, (await repository.ListSourcesAsync()).Count);

                var removedId = sources[0].Id;
                Assert.True(await repository.RemoveSourceAsync(removedId));
                Assert.Equal(0, await seeder.SeedAsync());
                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count - 1, (await repository.ListSourcesAsync()).Count);
                Assert.True(File.Exists(markerPath));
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
    public async Task DoesNotSeedAgainWhenMarkerListsSeededSources()
    {
        var directory = CreateTempDirectory();
        try
        {
            var markerPath = Path.Combine(directory, "default-sources-seeded");
            var markerLines = DefaultSourceCatalog.FreePublicSources
                .Select(static source => source.Id)
                .Prepend("v2");
            await File.WriteAllLinesAsync(markerPath, markerLines);
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                var seeder = new DefaultSourceSeeder(repository, markerPath: markerPath);

                Assert.Equal(0, await seeder.SeedAsync());
                Assert.Empty(await repository.ListSourcesAsync());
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
    public async Task LegacyTimestampMarkerSeedsNewSourcesWithoutRestoringRemovedLegacyOnes()
    {
        var directory = CreateTempDirectory();
        try
        {
            var markerPath = Path.Combine(directory, "default-sources-seeded");
            await File.WriteAllTextAsync(markerPath, "2026-12-15T09:02:58.8928886+00:00");
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                var legacy = DefaultSourceCatalog.FreePublicSources
                    .Where(static source => DefaultSourceCatalog.LegacyFreePublicSourceIds.Contains(source.Id, StringComparer.Ordinal))
                    .ToList();
                Assert.NotEmpty(legacy);
                foreach (var definition in legacy.Skip(1))
                {
                    await repository.UpsertSourceAsync(new ServerSource
                    {
                        Id = definition.Id,
                        Name = definition.Name,
                        Url = definition.Url,
                    });
                }

                // The first legacy source models an entry the user deleted before the upgrade.
                var seeder = new DefaultSourceSeeder(repository, markerPath: markerPath);
                var newDefinitions = DefaultSourceCatalog.FreePublicSources
                    .Where(static source => !DefaultSourceCatalog.LegacyFreePublicSourceIds.Contains(source.Id, StringComparer.Ordinal))
                    .ToList();
                Assert.NotEmpty(newDefinitions);

                Assert.Equal(newDefinitions.Count, await seeder.SeedAsync());

                var sources = await repository.ListSourcesAsync();
                Assert.Equal(legacy.Count - 1 + newDefinitions.Count, sources.Count);
                Assert.DoesNotContain(sources, source => source.Id == legacy[0].Id);
                Assert.All(newDefinitions, definition => Assert.Contains(sources, source =>
                    source.Id == definition.Id && source.Enabled && source.AutoUpdate && !source.IsUserAdded));

                Assert.Equal(0, await seeder.SeedAsync());
                var firstNewId = newDefinitions[0].Id;
                Assert.True(await repository.RemoveSourceAsync(firstNewId));
                Assert.Equal(0, await seeder.SeedAsync());
                Assert.DoesNotContain(await repository.ListSourcesAsync(), source => source.Id == firstNewId);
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
    public async Task AddsDefaultsWithoutRemovingExistingUserSources()
    {
        var directory = CreateTempDirectory();
        try
        {
            var markerPath = Path.Combine(directory, "default-sources-seeded");
            var repository = new SqliteServerRepository(Path.Combine(directory, "vpn.db"), new TestSecretProtector());
            try
            {
                await repository.UpsertSourceAsync(new VpnClient.Core.Models.ServerSource
                {
                    Id = "user-source",
                    Name = "User source",
                    Url = "https://example.com/user",
                    IsUserAdded = true,
                });

                var seeder = new DefaultSourceSeeder(repository, markerPath: markerPath);
                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count, await seeder.SeedAsync());

                var sources = await repository.ListSourcesAsync();
                Assert.Equal(DefaultSourceCatalog.FreePublicSources.Count + 1, sources.Count);
                Assert.Contains(sources, static source => source.Id == "user-source" && source.IsUserAdded);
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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "vpnclient-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class TestSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));

        public string Unprotect(string protectedText) =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText));
    }
}
