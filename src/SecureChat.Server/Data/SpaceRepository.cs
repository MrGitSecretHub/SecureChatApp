using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using SecureChat.Core.Contracts;
using SecureChat.Server.Services;

namespace SecureChat.Server.Data;

/// <summary>
/// Пространства: группы, каналы, сообщества и форумы.
/// Форум состоит из тем (тредов), канал — из сообщений, доступных всем участникам.
/// </summary>
public sealed class SpaceRepository
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ILogger<SpaceRepository> _logger;
    private readonly InviteTokenProtection _inviteTokens;
    private readonly int _inviteLifetimeDays;

    public SpaceRepository(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<SpaceRepository> logger)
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
        _inviteTokens = new InviteTokenProtection(configuration, environment);
        _inviteLifetimeDays = int.TryParse(configuration["Invites:LifetimeDays"], out var days)
            ? Math.Max(0, days)
            : 30;
    }

    private static async Task EnsureViewTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS SpaceMessageViews (
                MessageId TEXT NOT NULL,
                UserId    TEXT NOT NULL,
                ViewedAt  TEXT NOT NULL,
                PRIMARY KEY (MessageId, UserId)
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await EnsureViewTableAsync(connection, cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Spaces (
                Id          TEXT PRIMARY KEY,
                Name        TEXT NOT NULL,
                Type        TEXT NOT NULL,
                Description TEXT NOT NULL DEFAULT '',
                IsPublic    INTEGER NOT NULL DEFAULT 0,
                IsHidden    INTEGER NOT NULL DEFAULT 0,
                OwnerId     TEXT NOT NULL,
                CreatedAt   TEXT NOT NULL,
                SignMessages INTEGER NOT NULL DEFAULT 0,
                AvatarBase64 TEXT NOT NULL DEFAULT '',
                CallsEnabled INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE IF NOT EXISTS SpaceMembers (
                SpaceId          TEXT NOT NULL,
                UserId           TEXT NOT NULL,
                Role             TEXT NOT NULL,
                CanPost          INTEGER NOT NULL DEFAULT 1,
                MutedUntilUnixMs INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (SpaceId, UserId),
                FOREIGN KEY (SpaceId) REFERENCES Spaces(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS SpaceJoinRequests (
                Id          TEXT PRIMARY KEY,
                SpaceId     TEXT NOT NULL,
                UserId      TEXT NOT NULL,
                Message     TEXT NOT NULL DEFAULT '',
                CreatedAt   INTEGER NOT NULL,
                ResolvedBy  TEXT,
                Approved    INTEGER,
                UNIQUE (SpaceId, UserId),
                FOREIGN KEY (SpaceId) REFERENCES Spaces(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS SpaceInvites (
                Token        TEXT PRIMARY KEY,
                SpaceId      TEXT NOT NULL,
                CreatedBy    TEXT NOT NULL,
                CreatedAt    INTEGER NOT NULL,
                RevokedAt    INTEGER,
                FOREIGN KEY (SpaceId) REFERENCES Spaces(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS IX_SpaceInvites_Space
                ON SpaceInvites (SpaceId, RevokedAt);

            CREATE TABLE IF NOT EXISTS Topics (
                Id          TEXT PRIMARY KEY,
                SpaceId     TEXT NOT NULL,
                Title       TEXT NOT NULL,
                CreatedBy   TEXT NOT NULL,
                CreatedAt   TEXT NOT NULL,
                IsClosed    INTEGER NOT NULL DEFAULT 0,
                Position    INTEGER NOT NULL DEFAULT 0,
                IsPinned    INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (SpaceId) REFERENCES Spaces(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS SpaceMessages (
                Id         TEXT PRIMARY KEY,
                SpaceId    TEXT NOT NULL,
                TopicId    TEXT,
                SenderId   TEXT NOT NULL,
                SenderUsername TEXT NOT NULL,
                Text       TEXT NOT NULL DEFAULT '',
                EditedText TEXT,
                SentAtUnixMs INTEGER NOT NULL,
                Nonce      TEXT NOT NULL DEFAULT '',
                Tag        TEXT NOT NULL DEFAULT '',
                Ciphertext TEXT NOT NULL DEFAULT '',
                Signature  TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS SpaceKeys (
                SpaceId    TEXT NOT NULL,
                UserId     TEXT NOT NULL,
                Envelope   TEXT NOT NULL,
                PRIMARY KEY (SpaceId, UserId)
            );

            CREATE TABLE IF NOT EXISTS SpaceMessageReactions (
                MessageId  TEXT NOT NULL,
                UserId     TEXT NOT NULL,
                Emoji      TEXT NOT NULL,
                PRIMARY KEY (MessageId, UserId, Emoji)
            );

            CREATE TABLE IF NOT EXISTS AppMigrations (
                Name      TEXT PRIMARY KEY,
                AppliedAt TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_SpaceMessages_Space
                ON SpaceMessages (SpaceId, SentAtUnixMs);

            CREATE INDEX IF NOT EXISTS IX_SpaceMessages_Topic
                ON SpaceMessages (TopicId, SentAtUnixMs);

            CREATE INDEX IF NOT EXISTS IX_SpaceMembers_User
                ON SpaceMembers (UserId);

            CREATE INDEX IF NOT EXISTS IX_Topics_Space
                ON Topics (SpaceId, CreatedAt);
            """;

        await command.ExecuteNonQueryAsync(cancellationToken);
        await EnsureInviteColumnsAsync(connection, cancellationToken);
        await MigrateInviteTokensAsync(connection, cancellationToken);
        await EnsureMessageColumnsAsync(connection, cancellationToken);
        await EnsureMemberColumnsAsync(connection, cancellationToken);
        await EnsureSpaceColumnsAsync(connection, cancellationToken);
        await EnsureTopicColumnsAsync(connection, cancellationToken);
        await EnsureMigrationsAsync(connection, cancellationToken);
        _logger.LogInformation("Хранилище пространств готово");
    }

    /// <summary>Добавляет колонки тем форума в уже созданную базу:
    /// признак закрытой темы и её порядок в списке.</summary>
    private static async Task EnsureTopicColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(Topics);";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        var columns = new (string Name, string Definition)[]
        {
            ("IsClosed", "INTEGER NOT NULL DEFAULT 0"),
            ("Position", "INTEGER NOT NULL DEFAULT 0"),
            ("IsPinned", "INTEGER NOT NULL DEFAULT 0")
        };

        foreach (var column in columns)
        {
            if (existing.Contains(column.Name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand();
            alter.CommandText =
                $"ALTER TABLE Topics ADD COLUMN {column.Name} {column.Definition};";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Добавляет колонки шифротекста в уже созданную базу.</summary>
    public async Task RecordViewsAsync(
        string spaceId,
        IEnumerable<string> messageIds,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var ids = messageIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Take(200)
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
            await EnsureViewTableAsync(connection, cancellationToken);
            var now = DateTimeOffset.UtcNow.ToString("O");
            // Один INSERT вместо 200 автокоммитов: не блокируем запись
            // сообщений в других пространствах на сотни миллисекунд.
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO SpaceMessageViews (MessageId, UserId, ViewedAt)
                SELECT m.Id, $user, $at
                FROM json_each($ids) AS ids
                JOIN SpaceMessages m ON m.Id = ids.value AND m.SpaceId = $spaceId;
                """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$at", now);
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { _writeLock.Release(); }
    }

    public async Task<IReadOnlyList<string>> GetViewersAsync(
        string messageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await EnsureViewTableAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT u.Username FROM SpaceMessageViews v
            LEFT JOIN Users u ON u.Id = v.UserId
            WHERE v.MessageId = $id
            ORDER BY v.ViewedAt;
            """;
        command.Parameters.AddWithValue("$id", messageId);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(reader.IsDBNull(0) ? "?" : reader.GetString(0));
        return result;
    }

    public async Task<Dictionary<string, int>> GetViewCountsAsync(
        IEnumerable<string> messageIds,
        CancellationToken cancellationToken = default)
    {
        var ids = messageIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Take(200)
            .ToList();
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (ids.Count == 0) return result;
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await EnsureViewTableAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MessageId, COUNT(*) FROM SpaceMessageViews
            WHERE MessageId IN (SELECT value FROM json_each($ids))
            GROUP BY MessageId;
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = Convert.ToInt32(reader.GetInt64(1));
        }
        return result;
    }

    private async Task FillViewCountsAsync(
        List<SpaceMessageDto> messages,
        CancellationToken cancellationToken)
    {
        if (messages.Count == 0) return;
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await EnsureViewTableAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MessageId, COUNT(*) FROM SpaceMessageViews
            WHERE MessageId IN (SELECT value FROM json_each($ids))
            GROUP BY MessageId;
            """;
        command.Parameters.AddWithValue("$ids",
            JsonSerializer.Serialize(messages.Select(m => m.Id).ToList()));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            counts[reader.GetString(0)] = Convert.ToInt32(reader.GetInt64(1));
        foreach (var message in messages)
            message.ViewCount = counts.TryGetValue(message.Id, out var count) ? count : 0;
    }

    private static async Task EnsureInviteColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var info = connection.CreateCommand();
        info.CommandText = "PRAGMA table_info(SpaceInvites);";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        var columns = new (string Name, string Definition)[]
        {
            ("TokenEncrypted", "TEXT NOT NULL DEFAULT ''"),
            ("ExpiresAtUnixMs", "INTEGER NOT NULL DEFAULT 0")
        };

        foreach (var column in columns)
        {
            if (existing.Contains(column.Name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand();
            alter.CommandText =
                $"ALTER TABLE SpaceInvites ADD COLUMN {column.Name} {column.Definition};";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Одноразовая миграция старых приглашений: открытый токен заменяется
    /// его SHA-256 хэшем, а для администратора сохраняется зашифрованная копия.
    /// </summary>
    private async Task MigrateInviteTokensAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var select = connection.CreateCommand();
            select.CommandText = """
                SELECT Token FROM SpaceInvites
                WHERE Token <> '' AND LENGTH(Token) <> 64;
                """;
            var oldTokens = new List<string>();
            await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    oldTokens.Add(reader.GetString(0));
                }
            }

            foreach (var raw in oldTokens)
            {
                await using var update = connection.CreateCommand();
                update.CommandText = """
                    UPDATE SpaceInvites
                    SET Token = $hash, TokenEncrypted = $encrypted
                    WHERE Token = $raw;
                    """;
                update.Parameters.AddWithValue("$hash", _inviteTokens.Hash(raw));
                update.Parameters.AddWithValue("$encrypted", _inviteTokens.Encrypt(raw));
                update.Parameters.AddWithValue("$raw", raw);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            if (oldTokens.Count > 0)
            {
                _logger.LogInformation("Мигрировано приглашений: {Count}", oldTokens.Count);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task EnsureMessageColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(SpaceMessages);";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existing.Add(reader.GetString(1));
            }
        }

        var columns = new (string Name, string Definition)[]
        {
            ("Nonce", "TEXT NOT NULL DEFAULT ''"),
            ("Tag", "TEXT NOT NULL DEFAULT ''"),
            ("Ciphertext", "TEXT NOT NULL DEFAULT ''"),
            ("Signature", "TEXT NOT NULL DEFAULT ''"),
            ("EditedAtUnixMs", "INTEGER NOT NULL DEFAULT 0"),
            ("IsPinned", "INTEGER NOT NULL DEFAULT 0")
        };

        foreach (var column in columns)
        {
            if (existing.Contains(column.Name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand();
            alter.CommandText =
                $"ALTER TABLE SpaceMessages ADD COLUMN {column.Name} {column.Definition};";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Одноразовые бэкфиллы: выполняются один раз и помечаются в AppMigrations,
    /// чтобы не затирать пользовательский выбор при каждом запуске.</summary>
    private static async Task EnsureMigrationsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        async Task<bool> IsAppliedAsync(string name)
        {
            await using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM AppMigrations WHERE Name = $name;";
            query.Parameters.AddWithValue("$name", name);
            var result = await query.ExecuteScalarAsync(cancellationToken);
            return Convert.ToInt64(result) > 0;
        }

        async Task ApplyAsync(string name, string sql)
        {
            await using var update = connection.CreateCommand();
            update.CommandText = sql;
            await update.ExecuteNonQueryAsync(cancellationToken);

            await using var mark = connection.CreateCommand();
            mark.CommandText = """
                INSERT INTO AppMigrations (Name, AppliedAt)
                VALUES ($name, $now)
                ON CONFLICT(Name) DO NOTHING;
                """;
            mark.Parameters.AddWithValue("$name", name);
            mark.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await mark.ExecuteNonQueryAsync(cancellationToken);
        }

        // Каналы, созданные до появления подписей постов: включаем их один раз,
        // чтобы в ленте было видно, кто опубликовал пост.
        if (!await IsAppliedAsync("channels-sign-messages-default"))
        {
            await ApplyAsync(
                "channels-sign-messages-default",
                "UPDATE Spaces SET SignMessages = 1 WHERE Type = 'channel' AND SignMessages = 0;");
        }
    }

    /// <summary>Добавляет колонку подписей постов в уже созданную таблицу Spaces.</summary>
    private static async Task EnsureSpaceColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var info = connection.CreateCommand();
        info.CommandText = "PRAGMA table_info(Spaces);";
        await using var reader = await info.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            existing.Add(reader.GetString(1));
        }

        if (!existing.Contains("IsHidden"))
        {
            await using var alterHidden = connection.CreateCommand();
            alterHidden.CommandText = "ALTER TABLE Spaces ADD COLUMN IsHidden INTEGER NOT NULL DEFAULT 0;";
            await alterHidden.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!existing.Contains("SignMessages"))
        {
            await using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE Spaces ADD COLUMN SignMessages INTEGER NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync(cancellationToken);

            // Каналам, созданным до появления подписей, включаем их сразу:
            // иначе в ленте не видно, кто опубликовал пост.
            await using var enable = connection.CreateCommand();
            enable.CommandText = "UPDATE Spaces SET SignMessages = 1 WHERE Type = 'channel';";
            await enable.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!existing.Contains("AvatarBase64"))
        {
            await using var alterAvatar = connection.CreateCommand();
            alterAvatar.CommandText = "ALTER TABLE Spaces ADD COLUMN AvatarBase64 TEXT NOT NULL DEFAULT '';";
            await alterAvatar.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!existing.Contains("CallsEnabled"))
        {
            await using var alterCalls = connection.CreateCommand();
            alterCalls.CommandText = "ALTER TABLE Spaces ADD COLUMN CallsEnabled INTEGER NOT NULL DEFAULT 1;";
            await alterCalls.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Добавляет колонку мута в уже созданную таблицу SpaceMembers.</summary>
    private static async Task EnsureMemberColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var info = connection.CreateCommand();
        info.CommandText = "PRAGMA table_info(SpaceMembers);";
        await using var reader = await info.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            existing.Add(reader.GetString(1));
        }

        if (!existing.Contains("MutedUntilUnixMs"))
        {
            await using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE SpaceMembers ADD COLUMN MutedUntilUnixMs INTEGER NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Сохраняет «конверт» общего ключа пространства для участника.</summary>
    public async Task SaveSpaceKeyAsync(
        string spaceId,
        string userId,
        string envelope,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SpaceKeys (SpaceId, UserId, Envelope)
                VALUES ($spaceId, $userId, $envelope)
                ON CONFLICT(SpaceId, UserId) DO UPDATE SET Envelope = excluded.Envelope;
                """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$envelope", envelope);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Возвращает «конверт» ключа пространства для пользователя (или null).</summary>
    public async Task<string?> GetSpaceKeyAsync(
        string spaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Envelope FROM SpaceKeys WHERE SpaceId = $spaceId AND UserId = $userId;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$userId", userId);

        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    /// <summary>Возвращает «конверты» ключа пространства для всех участников.</summary>
    public async Task<Dictionary<string, string>> GetSpaceKeysAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT UserId, Envelope FROM SpaceKeys WHERE SpaceId = $spaceId;";
        command.Parameters.AddWithValue("$spaceId", spaceId);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }

    public async Task<SpaceDto> CreateAsync(
        string ownerId,
        string ownerUsername,
        CreateSpaceRequest request,
        CancellationToken cancellationToken = default)
    {
        // ID задаёт клиент: конверты ключа зашифрованы с привязкой к spaceId.
        // Для прямых вызовов (тесты, миграции) допускаем генерацию на сервере.
        if (!string.IsNullOrWhiteSpace(request.SpaceId) &&
            !Guid.TryParse(request.SpaceId, out _))
        {
            throw new ArgumentException("Некорректный ID пространства.", nameof(request));
        }

        var id = Guid.TryParse(request.SpaceId, out var parsedId)
            ? parsedId.ToString("N")
            : Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO Spaces
                        (Id, Name, Type, Description, IsPublic, IsHidden, OwnerId, CreatedAt, SignMessages, AvatarBase64, CallsEnabled)
                    VALUES
                        ($id, $name, $type, $description, $isPublic, $isHidden, $ownerId, $createdAt, $signMessages, '', 1);
                    """;
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$name", request.Name.Trim());
                insert.Parameters.AddWithValue("$type", request.Type);
                insert.Parameters.AddWithValue("$description", request.Description?.Trim() ?? string.Empty);
                insert.Parameters.AddWithValue("$isPublic", request.IsPublic ? 1 : 0);
                insert.Parameters.AddWithValue("$isHidden", request.IsHidden ? 1 : 0);
                insert.Parameters.AddWithValue("$ownerId", ownerId);
                insert.Parameters.AddWithValue("$createdAt", now.ToString("O"));
                // У каналов подписи постов включаем сразу: видно, кто опубликовал.
                insert.Parameters.AddWithValue(
                    "$signMessages",
                    string.Equals(request.Type, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var member = connection.CreateCommand())
            {
                member.CommandText = """
                    INSERT INTO SpaceMembers (SpaceId, UserId, Role, CanPost)
                    VALUES ($spaceId, $userId, $role, 1)
                    ON CONFLICT(SpaceId, UserId) DO NOTHING;
                    """;
                member.Parameters.AddWithValue("$spaceId", id);
                member.Parameters.AddWithValue("$userId", ownerId);
                member.Parameters.AddWithValue("$role", SpaceRoles.Owner);
                await member.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        finally
        {
            _writeLock.Release();
        }

        return await GetAsync(id, ownerId, cancellationToken) ?? throw new InvalidOperationException("Пространство не создано.");
    }

    public async Task<SpaceDto?> GetAsync(
        string spaceId,
        string viewerId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.Name, s.Type, s.Description, s.IsPublic, s.IsHidden, s.OwnerId,
                   COALESCE(m.Role, ''), COALESCE(m.CanPost, 0),
                   (SELECT COUNT(*) FROM SpaceMembers sm WHERE sm.SpaceId = s.Id),
                   (SELECT COUNT(*) FROM Topics t WHERE t.SpaceId = s.Id),
                   (SELECT Username FROM Users WHERE Users.Id = s.OwnerId),
                   s.SignMessages, s.AvatarBase64, s.CallsEnabled
            FROM Spaces s
            LEFT JOIN SpaceMembers m ON m.SpaceId = s.Id AND m.UserId = $viewerId
            WHERE s.Id = $spaceId
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$viewerId", viewerId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var ownerId = reader.GetString(6);
        var ownerUsername = reader.IsDBNull(11) ? ownerId : reader.GetString(11);

        return new SpaceDto
        {
            Id = reader.GetString(0),
            Name = reader.GetString(1),
            Type = reader.GetString(2),
            Description = reader.GetString(3),
            IsPublic = reader.GetInt64(4) == 1,
            IsHidden = reader.GetInt64(5) == 1,
            OwnerId = ownerId,
            OwnerUsername = ownerUsername,
            MyRole = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
            CanPost = !reader.IsDBNull(8) && reader.GetInt64(8) == 1,
            MemberCount = reader.GetInt32(9),
            TopicCount = reader.GetInt32(10),
            SignMessages = reader.GetInt64(12) == 1,
            AvatarBase64 = reader.IsDBNull(13) ? string.Empty : reader.GetString(13),
            CallsEnabled = reader.IsDBNull(14) || reader.GetInt64(14) == 1
        };
    }

    public async Task<List<SpaceDto>> ListForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.Name, s.Type, s.Description, s.IsPublic, s.IsHidden, s.OwnerId,
                   COALESCE(m.Role, ''), COALESCE(m.CanPost, 0),
                   (SELECT COUNT(*) FROM SpaceMembers sm WHERE sm.SpaceId = s.Id),
                   (SELECT COUNT(*) FROM Topics t WHERE t.SpaceId = s.Id),
                   (SELECT COALESCE(MAX(SentAtUnixMs), 0) FROM SpaceMessages sm WHERE sm.SpaceId = s.Id),
                   (SELECT COALESCE(Text, '') FROM SpaceMessages sm
                       WHERE sm.SpaceId = s.Id ORDER BY SentAtUnixMs DESC LIMIT 1),
                   (SELECT Username FROM Users WHERE Users.Id = s.OwnerId),
                   s.SignMessages, s.AvatarBase64, s.CallsEnabled
            FROM Spaces s
            LEFT JOIN SpaceMembers m ON m.SpaceId = s.Id AND m.UserId = $userId
            WHERE m.UserId IS NOT NULL OR (s.IsPublic = 1 AND s.IsHidden = 0)
            ORDER BY 11 DESC, s.Name COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$userId", userId);

        var result = new List<SpaceDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SpaceDto
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Type = reader.GetString(2),
                Description = reader.GetString(3),
                IsPublic = reader.GetInt64(4) == 1,
            IsHidden = reader.GetInt64(5) == 1,
                OwnerId = reader.GetString(6),
                MyRole = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                CanPost = !reader.IsDBNull(8) && reader.GetInt64(8) == 1,
                MemberCount = reader.GetInt32(9),
                TopicCount = reader.GetInt32(10),
                LastMessageAtUnixMs = reader.GetInt64(11),
                LastMessageText = reader.IsDBNull(12) ? string.Empty : reader.GetString(12),
                OwnerUsername = reader.IsDBNull(13) ? reader.GetString(6) : reader.GetString(13),
                SignMessages = reader.GetInt64(14) == 1,
                AvatarBase64 = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
                CallsEnabled = reader.IsDBNull(16) || reader.GetInt64(16) == 1
            });
        }

        return result;
    }

    /// <summary>Только пространства, где пользователь реально состоит.</summary>
    public async Task<List<SpaceDto>> ListMemberSpacesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.Name, s.Type, s.Description, s.IsPublic, s.IsHidden, s.OwnerId,
                   COALESCE(m.Role, ''), COALESCE(m.CanPost, 0),
                   (SELECT COUNT(*) FROM SpaceMembers sm WHERE sm.SpaceId = s.Id),
                   (SELECT COUNT(*) FROM Topics t WHERE t.SpaceId = s.Id),
                   (SELECT COALESCE(MAX(SentAtUnixMs), 0) FROM SpaceMessages sm WHERE sm.SpaceId = s.Id),
                   (SELECT COALESCE(Text, '') FROM SpaceMessages sm
                       WHERE sm.SpaceId = s.Id ORDER BY SentAtUnixMs DESC LIMIT 1),
                   (SELECT Username FROM Users WHERE Users.Id = s.OwnerId),
                   s.SignMessages, s.AvatarBase64, s.CallsEnabled
            FROM Spaces s
            INNER JOIN SpaceMembers m ON m.SpaceId = s.Id AND m.UserId = $userId
            ORDER BY 11 DESC, s.Name COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$userId", userId);

        var result = new List<SpaceDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SpaceDto
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Type = reader.GetString(2),
                Description = reader.GetString(3),
                IsPublic = reader.GetInt64(4) == 1,
                IsHidden = reader.GetInt64(5) == 1,
                OwnerId = reader.GetString(6),
                MyRole = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                CanPost = !reader.IsDBNull(8) && reader.GetInt64(8) == 1,
                MemberCount = reader.GetInt32(9),
                TopicCount = reader.GetInt32(10),
                LastMessageAtUnixMs = reader.GetInt64(11),
                LastMessageText = reader.IsDBNull(12) ? string.Empty : reader.GetString(12),
                OwnerUsername = reader.IsDBNull(13) ? reader.GetString(6) : reader.GetString(13),
                SignMessages = reader.GetInt64(14) == 1,
                AvatarBase64 = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
                CallsEnabled = reader.IsDBNull(16) || reader.GetInt64(16) == 1
            });
        }
        return result;
    }

    /// <summary>Реальное членство в пространстве — пропуск только для участников.</summary>
    public async Task<bool> IsMemberAsync(
        string spaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM SpaceMembers WHERE SpaceId = $spaceId AND UserId = $userId);
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$userId", userId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) != 0;
    }

    public async Task<List<SpaceMemberDto>> GetMembersAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT u.Id, u.Username, u.Tag, u.Nickname, m.Role, m.CanPost, m.MutedUntilUnixMs, u.SigningPublicKey
            FROM SpaceMembers m
            JOIN Users u ON u.Id = m.UserId
            WHERE m.SpaceId = $spaceId
            ORDER BY COALESCE(NULLIF(u.Nickname, ''), NULLIF(u.Tag, ''), u.Username) COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);

        var result = new List<SpaceMemberDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SpaceMemberDto
            {
                UserId = reader.GetString(0),
                Username = reader.GetString(1),
                Tag = reader.IsDBNull(2) || string.IsNullOrWhiteSpace(reader.GetString(2))
                    ? reader.GetString(1)
                    : reader.GetString(2),
                DisplayName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                Role = reader.GetString(4),
                CanPost = reader.GetInt64(5) == 1,
                OnlineStatus = "Онлайн",
                MutedUntilUnixMs = reader.GetInt64(6),
                SigningPublicKey = reader.IsDBNull(7) ? string.Empty : reader.GetString(7)
            });
        }

        return result;
    }

    public async Task<bool> AddMemberAsync(
        string spaceId,
        string userId,
        string? role,
        bool? canPost,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SpaceMembers (SpaceId, UserId, Role, CanPost)
                VALUES ($spaceId, $userId, $role, $canPost)
                ON CONFLICT(SpaceId, UserId) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$role", string.IsNullOrWhiteSpace(role) ? "member" : role);
            command.Parameters.AddWithValue("$canPost", canPost.HasValue ? (canPost.Value ? 1 : 0) : 1);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ============================== ЗАЯВКИ НА ВСТУПЛЕНИЕ ==============================

    /// <summary>Создаёт или обновляет заявку на вступление.</summary>
    // ============================== ССЫЛКИ-ПРИГЛАШЕНИЯ ==============================

    private async Task<SpaceInviteDto?> ReadInviteAsync(
        SqliteConnection connection,
        string token,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT i.Token, i.SpaceId, s.Name, s.Type, COALESCE(u.Username, ''),
                   i.CreatedAt, COALESCE(i.RevokedAt, 0), i.TokenEncrypted,
                   i.ExpiresAtUnixMs,
                   (SELECT COUNT(*) FROM SpaceMembers sm WHERE sm.SpaceId = i.SpaceId)
            FROM SpaceInvites i
            JOIN Spaces s ON s.Id = i.SpaceId
            LEFT JOIN Users u ON u.Id = i.CreatedBy
            WHERE i.Token = $tokenHash
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$tokenHash", _inviteTokens.Hash(token));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var expiresAt = reader.GetInt64(8);
        if (expiresAt > 0 && expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            return null;
        }

        var rawToken = _inviteTokens.Decrypt(reader.IsDBNull(7) ? null : reader.GetString(7));
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }

        return new SpaceInviteDto
        {
            Token = rawToken,
            SpaceId = reader.GetString(1),
            SpaceName = reader.GetString(2),
            SpaceType = reader.GetString(3),
            InviterUsername = reader.GetString(4),
            CreatedAtUnixMs = reader.GetInt64(5),
            RevokedAtUnixMs = reader.GetInt64(6),
            MemberCount = reader.GetInt32(9)
        };
    }

    public async Task<SpaceInviteDto?> GetInviteAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await ReadInviteAsync(connection, token.Trim(), cancellationToken);
    }

    public async Task<SpaceInviteDto?> GetActiveInviteAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TokenEncrypted FROM SpaceInvites
            WHERE SpaceId = $spaceId AND RevokedAt IS NULL
              AND (ExpiresAtUnixMs = 0 OR ExpiresAtUnixMs > $now)
            ORDER BY CreatedAt DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$now", now);
        var encrypted = await command.ExecuteScalarAsync(cancellationToken) as string;
        var token = _inviteTokens.Decrypt(encrypted);
        return string.IsNullOrWhiteSpace(token)
            ? null
            : await ReadInviteAsync(connection, token, cancellationToken);
    }

    public async Task<SpaceInviteDto?> GetOrCreateInviteAsync(
        string spaceId,
        string createdBy,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using (var existing = connection.CreateCommand())
            {
                existing.CommandText = """
                    SELECT TokenEncrypted FROM SpaceInvites
                    WHERE SpaceId = $spaceId AND RevokedAt IS NULL
                      AND (ExpiresAtUnixMs = 0 OR ExpiresAtUnixMs > $now)
                    ORDER BY CreatedAt DESC
                    LIMIT 1;
                    """;
                existing.Parameters.AddWithValue("$spaceId", spaceId);
                existing.Parameters.AddWithValue("$now", now);
                var encrypted = await existing.ExecuteScalarAsync(cancellationToken) as string;
                var active = _inviteTokens.Decrypt(encrypted);
                if (!string.IsNullOrWhiteSpace(active))
                {
                    return await ReadInviteAsync(connection, active, cancellationToken);
                }
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var expiresAt = _inviteLifetimeDays > 0
                ? now + (long)_inviteLifetimeDays * 24 * 60 * 60 * 1000
                : 0;
            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO SpaceInvites
                        (Token, SpaceId, CreatedBy, CreatedAt, RevokedAt, TokenEncrypted, ExpiresAtUnixMs)
                    VALUES ($hash, $spaceId, $createdBy, $createdAt, NULL, $encrypted, $expiresAt);
                    """;
                insert.Parameters.AddWithValue("$hash", _inviteTokens.Hash(token));
                insert.Parameters.AddWithValue("$spaceId", spaceId);
                insert.Parameters.AddWithValue("$createdBy", createdBy);
                insert.Parameters.AddWithValue("$createdAt", now);
                insert.Parameters.AddWithValue("$encrypted", _inviteTokens.Encrypt(token));
                insert.Parameters.AddWithValue("$expiresAt", expiresAt);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            return await ReadInviteAsync(connection, token, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> RevokeInvitesAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SpaceInvites
                SET RevokedAt = $now
                WHERE SpaceId = $spaceId AND RevokedAt IS NULL;
                """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> CreateJoinRequestAsync(
        string spaceId,
        string userId,
        string message,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            // Повторная заявка после отклонения — сбрасываем решение.
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SpaceJoinRequests (Id, SpaceId, UserId, Message, CreatedAt, ResolvedBy, Approved)
                VALUES ($id, $spaceId, $userId, $message, $createdAt, NULL, NULL)
                ON CONFLICT(SpaceId, UserId) DO UPDATE SET
                    Id = excluded.Id,
                    Message = excluded.Message,
                    CreatedAt = excluded.CreatedAt,
                    ResolvedBy = NULL,
                    Approved = NULL;
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$message", message.Trim());
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Список ожидающих заявок пространства.</summary>
    public async Task<List<SpaceJoinRequestDto>> ListPendingJoinRequestsAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.Id, r.SpaceId, s.Name, r.UserId, u.Username, r.Message, r.CreatedAt
            FROM SpaceJoinRequests r
            JOIN Spaces s ON s.Id = r.SpaceId
            LEFT JOIN Users u ON u.Id = r.UserId
            WHERE r.SpaceId = $spaceId AND r.Approved IS NULL
            ORDER BY r.CreatedAt ASC;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);

        var result = new List<SpaceJoinRequestDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SpaceJoinRequestDto
            {
                Id = reader.GetString(0),
                SpaceId = reader.GetString(1),
                SpaceName = reader.GetString(2),
                UserId = reader.GetString(3),
                Username = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                Message = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                CreatedAtUnixMs = reader.GetInt64(6)
            });
        }

        return result;
    }

    /// <summary>Решает заявку: принять или отклонить.</summary>
    public async Task<SpaceJoinRequestDto?> ResolveJoinRequestAsync(
        string requestId,
        bool approved,
        string resolvedBy,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            var request = await ReadJoinRequestAsync(connection, requestId, cancellationToken);
            if (request is null || request.Approved is not null)
            {
                return null;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SpaceJoinRequests
                SET ResolvedBy = $resolvedBy, Approved = $approved
                WHERE Id = $id AND Approved IS NULL;
                """;
            command.Parameters.AddWithValue("$resolvedBy", resolvedBy);
            command.Parameters.AddWithValue("$approved", approved ? 1 : 0);
            command.Parameters.AddWithValue("$id", requestId);

            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                return null;
            }

            request.Approved = approved;
            request.ResolvedBy = resolvedBy;
            return request;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Возвращает заявку по идентификатору (для проверки прав в ChatHub).</summary>
    public async Task<SpaceJoinRequestDto?> GetJoinRequestAsync(
        string requestId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await ReadJoinRequestAsync(connection, requestId, cancellationToken);
    }

    private static async Task<SpaceJoinRequestDto?> ReadJoinRequestAsync(
        SqliteConnection connection,
        string requestId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.Id, r.SpaceId, s.Name, r.UserId, u.Username, r.Message, r.CreatedAt,
                   r.ResolvedBy, r.Approved
            FROM SpaceJoinRequests r
            JOIN Spaces s ON s.Id = r.SpaceId
            LEFT JOIN Users u ON u.Id = r.UserId
            WHERE r.Id = $id;
            """;
        command.Parameters.AddWithValue("$id", requestId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new SpaceJoinRequestDto
        {
            Id = reader.GetString(0),
            SpaceId = reader.GetString(1),
            SpaceName = reader.GetString(2),
            UserId = reader.GetString(3),
            Username = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
            Message = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
            CreatedAtUnixMs = reader.GetInt64(6),
            ResolvedBy = reader.IsDBNull(7) ? null : reader.GetString(7),
            Approved = reader.IsDBNull(8) ? null : reader.GetInt64(8) != 0
        };
    }

    /// <summary>Замутить участника пространства на указанное время (Unix мс). 0 — снять мут.</summary>
    public async Task<bool> MuteSpaceMemberAsync(
        string spaceId,
        string userId,
        long mutedUntilUnixMs,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SpaceMembers
                SET MutedUntilUnixMs = $mutedUntil
                WHERE SpaceId = $spaceId AND UserId = $userId;
                """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$mutedUntil", mutedUntilUnixMs);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Снять мут с участника пространства.</summary>
    public async Task<bool> UnmuteSpaceMemberAsync(
        string spaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        return await MuteSpaceMemberAsync(spaceId, userId, 0, cancellationToken);
    }

    /// <summary>Замучен ли участник пространства прямо сейчас.</summary>
    public async Task<bool> IsMemberMutedAsync(
        string spaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MutedUntilUnixMs FROM SpaceMembers
            WHERE SpaceId = $spaceId AND UserId = $userId;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$userId", userId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return false;
        }

        return reader.GetInt64(0) > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    public async Task<bool> UpdateAsync(
        string spaceId,
        string name,
        string description,
        bool? isPublic = null,
        bool? isHidden = null,
        bool? signMessages = null,
        string? avatarBase64 = null,
        bool? callsEnabled = null,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Spaces
                SET Name = $name,
                    Description = $description,
                    IsPublic = COALESCE($isPublic, IsPublic),
                    IsHidden = COALESCE($isHidden, IsHidden),
                    SignMessages = COALESCE($signMessages, SignMessages),
                    AvatarBase64 = CASE WHEN $avatar IS NULL THEN AvatarBase64 ELSE $avatar END,
                    CallsEnabled = COALESCE($callsEnabled, CallsEnabled)
                WHERE Id = $spaceId;
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$description", description);
            command.Parameters.AddWithValue(
                "$isPublic",
                isPublic.HasValue ? (isPublic.Value ? 1 : 0) : DBNull.Value);
            command.Parameters.AddWithValue(
                "$isHidden",
                isHidden.HasValue ? (isHidden.Value ? 1 : 0) : DBNull.Value);
            command.Parameters.AddWithValue(
                "$signMessages",
                signMessages.HasValue ? (signMessages.Value ? 1 : 0) : DBNull.Value);
            command.Parameters.AddWithValue(
                "$avatar",
                avatarBase64 is null ? DBNull.Value : avatarBase64);
            command.Parameters.AddWithValue(
                "$callsEnabled",
                callsEnabled.HasValue ? (callsEnabled.Value ? 1 : 0) : DBNull.Value);
            command.Parameters.AddWithValue("$spaceId", spaceId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> UpdateMemberAsync(
        string spaceId,
        string userId,
        string role,
        bool canPost,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SpaceMembers
                SET Role = $role,
                    CanPost = $canPost
                WHERE SpaceId = $spaceId AND UserId = $userId;
                """;
            command.Parameters.AddWithValue("$role", role);
            command.Parameters.AddWithValue("$canPost", canPost ? 1 : 0);
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> RemoveMemberAsync(
        string spaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM SpaceMembers WHERE SpaceId = $spaceId AND UserId = $userId;";
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$userId", userId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteAsync(
        string spaceId,
        string requesterId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var check = connection.CreateCommand())
            {
                check.CommandText = """
                    SELECT OwnerId FROM Spaces WHERE Id = $spaceId AND OwnerId = $requesterId;
                    """;
                check.Parameters.AddWithValue("$spaceId", spaceId);
                check.Parameters.AddWithValue("$requesterId", requesterId);

                var owner = await check.ExecuteScalarAsync(cancellationToken) as string;
                if (owner is null)
                {
                    return false;
                }
            }

            await using var delete = connection.CreateCommand();
            delete.CommandText = """
                DELETE FROM SpaceMessages WHERE SpaceId = $spaceId;
                DELETE FROM Topics WHERE SpaceId = $spaceId;
                DELETE FROM SpaceMembers WHERE SpaceId = $spaceId;
                DELETE FROM Spaces WHERE Id = $spaceId;
                """;
            delete.Parameters.AddWithValue("$spaceId", spaceId);

            await delete.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<string> SaveMessageAsync(
        string spaceId,
        string? topicId,
        string senderId,
        string senderUsername,
        string text,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SpaceMessages
                    (Id, SpaceId, TopicId, SenderId, SenderUsername, Text, SentAtUnixMs)
                VALUES
                    ($id, $spaceId, $topicId, $senderId, $senderUsername, $text, $sentAt);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$topicId", (object?)topicId ?? DBNull.Value);
            command.Parameters.AddWithValue("$senderId", senderId);
            command.Parameters.AddWithValue("$senderUsername", senderUsername);
            command.Parameters.AddWithValue("$text", text);
            command.Parameters.AddWithValue("$sentAt", now);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }

        return id;
    }

    /// <summary>Сохраняет зашифрованное сообщение пространства.</summary>
    public async Task SaveEncryptedMessageAsync(
        SpaceMessageDto message,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(message.TopicId))
            {
                await using var topic = connection.CreateCommand();
                topic.CommandText = """
                    SELECT 1 FROM Topics
                    WHERE Id = $topicId AND SpaceId = $spaceId AND IsClosed = 0
                    LIMIT 1;
                    """;
                topic.Parameters.AddWithValue("$topicId", message.TopicId);
                topic.Parameters.AddWithValue("$spaceId", message.SpaceId);
                if (await topic.ExecuteScalarAsync(cancellationToken) is null)
                {
                    throw new InvalidOperationException(
                        "Тема не найдена, закрыта или принадлежит другому пространству.");
                }
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SpaceMessages
                    (Id, SpaceId, TopicId, SenderId, SenderUsername, Text,
                     SentAtUnixMs, Nonce, Tag, Ciphertext, Signature)
                VALUES
                    ($id, $spaceId, $topicId, $senderId, $senderUsername, '',
                     $sentAt, $nonce, $tag, $ciphertext, $signature);
                """;
            command.Parameters.AddWithValue("$id", message.Id);
            command.Parameters.AddWithValue("$spaceId", message.SpaceId);
            command.Parameters.AddWithValue("$topicId", (object?)message.TopicId ?? DBNull.Value);
            command.Parameters.AddWithValue("$senderId", message.SenderId);
            command.Parameters.AddWithValue("$senderUsername", message.SenderUsername);
            command.Parameters.AddWithValue("$sentAt", message.SentAtUnixMs);
            command.Parameters.AddWithValue("$nonce", message.Nonce);
            command.Parameters.AddWithValue("$tag", message.Tag);
            command.Parameters.AddWithValue("$ciphertext", message.Ciphertext);
            command.Parameters.AddWithValue("$signature", message.Signature);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Возвращает зашифрованные сообщения пространства. withoutTopicOnly —
    /// только сообщения вне тем (корень форума), иначе лента перемешивается с топиками.</summary>
    public async Task<List<SpaceMessageDto>> ListEncryptedMessagesAsync(
        string spaceId,
        string? topicId,
        int limit,
        bool withoutTopicOnly = false,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = topicId is null
            ? withoutTopicOnly
                ? """
                  SELECT m.Id, m.SpaceId, m.TopicId, m.SenderId, m.SenderUsername,
                         m.Nonce, m.Tag, m.Ciphertext, m.Signature, m.SentAtUnixMs,
                         m.EditedAtUnixMs, m.IsPinned, COALESCE(u.SigningPublicKey, '')
                  FROM SpaceMessages m
                  LEFT JOIN Users u ON u.Id = m.SenderId
                  WHERE m.SpaceId = $spaceId AND m.TopicId IS NULL AND m.Ciphertext <> ''
                  ORDER BY m.SentAtUnixMs DESC
                  LIMIT $limit;
                  """
                : """
                  SELECT m.Id, m.SpaceId, m.TopicId, m.SenderId, m.SenderUsername,
                         m.Nonce, m.Tag, m.Ciphertext, m.Signature, m.SentAtUnixMs,
                         m.EditedAtUnixMs, m.IsPinned, COALESCE(u.SigningPublicKey, '')
                  FROM SpaceMessages m
                  LEFT JOIN Users u ON u.Id = m.SenderId
                  WHERE m.SpaceId = $spaceId AND m.Ciphertext <> ''
                  ORDER BY m.SentAtUnixMs DESC
                  LIMIT $limit;
                  """
            : """
              SELECT m.Id, m.SpaceId, m.TopicId, m.SenderId, m.SenderUsername,
                     m.Nonce, m.Tag, m.Ciphertext, m.Signature, m.SentAtUnixMs,
                     m.EditedAtUnixMs, m.IsPinned, COALESCE(u.SigningPublicKey, '')
              FROM SpaceMessages m
              LEFT JOIN Users u ON u.Id = m.SenderId
              WHERE m.SpaceId = $spaceId AND m.TopicId = $topicId AND m.Ciphertext <> ''
              ORDER BY m.SentAtUnixMs DESC
              LIMIT $limit;
              """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$limit", limit);
        if (topicId is not null)
        {
            command.Parameters.AddWithValue("$topicId", topicId);
        }

        var result = new List<SpaceMessageDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SpaceMessageDto
            {
                Id = reader.GetString(0),
                SpaceId = reader.GetString(1),
                TopicId = reader.IsDBNull(2) ? null : reader.GetString(2),
                SenderId = reader.GetString(3),
                SenderUsername = reader.GetString(4),
                Nonce = reader.GetString(5),
                Tag = reader.GetString(6),
                Ciphertext = reader.GetString(7),
                Signature = reader.GetString(8),
                SentAtUnixMs = reader.GetInt64(9),
                EditedAtUnixMs = reader.GetInt64(10),
                IsPinned = reader.GetInt64(11) != 0,
                SigningPublicKey = reader.IsDBNull(12) ? string.Empty : reader.GetString(12)
            });
        }

        result.Reverse();
        await FillReactionsAsync(result, cancellationToken);
        await FillViewCountsAsync(result, cancellationToken);
        return result;
    }

    /// <summary>Возвращает одно сообщение пространства с реакциями или null.</summary>
    public async Task<SpaceMessageDto?> GetEncryptedMessageAsync(
        string spaceId,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.Id, m.SpaceId, m.TopicId, m.SenderId, m.SenderUsername,
                   m.Nonce, m.Tag, m.Ciphertext, m.Signature, m.SentAtUnixMs,
                   m.EditedAtUnixMs, m.IsPinned, COALESCE(u.SigningPublicKey, '')
            FROM SpaceMessages m
            LEFT JOIN Users u ON u.Id = m.SenderId
            WHERE m.SpaceId = $spaceId AND m.Id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);
        command.Parameters.AddWithValue("$id", messageId);

        SpaceMessageDto? message = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                message = ReadMessage(reader);
            }
        }

        if (message is not null)
        {
            await FillReactionsAsync(new List<SpaceMessageDto> { message }, cancellationToken);
        }

        return message;
    }

    /// <summary>Заменяет шифротекст сообщения при редактировании автором.</summary>
    public async Task<bool> UpdateEncryptedMessageAsync(
        SpaceMessageDto message,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SpaceMessages
                SET Nonce = $nonce, Tag = $tag, Ciphertext = $ciphertext,
                    Signature = $signature, EditedAtUnixMs = $editedAt
                WHERE SpaceId = $spaceId AND Id = $id AND SenderId = $senderId;
                """;
            command.Parameters.AddWithValue("$nonce", message.Nonce);
            command.Parameters.AddWithValue("$tag", message.Tag);
            command.Parameters.AddWithValue("$ciphertext", message.Ciphertext);
            command.Parameters.AddWithValue("$signature", message.Signature);
            command.Parameters.AddWithValue("$editedAt", message.EditedAtUnixMs);
            command.Parameters.AddWithValue("$spaceId", message.SpaceId);
            command.Parameters.AddWithValue("$id", message.Id);
            command.Parameters.AddWithValue("$senderId", message.SenderId);

            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Удаляет сообщение пространства вместе с его реакциями.</summary>
    public async Task<bool> DeleteEncryptedMessageAsync(
        string spaceId,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var reactions = connection.CreateCommand())
            {
                reactions.CommandText = "DELETE FROM SpaceMessageReactions WHERE MessageId = $id;";
                reactions.Parameters.AddWithValue("$id", messageId);
                await reactions.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM SpaceMessages WHERE SpaceId = $spaceId AND Id = $id;";
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$id", messageId);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Добавляет или снимает реакцию участника на сообщение.</summary>
    public async Task SetReactionAsync(
        string spaceId,
        string messageId,
        string userId,
        string emoji,
        bool on,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = on
                ? """
                  INSERT OR IGNORE INTO SpaceMessageReactions (MessageId, UserId, Emoji)
                  SELECT m.Id, $userId, $emoji FROM SpaceMessages m
                  WHERE m.Id = $id AND m.SpaceId = $spaceId;
                  """
                : """
                  DELETE FROM SpaceMessageReactions
                  WHERE MessageId = $id AND UserId = $userId AND Emoji = $emoji
                    AND MessageId IN (SELECT Id FROM SpaceMessages WHERE Id = $id AND SpaceId = $spaceId);
                  """;
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$id", messageId);
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$emoji", emoji);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Закрепляет или открепляет сообщение пространства.</summary>
    public async Task SetPinnedAsync(
        string spaceId,
        string messageId,
        bool pinned,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE SpaceMessages SET IsPinned = $pinned WHERE SpaceId = $spaceId AND Id = $id;";
            command.Parameters.AddWithValue("$pinned", pinned ? 1 : 0);
            command.Parameters.AddWithValue("$spaceId", spaceId);
            command.Parameters.AddWithValue("$id", messageId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static SpaceMessageDto ReadMessage(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        SpaceId = reader.GetString(1),
        TopicId = reader.IsDBNull(2) ? null : reader.GetString(2),
        SenderId = reader.GetString(3),
        SenderUsername = reader.GetString(4),
        Nonce = reader.GetString(5),
        Tag = reader.GetString(6),
        Ciphertext = reader.GetString(7),
        Signature = reader.GetString(8),
        SentAtUnixMs = reader.GetInt64(9),
        EditedAtUnixMs = reader.GetInt64(10),
        IsPinned = reader.GetInt64(11) != 0,
        SigningPublicKey = reader.IsDBNull(12) ? string.Empty : reader.GetString(12)
    };

    /// <summary>Загружает реакции для списка сообщений одним запросом.</summary>
    private async Task FillReactionsAsync(
        List<SpaceMessageDto> messages,
        CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            return;
        }

        var byId = messages.ToDictionary(item => item.Id, StringComparer.Ordinal);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MessageId, UserId, Emoji FROM SpaceMessageReactions
            WHERE MessageId IN (SELECT value FROM json_each($ids));
            """;
        command.Parameters.AddWithValue("$ids",
            JsonSerializer.Serialize(messages.Select(m => m.Id).ToList()));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (byId.TryGetValue(reader.GetString(0), out var message))
            {
                message.Reactions.Add(new Reaction
                {
                    UserId = reader.GetString(1),
                    Emoji = reader.GetString(2)
                });
            }
        }
    }

    public async Task<TopicDto> CreateTopicAsync(
        string spaceId,
        string title,
        string createdBy,
        string createdByUsername,
        string? firstMessage,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO Topics (Id, SpaceId, Title, CreatedBy, CreatedAt, Position)
                    VALUES ($id, $spaceId, $title, $createdBy, $createdAt, $position);
                    """;
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$spaceId", spaceId);
                insert.Parameters.AddWithValue("$title", title.Trim());
                insert.Parameters.AddWithValue("$createdBy", createdBy);
                insert.Parameters.AddWithValue("$createdAt", now.ToString("O"));

                // Новая тема встаёт в конец списка форума.
                insert.Parameters.AddWithValue("$position", await NextTopicPositionAsync(
                    connection,
                    spaceId,
                    cancellationToken));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            var hasFirstMessage = !string.IsNullOrWhiteSpace(firstMessage);
            if (hasFirstMessage)
            {
                // Вставляем здесь же, а не через SaveMessageAsync: тот берёт
                // тот же _writeLock и навсегда блокирует репозиторий.
                await using var message = connection.CreateCommand();
                message.CommandText = """
                    INSERT INTO SpaceMessages
                        (Id, SpaceId, TopicId, SenderId, SenderUsername, Text, SentAtUnixMs)
                    VALUES
                        ($messageId, $spaceId, $topicId, $senderId, $senderUsername, $text, $sentAt);
                    """;
                message.Parameters.AddWithValue("$messageId", Guid.NewGuid().ToString("N"));
                message.Parameters.AddWithValue("$spaceId", spaceId);
                message.Parameters.AddWithValue("$topicId", id);
                message.Parameters.AddWithValue("$senderId", createdBy);
                message.Parameters.AddWithValue("$senderUsername", createdByUsername);
                message.Parameters.AddWithValue("$text", firstMessage);
                message.Parameters.AddWithValue("$sentAt", now.ToUnixTimeMilliseconds());
                await message.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        finally
        {
            _writeLock.Release();
        }

        var createdAt = now.ToUnixTimeMilliseconds();
        var withFirstMessage = !string.IsNullOrWhiteSpace(firstMessage);
        return new TopicDto
        {
            Id = id,
            SpaceId = spaceId,
            Title = title.Trim(),
            CreatedBy = createdBy,
            CreatedByUsername = createdByUsername,
            CreatedAtUnixMs = createdAt,
            MessageCount = withFirstMessage ? 1 : 0,
            LastMessageAtUnixMs = withFirstMessage ? createdAt : 0
        };
    }

    /// <summary>Следующая позиция темы в списке форума (после последней).</summary>
    private static async Task<int> NextTopicPositionAsync(
        SqliteConnection connection,
        string spaceId,
        CancellationToken cancellationToken)
    {
        await using var query = connection.CreateCommand();
        query.CommandText = "SELECT COALESCE(MAX(Position), 0) + 1 FROM Topics WHERE SpaceId = $spaceId;";
        query.Parameters.AddWithValue("$spaceId", spaceId);
        var value = await query.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(value);
    }

    public async Task<List<TopicDto>> ListTopicsAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.Id, t.SpaceId, t.Title, t.CreatedBy, u.Username, t.CreatedAt,
                   (SELECT COUNT(*) FROM SpaceMessages sm WHERE sm.TopicId = t.Id),
                   (SELECT COALESCE(MAX(SentAtUnixMs), 0) FROM SpaceMessages sm WHERE sm.TopicId = t.Id),
                   t.IsClosed, t.Position, t.IsPinned
            FROM Topics t
            LEFT JOIN Users u ON u.Id = t.CreatedBy
            WHERE t.SpaceId = $spaceId
            ORDER BY t.IsPinned DESC, t.Position ASC, t.CreatedAt DESC;
            """;
        command.Parameters.AddWithValue("$spaceId", spaceId);

        var result = new List<TopicDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new TopicDto
            {
                Id = reader.GetString(0),
                SpaceId = reader.GetString(1),
                Title = reader.GetString(2),
                CreatedBy = reader.GetString(3),
                CreatedByUsername = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                CreatedAtUnixMs = DateTimeOffset.Parse(
                    reader.GetString(5),
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind).ToUnixTimeMilliseconds(),
                MessageCount = reader.GetInt32(6),
                LastMessageAtUnixMs = reader.GetInt64(7),
                IsClosed = reader.GetInt64(8) != 0,
                Position = reader.GetInt32(9),
                IsPinned = reader.GetInt64(10) != 0
            });
        }

        return result;
    }

    /// <summary>Переименовывает тему форума.</summary>
    public async Task<bool> RenameTopicAsync(
        string spaceId,
        string topicId,
        string title,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Topics SET Title = $title
                WHERE Id = $topicId AND SpaceId = $spaceId;
                """;
            command.Parameters.AddWithValue("$title", title.Trim());
            command.Parameters.AddWithValue("$topicId", topicId);
            command.Parameters.AddWithValue("$spaceId", spaceId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Закрывает или открывает тему форума.</summary>
    public async Task<bool> SetTopicClosedAsync(
        string spaceId,
        string topicId,
        bool isClosed,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Topics SET IsClosed = $isClosed
                WHERE Id = $topicId AND SpaceId = $spaceId;
                """;
            command.Parameters.AddWithValue("$isClosed", isClosed ? 1 : 0);
            command.Parameters.AddWithValue("$topicId", topicId);
            command.Parameters.AddWithValue("$spaceId", spaceId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Меняет порядок темы в списке форума.</summary>
    public async Task<bool> SetTopicPositionAsync(
        string spaceId,
        string topicId,
        int position,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Topics SET Position = $position
                WHERE Id = $topicId AND SpaceId = $spaceId;
                """;
            command.Parameters.AddWithValue("$position", position);
            command.Parameters.AddWithValue("$topicId", topicId);
            command.Parameters.AddWithValue("$spaceId", spaceId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Закрепляет или открепляет тему форума/канал сообщества.</summary>
    public async Task<bool> SetTopicPinnedAsync(
        string spaceId,
        string topicId,
        bool isPinned,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Topics SET IsPinned = $pinned
                WHERE Id = $topicId AND SpaceId = $spaceId;
                """;
            command.Parameters.AddWithValue("$pinned", isPinned ? 1 : 0);
            command.Parameters.AddWithValue("$topicId", topicId);
            command.Parameters.AddWithValue("$spaceId", spaceId);

            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteTopicAsync(
        string spaceId,
        string topicId,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var messages = connection.CreateCommand();
            messages.CommandText = """
                DELETE FROM SpaceMessages
                WHERE TopicId = $topicId AND SpaceId = $spaceId;
                """;
            messages.Parameters.AddWithValue("$topicId", topicId);
            messages.Parameters.AddWithValue("$spaceId", spaceId);
            await messages.ExecuteNonQueryAsync(cancellationToken);

            await using var topic = connection.CreateCommand();
            topic.CommandText = "DELETE FROM Topics WHERE Id = $topicId AND SpaceId = $spaceId;";
            topic.Parameters.AddWithValue("$topicId", topicId);
            topic.Parameters.AddWithValue("$spaceId", spaceId);
            return await topic.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<string>> GetMemberIdsAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT UserId FROM SpaceMembers WHERE SpaceId = $spaceId;";
        command.Parameters.AddWithValue("$spaceId", spaceId);

        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    /// <summary>
    /// Возвращает идентификаторы пространств, участником которых является пользователь.
    /// Нужно, чтобы при подключении к серверу он вступил в группы SignalR
    /// и получал сообщения, реакции и закрепления пространств.
    /// </summary>
    public async Task<List<string>> GetSpaceIdsForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT DISTINCT SpaceId FROM SpaceMembers WHERE UserId = $userId;";
        command.Parameters.AddWithValue("$userId", userId);

        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}