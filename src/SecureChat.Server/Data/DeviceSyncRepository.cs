using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecureChat.Core.Contracts;
using SecureChat.Core.Serialization;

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

    /// <summary>Минимальный интервал между фоновыми проверками истечения TTL сообщений.</summary>
    public const long MessageExpiryCleanupIntervalMs = 60_000;
    private const int ExpiryScanBatchSize = 1000;

    private readonly string _connectionString;
    private readonly ILogger<DeviceSyncRepository> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _expiryLock = new(1, 1);
    private volatile bool _initialized;
    private long _lastMessageExpiryCleanupUnixMs;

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

                    CREATE TABLE IF NOT EXISTS DeviceState (
                        UserId          TEXT NOT NULL,
                        DeviceId        TEXT NOT NULL,
                        Kind            TEXT NOT NULL DEFAULT 'state',
                        Payload         TEXT NOT NULL,
                        UpdatedAtUnixMs INTEGER NOT NULL,
                        PRIMARY KEY (UserId, DeviceId, Kind)
                    );

                    CREATE INDEX IF NOT EXISTS IX_SyncEvents_User_Seq
                        ON SyncEvents (UserId, Seq);

                    CREATE INDEX IF NOT EXISTS IX_DeviceState_User_Updated
                        ON DeviceState (UserId, UpdatedAtUnixMs);
                    """;
                await schema.ExecuteNonQueryAsync(cancellationToken);
            }

            await EnsureAuxiliarySchemaAsync(connection, cancellationToken);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // Заодно подчищаем просроченные события и сообщения при старте.
            await PruneCoreAsync(
                connection,
                now - EventRetentionMs,
                cancellationToken);
            await PurgeExpiredMessagesCoreAsync(connection, now, cancellationToken);
            Interlocked.Exchange(ref _lastMessageExpiryCleanupUnixMs, now);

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

    /// <summary>
    /// Дополнительные индексы/триггеры в уже существующих таблицах ChatRepository.
    /// Создаются только если таблицы присутствуют, чтобы репозиторий работал
    /// и автономно в тестах.
    /// </summary>
    private async Task EnsureAuxiliarySchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                tables.Add(reader.GetString(0));
            }
        }

        if (tables.Contains("Messages"))
        {
            await using var index = connection.CreateCommand();
            index.CommandText =
                "CREATE INDEX IF NOT EXISTS IX_Messages_ExpireAtUnixMs ON Messages (ExpireAtUnixMs);";
            await index.ExecuteNonQueryAsync(cancellationToken);
        }

        if (tables.Contains("Users"))
        {
            // Удаление аккаунта в ChatRepository не знает о DeviceState —
            // подчищаем записи устройств через триггер SQLite.
            await using var trigger = connection.CreateCommand();
            trigger.CommandText = """
                CREATE TRIGGER IF NOT EXISTS TRG_Users_Delete_DeviceState
                AFTER DELETE ON Users
                BEGIN
                    DELETE FROM DeviceState WHERE UserId = OLD.Id;
                END;
                """;
            await trigger.ExecuteNonQueryAsync(cancellationToken);
        }
    }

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

    /// <summary>Удаляет события пользователя старше указанного возраста и истёкшие сообщения.</summary>
    public async Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - EventRetentionMs;
        await EnforceMessageExpiryAsync(cancellationToken);
        return await PruneOlderThanAsync(cutoff, cancellationToken);
    }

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

    // ================================================================
    // ПЕРЕДАТЧИКИ СОСТОЯНИЯ МЕЖДУ СВОИМИ УСТРОЙСТВАМИ (ТОЛЬКО ШИФРОТЕКСТ)
    // ================================================================

    /// <summary>Состояние одного устройства аккаунта (сервер видит только SCSYNC1:...).</summary>
    public async Task<List<DeviceStateRecord>> GetDeviceStatesAsync(
        string userId,
        long afterUnixMs = 0,
        int limit = MaxEventsLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await EnsureInitializedAsync(cancellationToken);

        if (afterUnixMs < 0) afterUnixMs = 0;
        limit = Math.Clamp(limit, MinEventsLimit, MaxEventsLimit);

        var records = new List<DeviceStateRecord>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DeviceId, Kind, Payload, UpdatedAtUnixMs
            FROM DeviceState
            WHERE UserId = $userId AND UpdatedAtUnixMs > $after
            ORDER BY UpdatedAtUnixMs ASC, DeviceId ASC, Kind ASC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$after", afterUnixMs);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            records.Add(new DeviceStateRecord
            {
                DeviceId = reader.GetString(0),
                Kind = reader.GetString(1),
                Payload = reader.GetString(2),
                UpdatedAtUnixMs = reader.GetInt64(3)
            });
        }

        return records;
    }

    /// <summary>Состояние конкретного устройства и вида или null.</summary>
    public async Task<DeviceStateRecord?> GetDeviceStateAsync(
        string userId,
        string deviceId,
        string kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        await EnsureInitializedAsync(cancellationToken);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DeviceId, Kind, Payload, UpdatedAtUnixMs
            FROM DeviceState
            WHERE UserId = $userId AND DeviceId = $deviceId AND Kind = $kind;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$deviceId", deviceId);
        command.Parameters.AddWithValue("$kind", kind);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new DeviceStateRecord
        {
            DeviceId = reader.GetString(0),
            Kind = reader.GetString(1),
            Payload = reader.GetString(2),
            UpdatedAtUnixMs = reader.GetInt64(3)
        };
    }

    /// <summary>Создаёт или обновляет зашифрованное состояние устройства.</summary>
    public async Task<DeviceStateRecord> PutDeviceStateAsync(
        string userId,
        string deviceId,
        string kind,
        string payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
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
                INSERT INTO DeviceState (UserId, DeviceId, Kind, Payload, UpdatedAtUnixMs)
                VALUES ($userId, $deviceId, $kind, $payload, $updatedAt)
                ON CONFLICT(UserId, DeviceId, Kind) DO UPDATE SET
                    Payload = excluded.Payload,
                    UpdatedAtUnixMs = excluded.UpdatedAtUnixMs;
                """;
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$deviceId", deviceId);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$updatedAt", now);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }

        return new DeviceStateRecord
        {
            DeviceId = deviceId,
            Kind = kind,
            Payload = payload,
            UpdatedAtUnixMs = now
        };
    }

    public async Task<bool> DeleteDeviceStateAsync(
        string userId,
        string deviceId,
        string kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM DeviceState WHERE UserId = $userId AND DeviceId = $deviceId AND Kind = $kind;";
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$deviceId", deviceId);
            command.Parameters.AddWithValue("$kind", kind);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ================================================================
    // СЕРВЕРНОЕ ПРИМЕНЕНИЕ TTL / ИСЧЕЗАЮЩИХ СООБЩЕНИЙ
    // ================================================================

    /// <summary>
    /// Выполняет очистку истёкших сообщений не чаще раза в минуту
    /// (opportunistic cleanup при запросах синхронизации).
    /// </summary>
    public async Task<int> EnforceMessageExpiryAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var last = Interlocked.Read(ref _lastMessageExpiryCleanupUnixMs);
        if (now - last < MessageExpiryCleanupIntervalMs)
        {
            return 0;
        }

        if (!await _expiryLock.WaitAsync(0, cancellationToken))
        {
            return 0;
        }

        try
        {
            last = Interlocked.Read(ref _lastMessageExpiryCleanupUnixMs);
            if (now - last < MessageExpiryCleanupIntervalMs)
            {
                return 0;
            }

            var deleted = await PurgeExpiredMessagesAsync(now, cancellationToken);
            Interlocked.Exchange(ref _lastMessageExpiryCleanupUnixMs, now);
            return deleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Не удалось применить TTL сообщений.");
            return 0;
        }
        finally
        {
            _expiryLock.Release();
        }
    }

    /// <summary>
    /// Удаляет из ретрансляционной таблицы Messages все конверты, срок жизни
    /// которых (ExpireAtUnixMs в колонке или в JSON-конверте) уже истёк.
    /// Резервные копии истории и автоархив в файлах не затрагиваются.
    /// </summary>
    public async Task<int> PurgeExpiredMessagesAsync(
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            return await PurgeExpiredMessagesCoreAsync(connection, nowUnixMs, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<int> PurgeExpiredMessagesCoreAsync(
        SqliteConnection connection,
        long nowUnixMs,
        CancellationToken cancellationToken)
    {
        // Таблица Messages создаётся ChatRepository; при автономном использовании
        // репозитория в тестах её может не быть.
        await using (var exists = connection.CreateCommand())
        {
            exists.CommandText =
                "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'Messages';";
            if (await exists.ExecuteScalarAsync(cancellationToken) is null)
            {
                return 0;
            }
        }

        var expiredIds = new List<string>();
        long lastRowId = 0;

        while (true)
        {
            List<(long RowId, string Id, long ColumnExpire, string Envelope)> batch;
            await using (var select = connection.CreateCommand())
            {
                select.CommandText = """
                    SELECT rowid, Id, ExpireAtUnixMs, Envelope
                    FROM Messages
                    WHERE rowid > $lastRowId
                    ORDER BY rowid ASC
                    LIMIT $limit;
                    """;
                select.Parameters.AddWithValue("$lastRowId", lastRowId);
                select.Parameters.AddWithValue("$limit", ExpiryScanBatchSize);

                batch = new List<(long, string, long, string)>();
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    batch.Add((
                        reader.GetInt64(0),
                        reader.GetString(1),
                        reader.GetInt64(2),
                        reader.GetString(3)));
                }
            }

            if (batch.Count == 0)
            {
                break;
            }

            lastRowId = batch[^1].RowId;
            foreach (var (_, id, columnExpire, envelope) in batch)
            {
                var expireAt = columnExpire > 0
                    ? columnExpire
                    : TryGetExpireAtUnixMs(envelope);
                if (expireAt > 0 && expireAt <= nowUnixMs)
                {
                    expiredIds.Add(id);
                }
            }
        }

        if (expiredIds.Count == 0)
        {
            return 0;
        }

        var deleted = 0;
        for (var offset = 0; offset < expiredIds.Count; offset += 400)
        {
            var slice = expiredIds.Skip(offset).Take(400).ToArray();
            var names = slice.Select((_, i) => $"$id{i}").ToArray();
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"DELETE FROM Messages WHERE Id IN ({string.Join(", ", names)});";
            for (var i = 0; i < slice.Length; i++)
            {
                command.Parameters.AddWithValue(names[i], slice[i]);
            }

            deleted += await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (deleted > 0)
        {
            _logger.LogInformation("Удалено истёкших сообщений: {Count}", deleted);
        }

        return deleted;
    }

    /// <summary>
    /// Читает metadata-поле ExpireAtUnixMs из зашифрованного конверта,
    /// не раскрывая содержимое полезной нагрузки. 0 — срок не задан.
    /// </summary>
    public static long TryGetExpireAtUnixMs(string envelopeJson)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson) ||
            !envelopeJson.Contains("expireAtUnixMs", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        try
        {
            var envelope = ChatJson.Deserialize<EncryptedEnvelope>(envelopeJson);
            return envelope.ExpireAtUnixMs ?? 0;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return 0;
        }
    }
}

/// <summary>Зашифрованное состояние одного устройства (только opaque payload).</summary>
public sealed class DeviceStateRecord
{
    public string DeviceId { get; set; } = string.Empty;
    public string Kind { get; set; } = "state";
    public string Payload { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class DeviceStateResponse
{
    public List<DeviceStateRecord> States { get; set; } = new();
    public long LatestUpdatedAtUnixMs { get; set; }
}

public sealed class DeviceStatePutRequest
{
    public required string DeviceId { get; set; }
    public string Kind { get; set; } = "state";
    public required string Payload { get; set; }
}
