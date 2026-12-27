using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Data;

/// <summary>
/// Хранилище пользователей и зашифрованных конвертов. Сервер не хранит
/// открытый текст сообщений и не имеет ключей расшифровки.
/// </summary>
public sealed class ChatRepository
{
    private const int MaxPendingMessages = 500;
    private readonly string _connectionString;
    private readonly string _mediaDirectory;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ILogger<ChatRepository> _logger;

    public ChatRepository(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<ChatRepository> logger)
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
        _mediaDirectory = Path.Combine(
            Path.GetDirectoryName(builder.DataSource) ?? environment.ContentRootPath,
            "media");
    }

    public string MediaRoot => _mediaDirectory;

    /// <summary>Строка подключения к SQLite (для репозиториев, живущих в той же БД).</summary>
    public string ConnectionString => _connectionString;

    public string GetMediaPath(string mediaId)
    {
        var canonical = Guid.TryParse(mediaId, out var guid)
            ? guid.ToString("N")
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mediaId ?? string.Empty)))[..32].ToLowerInvariant();
        return Path.Combine(_mediaDirectory, canonical + ".bin");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var dataSource = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        Directory.CreateDirectory(Path.GetDirectoryName(dataSource)!);
        Directory.CreateDirectory(_mediaDirectory);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS Users (
                Id                 TEXT PRIMARY KEY,
                Username           TEXT NOT NULL COLLATE NOCASE UNIQUE,
                AuthHash           BLOB NOT NULL,
                AuthSalt           BLOB NOT NULL,
                EncryptionPublicKey TEXT NOT NULL,
                SigningPublicKey   TEXT NOT NULL,
                CreatedAt          TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Messages (
                Id          TEXT PRIMARY KEY,
                SenderId    TEXT NOT NULL,
                RecipientId TEXT NOT NULL,
                Envelope    TEXT NOT NULL,
                CreatedAt   TEXT NOT NULL,
                Delivered   INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (SenderId) REFERENCES Users(Id),
                FOREIGN KEY (RecipientId) REFERENCES Users(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_Messages_Pending
                ON Messages (RecipientId, Delivered, CreatedAt);

            -- Индекс для быстрого поиска всей переписки между двумя пользователями
            CREATE INDEX IF NOT EXISTS IX_Messages_Pair
                ON Messages (SenderId, RecipientId, CreatedAt);

            CREATE TABLE IF NOT EXISTS Media (
                Id          TEXT PRIMARY KEY,
                SenderId    TEXT NOT NULL,
                RecipientId TEXT NOT NULL,
                Size        INTEGER NOT NULL,
                CreatedAt   TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_Media_Recipient
                ON Media (RecipientId, CreatedAt);

            CREATE TABLE IF NOT EXISTS PendingMessageDeletions (
                UserId    TEXT NOT NULL,
                MessageId TEXT NOT NULL,
                DeletedAt INTEGER NOT NULL,
                PRIMARY KEY (UserId, MessageId)
            );

            CREATE INDEX IF NOT EXISTS IX_PendingMessageDeletions_DeletedAt
                ON PendingMessageDeletions (DeletedAt);

            CREATE TABLE IF NOT EXISTS AvatarHistory (
                Id         TEXT PRIMARY KEY,
                UserId     TEXT NOT NULL,
                Base64     TEXT NOT NULL,
                CreatedAt  TEXT NOT NULL,
                FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS IX_AvatarHistory_User
                ON AvatarHistory (UserId, CreatedAt);

            CREATE TABLE IF NOT EXISTS BannedUsers (
                UserId      TEXT PRIMARY KEY,
                BannedAt    TEXT NOT NULL,
                Reason      TEXT NOT NULL DEFAULT '',
                BannedBy    TEXT NOT NULL DEFAULT '',
                FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE
            );

            """;

        await command.ExecuteNonQueryAsync(cancellationToken);

        await EnsureProfileColumnsAsync(connection, cancellationToken);
        await EnsureUserTagsAsync(connection, cancellationToken);
        await EnsureMessageExpiryColumnsAsync(connection, cancellationToken);
        await EnsureMediaTableMigrationAsync(connection, cancellationToken);
        await EnsureMessagePairIndexAsync(connection, cancellationToken);

        // Push-топики для аккаунтов, которые не проходили логин после обновления.
        await using (var topics = connection.CreateCommand())
        {
            topics.CommandText = """
                UPDATE Users SET PushTopic = 'sc-' || lower(hex(randomblob(16)))
                WHERE PushTopic IS NULL OR PushTopic = '';
                """;
            await topics.ExecuteNonQueryAsync(cancellationToken);
        }

        var cutoff = DateTimeOffset.UtcNow.AddDays(-30).ToString("O");
        await using var cleanup = connection.CreateCommand();
        cleanup.CommandText =
            "DELETE FROM Messages WHERE Delivered = 1 AND CreatedAt < $cutoff;";
        cleanup.Parameters.AddWithValue("$cutoff", cutoff);
        await cleanup.ExecuteNonQueryAsync(cancellationToken);

        _logger.LogInformation("База данных готова: {DataSource}", dataSource);
    }

    private async Task EnsureProfileColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(Users);";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        var columns = new (string Name, string Definition)[]
        {
            ("Nickname", "TEXT NOT NULL DEFAULT ''"),
            ("Tag", "TEXT NOT NULL DEFAULT ''"),
            ("Bio", "TEXT NOT NULL DEFAULT ''"),
            ("AvatarBase64", "TEXT NOT NULL DEFAULT ''"),
            ("StatusMessage", "TEXT NOT NULL DEFAULT 'Онлайн'"),
            ("LastSeenUnixMs", "INTEGER NOT NULL DEFAULT 0"),
            ("IsAdmin", "INTEGER NOT NULL DEFAULT 0"),
            ("PushTopic", "TEXT NOT NULL DEFAULT ''"),
            ("TokenVersion", "INTEGER NOT NULL DEFAULT 0"),
            ("CoverBase64", "TEXT NOT NULL DEFAULT ''"),
            ("StatusText", "TEXT NOT NULL DEFAULT ''"),
            ("StatusExpiresAtUnixMs", "INTEGER NOT NULL DEFAULT 0"),
            ("RecoveryHash", "BLOB"),
            ("RecoverySalt", "BLOB")
        };

        foreach (var column in columns)
        {
            if (existing.Contains(column.Name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE Users ADD COLUMN {column.Name} {column.Definition};";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Публичный тег (@username): у старых аккаунтов инициализируется логином,
    /// затем поддерживается уникальный индекс без учёта регистра.
    /// </summary>
    private static async Task EnsureUserTagsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using (var migrate = connection.CreateCommand())
        {
            migrate.CommandText = """
                UPDATE Users
                SET Tag = Username
                WHERE Tag IS NULL OR Trim(Tag) = '';
                """;
            await migrate.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var index = connection.CreateCommand();
        index.CommandText = """
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Users_Tag
                ON Users (Tag COLLATE NOCASE);
            """;
        await index.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Добавляет колонку срока жизни в таблицу Messages для уже созданных баз.</summary>
    private async Task EnsureMessageExpiryColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(Messages);";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        if (!existing.Contains("ExpireAtUnixMs"))
        {
            await using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE Messages ADD COLUMN ExpireAtUnixMs INTEGER NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Пересоздаёт таблицу Media без внешних ключей, если они там есть.</summary>
    private async Task EnsureMediaTableMigrationAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        string? sql;
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='Media';";
            await using var reader = await check.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return; // таблицы нет — нечего мигрировать
            }
            sql = reader.GetString(0);
        }

        if (sql is null || !sql.Contains("FOREIGN KEY"))
        {
            return; // уже без внешних ключей
        }

        // Пересоздаём таблицу без внешних ключей, сохраняя данные.
        // Читатель sqlite_master закрыт перед началом транзакции и DDL,
        // иначе падаем с "database table is locked".
        await using var tx = connection.BeginTransaction();
        try
        {
            await using var cmd1 = connection.CreateCommand();
            cmd1.CommandText = """
                CREATE TABLE Media_new (
                    Id          TEXT PRIMARY KEY,
                    SenderId    TEXT NOT NULL,
                    RecipientId TEXT NOT NULL,
                    Size        INTEGER NOT NULL,
                    CreatedAt   TEXT NOT NULL
                );
                """;
            await cmd1.ExecuteNonQueryAsync(cancellationToken);

            await using var cmd2 = connection.CreateCommand();
            cmd2.CommandText = """
                INSERT INTO Media_new (Id, SenderId, RecipientId, Size, CreatedAt)
                SELECT Id, SenderId, RecipientId, Size, CreatedAt FROM Media;
                """;
            await cmd2.ExecuteNonQueryAsync(cancellationToken);

            await using var cmd3 = connection.CreateCommand();
            cmd3.CommandText = "DROP TABLE Media;";
            await cmd3.ExecuteNonQueryAsync(cancellationToken);

            await using var cmd4 = connection.CreateCommand();
            cmd4.CommandText = "ALTER TABLE Media_new RENAME TO Media;";
            await cmd4.ExecuteNonQueryAsync(cancellationToken);

            await using var cmd5 = connection.CreateCommand();
            cmd5.CommandText = "CREATE INDEX IF NOT EXISTS IX_Media_Recipient ON Media (RecipientId, CreatedAt);";
            await cmd5.ExecuteNonQueryAsync(cancellationToken);

            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<UserRecord>> GetContactsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT u.Id, u.Username, u.Tag, u.AuthHash, u.AuthSalt,
                   u.EncryptionPublicKey, u.SigningPublicKey, u.CreatedAt,
                   u.Nickname, u.Bio, u.AvatarBase64, u.StatusMessage, u.LastSeenUnixMs,
                   u.IsAdmin, u.PushTopic, u.TokenVersion, u.CoverBase64, u.StatusText, u.StatusExpiresAtUnixMs,
                   u.RecoveryHash, u.RecoverySalt
            FROM Users u
            WHERE u.Id <> $me AND u.Id IN (
                SELECT CASE WHEN SenderId = $me THEN RecipientId ELSE SenderId END
                FROM Messages
                WHERE SenderId = $me OR RecipientId = $me
            )
            ORDER BY u.Username COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$me", userId);
        var result = new List<UserRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(MapUser(reader));
        return result;
    }

    public async Task<IReadOnlyList<UserRecord>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Username, Tag, AuthHash, AuthSalt,
                   EncryptionPublicKey, SigningPublicKey, CreatedAt,
                   Nickname, Bio, AvatarBase64, StatusMessage, LastSeenUnixMs,
                   IsAdmin, PushTopic, TokenVersion, CoverBase64, StatusText, StatusExpiresAtUnixMs,
                   RecoveryHash, RecoverySalt
            FROM Users
            ORDER BY Username COLLATE NOCASE;
            """;
        var result = new List<UserRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(MapUser(reader));
        return result;
    }

    public async Task<UserRecord?> GetUserByUsernameAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        username = (username ?? string.Empty).Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Username, Tag, AuthHash, AuthSalt,
                   EncryptionPublicKey, SigningPublicKey, CreatedAt,
                   Nickname, Bio, AvatarBase64, StatusMessage, LastSeenUnixMs,
                   IsAdmin, PushTopic, TokenVersion, CoverBase64, StatusText, StatusExpiresAtUnixMs,
                   RecoveryHash, RecoverySalt
            FROM Users
            WHERE Username = $username COLLATE NOCASE
               OR (Tag <> '' AND Tag = $username COLLATE NOCASE)
            ORDER BY CASE WHEN Username = $username COLLATE NOCASE THEN 0 ELSE 1 END
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$username", username);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapUser(reader) : null;
    }

    public async Task<UserRecord?> GetUserByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Username, Tag, AuthHash, AuthSalt,
                   EncryptionPublicKey, SigningPublicKey, CreatedAt,
                   Nickname, Bio, AvatarBase64, StatusMessage, LastSeenUnixMs,
                   IsAdmin, PushTopic, TokenVersion, CoverBase64, StatusText, StatusExpiresAtUnixMs,
                   RecoveryHash, RecoverySalt
            FROM Users
            WHERE Id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapUser(reader) : null;
    }

    /// <summary>Push-топики нескольких пользователей одним запросом (без N+1).</summary>
    public async Task<List<string>> GetPushTopicsAsync(
        IReadOnlyCollection<string> userIds,
        CancellationToken cancellationToken = default)
    {
        var result = new List<string>();
        if (userIds.Count == 0)
        {
            return result;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT PushTopic FROM Users
            WHERE PushTopic <> ''
              AND Id IN (SELECT value FROM json_each($ids));
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(userIds));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    public async Task<int> GetTokenVersionAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TokenVersion FROM Users WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", userId);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        // -1 для удалённого пользователя: его старый JWT не должен
        // считаться валидным только потому, что version была 0.
        return result is null or DBNull ? -1 : Convert.ToInt32(result);
    }

    /// <summary>Инвалидирует все ранее выданные токены пользователя.</summary>
    public async Task<bool> IncrementTokenVersionAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE Users SET TokenVersion = TokenVersion + 1 WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", userId);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Забанить пользователя на сервере.</summary>
    public async Task<bool> BanUserAsync(
        string userId,
        string bannedBy,
        string reason,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO BannedUsers (UserId, BannedAt, Reason, BannedBy)
                VALUES ($userId, $bannedAt, $reason, $bannedBy)
                ON CONFLICT(UserId) DO UPDATE SET
                    BannedAt = $bannedAt,
                    Reason = $reason,
                    BannedBy = $bannedBy;
                """;
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$bannedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$reason", reason);
            command.Parameters.AddWithValue("$bannedBy", bannedBy);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Разбанить пользователя.</summary>
    public async Task<bool> UnbanUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM BannedUsers WHERE UserId = $userId;";
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Забанен ли пользователь на сервере.</summary>
    public async Task<bool> IsUserBannedAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM BannedUsers WHERE UserId = $userId LIMIT 1;";
        command.Parameters.AddWithValue("$userId", userId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken);
    }

    /// <summary>Заменяет хеш и соль auth-secret после смены пароля.</summary>
    public async Task<bool> UpdateUserPasswordAsync(
        string userId,
        byte[] authHash,
        byte[] authSalt,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Users
                SET AuthHash = $hash, AuthSalt = $salt
                WHERE Id = $userId;
                """;
            command.Parameters.AddWithValue("$hash", authHash);
            command.Parameters.AddWithValue("$salt", authSalt);
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Сохраняет новый хеш резервного кода восстановления.</summary>
    public async Task<bool> UpdateRecoveryCodeAsync(
        string userId,
        byte[]? recoveryHash,
        byte[]? recoverySalt,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Users
                SET RecoveryHash = $hash, RecoverySalt = $salt
                WHERE Id = $userId;
                """;
            command.Parameters.AddWithValue("$hash", (object?)recoveryHash ?? DBNull.Value);
            command.Parameters.AddWithValue("$salt", (object?)recoverySalt ?? DBNull.Value);
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Заменяет Identity-ключи аккаунта при входе с нового устройства.</summary>
    public async Task<bool> UpdateIdentityKeysAsync(
        string userId,
        string encryptionPublicKey,
        string signingPublicKey,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Users
                SET EncryptionPublicKey = $enc, SigningPublicKey = $sign
                WHERE Id = $userId;
                """;
            command.Parameters.AddWithValue("$enc", encryptionPublicKey);
            command.Parameters.AddWithValue("$sign", signingPublicKey);
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Полностью удаляет аккаунт: переписку, вложения, членство в пространствах
    /// и созданные пользователем пространства. Файлы вложений удаляются
    /// после фиксации транзакции.
    /// </summary>
    public async Task<bool> DeleteUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var mediaIds = new List<string>();

            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();

            await using (var collect = connection.CreateCommand())
            {
                collect.Transaction = transaction;
                collect.CommandText =
                    "SELECT Id FROM Media WHERE SenderId = $userId OR RecipientId = $userId;";
                collect.Parameters.AddWithValue("$userId", userId);

                await using var reader = await collect.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    mediaIds.Add(reader.GetString(0));
                }
            }

            // Пространства, которыми владел пользователь, удаляем целиком.
            await ExecuteForUserAsync(connection, transaction, userId, cancellationToken, """
                DELETE FROM SpaceMessageReactions
                WHERE MessageId IN (
                    SELECT Id FROM SpaceMessages
                    WHERE SpaceId IN (SELECT Id FROM Spaces WHERE OwnerId = $userId));
                DELETE FROM SpaceMessages
                WHERE SpaceId IN (SELECT Id FROM Spaces WHERE OwnerId = $userId);
                DELETE FROM Topics
                WHERE SpaceId IN (SELECT Id FROM Spaces WHERE OwnerId = $userId);
                DELETE FROM SpaceKeys
                WHERE SpaceId IN (SELECT Id FROM Spaces WHERE OwnerId = $userId);
                DELETE FROM SpaceMembers
                WHERE SpaceId IN (SELECT Id FROM Spaces WHERE OwnerId = $userId);
                DELETE FROM Spaces WHERE OwnerId = $userId;
                """);

            // Участие в чужих пространствах и собственные сообщения/реакции.
            await ExecuteForUserAsync(connection, transaction, userId, cancellationToken, """
                DELETE FROM SpaceMessageReactions
                WHERE UserId = $userId
                   OR MessageId IN (SELECT Id FROM SpaceMessages WHERE SenderId = $userId);
                DELETE FROM SpaceMessages WHERE SenderId = $userId;
                DELETE FROM SpaceKeys WHERE UserId = $userId;
                DELETE FROM SpaceMembers WHERE UserId = $userId;
                """);

            // Истории инициализирует StoryRepository; в тестах/упрощённом
            // запуске таблиц может не быть.
            if (await TableExistsAsync(connection, transaction, "Stories", cancellationToken))
            {
                await ExecuteForUserAsync(connection, transaction, userId, cancellationToken, """
                    DELETE FROM StoryViews
                    WHERE ViewerId = $userId
                       OR StoryId IN (SELECT Id FROM Stories WHERE OwnerId = $userId);
                    DELETE FROM StoryEnvelopes
                    WHERE RecipientId = $userId
                       OR StoryId IN (SELECT Id FROM Stories WHERE OwnerId = $userId);
                    DELETE FROM Stories WHERE OwnerId = $userId;
                    """);
            }

            // Личные чаты, вложения и бан.
            await ExecuteForUserAsync(connection, transaction, userId, cancellationToken, """
                DELETE FROM Messages WHERE SenderId = $userId OR RecipientId = $userId;
                DELETE FROM Media WHERE SenderId = $userId OR RecipientId = $userId;
                DELETE FROM BannedUsers WHERE UserId = $userId;
                """);

            // Серверные сессии и QR-привязки: чистим явно, даже если таблицы
            // ещё не созданы (тесты/старая БД) или FK выключены.
            var hasSessions = await TableExistsAsync(
                connection, transaction, "UserSessions", cancellationToken);
            var hasPairings = await TableExistsAsync(
                connection, transaction, "DevicePairingRequests", cancellationToken);
            if (hasPairings)
            {
                await ExecuteForUserAsync(connection, transaction, userId, cancellationToken, hasSessions
                    ? """
                      DELETE FROM DevicePairingRequests
                      WHERE ApprovedByUserId = $userId
                         OR (ApprovedSessionId IS NOT NULL AND ApprovedSessionId IN (
                             SELECT Id FROM UserSessions WHERE UserId = $userId));
                      """
                    : "DELETE FROM DevicePairingRequests WHERE ApprovedByUserId = $userId;");
            }
            if (hasSessions)
            {
                await ExecuteForUserAsync(connection, transaction, userId, cancellationToken,
                    "DELETE FROM UserSessions WHERE UserId = $userId;");
            }

            // Журнал синхронизации устройств и метаданные контактов чистим
            // guarded-проверкой: таблицы могут быть ещё не созданы.
            if (await TableExistsAsync(connection, transaction, "SyncEvents", cancellationToken))
            {
                await ExecuteForUserAsync(connection, transaction, userId, cancellationToken,
                    "DELETE FROM SyncEvents WHERE UserId = $userId;");
            }
            if (await TableExistsAsync(connection, transaction, "ContactMeta", cancellationToken))
            {
                await ExecuteForUserAsync(connection, transaction, userId, cancellationToken,
                    "DELETE FROM ContactMeta WHERE UserId = $userId;");
            }

            bool deleted;
            await using (var deleteUser = connection.CreateCommand())
            {
                deleteUser.Transaction = transaction;
                deleteUser.CommandText = "DELETE FROM Users WHERE Id = $userId;";
                deleteUser.Parameters.AddWithValue("$userId", userId);
                deleted = await deleteUser.ExecuteNonQueryAsync(cancellationToken) > 0;
            }

            await transaction.CommitAsync(cancellationToken);

            foreach (var mediaId in mediaIds)
            {
                try
                {
                    File.Delete(GetMediaPath(mediaId));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Не удалось удалить вложение {MediaId}", mediaId);
                }
            }

            // Зашифрованные бэкапы истории и Identity тоже принадлежат
            // удалённому аккаунту.
            var dataDirectory = Path.GetDirectoryName(_mediaDirectory);
            if (dataDirectory is not null && Guid.TryParse(userId, out _))
            {
                foreach (var folder in new[] { "history", "identity" })
                {
                    try
                    {
                        File.Delete(Path.Combine(dataDirectory, folder, userId + ".bin"));
                        if (folder == "history")
                        {
                            File.Delete(Path.Combine(dataDirectory, folder, userId + ".auto.bin"));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "Не удалось удалить бэкап {Folder}/{UserId}", folder, userId);
                    }
                }
            }

            return deleted;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM sqlite_master
            WHERE type = 'table' AND name = $name LIMIT 1;
            """;
        command.Parameters.AddWithValue("$name", table);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task ExecuteForUserAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string userId,
        CancellationToken cancellationToken,
        string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$userId", userId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Обновляет публичный профиль пользователя.</summary>
    public async Task UpdateProfileAsync(
        string userId,
        string nickname,
        string bio,
        string avatarBase64,
        string statusMessage,
        string coverBase64 = "",
        string statusText = "",
        long statusExpiresAtUnixMs = 0,
        string? tag = null,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Users
                SET Nickname = $nickname,
                    Tag = COALESCE(NULLIF($tag, ''), NULLIF(Tag, ''), Username),
                    Bio = $bio,
                    -- Пустой аватар из старого клиента не стирает сохранённый.
                    AvatarBase64 = COALESCE(NULLIF($avatar, ''), AvatarBase64),
                    StatusMessage = $status,
                    CoverBase64 = $cover,
                    StatusText = $statusText,
                    StatusExpiresAtUnixMs = $statusExpires
                WHERE Id = $id;
                """;
            command.Parameters.AddWithValue("$nickname", nickname);
            command.Parameters.AddWithValue("$tag", tag ?? string.Empty);
            command.Parameters.AddWithValue("$bio", bio);
            command.Parameters.AddWithValue("$avatar", avatarBase64);
            command.Parameters.AddWithValue("$status", statusMessage);
            command.Parameters.AddWithValue("$cover", coverBase64);
            command.Parameters.AddWithValue("$statusText", statusText);
            command.Parameters.AddWithValue("$statusExpires", statusExpiresAtUnixMs);
            command.Parameters.AddWithValue("$id", userId);

            string? previousAvatar;
            await using (var current = connection.CreateCommand())
            {
                current.CommandText = "SELECT AvatarBase64 FROM Users WHERE Id = $id;";
                current.Parameters.AddWithValue("$id", userId);
                previousAvatar = await current.ExecuteScalarAsync(cancellationToken) as string;
            }

            await command.ExecuteNonQueryAsync(cancellationToken);

            // История аватаров: сохраняем каждое новое изображение.
            if (!string.IsNullOrEmpty(avatarBase64))
            {
                if (!string.Equals(previousAvatar, avatarBase64, StringComparison.Ordinal))
                {
                    await using var history = connection.CreateCommand();
                    history.CommandText = """
                        INSERT INTO AvatarHistory (Id, UserId, Base64, CreatedAt)
                        VALUES ($id, $user, $base64, $at);
                        """;
                    history.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
                    history.Parameters.AddWithValue("$user", userId);
                    history.Parameters.AddWithValue("$base64", avatarBase64);
                    history.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                    await history.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>История аватаров пользователя (новые сначала).</summary>
    public async Task<IReadOnlyList<string>> GetAvatarHistoryAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Base64 FROM AvatarHistory
            WHERE UserId = $user
            ORDER BY CreatedAt DESC
            LIMIT 30;
            """;
        command.Parameters.AddWithValue("$user", userId);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>История аватаров с датами (новые сначала).</summary>
    public async Task<IReadOnlyList<AvatarHistoryEntryDto>> GetAvatarHistoryEntriesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Base64, CreatedAt FROM AvatarHistory
            WHERE UserId = $user
            ORDER BY CreatedAt DESC
            LIMIT 30;
            """;
        command.Parameters.AddWithValue("$user", userId);
        var result = new List<AvatarHistoryEntryDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var createdRaw = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var createdMs = DateTimeOffset.TryParse(
                createdRaw,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var parsed)
                ? parsed.ToUnixTimeMilliseconds()
                : 0;
            result.Add(new AvatarHistoryEntryDto
            {
                Id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                Base64 = reader.GetString(1),
                CreatedAtUnixMs = createdMs
            });
        }
        return result;
    }

    /// <summary>
    /// Удаляет запись истории аватаров пользователя. Текущий аватар профиля
    /// защищён от удаления на уровне запроса.
    /// </summary>
    public async Task<bool> DeleteAvatarHistoryEntryAsync(
        string userId,
        string entryId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(entryId))
        {
            return false;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM AvatarHistory
                WHERE Id = $id
                  AND UserId = $user
                  AND Base64 <> COALESCE((SELECT AvatarBase64 FROM Users WHERE Id = $user), '');
                """;
            command.Parameters.AddWithValue("$id", entryId);
            command.Parameters.AddWithValue("$user", userId);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Фиксирует время последнего выхода в сеть.</summary>
    public async Task TouchLastSeenAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Users
                SET LastSeenUnixMs = $now
                WHERE Id = $id;
                """;
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$id", userId);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> CreateUserAsync(
        UserRecord user,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Users
                    (Id, Username, Tag, AuthHash, AuthSalt,
                     EncryptionPublicKey, SigningPublicKey, CreatedAt, PushTopic,
                     RecoveryHash, RecoverySalt)
                VALUES
                    ($id, $username, $tag, $hash, $salt,
                     $encryptionKey, $signingKey, $createdAt, $pushTopic,
                     $recoveryHash, $recoverySalt);
                """;
            command.Parameters.AddWithValue("$id", user.Id);
            command.Parameters.AddWithValue("$username", user.Username);
            command.Parameters.AddWithValue("$tag",
                string.IsNullOrWhiteSpace(user.Tag) ? user.Username : user.Tag);
            command.Parameters.AddWithValue("$hash", user.AuthHash);
            command.Parameters.AddWithValue("$salt", user.AuthSalt);
            command.Parameters.AddWithValue("$encryptionKey", user.EncryptionPublicKey);
            command.Parameters.AddWithValue("$signingKey", user.SigningPublicKey);
            command.Parameters.AddWithValue("$createdAt", user.CreatedAt.ToString("O"));
            command.Parameters.AddWithValue("$pushTopic", user.PushTopic);
            command.Parameters.AddWithValue("$recoveryHash", (object?)user.RecoveryHash ?? DBNull.Value);
            command.Parameters.AddWithValue("$recoverySalt", (object?)user.RecoverySalt ?? DBNull.Value);

            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            // UNIQUE constraint: имя уже занято.
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Сохраняет ntfy-topic пользователя (для аккаунтов старой регистрации).</summary>
    public async Task SetPushTopicAsync(
        string userId,
        string topic,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Users SET PushTopic = $topic WHERE Id = $id;";
            command.Parameters.AddWithValue("$topic", topic);
            command.Parameters.AddWithValue("$id", userId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> SaveMessageAsync(
        string id,
        string senderId,
        string recipientId,
        string envelopeJson,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Messages
                    (Id, SenderId, RecipientId, Envelope, CreatedAt, Delivered)
                VALUES
                    ($id, $senderId, $recipientId, $envelope, $createdAt, 0)
                ON CONFLICT(Id) DO UPDATE SET
                    Envelope = excluded.Envelope
                -- Только автор и только в исходном направлении.
                -- Иначе получатель мог бы перезаписать чужое сообщение.
                WHERE Messages.SenderId = excluded.SenderId
                  AND Messages.RecipientId = excluded.RecipientId;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$senderId", senderId);
            command.Parameters.AddWithValue("$recipientId", recipientId);
            command.Parameters.AddWithValue("$envelope", envelopeJson);
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O"));

            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> CreateMediaAsync(
        MediaRecord media,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Media
                    (Id, SenderId, RecipientId, Size, CreatedAt)
                VALUES
                    ($id, $senderId, $recipientId, $size, $createdAt)
                ON CONFLICT(Id) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$id", media.Id);
            command.Parameters.AddWithValue("$senderId", media.SenderId);
            command.Parameters.AddWithValue("$recipientId", media.RecipientId);
            command.Parameters.AddWithValue("$size", media.Size);
            command.Parameters.AddWithValue("$createdAt", media.CreatedAt.ToString("O"));

            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteMediaAsync(
        string mediaId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Media WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", mediaId);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Удаляет запись медиа и сам файл на диске (для одноразовых и удаления).</summary>
    public async Task<bool> DeleteMediaWithFileAsync(
        string mediaId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaId) || !Guid.TryParse(mediaId, out _))
        {
            return false;
        }

        var deleted = await DeleteMediaAsync(mediaId, cancellationToken);
        if (!deleted)
        {
            return false;
        }

        try
        {
            var path = GetMediaPath(mediaId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Файл мог быть уже удалён или занят — запись медиа всё равно удалена.
        }

        return true;
    }

    public async Task<MediaRecord?> GetMediaAsync(
        string mediaId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, SenderId, RecipientId, Size, CreatedAt
            FROM Media
            WHERE Id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", mediaId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new MediaRecord
        {
            Id = reader.GetString(0),
            SenderId = reader.GetString(1),
            RecipientId = reader.GetString(2),
            Size = reader.GetInt64(3),
            CreatedAt = DateTimeOffset.Parse(
                reader.GetString(4),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind)
        };
    }

    public async Task<IReadOnlyList<PendingEnvelope>> GetPendingAsync(
        string recipientId,
        CancellationToken cancellationToken = default)
    {
        var result = new List<PendingEnvelope>();

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Envelope
            FROM Messages
            WHERE RecipientId = $recipientId AND Delivered = 0
            ORDER BY CreatedAt
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$recipientId", recipientId);
        command.Parameters.AddWithValue("$limit", MaxPendingMessages);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PendingEnvelope(reader.GetString(0), reader.GetString(1)));
        }

        return result;
    }

    public async Task<IReadOnlyList<DeliveredMessage>> GetRecipientMessagesAsync(
        string recipientId,
        IReadOnlyCollection<string> messageIds,
        CancellationToken cancellationToken = default)
    {
        if (messageIds.Count == 0)
        {
            return Array.Empty<DeliveredMessage>();
        }

        var ids = messageIds.Take(200).ToArray();
        var parameterNames = ids.Select((_, index) => $"$id{index}").ToArray();

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT Id, SenderId
            FROM Messages
            WHERE RecipientId = $recipientId
              AND Id IN ({string.Join(", ", parameterNames)});
            """;
        command.Parameters.AddWithValue("$recipientId", recipientId);
        for (var i = 0; i < ids.Length; i++)
        {
            command.Parameters.AddWithValue(parameterNames[i], ids[i]);
        }

        var messages = new List<DeliveredMessage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(new DeliveredMessage(reader.GetString(0), reader.GetString(1)));
        }

        return messages;
    }

    public async Task<IReadOnlyList<DeliveredMessage>> MarkDeliveredAsync(
        string recipientId,
        IReadOnlyCollection<string> messageIds,
        CancellationToken cancellationToken = default)
    {
        if (messageIds.Count == 0)
        {
            return Array.Empty<DeliveredMessage>();
        }

        var ids = messageIds.Take(200).ToArray();
        var parameterNames = ids.Select((_, index) => $"$id{index}").ToArray();

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE Messages
                SET Delivered = 1
                WHERE RecipientId = $recipientId
                  AND Delivered = 0
                  AND Id IN ({string.Join(", ", parameterNames)})
                RETURNING Id, SenderId;
                """;
            command.Parameters.AddWithValue("$recipientId", recipientId);
            for (var i = 0; i < ids.Length; i++)
            {
                command.Parameters.AddWithValue(parameterNames[i], ids[i]);
            }

            var delivered = new List<DeliveredMessage>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                delivered.Add(new DeliveredMessage(reader.GetString(0), reader.GetString(1)));
            }

            return delivered;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Удаляет личное сообщение, если пользователь — его отправитель.</summary>
    public async Task<bool> DeletePrivateMessageAsync(string messageId, string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM Messages
                WHERE Id = $messageId
                  AND SenderId = $userId;
                """;
            command.Parameters.AddWithValue("$messageId", messageId);
            command.Parameters.AddWithValue("$userId", userId);

            var result = await command.ExecuteNonQueryAsync(cancellationToken);
            return result > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Удаляет личное сообщение по просьбе получателя (для одноразовых сообщений).
    /// Разрешено, если пользователь — отправитель или получатель этого сообщения.
    /// </summary>
    public async Task<bool> DeletePrivateMessageByParticipantAsync(
        string messageId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM Messages
                WHERE Id = $messageId
                  AND (SenderId = $userId OR RecipientId = $userId);
                """;
            command.Parameters.AddWithValue("$messageId", messageId);
            command.Parameters.AddWithValue("$userId", userId);

            var result = await command.ExecuteNonQueryAsync(cancellationToken);
            return result > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Запоминает удалённые сообщения для участников: если пользователь офлайн,
    /// он получит событие удаления при следующем подключении и не сохранит копию.
    /// </summary>
    public async Task QueuePendingMessageDeletionsAsync(
        IEnumerable<string> userIds,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || userIds is null)
        {
            return;
        }

        var users = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (users.Count == 0)
        {
            return;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var cutoff = now - (long)TimeSpan.FromDays(90).TotalMilliseconds;

            await using (var prune = connection.CreateCommand())
            {
                prune.CommandText = "DELETE FROM PendingMessageDeletions WHERE DeletedAt < $cutoff;";
                prune.Parameters.AddWithValue("$cutoff", cutoff);
                await prune.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var userId in users)
            {
                await using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT OR REPLACE INTO PendingMessageDeletions (UserId, MessageId, DeletedAt)
                    VALUES ($userId, $messageId, $deletedAt);
                    """;
                insert.Parameters.AddWithValue("$userId", userId);
                insert.Parameters.AddWithValue("$messageId", messageId);
                insert.Parameters.AddWithValue("$deletedAt", now);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Не доставленные пользователю события удаления сообщений.</summary>
    public async Task<IReadOnlyList<string>> GetPendingMessageDeletionsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Array.Empty<string>();
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MessageId FROM PendingMessageDeletions
            WHERE UserId = $userId
            ORDER BY DeletedAt ASC;
            """;
        command.Parameters.AddWithValue("$userId", userId);

        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    /// <summary>Подтверждение клиента: события удаления обработаны.</summary>
    public async Task RemovePendingMessageDeletionsAsync(
        string userId,
        IEnumerable<string> messageIds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || messageIds is null)
        {
            return;
        }

        var ids = messageIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0)
        {
            return;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            foreach (var messageId in ids)
            {
                await using var delete = connection.CreateCommand();
                delete.CommandText = """
                    DELETE FROM PendingMessageDeletions
                    WHERE UserId = $userId AND MessageId = $messageId;
                    """;
                delete.Parameters.AddWithValue("$userId", userId);
                delete.Parameters.AddWithValue("$messageId", messageId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Удаляет всю личную переписку между двумя пользователями.</summary>
    public async Task<int> DeletePrivateConversationAsync(string userId1, string userId2, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId1) || string.IsNullOrWhiteSpace(userId2))
        {
            return 0;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM Messages
                WHERE (SenderId = $userId1 AND RecipientId = $userId2)
                   OR (SenderId = $userId2 AND RecipientId = $userId1);
                """;
            command.Parameters.AddWithValue("$userId1", userId1);
            command.Parameters.AddWithValue("$userId2", userId2);

            var result = await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Возвращает получателя личного сообщения (или null, если не найдено).</summary>
    public async Task<(string SenderId, string RecipientId)?> GetPrivateMessageAsync(string messageId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return null;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT SenderId, RecipientId
            FROM Messages
            WHERE Id = $messageId;
            """;
        command.Parameters.AddWithValue("$messageId", messageId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            return (reader.GetString(0), reader.GetString(1));
        }

        return null;
    }

    private static UserRecord MapUser(SqliteDataReader reader)
    {
        var username = reader.GetString(1);
        var rawTag = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
        return new UserRecord
        {
            Id = reader.GetString(0),
            Username = username,
            Tag = string.IsNullOrWhiteSpace(rawTag) ? username : rawTag,
            AuthHash = reader.GetFieldValue<byte[]>(3),
            AuthSalt = reader.GetFieldValue<byte[]>(4),
            EncryptionPublicKey = reader.GetString(5),
            SigningPublicKey = reader.GetString(6),
            CreatedAt = DateTimeOffset.Parse(
                reader.GetString(7),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            Nickname = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
            Bio = reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
            AvatarBase64 = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
            StatusMessage = reader.IsDBNull(11) ? "Онлайн" : reader.GetString(11),
            LastSeenUnixMs = reader.IsDBNull(12) ? 0 : reader.GetInt64(12),
            IsAdmin = reader.IsDBNull(13) ? false : reader.GetInt64(13) == 1,
            PushTopic = reader.IsDBNull(14) ? string.Empty : reader.GetString(14),
            TokenVersion = reader.IsDBNull(15) ? 0 : reader.GetInt32(15),
            CoverBase64 = reader.IsDBNull(16) ? string.Empty : reader.GetString(16),
            StatusText = reader.IsDBNull(17) ? string.Empty : reader.GetString(17),
            StatusExpiresAtUnixMs = reader.IsDBNull(18) ? 0 : reader.GetInt64(18),
            RecoveryHash = reader.IsDBNull(19) ? null : reader.GetFieldValue<byte[]>(19),
            RecoverySalt = reader.IsDBNull(20) ? null : reader.GetFieldValue<byte[]>(20)
        };
    }

    /// <summary>Свободен ли тег/логин для указанного пользователя (без учёта регистра).</summary>
    public async Task<bool> IsUsernameOrTagAvailableAsync(
        string tag,
        string excludeUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(1) FROM Users
            WHERE Id <> $id
              AND (Username = $tag COLLATE NOCASE
                   OR (Tag <> '' AND Tag = $tag COLLATE NOCASE));
            """;
        command.Parameters.AddWithValue("$id", excludeUserId);
        command.Parameters.AddWithValue("$tag", tag);
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        return count == 0;
    }

    /// <summary>Создаёт индекс для быстрого удаления всей переписки между двумя пользователями.</summary>
    private async Task EnsureMessagePairIndexAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS IX_Messages_Pair
                ON Messages (SenderId, RecipientId, CreatedAt);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}