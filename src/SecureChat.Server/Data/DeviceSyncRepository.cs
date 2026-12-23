using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Data;

/// <summary>
/// Журнал событий синхронизации устройств (SyncEvents) и метаданные контактов
/// (ContactMeta) в общей SQLite-БД. Сервер хранит только шифротекст payload.
/// Схема создаётся лениво; в Program.cs InitializeAsync вызывается на старте.
/// </summary>
public sealed class DeviceSyncRepository
{
    /// <summary>Срок хранения событий журнала — 30 дней.</summary>
    public const long EventRetentionMs = 30L * 24 * 60 * 60 * 1000;
    public const int MinEventsLimit = 1;
    public const int MaxEventsLimit = 500;

    private readonly string _connectionString;
    private readonly ILogger<DeviceSyncRepository> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _initialized;

    public DeviceSyncRepository(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<DeviceSyncRepository> logger)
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
    public DeviceSyncRepository(string connectionString, ILogger<DeviceSyncRepository> logger)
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

                    CREATE TABLE IF NOT EXISTS SyncEvents (
                        Seq INTEGER PRIMARY KEY AUTOINCREMENT,
                        UserId TEXT NOT NULL,
                        EventId TEXT NOT NULL,
                        Kind TEXT NOT NULL,
                        Payload TEXT NOT NULL,
                        CreatedAtUnixMs INTEGER NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS ContactMeta (
                        UserId TEXT PRIMARY KEY,
                        Payload TEXT NOT NULL,
                        UpdatedAtUnixMs INTEGER NOT NULL
                    );

                    CREATE INDEX IF NOT EXISTS IX_SyncEvents_User_Seq
                        ON SyncEvents (UserId, Seq);
                    """;
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }

            // Заодно подчищаем просроченные события при старте.
            await PruneCoreAsync(
                connection,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - EventRetentionMs,
                cancellationToken);

            _initialized = true;
            _logger.LogInformation("Таблицы синхронизации устройств готовы: {DataSource}", dataSource);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private Task EnsureInitializedAsync(CancellationToken cancellationToken) =>
        _initialized ? Task.CompletedTask : InitializeAsync(cancellationToken);

    /// <summary>Добавляет событие в журнал пользователя и возвращает его Seq.</summary>
    public Task<long> AddEventAsync(
        string userId,
        string eventId,
        string kind,
        string payload,
        CancellationToken cancellationToken = default) =>
        AddEventAsync(
            userId,
            eventId,
            kind,
            payload,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            cancellationToken);

    /// <summary>Добавляет событие с явной меткой времени (для тестов/миграций).</summary>
    public async Task<long> AddEventAsync(
        string userId,
        string eventId,
        string kind,
        string payload,
        long createdAtUnixMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(payload);

        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            // Удаляем события старше 30 дней до вставки нового.
            await PruneCoreAsync(
                connection,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - EventRetentionMs,
                cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SyncEvents (UserId, EventId, Kind, Payload, CreatedAtUnixMs)
                VALUES ($userId, $eventId, $kind, $payload, $createdAt)
                RETURNING Seq;
                """;
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$eventId", eventId);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$createdAt", createdAtUnixMs);

            var scalar = await command.ExecuteScalarAsync(cancellationToken);
            return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>События пользователя с Seq &gt; afterSeq по возрастанию Seq.</summary>
    public async Task<List<SyncEventDto>> GetEventsAsync(
        string userId,
        long afterSeq,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await EnsureInitializedAsync(cancellationToken);

        if (afterSeq < 0)
        {
            afterSeq = 0;
        }

        limit = Math.Clamp(limit, MinEventsLimit, MaxEventsLimit);

        var events = new List<SyncEventDto>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Seq, EventId, Kind, Payload, CreatedAtUnixMs
            FROM SyncEvents
            WHERE UserId = $userId AND Seq > $afterSeq
            ORDER BY Seq ASC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$afterSeq", afterSeq);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(new SyncEventDto
            {
                Seq = reader.GetInt64(0),
                EventId = reader.GetString(1),
                Kind = reader.GetString(2),
                Payload = reader.GetString(3),
                CreatedAtUnixMs = reader.GetInt64(4)
            });
        }

        return events;
    }

    /// <summary>Последний Seq пользователя или 0, если событий нет.</summary>
    public async Task<long> GetLatestSeqAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await EnsureInitializedAsync(cancellationToken);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COALESCE(MAX(Seq), 0) FROM SyncEvents WHERE UserId = $userId;";
        command.Parameters.AddWithValue("$userId", userId);

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        return scalar is null or DBNull
            ? 0
            : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    /// <summary>Удаляет события пользователя старше указанного возраста.</summary>
    public Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default) =>
        PruneOlderThanAsync(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - EventRetentionMs,
            cancellationToken);

    /// <summary>Удаляет события с CreatedAtUnixMs &lt; cutoffUnixMs (все пользователи).</summary>
    public async Task<int> PruneOlderThanAsync(
        long cutoffUnixMs,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            return await PruneCoreAsync(connection, cutoffUnixMs, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<int> PruneCoreAsync(
        SqliteConnection connection,
        long cutoffUnixMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM SyncEvents WHERE CreatedAtUnixMs < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", cutoffUnixMs);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Метаданные контактов пользователя или null.</summary>
    public async Task<ContactMetaRecord?> GetContactMetaAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await EnsureInitializedAsync(cancellationToken);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT Payload, UpdatedAtUnixMs FROM ContactMeta WHERE UserId = $userId;";
        command.Parameters.AddWithValue("$userId", userId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new ContactMetaRecord
        {
            Payload = reader.GetString(0),
            UpdatedAtUnixMs = reader.GetInt64(1)
        };
    }

    /// <summary>Создаёт или обновляет метаданные контактов пользователя.</summary>
    public async Task<ContactMetaRecord> PutContactMetaAsync(
        string userId,
        string payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(payload);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ContactMeta (UserId, Payload, UpdatedAtUnixMs)
                VALUES ($userId, $payload, $updatedAt)
                ON CONFLICT(UserId) DO UPDATE SET
                    Payload = excluded.Payload,
                    UpdatedAtUnixMs = excluded.UpdatedAtUnixMs;
                """;
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$updatedAt", now);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }

        return new ContactMetaRecord
        {
            Payload = payload,
            UpdatedAtUnixMs = now
        };
    }

    public async Task<bool> DeleteContactMetaAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM ContactMeta WHERE UserId = $userId;";
            command.Parameters.AddWithValue("$userId", userId);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
