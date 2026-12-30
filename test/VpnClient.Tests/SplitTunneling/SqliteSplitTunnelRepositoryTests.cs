using Microsoft.Data.Sqlite;
using VpnClient.Contracts;
using VpnClient.Core.Persistence;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Tests.SplitTunneling;

public sealed class SqliteSplitTunnelRepositoryTests
{
    [Fact]
    public async Task BuiltInsAreSeededAndCustomizationsPersistAcrossReopen()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "split.db");
            var repository = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await repository.InitializeAsync();
                var builtIns = await repository.ListProfilesAsync();
                Assert.Contains(builtIns, static profile => profile.Id == "banks-direct" && profile.Name == "Банки напрямую");
                Assert.False(await repository.GetSplitTunnelingEnabledAsync());

                var banks = await repository.GetProfileAsync("banks-direct");
                Assert.NotNull(banks);
                var customizedBanks = banks with
                {
                    Apps = [AppRule.FromExecutable(@"C:\Banking\BankClient.exe", "Bank Client")],
                    Domains = [DomainRule.Domain("bank.example"), DomainRule.Suffix(".bank.example")],
                    IpCidrs = ["1.1.1.1/32"],
                    LanBypass = true,
                    Mode = SplitTunnelMode.AllThroughVpnExceptSelected,
                };
                await repository.SaveProfileAsync(customizedBanks);
                await repository.SetActiveProfileAsync("banks-direct");
                await repository.SetSplitTunnelingEnabledAsync(true);

                var active = await repository.GetActiveProfileAsync();
                Assert.Equal("banks-direct", active.Id);
                Assert.Single(active.Apps);
                Assert.Equal(2, active.Domains.Count);
                Assert.Equal("1.1.1.1/32", Assert.Single(active.IpCidrs));
                Assert.True(await repository.GetSplitTunnelingEnabledAsync());
            }
            finally
            {
                repository.Dispose();
            }

            // Reopen + re-initialize: user customizations of built-ins are not reset.
            var reopened = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await reopened.InitializeAsync();
                var banks = await reopened.GetProfileAsync("banks-direct");
                Assert.NotNull(banks);
                Assert.Single(banks.Apps);
                Assert.True(await reopened.GetSplitTunnelingEnabledAsync());
            }
            finally
            {
                reopened.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CloneRenameAndDeleteProfilesRespectBuiltInProtection()
    {
        var directory = CreateTempDirectory();
        try
        {
            var repository = new SqliteSplitTunnelRepository(Path.Combine(directory, "split.db"));
            try
            {
                await repository.InitializeAsync();
                var source = await repository.GetProfileAsync("banks-direct");
                Assert.NotNull(source);
                var customized = source with
                {
                    Apps = [AppRule.FromExecutable(@"C:\Banking\BankClient.exe", "Bank Client")],
                    Domains = [DomainRule.Domain("bank.example")],
                    IpCidrs = ["1.1.1.1/32"],
                };
                await repository.SaveProfileAsync(customized);

                var clone = await repository.CloneProfileAsync("banks-direct", "Банки + офис");
                Assert.NotEqual(clone.Id, source.Id);
                Assert.Equal(customized.Apps[0].Value, Assert.Single(clone.Apps).Value);
                Assert.Equal(customized.Domains, clone.Domains);
                Assert.Equal(customized.IpCidrs, clone.IpCidrs);

                var renamed = await repository.SaveProfileAsync(clone with { Name = "Банки + офис renamed", Mode = SplitTunnelMode.OnlySelectedThroughVpn });
                Assert.Equal("Банки + офис renamed", renamed.Name);
                Assert.Equal(SplitTunnelMode.OnlySelectedThroughVpn, renamed.Mode);

                await Assert.ThrowsAsync<InvalidOperationException>(async () => await repository.DeleteProfileAsync("banks-direct"));
                Assert.True(await repository.DeleteProfileAsync(clone.Id));
                Assert.Null(await repository.GetProfileAsync(clone.Id));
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
    public async Task InvalidRulesRejectedAndDeletedActiveProfileFallsBack()
    {
        var directory = CreateTempDirectory();
        try
        {
            var repository = new SqliteSplitTunnelRepository(Path.Combine(directory, "split.db"));
            try
            {
                await repository.InitializeAsync();
                var clone = await repository.CloneProfileAsync("all-through-vpn", "Temporary");
                await repository.SetActiveProfileAsync(clone.Id);
                var invalid = clone with { IpCidrs = ["nope"] };
                await Assert.ThrowsAsync<FormatException>(() => repository.SaveProfileAsync(invalid));
                await repository.DeleteProfileAsync(clone.Id);
                var active = await repository.GetActiveProfileAsync();
                Assert.Equal("all-through-vpn", active.Id);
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
    public async Task ServiceRoutingModesDefaultPersistAcrossReopenAndValidate()
    {
        var directory = CreateTempDirectory();
        var databasePath = Path.Combine(directory, "split.db");
        try
        {
            var repository = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await repository.InitializeAsync();
                var initial = await repository.GetServiceRoutingAsync();
                Assert.Equal(ServiceRoutingMode.Default, initial.Ai);
                Assert.Equal(ServiceRoutingMode.Default, initial.YouTube);
                Assert.Equal(ServiceRoutingMode.Default, initial.Telegram);
                Assert.False(initial.HasOverrides);

                await repository.SetServiceRoutingAsync(new ServiceRoutingOptions
                {
                    Ai = ServiceRoutingMode.ThroughVpn,
                    YouTube = ServiceRoutingMode.Direct,
                    Telegram = ServiceRoutingMode.ThroughVpn,
                });
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.SetServiceRoutingAsync(new ServiceRoutingOptions
                {
                    Ai = (ServiceRoutingMode)99,
                }));
            }
            finally
            {
                repository.Dispose();
            }

            var reopened = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await reopened.InitializeAsync();
                var loaded = await reopened.GetServiceRoutingAsync();
                Assert.Equal(ServiceRoutingMode.ThroughVpn, loaded.Ai);
                Assert.Equal(ServiceRoutingMode.Direct, loaded.YouTube);
                Assert.Equal(ServiceRoutingMode.ThroughVpn, loaded.Telegram);
                Assert.True(loaded.HasOverrides);
            }
            finally
            {
                reopened.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("{not-json")]
    [InlineData("{\"ai\":\"Unknown\",\"youTube\":\"Direct\",\"telegram\":\"Default\"}")]
    [InlineData("{\"ai\":99,\"youTube\":\"Direct\",\"telegram\":\"Default\"}")]
    public async Task ServiceRoutingCorruptedPersistedValueFallsBackToDefaults(string rawJson)
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "split.db");
            var repository = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await repository.InitializeAsync();
                await WriteRawSettingAsync(databasePath, "service_routing", rawJson);

                var loaded = await repository.GetServiceRoutingAsync();

                Assert.Equal(ServiceRoutingMode.Default, loaded.Ai);
                Assert.Equal(ServiceRoutingMode.Default, loaded.YouTube);
                Assert.Equal(ServiceRoutingMode.Default, loaded.Telegram);
                Assert.False(loaded.HasOverrides);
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
    public async Task ServiceRoutingPersistedJsonOmitsComputedHasOverrides()
    {
        var directory = CreateTempDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "split.db");
            var repository = new SqliteSplitTunnelRepository(databasePath);
            try
            {
                await repository.InitializeAsync();
                await repository.SetServiceRoutingAsync(new ServiceRoutingOptions
                {
                    Ai = ServiceRoutingMode.ThroughVpn,
                    YouTube = ServiceRoutingMode.Direct,
                });

                var raw = await ReadRawSettingAsync(databasePath, "service_routing");

                Assert.NotNull(raw);
                Assert.DoesNotContain("hasOverrides", raw, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("throughvpn", raw, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("direct", raw, StringComparison.OrdinalIgnoreCase);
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
    public void RuleSetWriterWritesAtomicJsonForAppsDomainsIpsAndEmptyProfiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            var profile = new SplitTunnelProfile
            {
                Id = "test",
                Name = "Test",
                Mode = SplitTunnelMode.OnlySelectedThroughVpn,
                Apps = [AppRule.FromProcessName("chrome"), AppRule.FromExecutable(@"C:\Tools\App.exe")],
                Domains = [DomainRule.Domain("example.com")],
                IpCidrs = ["1.1.1.1/32", "2001:db8::/32"],
                LanBypass = true,
            };
            var output = SplitTunnelRuleSetWriter.Write(directory, profile);
            Assert.Contains("process_name", output.AppsJson);
            Assert.Contains("process_path", output.AppsJson);
            Assert.Contains("chrome_crashpad_handler.exe", output.AppsJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("domain", output.DomainsJson);
            Assert.Contains("ip_cidr", output.IpsJson);
            Assert.True(File.Exists(Path.Combine(directory, SplitTunnelRuleSets.AppsFileName)));
            Assert.True(File.Exists(Path.Combine(directory, SplitTunnelRuleSets.DomainsFileName)));
            Assert.True(File.Exists(Path.Combine(directory, SplitTunnelRuleSets.IpsFileName)));

            var emptyDirectory = Path.Combine(directory, "empty");
            SplitTunnelRuleSetWriter.Write(emptyDirectory, new SplitTunnelProfile { Id = "empty", Name = "Empty" });
            Assert.Contains("\"rules\": []", File.ReadAllText(Path.Combine(emptyDirectory, SplitTunnelRuleSets.AppsFileName)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientSplitTunnelTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task WriteRawSettingAsync(string databasePath, string key, string value)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO split_tunnel_settings(key,value) VALUES(@key,@value)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value;
            """;
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@value", value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ReadRawSettingAsync(string databasePath, string key)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM split_tunnel_settings WHERE key=@key";
        command.Parameters.AddWithValue("@key", key);
        return await command.ExecuteScalarAsync() as string;
    }

    private static async Task<SqliteConnection> OpenConnectionAsync(string databasePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        await connection.OpenAsync();
        return connection;
    }
}
