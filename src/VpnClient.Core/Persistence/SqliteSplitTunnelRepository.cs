using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Core.Persistence;

public sealed class SqliteSplitTunnelRepository : ISplitTunnelRepository, IDisposable
{
    private const string ServiceRoutingSettingKey = "service_routing";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions RoutingJsonOptions = CreateRoutingJsonOptions();
    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteSplitTunnelRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, SchemaSql, cancellationToken).ConfigureAwait(false);
            foreach (var profile in BuiltInSplitTunnelProfiles.All)
            {
                if (await ReadProfileAsync(connection, profile.Id, cancellationToken).ConfigureAwait(false) is null)
                {
                    await UpsertProfileInConnectionAsync(connection, transaction: null, profile, cancellationToken).ConfigureAwait(false);
                }
            }

            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SplitTunnelProfile>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT profile_json FROM split_tunnel_profiles ORDER BY name COLLATE NOCASE";
            var profiles = new List<SplitTunnelProfile>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var profile = JsonSerializer.Deserialize<SplitTunnelProfile>(reader.GetString(0), JsonOptions);
                if (profile is not null)
                {
                    profiles.Add(profile);
                }
            }

            return profiles;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SplitTunnelProfile?> GetProfileAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT profile_json FROM split_tunnel_profiles WHERE id=@id";
            command.Parameters.AddWithValue("@id", id);
            var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            return json is null ? null : JsonSerializer.Deserialize<SplitTunnelProfile>(json, JsonOptions);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SplitTunnelProfile> SaveProfileAsync(SplitTunnelProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        SplitTunnelingRenderer.Validate(profile);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var existing = await ReadProfileAsync(connection, profile.Id, cancellationToken).ConfigureAwait(false);
            var saved = profile with
            {
                CreatedAt = existing?.CreatedAt ?? profile.CreatedAt,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await UpsertProfileInConnectionAsync(connection, transaction: null, saved, cancellationToken).ConfigureAwait(false);
            return saved;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteProfileAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (BuiltInSplitTunnelProfiles.All.Any(profile => profile.Id == id))
        {
            throw new InvalidOperationException("Built-in profiles cannot be deleted; disable or copy them.");
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM split_tunnel_profiles WHERE id=@id";
            command.Parameters.AddWithValue("@id", id);
            var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;

            await using var active = connection.CreateCommand();
            active.CommandText =
                """
                UPDATE split_tunnel_settings SET value='all-through-vpn'
                WHERE key='active_profile_id' AND value=@id;
                """;
            active.Parameters.AddWithValue("@id", id);
            await active.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SplitTunnelProfile> CloneProfileAsync(string sourceId, string newName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var source = await GetProfileAsync(sourceId, cancellationToken).ConfigureAwait(false) ?? throw new KeyNotFoundException("Source profile not found.");
        var clone = source with
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = newName.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        return await SaveProfileAsync(clone, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SplitTunnelProfile> GetActiveProfileAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var active = connection.CreateCommand();
            active.CommandText = "SELECT value FROM split_tunnel_settings WHERE key='active_profile_id'";
            var activeId = await active.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string ?? "all-through-vpn";
            var profile = await ReadProfileAsync(connection, activeId, cancellationToken).ConfigureAwait(false);
            return profile ?? BuiltInSplitTunnelProfiles.AllThroughVpn;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetActiveProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            if (await ReadProfileAsync(connection, profileId, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new KeyNotFoundException("Profile not found.");
            }

            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO split_tunnel_settings(key,value) VALUES('active_profile_id',@value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
            command.Parameters.AddWithValue("@value", profileId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> GetSplitTunnelingEnabledAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM split_tunnel_settings WHERE key='split_tunneling_enabled'";
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            return bool.TryParse(value, out var enabled) && enabled;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSplitTunnelingEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO split_tunnel_settings(key,value) VALUES('split_tunneling_enabled',@value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
            command.Parameters.AddWithValue("@value", enabled ? "true" : "false");
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SplitTunnelProfile> SetProfileEnabledAsync(string profileId, bool enabled, CancellationToken cancellationToken = default)
    {
        var profile = await GetProfileAsync(profileId, cancellationToken).ConfigureAwait(false) ?? throw new KeyNotFoundException("Profile not found.");
        return await SaveProfileAsync(profile with { Enabled = enabled }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ServiceRoutingOptions> GetServiceRoutingAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM split_tunnel_settings WHERE key=@key";
            command.Parameters.AddWithValue("@key", ServiceRoutingSettingKey);
            var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            if (string.IsNullOrWhiteSpace(json))
            {
                return new ServiceRoutingOptions();
            }

            try
            {
                var options = JsonSerializer.Deserialize<ServiceRoutingOptions>(json, RoutingJsonOptions) ?? new ServiceRoutingOptions();
                ServiceRoutingCatalog.Validate(options);
                return options;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException)
            {
                return new ServiceRoutingOptions();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetServiceRoutingAsync(ServiceRoutingOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ServiceRoutingCatalog.Validate(options);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO split_tunnel_settings(key,value) VALUES(@key,@value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
            command.Parameters.AddWithValue("@key", ServiceRoutingSettingKey);
            command.Parameters.AddWithValue("@value", JsonSerializer.Serialize(options, RoutingJsonOptions));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static JsonSerializerOptions CreateRoutingJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (!_initialized)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA busy_timeout=5000;", cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SplitTunnelProfile?> ReadProfileAsync(SqliteConnection connection, string id, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT profile_json FROM split_tunnel_profiles WHERE id=@id";
        command.Parameters.AddWithValue("@id", id);
        var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return json is null ? null : JsonSerializer.Deserialize<SplitTunnelProfile>(json, JsonOptions);
    }

    private static async Task UpsertProfileInConnectionAsync(SqliteConnection connection, SqliteTransaction? transaction, SplitTunnelProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO split_tunnel_profiles(id,name,profile_json,created_at,updated_at)
            VALUES(@id,@name,@json,@created,@updated)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name, profile_json=excluded.profile_json, updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("@id", profile.Id);
        command.Parameters.AddWithValue("@name", profile.Name);
        command.Parameters.AddWithValue("@json", JsonSerializer.Serialize(profile, JsonOptions));
        command.Parameters.AddWithValue("@created", profile.CreatedAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@updated", profile.UpdatedAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private const string SchemaSql =
        """
        CREATE TABLE IF NOT EXISTS split_tunnel_profiles(
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            profile_json TEXT NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS split_tunnel_settings(
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        INSERT OR IGNORE INTO split_tunnel_settings(key,value) VALUES('active_profile_id','all-through-vpn');
        INSERT OR IGNORE INTO split_tunnel_settings(key,value) VALUES('split_tunneling_enabled','false');
        """;
}
