using System.Globalization;
using Microsoft.Data.Sqlite;
using VpnClient.Core.Checking;
using VpnClient.Core.Security;

namespace VpnClient.Core.Persistence;

public sealed class SqliteServerCheckRepository : IServerCheckRepository, IDisposable
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteServerCheckRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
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

            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, SchemaSql, cancellationToken).ConfigureAwait(false);
            await EnsureSchemaColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA user_version=4;", cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AddResultAsync(CheckResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        await AddResultsAsync([result], cancellationToken).ConfigureAwait(false);
    }

    public async Task AddResultsAsync(IEnumerable<CheckResult> results, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        var resultList = results.ToList();
        if (resultList.Count == 0)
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

            foreach (var result in resultList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentException.ThrowIfNullOrWhiteSpace(result.ServerId);

                // Checks for removed servers are intentionally discarded; FK would reject them anyway.
                if (!await ServerExistsAsync(connection, sqliteTransaction, result.ServerId, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                var normalized = result.WithoutMetricsOnFailure();
                var safeError = normalized.ErrorSanitized is null ? null : SensitiveDataSanitizer.Sanitize(normalized.ErrorSanitized);
                var checkedAt = FormatTimestamp(normalized.CheckedAt);

                await using (var history = connection.CreateCommand())
                {
                    history.Transaction = sqliteTransaction;
                    history.CommandText =
                        """
                        INSERT INTO check_history (
                            server_id, checked_at, tcp_connected, proxy_http204_connected, success,
                            tcp_latency_ms, proxy_latency_ms, latency_ms, connect_ms, first_byte_ms,
                            download_kbps, upload_kbps, speed_measured_at, jitter_ms, probe_count, probe_success_count,
                            http_status, failure_kind, error_sanitized)
                        VALUES (
                            @server_id, @checked_at, @tcp_connected, @proxy_http204_connected, @success,
                            @tcp_latency_ms, @proxy_latency_ms, @latency_ms, @connect_ms, @first_byte_ms,
                            @download_kbps, @upload_kbps, @speed_measured_at, @jitter_ms, @probe_count, @probe_success_count,
                            @http_status, @failure_kind, @error_sanitized);
                        """;
                    AddCommonParameters(history, normalized, checkedAt, safeError);
                    await history.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using (var latest = connection.CreateCommand())
                {
                    latest.Transaction = sqliteTransaction;
                    latest.CommandText =
                        """
                        INSERT INTO checks (
                            server_id, checked_at, tcp_connected, proxy_http204_connected, success,
                            tcp_latency_ms, proxy_latency_ms, latency_ms, connect_ms, first_byte_ms,
                            download_kbps, upload_kbps, speed_measured_at, jitter_ms, probe_count, probe_success_count,
                            http_status, failure_kind, error_sanitized)
                        VALUES (
                            @server_id, @checked_at, @tcp_connected, @proxy_http204_connected, @success,
                            @tcp_latency_ms, @proxy_latency_ms, @latency_ms, @connect_ms, @first_byte_ms,
                            @download_kbps, @upload_kbps, @speed_measured_at, @jitter_ms, @probe_count, @probe_success_count,
                            @http_status, @failure_kind, @error_sanitized)
                        ON CONFLICT(server_id) DO UPDATE SET
                            checked_at=excluded.checked_at,
                            tcp_connected=excluded.tcp_connected,
                            proxy_http204_connected=excluded.proxy_http204_connected,
                            success=excluded.success,
                            tcp_latency_ms=excluded.tcp_latency_ms,
                            proxy_latency_ms=excluded.proxy_latency_ms,
                            latency_ms=excluded.latency_ms,
                            connect_ms=excluded.connect_ms,
                            first_byte_ms=excluded.first_byte_ms,
                            download_kbps=CASE
                                WHEN excluded.success=1 AND excluded.download_kbps IS NULL AND excluded.upload_kbps IS NULL
                                THEN download_kbps ELSE excluded.download_kbps END,
                            upload_kbps=CASE
                                WHEN excluded.success=1 AND excluded.download_kbps IS NULL AND excluded.upload_kbps IS NULL
                                THEN upload_kbps ELSE excluded.upload_kbps END,
                            speed_measured_at=CASE
                                WHEN excluded.success=1 AND excluded.download_kbps IS NULL AND excluded.upload_kbps IS NULL
                                THEN speed_measured_at ELSE excluded.speed_measured_at END,
                            jitter_ms=excluded.jitter_ms,
                            probe_count=excluded.probe_count,
                            probe_success_count=excluded.probe_success_count,
                            http_status=excluded.http_status,
                            failure_kind=excluded.failure_kind,
                            error_sanitized=excluded.error_sanitized;
                        """;
                    AddCommonParameters(latest, normalized, checkedAt, safeError);
                    await latest.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using (var server = connection.CreateCommand())
                {
                    server.Transaction = sqliteTransaction;
                    server.CommandText =
                        """
                        UPDATE servers SET
                            last_checked_at=@checked_at,
                            last_success_at=CASE WHEN @success=1 THEN @checked_at ELSE last_success_at END,
                            last_failure_at=CASE WHEN @success=0 THEN @checked_at ELSE last_failure_at END,
                            last_error=@last_error
                        WHERE id=@server_id;
                        """;
                    server.Parameters.AddWithValue("@checked_at", checkedAt);
                    server.Parameters.AddWithValue("@success", normalized.Success ? 1 : 0);
                    server.Parameters.AddWithValue("@server_id", normalized.ServerId);
                    server.Parameters.AddWithValue("@last_error", normalized.Success ? DBNull.Value : safeError is null ? DBNull.Value : safeError);
                    await server.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CheckResult>> GetRecentResultsAsync(string serverId, int limit = 50, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT * FROM check_history
                WHERE server_id=@server_id
                ORDER BY checked_at DESC, id DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@server_id", serverId);
            command.Parameters.AddWithValue("@limit", limit);
            var results = new List<CheckResult>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(ReadResult(reader));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<CheckResult>>> GetRecentResultsForServersAsync(
        IReadOnlyCollection<string> serverIds,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serverIds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var requestedIds = new HashSet<string>(serverIds, StringComparer.OrdinalIgnoreCase);
        var results = new Dictionary<string, IReadOnlyList<CheckResult>>(StringComparer.OrdinalIgnoreCase);
        if (requestedIds.Count == 0)
        {
            return results;
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT server_id, checked_at, tcp_connected, proxy_http204_connected, success,
                       tcp_latency_ms, proxy_latency_ms, latency_ms, connect_ms, first_byte_ms,
                       download_kbps, upload_kbps, speed_measured_at, jitter_ms, probe_count, probe_success_count,
                       http_status, failure_kind, error_sanitized
                FROM (
                    SELECT *,
                           ROW_NUMBER() OVER (
                               PARTITION BY server_id
                               ORDER BY checked_at DESC, id DESC
                           ) AS history_rank
                    FROM check_history
                )
                WHERE history_rank <= @limit
                ORDER BY server_id, checked_at DESC, id DESC;
                """;
            command.Parameters.AddWithValue("@limit", limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var result = ReadResult(reader);
                if (!requestedIds.Contains(result.ServerId))
                {
                    continue;
                }

                if (!results.TryGetValue(result.ServerId, out var history))
                {
                    history = new List<CheckResult>();
                    results[result.ServerId] = history;
                }

                ((List<CheckResult>)history).Add(result);
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CheckResult>> GetLatestResultsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM checks ORDER BY checked_at DESC";
            var results = new List<CheckResult>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(ReadResult(reader));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> PruneHistoryAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM check_history WHERE checked_at < @older_than";
            command.Parameters.AddWithValue("@older_than", FormatTimestamp(olderThan));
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

    private static async Task<bool> ServerExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string serverId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM servers WHERE id=@id";
        command.Parameters.AddWithValue("@id", serverId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is not null;
    }

    private static void AddCommonParameters(SqliteCommand command, CheckResult result, string checkedAt, string? safeError)
    {
        command.Parameters.AddWithValue("@server_id", result.ServerId);
        command.Parameters.AddWithValue("@checked_at", checkedAt);
        command.Parameters.AddWithValue("@tcp_connected", result.TcpConnected ? 1 : 0);
        command.Parameters.AddWithValue("@proxy_http204_connected", result.ProxyHttp204Connected ? 1 : 0);
        command.Parameters.AddWithValue("@success", result.Success ? 1 : 0);
        AddNullableInt(command, "@tcp_latency_ms", result.TcpLatencyMs);
        AddNullableInt(command, "@proxy_latency_ms", result.ProxyLatencyMs);
        AddNullableInt(command, "@latency_ms", result.LatencyMs);
        AddNullableInt(command, "@connect_ms", result.ConnectMs);
        AddNullableInt(command, "@first_byte_ms", result.FirstByteMs);
        AddNullableDouble(command, "@download_kbps", result.DownloadKbps);
        AddNullableDouble(command, "@upload_kbps", result.UploadKbps);
        AddNullableText(command, "@speed_measured_at", result.SpeedMeasuredAt is null ? null : FormatTimestamp(result.SpeedMeasuredAt.Value));
        AddNullableDouble(command, "@jitter_ms", result.JitterMs);
        AddNullableInt(command, "@probe_count", result.ProbeCount);
        AddNullableInt(command, "@probe_success_count", result.ProbeSuccessCount);
        AddNullableInt(command, "@http_status", result.HttpStatus);
        command.Parameters.AddWithValue("@failure_kind", result.FailureKind.ToString());
        command.Parameters.AddWithValue("@error_sanitized", safeError is null ? DBNull.Value : safeError);
    }

    private static void AddNullableInt(SqliteCommand command, string name, int? value)
    {
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value.Value);
    }

    private static void AddNullableDouble(SqliteCommand command, string name, double? value)
    {
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value.Value);
    }

    private static void AddNullableText(SqliteCommand command, string name, string? value)
    {
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value);
    }

    private static CheckResult ReadResult(SqliteDataReader reader)
    {
        return new CheckResult
        {
            ServerId = reader.GetString(reader.GetOrdinal("server_id")),
            CheckedAt = ParseTimestamp(ReadString(reader, "checked_at")) ?? DateTimeOffset.UtcNow,
            TcpConnected = reader.GetInt32(reader.GetOrdinal("tcp_connected")) == 1,
            ProxyHttp204Connected = reader.GetInt32(reader.GetOrdinal("proxy_http204_connected")) == 1,
            Success = reader.GetInt32(reader.GetOrdinal("success")) == 1,
            TcpLatencyMs = ReadNullableInt(reader, "tcp_latency_ms"),
            ProxyLatencyMs = ReadNullableInt(reader, "proxy_latency_ms"),
            LatencyMs = ReadNullableInt(reader, "latency_ms"),
            ConnectMs = ReadNullableInt(reader, "connect_ms"),
            FirstByteMs = ReadNullableInt(reader, "first_byte_ms"),
            DownloadKbps = ReadNullableDouble(reader, "download_kbps"),
            UploadKbps = ReadNullableDouble(reader, "upload_kbps"),
            SpeedMeasuredAt = ParseTimestamp(ReadNullableString(reader, "speed_measured_at")),
            JitterMs = ReadNullableDouble(reader, "jitter_ms"),
            ProbeCount = ReadNullableInt(reader, "probe_count"),
            ProbeSuccessCount = ReadNullableInt(reader, "probe_success_count"),
            HttpStatus = ReadNullableInt(reader, "http_status"),
            FailureKind = Enum.TryParse<CheckFailureKind>(ReadString(reader, "failure_kind", nameof(CheckFailureKind.None)), out var kind)
                ? kind
                : CheckFailureKind.RequestFailed,
            ErrorSanitized = ReadNullableString(reader, "error_sanitized"),
        }.WithoutMetricsOnFailure();
    }

    private static int? ReadNullableInt(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static double? ReadNullableDouble(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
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

    private const string SchemaSql =
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            applied_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS checks (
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
            speed_measured_at TEXT NULL,
            jitter_ms REAL NULL,
            probe_count INTEGER NULL,
            probe_success_count INTEGER NULL,
            http_status INTEGER NULL,
            failure_kind TEXT NOT NULL DEFAULT 'None',
            error_sanitized TEXT NULL,
            FOREIGN KEY(server_id) REFERENCES servers(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS check_history (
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
            speed_measured_at TEXT NULL,
            jitter_ms REAL NULL,
            probe_count INTEGER NULL,
            probe_success_count INTEGER NULL,
            http_status INTEGER NULL,
            failure_kind TEXT NOT NULL DEFAULT 'None',
            error_sanitized TEXT NULL,
            FOREIGN KEY(server_id) REFERENCES servers(id) ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS ix_check_history_server_checked ON check_history(server_id, checked_at DESC);
        CREATE INDEX IF NOT EXISTS ix_check_history_checked_at ON check_history(checked_at);
        CREATE INDEX IF NOT EXISTS ix_checks_success ON checks(success);

        INSERT OR IGNORE INTO schema_migrations(version, applied_at)
        VALUES (2, strftime('%Y-%m-%dT%H:%M:%fZ','now'));

        INSERT OR IGNORE INTO schema_migrations(version, applied_at)
        VALUES (3, strftime('%Y-%m-%dT%H:%M:%fZ','now'));

        INSERT OR IGNORE INTO schema_migrations(version, applied_at)
        VALUES (4, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
        """;

    private static async Task EnsureSchemaColumnsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await EnsureColumnAsync(connection, "checks", "probe_count", "INTEGER NULL", cancellationToken).ConfigureAwait(false);
        await EnsureColumnAsync(connection, "checks", "probe_success_count", "INTEGER NULL", cancellationToken).ConfigureAwait(false);
        await EnsureColumnAsync(connection, "checks", "speed_measured_at", "TEXT NULL", cancellationToken).ConfigureAwait(false);
        await EnsureColumnAsync(connection, "check_history", "probe_count", "INTEGER NULL", cancellationToken).ConfigureAwait(false);
        await EnsureColumnAsync(connection, "check_history", "probe_success_count", "INTEGER NULL", cancellationToken).ConfigureAwait(false);
        await EnsureColumnAsync(connection, "check_history", "speed_measured_at", "TEXT NULL", cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        string table,
        string column,
        string definition,
        CancellationToken cancellationToken)
    {
        if (await ColumnExistsAsync(connection, table, column, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await ExecuteAsync(connection, $"ALTER TABLE {table} ADD COLUMN {column} {definition};", cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ColumnExistsAsync(
        SqliteConnection connection,
        string table,
        string column,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = table == "checks" ? "PRAGMA table_info(checks);" : "PRAGMA table_info(check_history);";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
