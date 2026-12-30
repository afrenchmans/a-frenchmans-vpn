using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using VpnClient.Core.Models;
using VpnClient.Core.Security;

namespace VpnClient.Core.Persistence;

public sealed class SqliteServerRepository : IServerRepository, IDisposable
{
    private const int SchemaVersion = 2;
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly ISecretProtector _secretProtector;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteServerRepository(string databasePath, ISecretProtector secretProtector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(secretProtector);

        _databasePath = Path.GetFullPath(databasePath);
        _secretProtector = secretProtector;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        }.ToString();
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

            var directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA foreign_keys=ON;", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA busy_timeout=5000;", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, SchemaSql, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, $"PRAGMA user_version={SchemaVersion};", cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertSourceAsync(ServerSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            ServerSource? existing = null;

            await using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT * FROM sources WHERE id = @id";
                read.Parameters.AddWithValue("@id", source.Id);
                await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    existing = ReadSource(reader);
                }
            }

            var merged = source with
            {
                CreatedAt = existing?.CreatedAt ?? source.CreatedAt,
                LastFetchAt = source.LastFetchAt ?? existing?.LastFetchAt,
                LastSuccessAt = source.LastSuccessAt ?? existing?.LastSuccessAt,
                LastError = source.LastError is null ? existing?.LastError : SanitizeError(source.LastError),
                Name = string.IsNullOrWhiteSpace(source.Name) ? existing?.Name ?? string.Empty : source.Name,
                IsUserAdded = source.IsUserAdded || existing?.IsUserAdded == true,
            };

            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO sources (
                    id, name, protected_url, type, enabled, auto_update, update_interval_minutes,
                    created_at, last_fetch_at, last_success_at, last_error, is_user_added)
                VALUES (
                    @id, @name, @protected_url, @type, @enabled, @auto_update, @update_interval_minutes,
                    @created_at, @last_fetch_at, @last_success_at, @last_error, @is_user_added)
                ON CONFLICT(id) DO UPDATE SET
                    name=excluded.name,
                    protected_url=excluded.protected_url,
                    type=excluded.type,
                    enabled=excluded.enabled,
                    auto_update=excluded.auto_update,
                    update_interval_minutes=excluded.update_interval_minutes,
                    last_fetch_at=excluded.last_fetch_at,
                    last_success_at=excluded.last_success_at,
                    last_error=excluded.last_error,
                    is_user_added=excluded.is_user_added;
                """;
            command.Parameters.AddWithValue("@id", merged.Id);
            command.Parameters.AddWithValue("@name", merged.Name);
            command.Parameters.AddWithValue("@protected_url", _secretProtector.Protect(merged.Url));
            command.Parameters.AddWithValue("@type", merged.Type.ToString());
            command.Parameters.AddWithValue("@enabled", merged.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("@auto_update", merged.AutoUpdate ? 1 : 0);
            command.Parameters.AddWithValue("@update_interval_minutes", Math.Max(1, merged.UpdateIntervalMinutes));
            command.Parameters.AddWithValue("@created_at", FormatTimestamp(merged.CreatedAt));
            AddNullableTimestamp(command, "@last_fetch_at", merged.LastFetchAt);
            AddNullableTimestamp(command, "@last_success_at", merged.LastSuccessAt);
            AddNullableText(command, "@last_error", merged.LastError);
            command.Parameters.AddWithValue("@is_user_added", merged.IsUserAdded ? 1 : 0);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ServerSource?> GetSourceAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM sources WHERE id = @id";
            command.Parameters.AddWithValue("@id", id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSource(reader) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ServerSource>> ListSourcesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM sources ORDER BY created_at, name";
            var result = new List<ServerSource>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(ReadSource(reader));
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveSourceAsync(string id, bool removeServers = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            if (removeServers)
            {
                await using var removeServersCommand = connection.CreateCommand();
                removeServersCommand.Transaction = (SqliteTransaction)transaction;
                removeServersCommand.CommandText = "DELETE FROM servers WHERE source_id = @id";
                removeServersCommand.Parameters.AddWithValue("@id", id);
                await removeServersCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var clearSourceCommand = connection.CreateCommand();
                clearSourceCommand.Transaction = (SqliteTransaction)transaction;
                clearSourceCommand.CommandText = "UPDATE servers SET source_id=NULL, source=NULL WHERE source_id = @id";
                clearSourceCommand.Parameters.AddWithValue("@id", id);
                await clearSourceCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = "DELETE FROM sources WHERE id = @id";
            command.Parameters.AddWithValue("@id", id);
            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertServersAsync(IEnumerable<ServerConfig> servers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var incomingList = servers.ToList();
        if (incomingList.Count == 0)
        {
            return;
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTransaction = (SqliteTransaction)transaction;

            foreach (var incoming in incomingList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateServer(incoming);
                var existing = await ReadServerByIdAsync(connection, sqliteTransaction, incoming.Id, cancellationToken).ConfigureAwait(false);
                var merged = Merge(existing, incoming);
                await UpsertServerInTransactionAsync(connection, sqliteTransaction, merged, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ServerConfig?> GetServerAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            return await ReadServerByIdAsync(connection, transaction: null, id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ServerConfig>> ListServersAsync(ServerFilter? filter = null, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM servers";
            var servers = new List<ServerConfig>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                servers.Add(ReadServer(reader));
            }

            return ApplyFilter(servers, filter);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveServerAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM servers WHERE id = @id";
            command.Parameters.AddWithValue("@id", id);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> RemoveServersAsync(
        IReadOnlyCollection<string> ids,
        bool keepFavorites = true,
        bool keepManual = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTransaction = (SqliteTransaction)transaction;
            var removed = new List<string>();
            foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                await using var command = connection.CreateCommand();
                command.Transaction = sqliteTransaction;
                command.CommandText =
                    """
                    DELETE FROM servers
                    WHERE id = @id
                      AND (@keep_favorites = 1 AND is_favorite = 1) = 0
                      AND (@keep_manual = 1 AND (source_id = 'manual' OR source_id IS NULL)) = 0
                    """;
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@keep_favorites", keepFavorites ? 1 : 0);
                command.Parameters.AddWithValue("@keep_manual", keepManual ? 1 : 0);
                if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
                {
                    removed.Add(id);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> SetFavoriteAsync(string id, bool isFavorite, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE servers SET is_favorite=@is_favorite WHERE id=@id";
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@is_favorite", isFavorite ? 1 : 0);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> RemoveStaleAsync(
        DateTimeOffset olderThan,
        bool keepFavorites = true,
        bool keepManual = true,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                DELETE FROM servers
                WHERE last_seen_at < @older_than
                  AND source_id IS NOT NULL
                  AND source_id <> ''
                  AND (@keep_favorites = 1 AND is_favorite = 1) = 0
                  AND (@keep_manual = 1 AND (source_id = 'manual' OR source_id IS NULL)) = 0
                """;
            command.Parameters.AddWithValue("@older_than", FormatTimestamp(olderThan));
            command.Parameters.AddWithValue("@keep_favorites", keepFavorites ? 1 : 0);
            command.Parameters.AddWithValue("@keep_manual", keepManual ? 1 : 0);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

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
        await ExecuteAsync(connection, "PRAGMA foreign_keys=ON;", cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ServerConfig Merge(ServerConfig? existing, ServerConfig incoming)
    {
        var sources = (existing?.Sources ?? []).Concat(incoming.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var risks = incoming.RiskFlags.Count > 0 ? incoming.RiskFlags : existing?.RiskFlags ?? [];
        return incoming with
        {
            DisplayName = !string.IsNullOrWhiteSpace(incoming.DisplayName) ? incoming.DisplayName : existing?.DisplayName ?? string.Empty,
            Country = incoming.Country ?? existing?.Country,
            CountryName = incoming.CountryName ?? existing?.CountryName,
            Source = incoming.Source ?? existing?.Source,
            SourceId = incoming.SourceId ?? existing?.SourceId,
            RawLink = !string.IsNullOrEmpty(incoming.RawLink) ? incoming.RawLink : existing?.RawLink,
            Parameters = incoming.Parameters.Count > 0 ? incoming.Parameters : existing?.Parameters ?? [],
            RiskFlags = risks,
            Sources = sources,
            AddedAt = existing?.AddedAt ?? incoming.AddedAt,
            FirstSeenAt = existing?.FirstSeenAt ?? incoming.FirstSeenAt,
            LastSeenAt = incoming.LastSeenAt == default ? DateTimeOffset.UtcNow : incoming.LastSeenAt,
            LastCheckedAt = incoming.LastCheckedAt ?? existing?.LastCheckedAt,
            LastSuccessAt = incoming.LastSuccessAt ?? existing?.LastSuccessAt,
            LastFailureAt = incoming.LastFailureAt ?? existing?.LastFailureAt,
            LastError = incoming.LastError ?? existing?.LastError,
            IsFavorite = existing?.IsFavorite ?? incoming.IsFavorite,
            IsEnabled = existing?.IsEnabled ?? incoming.IsEnabled,
        };
    }

    private async Task<ServerConfig?> ReadServerByIdAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM servers WHERE id = @id";
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadServer(reader) : null;
    }

    private async Task UpsertServerInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ServerConfig server,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO servers (
                id, protocol, host, port, display_name, country, country_name, source_id, source,
                protected_parameters, protected_raw_link, risk_flags_json, tags_json, sources_json,
                added_at, first_seen_at, last_seen_at, last_checked_at, last_success_at, last_failure_at,
                last_error, is_favorite, is_enabled)
            VALUES (
                @id, @protocol, @host, @port, @display_name, @country, @country_name, @source_id, @source,
                @protected_parameters, @protected_raw_link, @risk_flags_json, @tags_json, @sources_json,
                @added_at, @first_seen_at, @last_seen_at, @last_checked_at, @last_success_at, @last_failure_at,
                @last_error, @is_favorite, @is_enabled)
            ON CONFLICT(id) DO UPDATE SET
                protocol=excluded.protocol,
                host=excluded.host,
                port=excluded.port,
                display_name=excluded.display_name,
                country=excluded.country,
                country_name=excluded.country_name,
                source_id=excluded.source_id,
                source=excluded.source,
                protected_parameters=excluded.protected_parameters,
                protected_raw_link=excluded.protected_raw_link,
                risk_flags_json=excluded.risk_flags_json,
                tags_json=excluded.tags_json,
                sources_json=excluded.sources_json,
                added_at=excluded.added_at,
                first_seen_at=excluded.first_seen_at,
                last_seen_at=excluded.last_seen_at,
                last_checked_at=excluded.last_checked_at,
                last_success_at=excluded.last_success_at,
                last_failure_at=excluded.last_failure_at,
                last_error=excluded.last_error,
                is_favorite=excluded.is_favorite,
                is_enabled=excluded.is_enabled;
            """;
        command.Parameters.AddWithValue("@id", server.Id);
        command.Parameters.AddWithValue("@protocol", server.Protocol.ToString());
        command.Parameters.AddWithValue("@host", server.Host);
        command.Parameters.AddWithValue("@port", server.Port);
        command.Parameters.AddWithValue("@display_name", server.DisplayName);
        AddNullableText(command, "@country", server.Country);
        AddNullableText(command, "@country_name", server.CountryName);
        AddNullableText(command, "@source_id", server.SourceId);
        AddNullableText(command, "@source", server.Source);
        command.Parameters.AddWithValue("@protected_parameters", _secretProtector.Protect(JsonSerializer.Serialize(server.Parameters)));
        command.Parameters.AddWithValue("@protected_raw_link", server.RawLink is null ? DBNull.Value : _secretProtector.Protect(server.RawLink));
        command.Parameters.AddWithValue("@risk_flags_json", JsonSerializer.Serialize(server.RiskFlags.Select(static risk => risk.ToString())));
        command.Parameters.AddWithValue("@tags_json", JsonSerializer.Serialize(server.Tags));
        command.Parameters.AddWithValue("@sources_json", JsonSerializer.Serialize(server.Sources));
        command.Parameters.AddWithValue("@added_at", FormatTimestamp(server.AddedAt));
        command.Parameters.AddWithValue("@first_seen_at", FormatTimestamp(server.FirstSeenAt));
        command.Parameters.AddWithValue("@last_seen_at", FormatTimestamp(server.LastSeenAt));
        AddNullableTimestamp(command, "@last_checked_at", server.LastCheckedAt);
        AddNullableTimestamp(command, "@last_success_at", server.LastSuccessAt);
        AddNullableTimestamp(command, "@last_failure_at", server.LastFailureAt);
        AddNullableText(command, "@last_error", server.LastError is null ? null : SanitizeError(server.LastError));
        command.Parameters.AddWithValue("@is_favorite", server.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("@is_enabled", server.IsEnabled ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private ServerConfig ReadServer(SqliteDataReader reader)
    {
        var parametersJson = _secretProtector.Unprotect(ReadString(reader, "protected_parameters"));
        var parameterValues = JsonSerializer.Deserialize<Dictionary<string, string>>(parametersJson) ?? [];
        var parameters = new Dictionary<string, string>(parameterValues, StringComparer.OrdinalIgnoreCase);
        var rawLinkProtected = ReadNullableString(reader, "protected_raw_link");
        var riskNames = ReadJsonList(ReadString(reader, "risk_flags_json", "[]"));
        var risks = riskNames
            .Where(static name => Enum.TryParse<ServerRisk>(name, out _))
            .Select(static name => Enum.Parse<ServerRisk>(name))
            .Distinct()
            .ToList();

        return new ServerConfig
        {
            Id = ReadString(reader, "id"),
            Protocol = Enum.TryParse<ServerProtocol>(ReadString(reader, "protocol"), out var protocol) ? protocol : ServerProtocol.VLess,
            Host = ReadString(reader, "host"),
            Port = reader.GetInt32(reader.GetOrdinal("port")),
            DisplayName = ReadString(reader, "display_name"),
            Country = ReadNullableString(reader, "country"),
            CountryName = ReadNullableString(reader, "country_name"),
            SourceId = ReadNullableString(reader, "source_id"),
            Source = ReadNullableString(reader, "source"),
            RawLink = rawLinkProtected is null ? null : _secretProtector.Unprotect(rawLinkProtected),
            Parameters = parameters,
            RiskFlags = risks,
            Tags = ReadJsonList(ReadString(reader, "tags_json", "[]")),
            Sources = ReadJsonList(ReadString(reader, "sources_json", "[]")),
            AddedAt = ParseTimestamp(ReadString(reader, "added_at")) ?? DateTimeOffset.UtcNow,
            FirstSeenAt = ParseTimestamp(ReadString(reader, "first_seen_at")) ?? DateTimeOffset.UtcNow,
            LastSeenAt = ParseTimestamp(ReadString(reader, "last_seen_at")) ?? DateTimeOffset.UtcNow,
            LastCheckedAt = ParseTimestamp(ReadNullableString(reader, "last_checked_at")),
            LastSuccessAt = ParseTimestamp(ReadNullableString(reader, "last_success_at")),
            LastFailureAt = ParseTimestamp(ReadNullableString(reader, "last_failure_at")),
            LastError = ReadNullableString(reader, "last_error"),
            IsFavorite = reader.GetInt32(reader.GetOrdinal("is_favorite")) == 1,
            IsEnabled = reader.GetInt32(reader.GetOrdinal("is_enabled")) == 1,
        };
    }

    private ServerSource ReadSource(SqliteDataReader reader)
    {
        var protectedUrl = ReadString(reader, "protected_url");
        return new ServerSource
        {
            Id = ReadString(reader, "id"),
            Name = ReadString(reader, "name"),
            Url = _secretProtector.Unprotect(protectedUrl),
            Type = Enum.TryParse<ServerSourceType>(ReadString(reader, "type", "Auto"), out var type) ? type : ServerSourceType.Auto,
            Enabled = reader.GetInt32(reader.GetOrdinal("enabled")) == 1,
            AutoUpdate = reader.GetInt32(reader.GetOrdinal("auto_update")) == 1,
            UpdateIntervalMinutes = reader.GetInt32(reader.GetOrdinal("update_interval_minutes")),
            CreatedAt = ParseTimestamp(ReadString(reader, "created_at")) ?? DateTimeOffset.UtcNow,
            LastFetchAt = ParseTimestamp(ReadNullableString(reader, "last_fetch_at")),
            LastSuccessAt = ParseTimestamp(ReadNullableString(reader, "last_success_at")),
            LastError = ReadNullableString(reader, "last_error"),
            IsUserAdded = reader.GetInt32(reader.GetOrdinal("is_user_added")) == 1,
        };
    }

    private static List<ServerConfig> ApplyFilter(IEnumerable<ServerConfig> servers, ServerFilter? filter)
    {
        if (filter is null)
        {
            return servers.OrderBy(static s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var query = servers;
        if (filter.Protocol is not null)
        {
            query = query.Where(s => s.Protocol == filter.Protocol);
        }

        if (!string.IsNullOrWhiteSpace(filter.Country))
        {
            query = query.Where(s => string.Equals(s.Country, filter.Country, StringComparison.OrdinalIgnoreCase));
        }

        if (filter.FavoritesOnly)
        {
            query = query.Where(static s => s.IsFavorite);
        }

        if (filter.Enabled is not null)
        {
            query = query.Where(s => s.IsEnabled == filter.Enabled);
        }

        if (!string.IsNullOrWhiteSpace(filter.SourceId))
        {
            query = query.Where(s => s.SourceId == filter.SourceId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            query = query.Where(s =>
                s.DisplayName.Contains(filter.Search, StringComparison.OrdinalIgnoreCase)
                || s.Host.Contains(filter.Search, StringComparison.OrdinalIgnoreCase)
                || (s.Country?.Contains(filter.Search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return query.OrderBy(static s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> ReadJsonList(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string ReadString(SqliteDataReader reader, string name, string fallback = "")
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? fallback : reader.GetString(ordinal);
    }

    private static string? ReadNullableString(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static string FormatTimestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseTimestamp(string? value)
    {
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;
    }

    private static void AddNullableText(SqliteCommand command, string name, string? value)
    {
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value);
    }

    private static void AddNullableTimestamp(SqliteCommand command, string name, DateTimeOffset? value)
    {
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : FormatTimestamp(value.Value));
    }

    private static string SanitizeError(string error) => VpnClient.Core.Security.SensitiveDataSanitizer.Sanitize(error);

    private static void ValidateServer(ServerConfig server)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(server.Host);
        if (!ServerIdentity.IsValidHost(server.Host))
        {
            throw new ArgumentException("Invalid server host.", nameof(server));
        }

        if (!ServerIdentity.IsValidPort(server.Port))
        {
            throw new ArgumentException("Invalid server port.", nameof(server));
        }
    }

    private const string SchemaSql =
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            applied_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS sources (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL DEFAULT '',
            protected_url TEXT NOT NULL,
            type TEXT NOT NULL DEFAULT 'Auto',
            enabled INTEGER NOT NULL DEFAULT 1,
            auto_update INTEGER NOT NULL DEFAULT 1,
            update_interval_minutes INTEGER NOT NULL DEFAULT 60,
            created_at TEXT NOT NULL,
            last_fetch_at TEXT NULL,
            last_success_at TEXT NULL,
            last_error TEXT NULL,
            is_user_added INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS servers (
            id TEXT PRIMARY KEY,
            protocol TEXT NOT NULL,
            host TEXT NOT NULL,
            port INTEGER NOT NULL CHECK(port BETWEEN 1 AND 65535),
            display_name TEXT NOT NULL DEFAULT '',
            country TEXT NULL,
            country_name TEXT NULL,
            source_id TEXT NULL,
            source TEXT NULL,
            protected_parameters TEXT NOT NULL DEFAULT '',
            protected_raw_link TEXT NULL,
            risk_flags_json TEXT NOT NULL DEFAULT '[]',
            tags_json TEXT NOT NULL DEFAULT '[]',
            sources_json TEXT NOT NULL DEFAULT '[]',
            added_at TEXT NOT NULL,
            first_seen_at TEXT NOT NULL,
            last_seen_at TEXT NOT NULL,
            last_checked_at TEXT NULL,
            last_success_at TEXT NULL,
            last_failure_at TEXT NULL,
            last_error TEXT NULL,
            is_favorite INTEGER NOT NULL DEFAULT 0,
            is_enabled INTEGER NOT NULL DEFAULT 1,
            FOREIGN KEY(source_id) REFERENCES sources(id) ON DELETE SET NULL
        );

        CREATE INDEX IF NOT EXISTS ix_servers_protocol ON servers(protocol);
        CREATE INDEX IF NOT EXISTS ix_servers_country ON servers(country);
        CREATE INDEX IF NOT EXISTS ix_servers_source_id ON servers(source_id);
        CREATE INDEX IF NOT EXISTS ix_servers_last_seen_at ON servers(last_seen_at);
        CREATE INDEX IF NOT EXISTS ix_servers_is_favorite ON servers(is_favorite);

        INSERT OR IGNORE INTO schema_migrations(version, applied_at)
        VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
        """;
}
