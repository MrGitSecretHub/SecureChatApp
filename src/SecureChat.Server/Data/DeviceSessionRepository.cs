using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecureChat.Core.Contracts;
using SecureChat.Server.Services;

namespace SecureChat.Server.Data;

/// <summary>Серверная сессия устройства (строка UserSessions).</summary>
public sealed class UserSessionRecord
{
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public string DeviceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public long CreatedAtUnixMs { get; init; }
    public long LastSeenUnixMs { get; init; }
    public long? RevokedAtUnixMs { get; init; }
    public string RevokedReason { get; init; } = string.Empty;
}

/// <summary>Строка запроса QR-привязки устройства (DevicePairingRequests).</summary>
public sealed class DevicePairingRecord
{
    public required string Id { get; init; }
    public string EphemeralPublicKey { get; init; } = string.Empty;
    public byte[] PollSecretHash { get; init; } = Array.Empty<byte>();
    public string DeviceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public long CreatedAtUnixMs { get; init; }
    public long ExpiresAtUnixMs { get; init; }
    public string Status { get; init; } = PairingStatuses.Pending;
    public string? ApprovedByUserId { get; init; }
    public string? ApprovedSessionId { get; init; }
    public long? ApprovedAtUnixMs { get; init; }
    public long? ReadyAtUnixMs { get; init; }
    public string? BundleJson { get; init; }
}

public static class PairingStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Ready = "ready";
}

/// <summary>
/// Хранилище серверных сессий устройств и одноразовых QR-привязок в общей SQLite-БД.
/// Использует ленивую инициализацию схемы, поэтому безопасно создаётся и в тестах,
/// и как singleton в DI (Program.cs вызывает InitializeAsync на старте).
/// </summary>
public sealed class DeviceSessionRepository
{
    private const int SqliteConstraintError = 19;
    private const string SessionColumns = """
        Id, UserId, DeviceId, DeviceName, Platform, AppVersion,
        CreatedAtUnixMs, LastSeenUnixMs, RevokedAtUnixMs, RevokedReason
        """;
    private const string PairingColumns = """
        Id, EphemeralPublicKey, PollSecretHash, DeviceId, DeviceName, Platform, AppVersion,
        CreatedAtUnixMs, ExpiresAtUnixMs, Status, ApprovedByUserId, ApprovedSessionId,
        ApprovedAtUnixMs, ReadyAtUnixMs, BundleJson
        """;

    private readonly string _connectionString;
    private readonly ILogger<DeviceSessionRepository> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _initialized;

    public DeviceSessionRepository(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<DeviceSessionRepository> logger)
    {
        _logger = logger;

        var raw = configuration.GetConnectionString("Chat")
            ?? "Data Source=App_Data/securechat.db";

        var builder = new SqliteConnectionStringBuilder(raw);
        if (!Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = ServerDataPaths.ResolveDatabasePath(builder.DataSource, environment);
        }

        _connectionString = builder.ToString();
    }

    /// <summary>Конструктор для тестов/fallback-репозитория по готовой строке подключения.</summary>
    public DeviceSessionRepository(string connectionString, ILogger<DeviceSessionRepository> logger)
    {
        _logger = logger;
        var builder = new SqliteConnectionStringBuilder(connectionString);
        _connectionString = builder.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            var dataSource = new SqliteConnectionStringBuilder(_connectionString).DataSource;
            var directory = Path.GetDirectoryName(dataSource);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var schema = connection.CreateCommand())
            {
                schema.CommandText = """
                    PRAGMA journal_mode = WAL;
                    PRAGMA foreign_keys = ON;

                    CREATE TABLE IF NOT EXISTS UserSessions (
                        Id TEXT PRIMARY KEY,
                        UserId TEXT NOT NULL,
                        DeviceId TEXT NOT NULL DEFAULT '',
                        DeviceName TEXT NOT NULL DEFAULT '',
                        Platform TEXT NOT NULL DEFAULT '',
                        AppVersion TEXT NOT NULL DEFAULT '',
                        CreatedAtUnixMs INTEGER NOT NULL DEFAULT 0,
                        LastSeenUnixMs INTEGER NOT NULL DEFAULT 0,
                        RevokedAtUnixMs INTEGER NULL,
                        RevokedReason TEXT NOT NULL DEFAULT ''
                    );

                    CREATE TABLE IF NOT EXISTS DevicePairingRequests (
                        Id TEXT PRIMARY KEY,
                        EphemeralPublicKey TEXT NOT NULL,
                        PollSecretHash BLOB NOT NULL,
                        DeviceId TEXT NOT NULL DEFAULT '',
                        DeviceName TEXT NOT NULL DEFAULT '',
                        Platform TEXT NOT NULL DEFAULT '',
                        AppVersion TEXT NOT NULL DEFAULT '',
                        CreatedAtUnixMs INTEGER NOT NULL DEFAULT 0,
                        ExpiresAtUnixMs INTEGER NOT NULL DEFAULT 0,
                        Status TEXT NOT NULL DEFAULT 'pending',
                        ApprovedByUserId TEXT NULL,
                        ApprovedSessionId TEXT NULL,
                        ApprovedAtUnixMs INTEGER NULL,
                        ReadyAtUnixMs INTEGER NULL,
                        BundleJson TEXT NULL
                    );
                    """;
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }

            // Безопасная миграция: если таблицы были созданы ранней версией без
            // части колонок, добавляем недостающие до создания индексов.
            await EnsureColumnsAsync(connection, "UserSessions", new (string, string)[]
            {
                ("UserId", "TEXT NOT NULL DEFAULT ''"),
                ("DeviceId", "TEXT NOT NULL DEFAULT ''"),
                ("DeviceName", "TEXT NOT NULL DEFAULT ''"),
                ("Platform", "TEXT NOT NULL DEFAULT ''"),
                ("AppVersion", "TEXT NOT NULL DEFAULT ''"),
                ("CreatedAtUnixMs", "INTEGER NOT NULL DEFAULT 0"),
                ("LastSeenUnixMs", "INTEGER NOT NULL DEFAULT 0"),
                ("RevokedAtUnixMs", "INTEGER NULL"),
                ("RevokedReason", "TEXT NOT NULL DEFAULT ''")
            }, cancellationToken);

            await EnsureColumnsAsync(connection, "DevicePairingRequests", new (string, string)[]
            {
                ("EphemeralPublicKey", "TEXT NOT NULL DEFAULT ''"),
                ("PollSecretHash", "BLOB NOT NULL DEFAULT X''"),
                ("DeviceId", "TEXT NOT NULL DEFAULT ''"),
                ("DeviceName", "TEXT NOT NULL DEFAULT ''"),
                ("Platform", "TEXT NOT NULL DEFAULT ''"),
                ("AppVersion", "TEXT NOT NULL DEFAULT ''"),
                ("CreatedAtUnixMs", "INTEGER NOT NULL DEFAULT 0"),
                ("ExpiresAtUnixMs", "INTEGER NOT NULL DEFAULT 0"),
                ("Status", "TEXT NOT NULL DEFAULT 'pending'"),
                ("ApprovedByUserId", "TEXT NULL"),
                ("ApprovedSessionId", "TEXT NULL"),
                ("ApprovedAtUnixMs", "INTEGER NULL"),
                ("ReadyAtUnixMs", "INTEGER NULL"),
                ("BundleJson", "TEXT NULL")
            }, cancellationToken);

            await using (var indexes = connection.CreateCommand())
            {
                indexes.CommandText = """
                    CREATE INDEX IF NOT EXISTS IX_UserSessions_User
                        ON UserSessions (UserId, RevokedAtUnixMs, LastSeenUnixMs);
                    CREATE INDEX IF NOT EXISTS IX_UserSessions_UserDevice
                        ON UserSessions (UserId, DeviceId);
                    CREATE INDEX IF NOT EXISTS IX_DevicePairingRequests_Expires
                        ON DevicePairingRequests (ExpiresAtUnixMs);
                    CREATE INDEX IF NOT EXISTS IX_DevicePairingRequests_User
                        ON DevicePairingRequests (ApprovedByUserId);
                    """;
                await indexes.ExecuteNonQueryAsync(cancellationToken);
            }

            _initialized = true;
            _logger.LogInformation("Таблицы сессий и QR-привязок готовы: {DataSource}", dataSource);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static async Task EnsureColumnsAsync(
        SqliteConnection connection,
        string table,
        IReadOnlyList<(string Name, string Definition)> columns,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        foreach (var (name, definition) in columns)
        {
            if (existing.Contains(name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {name} {definition};";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (!_initialized)
        {
            await InitializeAsync(cancellationToken);
        }
    }

    // ============================================================
    // СЕССИИ УСТРОЙСТВ
    // ============================================================

    /// <summary>Создаёт новую активную сессию (всегда новую строку, даже для того же DeviceId).</summary>
    public async Task<UserSessionRecord> CreateSessionAsync(
        string userId,
        DeviceInfoDto? device,
        string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new ArgumentException("UserId обязателен.", nameof(userId));
        }

        await EnsureInitializedAsync(cancellationToken);
        var normalized = DeviceInfoNormalizer.Normalize(device);
        var id = string.IsNullOrWhiteSpace(sessionId)
            ? Guid.NewGuid().ToString("N")
            : sessionId.Trim();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            // Повторный вход на том же устройстве заменяет его прошлую сессию,
            // чтобы список устройств не копил дубли одного телефона/ПК.
            if (!string.IsNullOrEmpty(normalized.DeviceId))
            {
                await using var replace = connection.CreateCommand();
                replace.CommandText = """
                    UPDATE UserSessions
                    SET RevokedAtUnixMs = $now, RevokedReason = 'replaced'
                    WHERE UserId = $userId
                      AND DeviceId = $deviceId
                      AND RevokedAtUnixMs IS NULL;
                    """;
                replace.Parameters.AddWithValue("$now", now);
                replace.Parameters.AddWithValue("$userId", userId);
                replace.Parameters.AddWithValue("$deviceId", normalized.DeviceId);
                await replace.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO UserSessions
                    (Id, UserId, DeviceId, DeviceName, Platform, AppVersion,
                     CreatedAtUnixMs, LastSeenUnixMs, RevokedAtUnixMs, RevokedReason)
                VALUES
                    ($id, $userId, $deviceId, $deviceName, $platform, $appVersion,
                     $now, $now, NULL, '');
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$deviceId", normalized.DeviceId);
            command.Parameters.AddWithValue("$deviceName", normalized.DeviceName);
            command.Parameters.AddWithValue("$platform", normalized.Platform);
            command.Parameters.AddWithValue("$appVersion", normalized.AppVersion);
            command.Parameters.AddWithValue("$now", now);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }

        return new UserSessionRecord
        {
            Id = id,
            UserId = userId,
            DeviceId = normalized.DeviceId,
            DeviceName = normalized.DeviceName,
            Platform = normalized.Platform,
            AppVersion = normalized.AppVersion,
            CreatedAtUnixMs = now,
            LastSeenUnixMs = now
        };
    }

    public async Task<UserSessionRecord?> GetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        await EnsureInitializedAsync(cancellationToken);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SessionColumns} FROM UserSessions WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapSession(reader) : null;
    }

    /// <summary>Возвращает активную (не отозванную) сессию, принадлежащую пользователю.</summary>
    public async Task<UserSessionRecord?> GetActiveSessionAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        await EnsureInitializedAsync(cancellationToken);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {SessionColumns} FROM UserSessions
            WHERE Id = $id AND UserId = $userId AND RevokedAtUnixMs IS NULL
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$userId", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapSession(reader) : null;
    }

    /// <summary>Активные сессии пользователя, свежие сверху.</summary>
    public async Task<IReadOnlyList<UserSessionRecord>> ListActiveSessionsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Array.Empty<UserSessionRecord>();
        }

        await EnsureInitializedAsync(cancellationToken);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {SessionColumns} FROM UserSessions
            WHERE UserId = $userId AND RevokedAtUnixMs IS NULL
            ORDER BY LastSeenUnixMs DESC, CreatedAtUnixMs DESC, Id ASC;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        var result = new List<UserSessionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(MapSession(reader));
        }
        return result;
    }

    /// <summary>Отзывает конкретную активную сессию владельца. False — не найдена/чужая/уже отозвана.</summary>
    public async Task<bool> RevokeSessionAsync(
        string userId,
        string sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        await EnsureInitializedAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE UserSessions
                SET RevokedAtUnixMs = $now, RevokedReason = $reason
                WHERE Id = $id AND UserId = $userId AND RevokedAtUnixMs IS NULL;
                """;
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$reason", reason ?? string.Empty);
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$userId", userId);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Отзывает все активные сессии пользователя (опционально кроме одной).</summary>
    public async Task<int> RevokeAllSessionsAsync(
        string userId,
        string reason,
        string? exceptSessionId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return 0;
        }

        await EnsureInitializedAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = string.IsNullOrWhiteSpace(exceptSessionId)
                ? """
                  UPDATE UserSessions
                  SET RevokedAtUnixMs = $now, RevokedReason = $reason
                  WHERE UserId = $userId AND RevokedAtUnixMs IS NULL;
                  """
                : """
                  UPDATE UserSessions
                  SET RevokedAtUnixMs = $now, RevokedReason = $reason
                  WHERE UserId = $userId AND RevokedAtUnixMs IS NULL AND Id <> $exceptId;
                  """;
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$reason", reason ?? string.Empty);
            command.Parameters.AddWithValue("$userId", userId);
            if (!string.IsNullOrWhiteSpace(exceptSessionId))
            {
                command.Parameters.AddWithValue("$exceptId", exceptSessionId);
            }
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Обновляет LastSeenUnixMs не чаще, чем раз в minIntervalMs (защита от записи
    /// в БД на каждый HTTP-запрос с токеном).
    /// </summary>
    public async Task<bool> TouchSessionAsync(
        string sessionId,
        long nowUnixMs,
        long minIntervalMs = 15_000,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        await EnsureInitializedAsync(cancellationToken);
        var threshold = nowUnixMs - Math.Max(0, minIntervalMs);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE UserSessions
                SET LastSeenUnixMs = $now
                WHERE Id = $id
                  AND RevokedAtUnixMs IS NULL
                  AND LastSeenUnixMs <= $threshold;
                """;
            command.Parameters.AddWithValue("$now", nowUnixMs);
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$threshold", threshold);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ============================================================
    // QR-ПРИВЯЗКА УСТРОЙСТВ
    // ============================================================

    public async Task<DevicePairingRecord> CreatePairingAsync(
        DevicePairingCreateRequest request,
        string pairingId,
        byte[] pollSecretHash,
        long nowUnixMs,
        long expiresAtUnixMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(pollSecretHash);
        await EnsureInitializedAsync(cancellationToken);
        var normalized = DeviceInfoNormalizer.Normalize(request.Device);

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO DevicePairingRequests
                    (Id, EphemeralPublicKey, PollSecretHash,
                     DeviceId, DeviceName, Platform, AppVersion,
                     CreatedAtUnixMs, ExpiresAtUnixMs, Status,
                     ApprovedByUserId, ApprovedSessionId, ApprovedAtUnixMs, ReadyAtUnixMs, BundleJson)
                VALUES
                    ($id, $ephemeralKey, $hash,
                     $deviceId, $deviceName, $platform, $appVersion,
                     $now, $expires, $status,
                     NULL, NULL, NULL, NULL, NULL);
                """;
            command.Parameters.AddWithValue("$id", pairingId);
            command.Parameters.AddWithValue("$ephemeralKey", request.EphemeralPublicKey);
            command.Parameters.AddWithValue("$hash", pollSecretHash);
            command.Parameters.AddWithValue("$deviceId", normalized.DeviceId);
            command.Parameters.AddWithValue("$deviceName", normalized.DeviceName);
            command.Parameters.AddWithValue("$platform", normalized.Platform);
            command.Parameters.AddWithValue("$appVersion", normalized.AppVersion);
            command.Parameters.AddWithValue("$now", nowUnixMs);
            command.Parameters.AddWithValue("$expires", expiresAtUnixMs);
            command.Parameters.AddWithValue("$status", PairingStatuses.Pending);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }

        return new DevicePairingRecord
        {
            Id = pairingId,
            EphemeralPublicKey = request.EphemeralPublicKey,
            PollSecretHash = pollSecretHash,
            DeviceId = normalized.DeviceId,
            DeviceName = normalized.DeviceName,
            Platform = normalized.Platform,
            AppVersion = normalized.AppVersion,
            CreatedAtUnixMs = nowUnixMs,
            ExpiresAtUnixMs = expiresAtUnixMs,
            Status = PairingStatuses.Pending
        };
    }

    public async Task<DevicePairingRecord?> GetPairingAsync(
        string pairingId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pairingId))
        {
            return null;
        }

        await EnsureInitializedAsync(cancellationToken);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {PairingColumns} FROM DevicePairingRequests
            WHERE Id = $id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", pairingId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapPairing(reader) : null;
    }

    /// <summary>Атомарно переводит pending → approved; сессия в UserSessions ещё не создаётся.</summary>
    public async Task<bool> ApprovePairingAsync(
        string pairingId,
        string userId,
        string sessionId,
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE DevicePairingRequests
                SET Status = $approved,
                    ApprovedByUserId = $userId,
                    ApprovedSessionId = $sessionId,
                    ApprovedAtUnixMs = $now
                WHERE Id = $id
                  AND Status = $pending
                  AND ExpiresAtUnixMs > $now;
                """;
            command.Parameters.AddWithValue("$approved", PairingStatuses.Approved);
            command.Parameters.AddWithValue("$pending", PairingStatuses.Pending);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$sessionId", sessionId);
            command.Parameters.AddWithValue("$now", nowUnixMs);
            command.Parameters.AddWithValue("$id", pairingId);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Транзакция загрузки бандла: approved → ready и вставка UserSessions
    /// с ApprovedSessionId и метаданными из запроса привязки. Повторный вызов невозможен.
    /// </summary>
    public async Task<bool> TryStorePairingBundleAsync(
        string pairingId,
        string userId,
        string bundleJson,
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            DevicePairingRecord? row = null;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = (SqliteTransaction)transaction;
                select.CommandText = $"SELECT {PairingColumns} FROM DevicePairingRequests WHERE Id = $id LIMIT 1;";
                select.Parameters.AddWithValue("$id", pairingId);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    row = MapPairing(reader);
                }
            }

            if (row is null ||
                row.Status != PairingStatuses.Approved ||
                !string.Equals(row.ApprovedByUserId, userId, StringComparison.Ordinal) ||
                row.ExpiresAtUnixMs <= nowUnixMs ||
                string.IsNullOrWhiteSpace(row.ApprovedSessionId))
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await using (var update = connection.CreateCommand())
            {
                update.Transaction = (SqliteTransaction)transaction;
                update.CommandText = """
                    UPDATE DevicePairingRequests
                    SET Status = $ready,
                        BundleJson = $bundle,
                        ReadyAtUnixMs = $now
                    WHERE Id = $id
                      AND Status = $approved
                      AND ApprovedByUserId = $userId
                      AND ExpiresAtUnixMs > $now;
                    """;
                update.Parameters.AddWithValue("$ready", PairingStatuses.Ready);
                update.Parameters.AddWithValue("$approved", PairingStatuses.Approved);
                update.Parameters.AddWithValue("$bundle", bundleJson);
                update.Parameters.AddWithValue("$now", nowUnixMs);
                update.Parameters.AddWithValue("$id", pairingId);
                update.Parameters.AddWithValue("$userId", userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return false;
                }
            }

            try
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = (SqliteTransaction)transaction;
                insert.CommandText = """
                    INSERT INTO UserSessions
                        (Id, UserId, DeviceId, DeviceName, Platform, AppVersion,
                         CreatedAtUnixMs, LastSeenUnixMs, RevokedAtUnixMs, RevokedReason)
                    VALUES
                        ($id, $userId, $deviceId, $deviceName, $platform, $appVersion,
                         $now, $now, NULL, '');
                    """;
                insert.Parameters.AddWithValue("$id", row.ApprovedSessionId);
                insert.Parameters.AddWithValue("$userId", row.ApprovedByUserId);
                insert.Parameters.AddWithValue("$deviceId", row.DeviceId);
                insert.Parameters.AddWithValue("$deviceName", row.DeviceName);
                insert.Parameters.AddWithValue("$platform", row.Platform);
                insert.Parameters.AddWithValue("$appVersion", row.AppVersion);
                insert.Parameters.AddWithValue("$now", nowUnixMs);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteConstraintError)
            {
                _logger.LogWarning("Не удалось создать сессию привязки {SessionId}: уже существует", row.ApprovedSessionId);
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Атомарно забирает готовый бандл (ready): читает BundleJson и удаляет строку
    /// запроса. Возвращает null, если строки нет/не ready/просрочена/уже забрана.
    /// </summary>
    public async Task<DevicePairingRecord?> ClaimReadyPairingAsync(
        string pairingId,
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pairingId))
        {
            return null;
        }

        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            DevicePairingRecord? row = null;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = (SqliteTransaction)transaction;
                select.CommandText = $"""
                    SELECT {PairingColumns} FROM DevicePairingRequests
                    WHERE Id = $id
                      AND Status = $ready
                      AND ExpiresAtUnixMs > $now
                    LIMIT 1;
                    """;
                select.Parameters.AddWithValue("$id", pairingId);
                select.Parameters.AddWithValue("$ready", PairingStatuses.Ready);
                select.Parameters.AddWithValue("$now", nowUnixMs);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    row = MapPairing(reader);
                }
            }

            if (row is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }

            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = (SqliteTransaction)transaction;
                delete.CommandText = "DELETE FROM DevicePairingRequests WHERE Id = $id;";
                delete.Parameters.AddWithValue("$id", pairingId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return row;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Удаляет запрос привязки и связанную с ним сессию (если она уже была создана).</summary>
    public async Task<bool> DeletePairingAndSessionAsync(
        string pairingId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pairingId))
        {
            return false;
        }

        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            string? approvedSessionId = null;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = (SqliteTransaction)transaction;
                select.CommandText = "SELECT ApprovedSessionId FROM DevicePairingRequests WHERE Id = $id LIMIT 1;";
                select.Parameters.AddWithValue("$id", pairingId);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return false;
                }

                approvedSessionId = reader.IsDBNull(0) ? null : reader.GetString(0);
            }

            if (!string.IsNullOrWhiteSpace(approvedSessionId))
            {
                await using var deleteSession = connection.CreateCommand();
                deleteSession.Transaction = (SqliteTransaction)transaction;
                deleteSession.CommandText = "DELETE FROM UserSessions WHERE Id = $id;";
                deleteSession.Parameters.AddWithValue("$id", approvedSessionId);
                await deleteSession.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var deletePairing = connection.CreateCommand())
            {
                deletePairing.Transaction = (SqliteTransaction)transaction;
                deletePairing.CommandText = "DELETE FROM DevicePairingRequests WHERE Id = $id;";
                deletePairing.Parameters.AddWithValue("$id", pairingId);
                await deletePairing.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Удаляет просроченные запросы привязки и связанные с ними сессии
    /// (если сессия уже была вставлена). Возвращает id затронутых сессий для обрыва соединений.
    /// </summary>
    public async Task<IReadOnlyList<string>> PurgeExpiredPairingsAsync(
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            var sessionIds = new List<string>();
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = (SqliteTransaction)transaction;
                select.CommandText = """
                    SELECT ApprovedSessionId FROM DevicePairingRequests
                    WHERE ExpiresAtUnixMs <= $now
                      AND ApprovedSessionId IS NOT NULL
                      AND ApprovedSessionId <> '';
                    """;
                select.Parameters.AddWithValue("$now", nowUnixMs);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    sessionIds.Add(reader.GetString(0));
                }
            }

            if (sessionIds.Count > 0)
            {
                await using var deleteSessions = connection.CreateCommand();
                deleteSessions.Transaction = (SqliteTransaction)transaction;
                deleteSessions.CommandText = """
                    DELETE FROM UserSessions
                    WHERE Id IN (
                        SELECT ApprovedSessionId FROM DevicePairingRequests
                        WHERE ExpiresAtUnixMs <= $now
                          AND ApprovedSessionId IS NOT NULL
                          AND ApprovedSessionId <> ''
                    );
                    """;
                deleteSessions.Parameters.AddWithValue("$now", nowUnixMs);
                await deleteSessions.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var deletePairings = connection.CreateCommand())
            {
                deletePairings.Transaction = (SqliteTransaction)transaction;
                deletePairings.CommandText = "DELETE FROM DevicePairingRequests WHERE ExpiresAtUnixMs <= $now;";
                deletePairings.Parameters.AddWithValue("$now", nowUnixMs);
                await deletePairings.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return sessionIds.Distinct(StringComparer.Ordinal).ToList();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Отменяет привязки, одобренные пользователем (approved/ready), удаляя также
    /// созданные ими сессии. Возвращает id удалённых сессий для обрыва соединений.
    /// </summary>
    public async Task<IReadOnlyList<string>> CancelPairingsForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Array.Empty<string>();
        }

        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            var sessionIds = new List<string>();
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = (SqliteTransaction)transaction;
                select.CommandText = """
                    SELECT ApprovedSessionId FROM DevicePairingRequests
                    WHERE ApprovedByUserId = $userId
                      AND ApprovedSessionId IS NOT NULL
                      AND ApprovedSessionId <> '';
                    """;
                select.Parameters.AddWithValue("$userId", userId);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    sessionIds.Add(reader.GetString(0));
                }
            }

            foreach (var sessionId in sessionIds.Distinct(StringComparer.Ordinal))
            {
                await using var deleteSession = connection.CreateCommand();
                deleteSession.Transaction = (SqliteTransaction)transaction;
                deleteSession.CommandText = "DELETE FROM UserSessions WHERE Id = $id;";
                deleteSession.Parameters.AddWithValue("$id", sessionId);
                await deleteSession.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var deletePairings = connection.CreateCommand())
            {
                deletePairings.Transaction = (SqliteTransaction)transaction;
                deletePairings.CommandText = "DELETE FROM DevicePairingRequests WHERE ApprovedByUserId = $userId;";
                deletePairings.Parameters.AddWithValue("$userId", userId);
                await deletePairings.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return sessionIds.Distinct(StringComparer.Ordinal).ToList();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ============================================================
    // УДАЛЕНИЕ ДАННЫХ АККАУНТА
    // ============================================================

    /// <summary>
    /// Удаляет все сессии и привязки пользователя (явно, без расчёта на FK/каскады).
    /// Вызывается после успешного удаления пользователя из Users.
    /// </summary>
    public async Task DeleteAllForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            await using (var deletePairings = connection.CreateCommand())
            {
                deletePairings.Transaction = (SqliteTransaction)transaction;
                deletePairings.CommandText = """
                    DELETE FROM DevicePairingRequests
                    WHERE ApprovedByUserId = $userId
                       OR (ApprovedSessionId IS NOT NULL AND ApprovedSessionId IN (
                           SELECT Id FROM UserSessions WHERE UserId = $userId));
                    """;
                deletePairings.Parameters.AddWithValue("$userId", userId);
                await deletePairings.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var deleteSessions = connection.CreateCommand())
            {
                deleteSessions.Transaction = (SqliteTransaction)transaction;
                deleteSessions.CommandText = "DELETE FROM UserSessions WHERE UserId = $userId;";
                deleteSessions.Parameters.AddWithValue("$userId", userId);
                await deleteSessions.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static UserSessionRecord MapSession(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        UserId = reader.GetString(1),
        DeviceId = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
        DeviceName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
        Platform = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
        AppVersion = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
        CreatedAtUnixMs = reader.GetInt64(6),
        LastSeenUnixMs = reader.GetInt64(7),
        RevokedAtUnixMs = reader.IsDBNull(8) ? null : reader.GetInt64(8),
        RevokedReason = reader.IsDBNull(9) ? string.Empty : reader.GetString(9)
    };

    private static DevicePairingRecord MapPairing(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        EphemeralPublicKey = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
        PollSecretHash = reader.IsDBNull(2) ? Array.Empty<byte>() : (byte[])reader.GetValue(2),
        DeviceId = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
        DeviceName = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
        Platform = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
        AppVersion = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
        CreatedAtUnixMs = reader.GetInt64(7),
        ExpiresAtUnixMs = reader.GetInt64(8),
        Status = reader.IsDBNull(9) ? PairingStatuses.Pending : reader.GetString(9),
        ApprovedByUserId = reader.IsDBNull(10) ? null : reader.GetString(10),
        ApprovedSessionId = reader.IsDBNull(11) ? null : reader.GetString(11),
        ApprovedAtUnixMs = reader.IsDBNull(12) ? null : reader.GetInt64(12),
        ReadyAtUnixMs = reader.IsDBNull(13) ? null : reader.GetInt64(13),
        BundleJson = reader.IsDBNull(14) ? null : reader.GetString(14)
    };
}
