using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecureChat.Core.Contracts;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

public sealed class StoredMessage
{
    public string Id { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;

    /// <summary>Подпись к медиа-вложению; отображается под медиа в том же пузыре.</summary>
    public string? Caption { get; set; }

    public long SentAtUnixMs { get; set; }

    /// <summary>Время автоудаления сообщения (0 — бессрочно).</summary>
    public long ExpireAtUnixMs { get; set; }
    public bool IsMine { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Kind { get; set; } = MessageKinds.Text;
    public string MediaId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long MediaSize { get; set; }
    public string MediaKey { get; set; } = string.Empty;
    public string MediaNonce { get; set; } = string.Empty;
    public string MediaTag { get; set; } = string.Empty;
    public int MediaWidth { get; set; }
    public int MediaHeight { get; set; }
    public long MediaDurationMs { get; set; }
    public string? ThumbnailBase64 { get; set; }
    public string? ThumbnailContentType { get; set; }
    public bool MediaDownloaded { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsForwarded { get; set; }
    public string? ForwardedFrom { get; set; }
    public string? ReplyToMessageId { get; set; }
    public string? ReplyToText { get; set; }
    public string? ReplyToFileName { get; set; }
    public string? ReplyToSender { get; set; }
    public bool IsEdited { get; set; }
    public string? EditedText { get; set; }

    /// <summary>
    /// Предыдущие версии текста сообщения (JSON-массив <see cref="MessageEditVersion"/>).
    /// Отсутствует у сообщений, созданных до появления истории правок.
    /// </summary>
    public string? EditHistoryJson { get; set; }

    public string DeliveryStatus { get; set; } = "Отправка";
    public string SenderUsername { get; set; } = string.Empty;
    public string? SenderAvatarBase64 { get; set; }
    public bool IsPinned { get; set; } = false;
    public bool IsBookmarked { get; set; }
    public string? ReactionsJson { get; set; } = string.Empty;
    public bool IsDraft { get; set; } = false;
    public string? DraftText { get; set; } = string.Empty;

    /// <summary>Идентификатор альбома (несколько фото одним блоком).</summary>
    public string? AlbumId { get; set; }

    /// <summary>Номер вложения в альбоме (с нуля).</summary>
    public int AlbumIndex { get; set; }

    /// <summary>Всего вложений в альбоме.</summary>
    public int AlbumCount { get; set; }

    /// <summary>Одноразовое сообщение: исчезает у получателя после просмотра.</summary>
    public bool IsOnce { get; set; }
}

/// <summary>Одна предыдущая версия текста сообщения в истории правок.</summary>
public sealed class MessageEditVersion
{
    public string Text { get; set; } = string.Empty;

    /// <summary>Время, когда эта версия была активна (Unix мс).</summary>
    public long AtUnixMs { get; set; }
}

public sealed class StoredConversation
{
    public string UserId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;

    /// <summary>Отображаемое имя собеседника (публичный профиль).</summary>
    public string Nickname { get; set; } = string.Empty;

    /// <summary>Публичный уникальный тег (@username) для упоминаний и поиска.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>Локальное имя контакта: синхронизируется между своими устройствами (E2E).</summary>
    public string LocalAlias { get; set; } = string.Empty;

    /// <summary>Время последнего локального изменения имени контакта (Unix мс, 0 — не менялось).</summary>
    public long LocalAliasUpdatedAtUnixMs { get; set; }

    /// <summary>Локальная заметка о контакте: синхронизируется между своими устройствами (E2E).</summary>
    public string LocalNote { get; set; } = string.Empty;

    /// <summary>Время последнего локального изменения заметки (Unix мс, 0 — не менялось).</summary>
    public long LocalNoteUpdatedAtUnixMs { get; set; }

    /// <summary>Контакт отмечен звёздочкой в локальном списке контактов.</summary>
    public bool IsFavorite { get; set; }

    /// <summary>Время последнего локального изменения отметки «избранное» (Unix мс, 0 — не менялось).</summary>
    public long FavoriteUpdatedAtUnixMs { get; set; }
    /// <summary>Чат закреплён вверху списка.</summary>
    public bool IsPinned { get; set; }

    /// <summary>Время последнего локального изменения закрепления (Unix мс).</summary>
    public long PinnedUpdatedAtUnixMs { get; set; }

    /// <summary>Имя для показа в списках/шапке: локальное имя, иначе ник, иначе @тег, иначе логин.</summary>
    [JsonIgnore]
    public string DisplayName => string.Equals(Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase)
        ? Username
        : !string.IsNullOrWhiteSpace(LocalAlias)
            ? LocalAlias
            : !string.IsNullOrWhiteSpace(Nickname)
                ? Nickname
                : !string.IsNullOrWhiteSpace(Tag)
                    ? "@" + Tag
                    : Username;

    /// <summary>Публичный тег с @ (с fallback на логин для старых записей).</summary>
    [JsonIgnore]
    public string PublicTag => "@" + (string.IsNullOrWhiteSpace(Tag) ? Username : Tag);

    public string EncryptionPublicKey { get; set; } = string.Empty;
    public string SigningPublicKey { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string OnlineStatus { get; set; } = "Онлайн";
    public string OnlineStatusColor { get; set; } = "#3BA55D";
    public long LastSeenUnixMs { get; set; }
    public string Bio { get; set; } = string.Empty;
    public string? AvatarBase64 { get; set; }
    public string DraftText { get; set; } = string.Empty;
    public string LastMessage { get; set; } = string.Empty;
    public long LastMessageAtUnixMs { get; set; }
    public int UnreadCount { get; set; }
    public bool KeysChanged { get; set; }
    public bool KeyVerified { get; set; }
    public bool IsArchived { get; set; }

    /// <summary>Чат скрыт: виден только после ввода PIN-кода в разделе «Скрытые чаты».</summary>
    public bool IsHidden { get; set; }

    /// <summary>Защищённый чат: запрет скриншотов, копирования, пересылки и превью в уведомлениях.</summary>
    public bool IsProtected { get; set; }

    /// <summary>TTL чата в минутах; 0 — сообщения не исчезают автоматически.</summary>
    public int TtlMinutes { get; set; }

    /// <summary>Уведомления и звук для этого чата отключены.</summary>
    public bool IsMuted { get; set; }
    public List<StoredMessage> Messages { get; set; } = new();
}

/// <summary>Совпадение при глобальном поиске по локальной истории.</summary>
public sealed class StoredMessageSearchResult
{
    public required string Username { get; init; }
    public required string MessageId { get; init; }
    public required string Text { get; init; }
    public long SentAtUnixMs { get; init; }
    public bool IsMine { get; init; }
    public string Kind { get; init; } = string.Empty;
    public bool HasMedia { get; init; }
}

/// <summary>Пользовательская папка чатов: имя и список логинов внутри неё.</summary>
public sealed class StoredChatFolder
{
    public required string Name { get; set; }
    public List<string> Usernames { get; set; } = new();
    public string Icon { get; set; } = "📁";
    public string Color { get; set; } = string.Empty;
}

/// <summary>
/// Снимок локальной истории для переноса на другое устройство.
/// Перед отправкой шифруется паролем аккаунта на клиенте.
/// </summary>
public sealed class HistoryArchive
{
    public int SchemaVersion { get; set; } = 1;
    public string Username { get; set; } = string.Empty;
    public long CreatedAtUnixMs { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public List<StoredConversation> Conversations { get; set; } = new();
    public List<StoredChatFolder> ChatFolders { get; set; } = new();
    public List<StoredSpaceMessage> SpaceMessages { get; set; } = new();
    public Dictionary<string, long> SpaceTopicLastRead { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public List<string> SpaceMutedIds { get; set; } = new();
    public List<string> SpacePinnedIds { get; set; } = new();
}

/// <summary>Итог слияния архива с локальной историей.</summary>
public sealed class HistoryImportResult
{
    public int AddedConversations { get; set; }
    public int AddedMessages { get; set; }
    public int AddedSpaceMessages { get; set; }
    public int AddedFolders { get; set; }

    /// <summary>При слиянии обновились локальные метаданные/флаги существующих чатов.</summary>
    public bool MetadataChanged { get; set; }
}

/// <summary>Результат поиска по локальному кэшу сообщений пространств.</summary>
public sealed class StoredSpaceMessageSearchResult
{
    public string SpaceId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string SenderUsername { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public long SentAtUnixMs { get; set; }
}

/// <summary>Расшифрованная копия сообщения пространства для офлайн-доступа.</summary>
public sealed class StoredSpaceMessage
{
    public string Id { get; set; } = string.Empty;
    public string SpaceId { get; set; } = string.Empty;
    public string? TopicId { get; set; }
    public string SenderId { get; set; } = string.Empty;
    public string SenderUsername { get; set; } = string.Empty;
    public long SentAtUnixMs { get; set; }
    public long EditedAtUnixMs { get; set; }
    public bool IsPinned { get; set; }
    public int ViewCount { get; set; }
    public string PayloadJson { get; set; } = string.Empty;
}

/// <summary>Локальная запись о групповом звонке в пространстве (не уходит на сервер).</summary>
public sealed class StoredSpaceCallLog
{
    public string Id { get; set; } = string.Empty;
    public string SpaceId { get; set; } = string.Empty;
    public string? TopicId { get; set; }
    public long SentAtUnixMs { get; set; }
    public string Text { get; set; } = string.Empty;
}

public sealed class LocalState
{
    public List<StoredConversation> Conversations { get; set; } = new();

    /// <summary>Пользовательские папки чатов; порядок = порядок вкладок.</summary>
    public List<StoredChatFolder> ChatFolders { get; set; } = new();

    /// <summary>Обои пространств: spaceId -> путь к файлу.</summary>
    public Dictionary<string, string> SpaceWallpaperPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Обои пространств: spaceId -> затемнять вуалью.</summary>
    public Dictionary<string, bool> SpaceWallpaperDims { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Пространства с отключённым звуком (локальная настройка устройства).</summary>
    public List<string> SpaceMutedIds { get; set; } = new();
    /// <summary>Закреплённые вверху списка пространства (локальная настройка устройства).</summary>
    public List<string> SpacePinnedIds { get; set; } = new();

    /// <summary>Свои пакеты GIF и стикеров, импортированные на устройство.</summary>
    public List<CustomPack> CustomPacks { get; set; } = new();

    /// <summary>Отложенные посты пространств (уже зашифрованные, ждут своего времени).</summary>
    public List<ScheduledSpacePost> ScheduledSpacePosts { get; set; } = new();
    public List<ScheduledPrivateMessage> ScheduledPrivateMessages { get; set; } = new();

    /// <summary>Кэш расшифрованных сообщений пространств.</summary>
    public List<StoredSpaceMessage> SpaceMessages { get; set; } = new();

    /// <summary>Локальная история звонков в пространствах (только на устройстве).</summary>
    public List<StoredSpaceCallLog> SpaceCallLogs { get; set; } = new();

    /// <summary>TOFU-ключи подписи участников пространств: spaceId|userId → signing public key.</summary>
    public Dictionary<string, string> SpaceMemberSigningKeys { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Последнее прочитанное сообщение темы форума: spaceId|topicId -> Unix ms.</summary>
    public Dictionary<string, long> SpaceTopicLastRead { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Истории (24 часа).</summary>
    public List<StoredStory> Stories { get; set; } = new();
}

/// <summary>История: текстовый/медиа-пост, доступный 24 часа.</summary>
public sealed class StoredStory
{
    public string Id { get; set; } = string.Empty;
    public string OwnerUsername { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string ImageBase64 { get; set; } = string.Empty;
    public long CreatedAtUnixMs { get; set; }
    public int LifetimeHours { get; set; } = 24;
    public long ExpiresAtUnixMs => CreatedAtUnixMs + LifetimeHours * 60L * 60 * 1000;
}

/// <summary>Пользовательский пак: набор файлов (GIF или стикеры) на устройстве.</summary>
public sealed class CustomPack
{
    public required string Id { get; set; }
    public required string Name { get; set; }

    /// <summary>"gif" — анимированные GIF, "sticker" — картинки-стикеры.</summary>
    public required string Kind { get; set; }

    public List<CustomPackItem> Items { get; set; } = new();
}

/// <summary>Файл внутри пользовательского пака.</summary>
public sealed class CustomPackItem
{
    public required string Id { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long Size { get; set; }
}

/// <summary>Исходящее сообщение, ожидающее отправки после восстановления связи.</summary>
public sealed class PendingOutgoingMessage
{
    public required string Username { get; init; }
    public required StoredMessage Message { get; init; }
}

/// <summary>
/// Локальная история чатов. Файл целиком шифруется AES-256-GCM ключом,
/// который хранится в защищённом хранилище устройства.
/// </summary>
public sealed class LocalStore
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SCST");
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("SecureChat.LocalStore.v1");
    private const byte Version = 2;
    private const string DeviceKeyPrefix = "local.key";

    private static readonly byte[] MediaMagic = Encoding.ASCII.GetBytes("SCMD");
    private const byte MediaVersion = 2;
    private const byte LegacyMediaVersion = 1;
    private const byte PackVersion = 1;
    private const int MediaChunkSize = 4 * 1024 * 1024;
    private const int MediaChunkedHeaderLength = 4 + 1 + 12 + 8 + 4;
    private const string MediaDirectoryName = "securechat.media";

    /// <summary>Статус исходящего сообщения, которое ждёт восстановления сети.</summary>
    public const string QueuedStatus = "В очереди";

    /// <summary>Максимальная длина локального имени контакта.</summary>
    public const int LocalAliasMaxLength = 64;

    /// <summary>Максимальная длина локальной заметки о контакте.</summary>
    public const int LocalNoteMaxLength = 2000;

    private readonly SecretStore _secrets;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private LocalState? _state;
    private byte[] _deviceKey = Array.Empty<byte>();
    private string _owner = string.Empty;
    private int _saveRevision;
    private long _lastPersistedRevision;
    private long _storeGeneration;
    private int _saveDirty;
    private long _lastMutationTick;
    private long _firstDirtyTick;
    private int _saveWorkerRunning;
    private Task? _saveTask;
    private string SqlitePath =>
        Path.Combine(FileSystem.AppDataDirectory, $"securechat.local.{_owner}.db");
    private Dictionary<string, string>? _persistedBuckets;
    private long _persistedGeneration = -1;

    private sealed record SearchEntry(
        string Username, string MessageId, string Text, string TextLower,
        long SentAtUnixMs, bool IsMine, string Kind, bool HasMedia);

    private readonly List<SearchEntry> _searchEntries = new();
    private readonly Dictionary<string, List<int>> _searchTokens = new(StringComparer.Ordinal);
    private bool _searchIndexDirty = true;
    private readonly Dictionary<string, string> _spaceTextCache = new(StringComparer.Ordinal);
    private bool _spaceTextDirty = true;

    public LocalStore(SecretStore secrets) => _secrets = secrets;

    /// <summary>История аккаунта уже загружена и готова к работе.</summary>
    public bool IsInitialized => _state is not null;

    /// <summary>Файл истории отдельный для каждого аккаунта на этом устройстве.</summary>
    private string FilePath =>
        Path.Combine(FileSystem.AppDataDirectory, $"securechat.local.{_owner}.bin");

    private string MediaDirectory =>
        Path.Combine(FileSystem.AppDataDirectory, MediaDirectoryName, _owner);

    private string MediaPath(string messageId) =>
        Path.Combine(MediaDirectory, messageId + ".bin");

    /// <summary>Каталог файлов пользовательских паков (GIF и стикеры).</summary>
    private string PackDirectory =>
        Path.Combine(FileSystem.AppDataDirectory, "securechat.packs", _owner);

    private string PackPath(string itemId) =>
        Path.Combine(PackDirectory, itemId + ".bin");

    /// <summary>Шифротекст вложения, ещё не загруженный на сервер.</summary>
    private string PendingUploadPath(string messageId) =>
        Path.Combine(MediaDirectory, messageId + ".pending");

    /// <summary>
    /// Удаляет локальные файлы вложения. Ключ файла — messageId, не MediaId:
    /// расшифровка использует messageId как AAD.
    /// </summary>
    private void DeleteMediaFiles(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return;
        DeletePendingUploadFile(messageId);
        try { File.Delete(MediaPath(messageId)); } catch { }
        try { File.Delete(MediaPath(messageId) + ".thumb"); } catch { }
    }

    /// <summary>
    /// Загружает историю владельца <paramref name="username"/>. Если в памяти открыта
    /// история другого аккаунта, она заменяется историей этого пользователя.
    /// </summary>
    public async Task InitializeAsync(string username)
    {
        var owner = username.Trim().ToLowerInvariant();
        if (owner.Length == 0)
        {
            throw new InvalidOperationException("Пользователь не задан, локальная история недоступна.");
        }

        var shouldPersistSqlite = false;
        await _lock.WaitAsync();
        try
        {
            if (_state is not null && _owner == owner)
            {
                return;
            }

            _state = null;
            _searchIndexDirty = true;
            _spaceTextDirty = true;
            _storeGeneration++;
            Volatile.Write(ref _saveDirty, 0);
            _saveRevision++;
            _owner = owner;
            var deviceKeyName = $"{DeviceKeyPrefix}.{owner}";

            var keyBase64 = await _secrets.GetAsync(deviceKeyName);
            if (string.IsNullOrWhiteSpace(keyBase64))
            {
                _deviceKey = RandomNumberGenerator.GetBytes(32);
                await _secrets.SetAsync(deviceKeyName, Convert.ToBase64String(_deviceKey));
            }
            else
            {
                _deviceKey = Convert.FromBase64String(keyBase64);
            }

            _persistedBuckets = null;
            _persistedGeneration = -1;
            if (File.Exists(SqlitePath))
            {
                _state = await Task.Run(LoadSqliteState);
            }
            else if (File.Exists(FilePath))
            {
                var protectedBytes = await File.ReadAllBytesAsync(FilePath);
                try
                {
                    _state = await Task.Run(() => Decrypt(protectedBytes));
                    shouldPersistSqlite = true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(protectedBytes);
                }
            }
            else
            {
                _state = new LocalState();
            }

            if (_state is not null)
            {
                NormalizeOneTimePreviews(_state);
            }
        }
        finally
        {
            _lock.Release();
        }

        if (shouldPersistSqlite)
        {
            await SaveAsync();
        }
    }

    public async Task<IReadOnlyList<StoredConversation>> GetConversationsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .Where(item => !item.IsArchived && !item.IsHidden)
                .OrderByDescending(item => item.IsPinned)
                .ThenByDescending(item => item.LastMessageAtUnixMs)
                .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
                .Select(CloneHeader)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<StoredConversation>> GetArchivedConversationsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .Where(item => item.IsArchived && !item.IsHidden)
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
                .Select(CloneHeader)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<StoredConversation>> GetHiddenConversationsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .Where(item => item.IsHidden)
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
                .Select(CloneHeader)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetConversationPinnedAsync(string username, bool pinned)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null || conversation.IsPinned == pinned)
            {
                return conversation is not null;
            }

            conversation.IsPinned = pinned;
            conversation.PinnedUpdatedAtUnixMs = NextMetaTimestamp(
                conversation.PinnedUpdatedAtUnixMs);
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetConversationHiddenAsync(string username, bool hidden)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            conversation.IsHidden = hidden;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetConversationProtectedAsync(string username, bool isProtected)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            conversation.IsProtected = isProtected;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetConversationArchivedAsync(string username, bool archived)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            conversation.IsArchived = archived;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetConversationMutedAsync(string username, bool muted)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            conversation.IsMuted = muted;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Нормализует локальное имя контакта: обрезает пробелы и ограничивает длину.</summary>
    public static string NormalizeLocalAlias(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            return string.Empty;
        }

        var normalized = alias.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        var builder = new StringBuilder(normalized.Length);
        var previousSpace = false;
        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                }
                previousSpace = true;
            }
            else
            {
                builder.Append(ch);
                previousSpace = false;
            }
        }

        var result = builder.ToString().Trim();
        return result.Length <= LocalAliasMaxLength
            ? result
            : result[..LocalAliasMaxLength].TrimEnd();
    }

    /// <summary>Нормализует локальную заметку: обрезает края и ограничивает длину.</summary>
    public static string NormalizeLocalNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return string.Empty;
        }

        var normalized = note.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return normalized.Length <= LocalNoteMaxLength
            ? normalized
            : normalized[..LocalNoteMaxLength].TrimEnd();
    }

    /// <summary>Локальное имя контакта (пустая строка очищает).</summary>
    public async Task<bool> SetConversationAliasAsync(string username, string? alias)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var normalized = NormalizeLocalAlias(alias);
            if (!string.Equals(conversation.LocalAlias ?? string.Empty, normalized, StringComparison.Ordinal))
            {
                conversation.LocalAlias = normalized;
                conversation.LocalAliasUpdatedAtUnixMs = NextMetaTimestamp(
                    conversation.LocalAliasUpdatedAtUnixMs);
                await SaveAsync();
            }
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Локальная заметка о контакте (пустая строка очищает).</summary>
    public async Task<bool> SetConversationNoteAsync(string username, string? note)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var normalized = NormalizeLocalNote(note);
            if (!string.Equals(conversation.LocalNote ?? string.Empty, normalized, StringComparison.Ordinal))
            {
                conversation.LocalNote = normalized;
                conversation.LocalNoteUpdatedAtUnixMs = NextMetaTimestamp(
                    conversation.LocalNoteUpdatedAtUnixMs);
                await SaveAsync();
            }
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Отметка контакта «в избранном» в локальном списке контактов.</summary>
    public async Task<bool> SetConversationFavoriteAsync(string username, bool favorite)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            if (conversation.IsFavorite != favorite)
            {
                conversation.IsFavorite = favorite;
                conversation.FavoriteUpdatedAtUnixMs = NextMetaTimestamp(
                    conversation.FavoriteUpdatedAtUnixMs);
                await SaveAsync();
            }
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Монотонная метка времени изменения локальных метаданных контакта.</summary>
    private static long NextMetaTimestamp(long previousUnixMs)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return now > previousUnixMs ? now : previousUnixMs + 1;
    }

    /// <summary>
    /// Применять ли поле метаданных: более новая метка времени перезаписывает
    /// значение (в том числе пустым), старый формат без меток — только непустым.
    /// </summary>
    private static bool ShouldApplyMetaField(long incomingUnixMs, long localUnixMs, bool incomingEmpty)
    {
        if (incomingUnixMs > localUnixMs)
        {
            return true;
        }

        return incomingUnixMs == 0 && localUnixMs == 0 && !incomingEmpty;
    }

    private bool IsExcludedMetaConversation(StoredConversation conversation) =>
        string.Equals(conversation.Username, _owner, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Снимок локальных метаданных контактов (имя, заметка, избранное) для
    /// синхронизации между устройствами аккаунта. Служебные чаты исключаются.
    /// </summary>
    public async Task<ContactMetaSyncPayload> ExportContactMetaAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var payload = new ContactMetaSyncPayload();
            long maxUpdated = 0;

            foreach (var conversation in _state!.Conversations
                         .OrderBy(item => item.Username, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(conversation.Username) ||
                    IsExcludedMetaConversation(conversation))
                {
                    continue;
                }

                var alias = NormalizeLocalAlias(conversation.LocalAlias);
                var note = NormalizeLocalNote(conversation.LocalNote);
                var hasLocalData =
                    conversation.LocalAliasUpdatedAtUnixMs > 0 ||
                    conversation.LocalNoteUpdatedAtUnixMs > 0 ||
                    conversation.FavoriteUpdatedAtUnixMs > 0 ||
                    conversation.PinnedUpdatedAtUnixMs > 0 ||
                    !string.IsNullOrEmpty(alias) ||
                    !string.IsNullOrEmpty(note) ||
                    conversation.IsFavorite ||
                    conversation.IsPinned;
                if (!hasLocalData)
                {
                    continue;
                }

                var updatedAt = Math.Max(
                    conversation.LocalAliasUpdatedAtUnixMs,
                    Math.Max(
                        conversation.LocalNoteUpdatedAtUnixMs,
                        Math.Max(
                            conversation.FavoriteUpdatedAtUnixMs,
                            conversation.PinnedUpdatedAtUnixMs)));
                payload.Contacts[conversation.Username] = new ContactMetaEntryDto
                {
                    Alias = alias,
                    Note = note,
                    IsFavorite = conversation.IsFavorite,
                    UpdatedAtUnixMs = updatedAt,
                    AliasUpdatedAtUnixMs = conversation.LocalAliasUpdatedAtUnixMs,
                    NoteUpdatedAtUnixMs = conversation.LocalNoteUpdatedAtUnixMs,
                    FavoriteUpdatedAtUnixMs = conversation.FavoriteUpdatedAtUnixMs,
                    IsPinned = conversation.IsPinned,
                    PinnedUpdatedAtUnixMs = conversation.PinnedUpdatedAtUnixMs
                };
                if (updatedAt > maxUpdated)
                {
                    maxUpdated = updatedAt;
                }
            }

            payload.UpdatedAtUnixMs = maxUpdated;
            return payload;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Применяет метаданные контактов с другого устройства к существующим чатам
    /// (новые контакты не создаются). Для каждого поля побеждает более новая
    /// метка времени. Возвращает число контактов, у которых изменились значения.
    /// </summary>
    public async Task<int> ApplyContactMetaAsync(ContactMetaSyncPayload remote)
    {
        if (remote?.Contacts is null || remote.Contacts.Count == 0)
        {
            return 0;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var changedContacts = 0;
            var dirty = false;

            foreach (var (username, entry) in remote.Contacts)
            {
                if (string.IsNullOrWhiteSpace(username) || entry is null)
                {
                    continue;
                }

                var conversation = Find(username);
                if (conversation is null || IsExcludedMetaConversation(conversation))
                {
                    continue;
                }

                var legacyTs = entry.UpdatedAtUnixMs;
                var perField = entry.AliasUpdatedAtUnixMs > 0 ||
                               entry.NoteUpdatedAtUnixMs > 0 ||
                               entry.FavoriteUpdatedAtUnixMs > 0;
                var incomingAliasTs = perField ? entry.AliasUpdatedAtUnixMs : legacyTs;
                var incomingNoteTs = perField ? entry.NoteUpdatedAtUnixMs : legacyTs;
                var incomingFavoriteTs = perField ? entry.FavoriteUpdatedAtUnixMs : legacyTs;
                var incomingPinnedTs = perField ? entry.PinnedUpdatedAtUnixMs : legacyTs;
                var contactChanged = false;

                var incomingAlias = NormalizeLocalAlias(entry.Alias);
                if (ShouldApplyMetaField(
                        incomingAliasTs,
                        conversation.LocalAliasUpdatedAtUnixMs,
                        string.IsNullOrEmpty(incomingAlias)))
                {
                    if (!string.Equals(
                            conversation.LocalAlias ?? string.Empty,
                            incomingAlias,
                            StringComparison.Ordinal))
                    {
                        conversation.LocalAlias = incomingAlias;
                        contactChanged = true;
                    }
                    if (incomingAliasTs > conversation.LocalAliasUpdatedAtUnixMs)
                    {
                        conversation.LocalAliasUpdatedAtUnixMs = incomingAliasTs;
                        dirty = true;
                    }
                }

                var incomingNote = NormalizeLocalNote(entry.Note);
                if (ShouldApplyMetaField(
                        incomingNoteTs,
                        conversation.LocalNoteUpdatedAtUnixMs,
                        string.IsNullOrEmpty(incomingNote)))
                {
                    if (!string.Equals(
                            conversation.LocalNote ?? string.Empty,
                            incomingNote,
                            StringComparison.Ordinal))
                    {
                        conversation.LocalNote = incomingNote;
                        contactChanged = true;
                    }
                    if (incomingNoteTs > conversation.LocalNoteUpdatedAtUnixMs)
                    {
                        conversation.LocalNoteUpdatedAtUnixMs = incomingNoteTs;
                        dirty = true;
                    }
                }

                if (ShouldApplyMetaField(
                        incomingFavoriteTs,
                        conversation.FavoriteUpdatedAtUnixMs,
                        !entry.IsFavorite))
                {
                    if (conversation.IsFavorite != entry.IsFavorite)
                    {
                        conversation.IsFavorite = entry.IsFavorite;
                        contactChanged = true;
                    }
                    if (incomingFavoriteTs > conversation.FavoriteUpdatedAtUnixMs)
                    {
                        conversation.FavoriteUpdatedAtUnixMs = incomingFavoriteTs;
                        dirty = true;
                    }
                }

                if (ShouldApplyMetaField(
                        incomingPinnedTs,
                        conversation.PinnedUpdatedAtUnixMs,
                        !entry.IsPinned))
                {
                    if (conversation.IsPinned != entry.IsPinned)
                    {
                        conversation.IsPinned = entry.IsPinned;
                        contactChanged = true;
                    }
                    if (incomingPinnedTs > conversation.PinnedUpdatedAtUnixMs)
                    {
                        conversation.PinnedUpdatedAtUnixMs = incomingPinnedTs;
                        dirty = true;
                    }
                }

                if (contactChanged)
                {
                    changedContacts++;
                    dirty = true;
                }
            }

            if (dirty)
            {
                await SaveAsync();
            }
            return changedContacts;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Локальная настройка: пространства с отключённым звуком.</summary>
    public async Task<IReadOnlyList<string>> GetMutedSpaceIdsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.SpaceMutedIds.ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetPinnedSpaceIdsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.SpacePinnedIds.ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetSpacePinnedAsync(string spaceId, bool pinned)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var list = _state!.SpacePinnedIds;
            var exists = list.Any(item => string.Equals(item, spaceId, StringComparison.Ordinal));
            var changed = false;
            if (pinned && !exists)
            {
                list.Add(spaceId);
                changed = true;
            }
            else if (!pinned && exists)
            {
                list.RemoveAll(item => string.Equals(item, spaceId, StringComparison.Ordinal));
                changed = true;
            }

            if (changed) await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    // ============================== ОТЛОЖЕННЫЕ ПОСТЫ ==============================


    public async Task AddScheduledPrivateMessageAsync(ScheduledPrivateMessage message)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.ScheduledPrivateMessages.RemoveAll(x => x.Id == message.Id);
            _state.ScheduledPrivateMessages.Add(message);
            await SaveAsync();
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<ScheduledPrivateMessage>> GetScheduledPrivateMessagesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.ScheduledPrivateMessages
                .OrderBy(x => x.SendAtUnixMs)
                .Select(x => new ScheduledPrivateMessage
                {
                    Id = x.Id, Username = x.Username, Text = x.Text, SendAtUnixMs = x.SendAtUnixMs
                })
                .ToList();
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<ScheduledPrivateMessage>> GetDueScheduledPrivateMessagesAsync(
        long nowUnixMs,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            return _state!.ScheduledPrivateMessages
                .Where(item => item.SendAtUnixMs <= nowUnixMs)
                .Select(item => new ScheduledPrivateMessage
                {
                    Id = item.Id,
                    Username = item.Username,
                    Text = item.Text,
                    SendAtUnixMs = item.SendAtUnixMs
                })
                .OrderBy(item => item.SendAtUnixMs)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveScheduledPrivateMessageAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            if (_state!.ScheduledPrivateMessages.RemoveAll(x => x.Id == id) > 0)
                await SaveAsync();
        }
        finally { _lock.Release(); }
    }

    /// <summary>Добавляет отложенный пост в локальную очередь.</summary>
    public async Task AddScheduledSpacePostAsync(ScheduledSpacePost post)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.ScheduledSpacePosts.RemoveAll(item => item.Id == post.Id);
            _state.ScheduledSpacePosts.Add(post);
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Возвращает все отложенные посты, отсортированные по времени отправки.</summary>
    public async Task<IReadOnlyList<ScheduledSpacePost>> GetScheduledSpacePostsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.ScheduledSpacePosts
                .OrderBy(item => item.SendAtUnixMs)
                .Select(CloneScheduledPost)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет отложенный пост по id.</summary>
    public async Task RemoveScheduledSpacePostAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            if (_state!.ScheduledSpacePosts.RemoveAll(item => item.Id == id) > 0)
            {
                await SaveAsync();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private static ScheduledSpacePost CloneScheduledPost(ScheduledSpacePost post) => new()
    {
        Id = post.Id,
        SpaceId = post.SpaceId,
        TopicId = post.TopicId,
        SendAtUnixMs = post.SendAtUnixMs,
        Preview = post.Preview,
        Cipher = new SpaceCipher
        {
            MessageId = post.Cipher.MessageId,
            TopicId = post.Cipher.TopicId,
            Nonce = post.Cipher.Nonce,
            Tag = post.Cipher.Tag,
            Ciphertext = post.Cipher.Ciphertext,
            Signature = post.Cipher.Signature
        }
    };

    public async Task SetSpaceMutedAsync(string spaceId, bool muted)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var list = _state!.SpaceMutedIds;
            var exists = list.Any(item => string.Equals(item, spaceId, StringComparison.Ordinal));
            if (muted && !exists)
            {
                list.Add(spaceId);
            }
            else if (!muted && exists)
            {
                list.RemoveAll(item => string.Equals(item, spaceId, StringComparison.Ordinal));
            }

            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Пользовательские папки в порядке панели вкладок.</summary>
    public async Task<IReadOnlyList<StoredChatFolder>> GetChatFoldersAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.ChatFolders
                .Select(folder => new StoredChatFolder
                {
                    Name = folder.Name,
                    Usernames = new List<string>(folder.Usernames),
                    Icon = folder.Icon,
                    Color = folder.Color,
                })
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Создаёт папку (originalName = null) либо переименовывает её и задаёт состав.
    /// false — если исходная папка не найдена или имя уже занято другой папкой.
    /// </summary>
    public async Task<bool> SaveChatFolderAsync(
        string? originalName,
        string name,
        List<string> usernames,
        string icon = "📁",
        string color = "")
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var folders = _state!.ChatFolders;
            StoredChatFolder? target = null;
            if (originalName is not null)
            {
                target = folders.FirstOrDefault(f =>
                    string.Equals(f.Name, originalName, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                {
                    return false;
                }
            }

            var clash = folders.FirstOrDefault(f =>
                string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            if (clash is not null && !ReferenceEquals(clash, target))
            {
                return false;
            }

            if (target is null)
            {
                target = new StoredChatFolder { Name = name };
                folders.Add(target);
            }

            target.Name = name;
            target.Usernames = usernames;
            target.Icon = string.IsNullOrWhiteSpace(icon) ? "📁" : icon.Trim();
            target.Color = color ?? string.Empty;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteChatFolderAsync(string name)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var folder = _state!.ChatFolders.FirstOrDefault(f =>
                string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            if (folder is null)
            {
                return false;
            }

            _state!.ChatFolders.Remove(folder);
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteConversationAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            _state!.Conversations.Remove(conversation);
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет все сообщения в диалоге, но оставляет сам чат в списке.</summary>
    public async Task<bool> ClearConversationMessagesAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            conversation.Messages.Clear();
            conversation.LastMessage = string.Empty;
            conversation.LastMessageAtUnixMs = 0;
            conversation.UnreadCount = 0;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Получить путь к обоям пространства.</summary>
    public async Task<string?> GetSpaceWallpaperPathAsync(string spaceId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.SpaceWallpaperPaths.TryGetValue(spaceId, out var path);
            return path;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Получить флаг затемнения обоев пространства.</summary>
    public async Task<bool> GetSpaceWallpaperDimAsync(string spaceId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.SpaceWallpaperDims.TryGetValue(spaceId, out var dim) && dim;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Сохранить обои пространства.</summary>
    public async Task<bool> SetSpaceWallpaperAsync(string spaceId, string path, bool dim)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.SpaceWallpaperPaths[spaceId] = path;
            _state!.SpaceWallpaperDims[spaceId] = dim;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удалить обои пространства.</summary>
    public async Task<bool> RemoveSpaceWallpaperAsync(string spaceId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var removedPaths = _state!.SpaceWallpaperPaths.Remove(spaceId);
            var removedDims = _state!.SpaceWallpaperDims.Remove(spaceId);
            if (removedPaths || removedDims)
            {
                await SaveAsync();
            }
            return removedPaths || removedDims;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<StoredConversation?> GetConversationAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            return conversation is null ? null : Clone(conversation);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<StoredMessage?> GetMessageAsync(string username, string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var message = Find(username)?.Messages.FirstOrDefault(item => item.Id == messageId);
            return message is null ? null : CloneMessage(message);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<PendingUploadMessage>> GetPendingUploadMessagesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var result = new List<PendingUploadMessage>();
            foreach (var conversation in _state!.Conversations)
            {
                foreach (var message in conversation.Messages)
                {
                    if (!message.IsMine || string.IsNullOrWhiteSpace(message.MediaId))
                    {
                        continue;
                    }
                    if (!string.Equals(message.DeliveryStatus, QueuedStatus, StringComparison.Ordinal) &&
                        !string.Equals(message.Status, QueuedStatus, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!Guid.TryParse(message.Id, out _))
                    {
                        continue;
                    }
                    var path = PendingUploadPath(message.Id);
                    if (!File.Exists(path))
                    {
                        continue;
                    }
                    result.Add(new PendingUploadMessage(conversation.Username, CloneMessage(message)));
                }
            }
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Ищет подстроку во всех сообщениях (включая архив). Черновики
    /// и служебные записи без текста пропускаются.
    /// </summary>
    public async Task<IReadOnlyList<StoredMessageSearchResult>> SearchMessagesAsync(
        string query,
        int limit = 100)
    {
        var needle = (query ?? string.Empty).Trim();
        if (needle.Length < 2)
        {
            return Array.Empty<StoredMessageSearchResult>();
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            EnsureSearchIndex();
            var lowerNeedle = needle.ToLowerInvariant();
            var tokens = Tokenize(lowerNeedle);
            IEnumerable<SearchEntry> candidates;
            if (tokens.Count == 0)
            {
                candidates = _searchEntries.Where(e => e.TextLower.Contains(lowerNeedle));
            }
            else
            {
                var smallest = tokens
                    .Select(token => _searchTokens.TryGetValue(token, out var list) ? list : null)
                    .Where(list => list is not null)
                    .OrderBy(list => list!.Count)
                    .FirstOrDefault();
                if (smallest is null)
                {
                    return Array.Empty<StoredMessageSearchResult>();
                }

                candidates = smallest!
                    .Select(index => _searchEntries[index])
                    .Where(e => e.TextLower.Contains(lowerNeedle));
            }

            return candidates
                .OrderByDescending(e => e.SentAtUnixMs)
                .Take(limit)
                .Select(e => new StoredMessageSearchResult
                {
                    Username = e.Username,
                    MessageId = e.MessageId,
                    Text = e.Text,
                    SentAtUnixMs = e.SentAtUnixMs,
                    IsMine = e.IsMine,
                    Kind = e.Kind,
                    HasMedia = e.HasMedia
                })
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    private void EnsureSearchIndex()
    {
        if (!_searchIndexDirty) return;
        _searchIndexDirty = false;
        _searchEntries.Clear();
        _searchTokens.Clear();
        foreach (var conversation in _state!.Conversations)
        {
            if (conversation.IsHidden) continue;
            foreach (var message in conversation.Messages)
            {
                if (message.IsDraft || message.IsOnce ||
                    message.Kind == SecureChat.Core.Contracts.MessageKinds.Call) continue;
                var text = !string.IsNullOrEmpty(message.Caption) ? message.Caption! : message.Text;
                if (string.IsNullOrWhiteSpace(text)) continue;
                var lower = text.ToLowerInvariant();
                var entry = new SearchEntry(
                    conversation.Username,
                    message.Id,
                    text,
                    lower,
                    message.SentAtUnixMs,
                    message.IsMine,
                    message.Kind,
                    !string.IsNullOrEmpty(message.MediaId));
                var index = _searchEntries.Count;
                _searchEntries.Add(entry);
                foreach (var token in Tokenize(lower))
                {
                    if (!_searchTokens.TryGetValue(token, out var list))
                    {
                        list = new List<int>();
                        _searchTokens[token] = list;
                    }
                    list.Add(index);
                }
            }
        }
    }

    private static List<string> Tokenize(string text)
    {
        var result = new List<string>();
        var buffer = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buffer.Append(ch);
            }
            else if (buffer.Length >= 2)
            {
                result.Add(buffer.ToString());
                buffer.Clear();
            }
            else
            {
                buffer.Clear();
            }
        }
        if (buffer.Length >= 2) result.Add(buffer.ToString());
        return result;
    }

    public async Task<IReadOnlyList<StoredMessageSearchResult>> GetBookmarkedMessagesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .SelectMany(conversation => conversation.Messages
                    .Where(m => m.IsBookmarked)
                    .Select(m => new StoredMessageSearchResult
                    {
                        Username = conversation.Username,
                        MessageId = m.Id,
                        Text = m.Text,
                        SentAtUnixMs = m.SentAtUnixMs,
                        IsMine = m.IsMine,
                        Kind = m.Kind,
                        HasMedia = !string.IsNullOrEmpty(m.MediaId)
                    }))
                .OrderByDescending(x => x.SentAtUnixMs)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Переключает закладку сообщения.</summary>
    public async Task<bool> ToggleBookmarkAsync(string username, string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            var message = conversation?.Messages.FirstOrDefault(m => m.Id == messageId);
            if (message is null) return false;
            message.IsBookmarked = !message.IsBookmarked;
            await SaveAsync();
            return message.IsBookmarked;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Возвращает исходящие сообщения, которые не удалось отправить при потере
    /// связи. Они отправляются автоматически после переподключения.
    /// </summary>
    /// <summary>
    /// Сообщения, застрявшие в «Отправка» после аварийного завершения,
    /// возвращает в очередь. Вызывается один раз при старте.
    /// </summary>
    public async Task<int> RequeueStaleSendingAsync(TimeSpan olderThan)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var cutoff = DateTimeOffset.UtcNow.Subtract(olderThan).ToUnixTimeMilliseconds();
            var changed = 0;
            foreach (var conversation in _state!.Conversations)
            {
                foreach (var message in conversation.Messages)
                {
                    if (!message.IsMine ||
                        message.SentAtUnixMs >= cutoff ||
                        !string.Equals(message.DeliveryStatus, "Отправка", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    message.DeliveryStatus = QueuedStatus;
                    changed++;
                }
            }

            if (changed > 0)
            {
                await SaveAsync();
            }
            return changed;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<PendingOutgoingMessage>> GetPendingOutgoingAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            return _state!.Conversations
                .SelectMany(conversation => conversation.Messages
                    .Where(message => message.IsMine &&
                        (string.Equals(message.DeliveryStatus, QueuedStatus, StringComparison.Ordinal) ||
                         string.Equals(message.DeliveryStatus, "Не отправлено", StringComparison.Ordinal)))
                    .Select(message => new PendingOutgoingMessage
                    {
                        Username = conversation.Username,
                        Message = CloneMessage(message)
                    }))
                .OrderBy(item => item.Message.SentAtUnixMs)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteMessageAsync(string username, string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var removed = conversation.Messages.RemoveAll(item => item.Id == messageId) > 0;
            if (removed)
            {
                await SaveAsync();
                DeleteMediaFiles(messageId);
            }

            return removed;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Ищет логин чата по идентификатору собеседника — сервер присылает в событиях
    /// удаления именно UserId, а локальные чаты хранятся по логину.
    /// </summary>
    public async Task<string?> FindUsernameByUserIdAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .FirstOrDefault(item => string.Equals(item.UserId, userId, StringComparison.Ordinal))
                ?.Username;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет сообщение из всех чатов по его идентификатору.</summary>
    public async Task<bool> DeleteMessageEverywhereAsync(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var removed = false;
            foreach (var conversation in _state!.Conversations)
            {
                if (conversation.Messages.RemoveAll(item => item.Id == messageId) > 0)
                {
                    removed = true;
                }
            }

            if (removed)
            {
                await SaveAsync();
                DeleteMediaFiles(messageId);
            }

            return removed;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetFavoriteAsync(string username, string messageId, bool favorite)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null || message.IsFavorite == favorite)
            {
                return false;
            }

            message.IsFavorite = favorite;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> ToggleReactionAsync(
        string username,
        string messageId,
        string reaction,
        string userId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null)
            {
                return false;
            }

            var reactions = ReadReactions(message.ReactionsJson);

            // Снимается только собственная реакция: чужие не затрагиваются.
            var existing = reactions.FirstOrDefault(item =>
                string.Equals(item.Emoji, reaction, StringComparison.Ordinal) &&
                string.Equals(item.UserId, userId, StringComparison.Ordinal));

            if (existing is not null)
            {
                reactions.Remove(existing);
            }
            else
            {
                reactions.Add(new Reaction { Emoji = reaction, UserId = userId });
            }

            message.ReactionsJson = JsonSerializer.Serialize(reactions);
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Заменяет набор реакций (приходит от собеседника).</summary>
    public async Task<bool> SetReactionsAsync(
        string username,
        string messageId,
        IReadOnlyList<Reaction> reactions)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null)
            {
                return false;
            }

            var json = JsonSerializer.Serialize(reactions);
            if (string.Equals(message.ReactionsJson, json, StringComparison.Ordinal))
            {
                return false;
            }

            message.ReactionsJson = json;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static List<Reaction> ReadReactions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<Reaction>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<Reaction>>(json) ?? new List<Reaction>();
        }
        catch (JsonException)
        {
            // Старый формат — простой список эмодзи без авторов.
            try
            {
                var legacy = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
                return legacy
                    .Select(item => new Reaction { Emoji = item, UserId = string.Empty })
                    .ToList();
            }
            catch (JsonException)
            {
                return new List<Reaction>();
            }
        }
    }

    public async Task<bool> UpdateMessageStateAsync(
        string username,
        string messageId,
        bool? pinned,
        IReadOnlyList<Reaction>? reactions)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null)
            {
                return false;
            }

            var changed = false;
            if (pinned is not null && message.IsPinned != pinned.Value)
            {
                message.IsPinned = pinned.Value;
                changed = true;
            }

            if (reactions is not null)
            {
                var json = JsonSerializer.Serialize(reactions.ToList());
                if (!string.Equals(message.ReactionsJson, json, StringComparison.Ordinal))
                {
                    message.ReactionsJson = json;
                    changed = true;
                }
            }
            if (changed)
            {
                await SaveAsync();
            }

            return changed;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetPinnedAsync(string username, string messageId, bool pinned)    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null || message.IsPinned == pinned)
            {
                return false;
            }

            message.IsPinned = pinned;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveDraftAsync(string username, string text)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return;
            }

            conversation.DraftText = text ?? string.Empty;
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string> GetDraftAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return Find(username)?.DraftText ?? string.Empty;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<StoredConversation> AddOrUpdateContactAsync(UserProfileDto profile)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(profile.Username);
            var changed = false;
            var avatar = profile.AvatarBase64 ?? string.Empty;
            var bio = profile.Bio ?? string.Empty;
            var status = profile.OnlineStatus ?? "Онлайн";
            var statusColor = profile.OnlineStatusColor ?? "#3BA55D";
            var nickname = (profile.Nickname ?? string.Empty).Trim();
            var tag = string.IsNullOrWhiteSpace(profile.Tag)
                ? profile.Username
                : profile.Tag!.Trim().TrimStart('@');

            if (conversation is null)
            {
                conversation = new StoredConversation
                {
                    UserId = profile.Id,
                    Username = profile.Username,
                    Nickname = nickname,
                    Tag = tag,
                    EncryptionPublicKey = profile.EncryptionPublicKey,
                    SigningPublicKey = profile.SigningPublicKey,
                    Fingerprint = profile.Fingerprint,
                    AvatarBase64 = avatar,
                    Bio = bio,
                    OnlineStatus = status,
                    OnlineStatusColor = statusColor,
                    LastSeenUnixMs = profile.LastSeenUnixMs
                };
                _state!.Conversations.Add(conversation);
                changed = true;
            }
            else
            {
                if (!string.Equals(
                        conversation.SigningPublicKey,
                        profile.SigningPublicKey,
                        StringComparison.Ordinal) ||
                    !string.Equals(
                        conversation.EncryptionPublicKey,
                        profile.EncryptionPublicKey,
                        StringComparison.Ordinal))
                {
                    conversation.KeysChanged = true;
                    conversation.KeyVerified = false;
                    changed = true;
                }

                changed |= conversation.UserId != profile.Id ||
                           !string.Equals(conversation.Nickname, nickname, StringComparison.Ordinal) ||
                           !string.Equals(conversation.Tag, tag, StringComparison.Ordinal) ||
                           !string.Equals(conversation.Fingerprint, profile.Fingerprint, StringComparison.Ordinal) ||
                           !string.Equals(conversation.AvatarBase64 ?? string.Empty, avatar, StringComparison.Ordinal) ||
                           !string.Equals(conversation.Bio, bio, StringComparison.Ordinal) ||
                           !string.Equals(conversation.OnlineStatus, status, StringComparison.Ordinal) ||
                           !string.Equals(conversation.OnlineStatusColor, statusColor, StringComparison.Ordinal) ||
                           conversation.LastSeenUnixMs != profile.LastSeenUnixMs;

                conversation.UserId = profile.Id;
                conversation.Username = profile.Username;
                conversation.Nickname = nickname;
                conversation.Tag = tag;
                conversation.EncryptionPublicKey = profile.EncryptionPublicKey;
                conversation.SigningPublicKey = profile.SigningPublicKey;
                conversation.Fingerprint = profile.Fingerprint;
                conversation.OnlineStatus = status;
                conversation.OnlineStatusColor = statusColor;
                conversation.LastSeenUnixMs = profile.LastSeenUnixMs;
                conversation.AvatarBase64 = avatar;
                conversation.Bio = bio;
            }

            // Профиль presence обновляется часто; не переписываем всю
            // историю, если данные не изменились.
            if (changed)
            {
                await SaveAsync();
            }
            return CloneHeader(conversation);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> AddMessageAsync(
        string username,
        StoredMessage message,
        bool incrementUnread)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username)
                ?? throw new InvalidOperationException("Контакт не найден.");

            if (conversation.Messages.Any(item => item.Id == message.Id))
            {
                return false;
            }

            // Копия сохраняется целиком: иначе теряются автор, закрепление,
            // реакции, признак пересылки и черновик.
            conversation.Messages.Add(CloneMessage(message));

            if (message.SentAtUnixMs >= conversation.LastMessageAtUnixMs &&
                message.Kind != SecureChat.Core.Contracts.MessageKinds.PollVote)
            {
                conversation.LastMessage = PreviewFor(message);
                conversation.LastMessageAtUnixMs = message.SentAtUnixMs;
            }

            if (!message.IsMine && incrementUnread)
            {
                conversation.UnreadCount++;
            }

            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Локальные записи о звонках из указанной переписки.</summary>
    public async Task<IReadOnlyList<StoredMessage>> GetCallLogMessagesAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return Array.Empty<StoredMessage>();
            }

            return conversation.Messages
                .Where(item => item.Kind == SecureChat.Core.Contracts.MessageKinds.Call)
                .Select(CloneMessage)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет перенесённые записи о звонках и пересчитывает превью чата.</summary>
    public async Task<bool> RemoveCallLogMessagesAsync(
        string username,
        IReadOnlyCollection<string> messageIds)
    {
        if (messageIds is null || messageIds.Count == 0)
        {
            return false;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var ids = new HashSet<string>(messageIds, StringComparer.Ordinal);
            var removed = conversation.Messages.RemoveAll(item =>
                item.Kind == SecureChat.Core.Contracts.MessageKinds.Call &&
                ids.Contains(item.Id)) > 0;
            if (!removed)
            {
                return false;
            }

            var latest = conversation.Messages
                .Where(item => !item.IsDraft &&
                               item.Kind != SecureChat.Core.Contracts.MessageKinds.PollVote)
                .OrderByDescending(item => item.SentAtUnixMs)
                .FirstOrDefault();
            conversation.LastMessage = latest is null ? string.Empty : PreviewFor(latest);
            conversation.LastMessageAtUnixMs = latest?.SentAtUnixMs ?? 0;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Обновляет текст локальной записи (используется для служебных
    /// сообщений о звонках: «идёт вызов» → «завершён»/«пропущен»).
    /// </summary>
    public async Task<bool> UpdateMessageTextAsync(
        string username,
        string messageId,
        string text)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            var message = conversation?.Messages.FirstOrDefault(item => item.Id == messageId);
            if (conversation is null || message is null)
            {
                return false;
            }

            message.Text = text;
            var latest = conversation.Messages
                .Where(item => !item.IsDraft &&
                               item.Kind != SecureChat.Core.Contracts.MessageKinds.PollVote)
                .OrderByDescending(item => item.SentAtUnixMs)
                .FirstOrDefault();
            if (latest is not null)
            {
                conversation.LastMessage = PreviewFor(latest);
                conversation.LastMessageAtUnixMs = latest.SentAtUnixMs;
            }

            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Задаёт TTL чата в минутах (0 — выключить).</summary>
    public async Task SetChatTtlAsync(string username, int minutes)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null) return;
            conversation.TtlMinutes = Math.Clamp(minutes, 0, 60 * 24 * 7);
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>TTL чата в минутах.</summary>
    public async Task<int> GetChatTtlAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return Find(username)?.TtlMinutes ?? 0;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет сообщения, срок жизни которых истёк.</summary>
    public async Task<int> PurgeExpiredMessagesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var removed = 0;
            foreach (var conversation in _state!.Conversations)
            {
                var expired = conversation.Messages
                    .Where(m => m.ExpireAtUnixMs > 0 && m.ExpireAtUnixMs <= now)
                    .ToList();
                foreach (var message in expired)
                {
                    conversation.Messages.Remove(message);
                    DeleteMediaFiles(message.Id);
                }
                removed += expired.Count;
            }
            if (removed > 0) await SaveAsync();
            return removed;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Отмечает входящие сообщения прочитанными и возвращает их id для отправки отправителю.</summary>
    /// <summary>Возвращает ID последнего сообщения в чате (для синхронизации курсора прочтения).</summary>
    public async Task<string?> GetLastMessageIdAsync(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            return conversation?.Messages
                .OrderByDescending(item => item.SentAtUnixMs)
                .Select(item => item.Id)
                .FirstOrDefault();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> MarkIncomingReadAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return Array.Empty<string>();
            }

            var unread = conversation.Messages
                .Where(item => !item.IsMine && item.Status == "Получено")
                .ToList();
            if (unread.Count == 0)
            {
                return Array.Empty<string>();
            }

            foreach (var message in unread)
            {
                message.Status = "Прочитано";
            }

            await SaveAsync();
            return unread.Select(item => item.Id).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task MarkReadAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null || conversation.UnreadCount == 0)
            {
                return;
            }

            conversation.UnreadCount = 0;
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> UpdateStatusAsync(
        IEnumerable<string> messageIds,
        string status)
    {
        var ids = messageIds.ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return Array.Empty<string>();
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var changed = new List<string>();

            foreach (var conversation in _state!.Conversations)
            {
                var touched = false;
                foreach (var message in conversation.Messages)
                {
                    if (!ids.Contains(message.Id))
                    {
                        continue;
                    }

                    var rank = DeliveryRank(status);
                    var currentRank = DeliveryRank(message.DeliveryStatus);

                    // Служебные статусы («В очереди», «Ошибка») не должны
                    // понижать уже отправленные или доставленные сообщения.
                    if (rank < 0 && currentRank > 0)
                    {
                        continue;
                    }

                    if (rank >= 0 && rank < currentRank)
                    {
                        continue;
                    }

                    if (message.Status != status ||
                        (message.IsMine && message.DeliveryStatus != status))
                    {
                        message.Status = status;
                        if (message.IsMine)
                        {
                            message.DeliveryStatus = status;
                        }

                        touched = true;
                    }
                }

                if (touched)
                {
                    changed.Add(conversation.Username);
                }
            }

            if (changed.Count > 0)
            {
                await SaveAsync();
            }

            return changed;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> IsKeyVerifiedAsync(string username)
    {
        await _lock.WaitAsync();
        try { EnsureInitialized(); return Find(username)?.KeyVerified ?? false; }
        finally { _lock.Release(); }
    }

    public async Task SetKeyVerifiedAsync(string username, bool verified)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null || conversation.KeyVerified == verified) return;
            conversation.KeyVerified = verified;
            await SaveAsync();
        }
        finally { _lock.Release(); }
    }

    /// <summary>Отметить смену ключей, НЕ принимая новые ключи до подтверждения.</summary>
    public async Task MarkKeysChangedAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null || conversation.KeysChanged)
            {
                return;
            }

            conversation.KeysChanged = true;
            conversation.KeyVerified = false;
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearKeysChangedAsync(string username)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null || !conversation.KeysChanged)
            {
                return;
            }

            conversation.KeysChanged = false;
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Максимум предыдущих версий текста в одной истории правок.</summary>
    public const int MaxEditHistoryEntries = 50;

    /// <summary>Читает историю правок из JSON; старые записи без поля возвращают пустой список.</summary>
    public static IReadOnlyList<MessageEditVersion> ReadEditHistory(string? editHistoryJson)
    {
        if (string.IsNullOrWhiteSpace(editHistoryJson))
        {
            return Array.Empty<MessageEditVersion>();
        }

        try
        {
            var versions = JsonSerializer.Deserialize<List<MessageEditVersion>>(editHistoryJson);
            if (versions is null || versions.Count == 0)
            {
                return Array.Empty<MessageEditVersion>();
            }

            return versions
                .Where(item => item is not null)
                .Select(item => new MessageEditVersion
                {
                    Text = item.Text ?? string.Empty,
                    AtUnixMs = item.AtUnixMs
                })
                .ToList();
        }
        catch
        {
            // Повреждённый JSON не должен ломать открытие чата.
            return Array.Empty<MessageEditVersion>();
        }
    }

    /// <summary>История правок конкретного сообщения (в хронологическом порядке).</summary>
    public async Task<IReadOnlyList<MessageEditVersion>> GetMessageEditHistoryAsync(
        string username,
        string messageId)
    {
        var message = await GetMessageAsync(username, messageId);
        return message is null
            ? Array.Empty<MessageEditVersion>()
            : ReadEditHistory(message.EditHistoryJson);
    }

    /// <summary>
    /// Добавляет предыдущий текст в историю правок перед перезаписью.
    /// Первая версия получает время отправки исходного сообщения.
    /// </summary>
    private static void AppendEditHistory(
        StoredMessage message,
        string previousText,
        long editedAtUnixMs)
    {
        if (string.IsNullOrEmpty(previousText) ||
            string.Equals(previousText, message.Text, StringComparison.Ordinal))
        {
            return;
        }

        var versions = ReadEditHistory(message.EditHistoryJson).ToList();
        if (versions.Count > 0 &&
            string.Equals(versions[^1].Text, previousText, StringComparison.Ordinal))
        {
            // Не дублируем подряд идущие одинаковые версии.
            return;
        }

        var first = versions.Count == 0;
        versions.Add(new MessageEditVersion
        {
            Text = previousText,
            AtUnixMs = first && message.SentAtUnixMs > 0 ? message.SentAtUnixMs : editedAtUnixMs
        });
        if (versions.Count > MaxEditHistoryEntries)
        {
            versions.RemoveRange(0, versions.Count - MaxEditHistoryEntries);
        }

        message.EditHistoryJson = JsonSerializer.Serialize(versions);
    }

    /// <summary>Объединяет историю правок с HISTORY, пришедшей с другого устройства.</summary>
    private static void MergeEditHistory(StoredMessage target, string? incomingJson)
    {
        if (string.IsNullOrWhiteSpace(incomingJson))
        {
            return;
        }

        var versions = ReadEditHistory(target.EditHistoryJson).ToList();
        foreach (var item in ReadEditHistory(incomingJson))
        {
            if (versions.Any(existing =>
                    existing.AtUnixMs == item.AtUnixMs &&
                    string.Equals(existing.Text, item.Text, StringComparison.Ordinal)))
            {
                continue;
            }

            versions.Add(item);
        }

        if (versions.Count == 0)
        {
            return;
        }

        versions = versions.OrderBy(item => item.AtUnixMs).ToList();
        if (versions.Count > MaxEditHistoryEntries)
        {
            versions.RemoveRange(0, versions.Count - MaxEditHistoryEntries);
        }

        target.EditHistoryJson = JsonSerializer.Serialize(versions);
    }

    public async Task<bool> EditMessageAsync(string username, string messageId, string newText)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null || !message.IsMine ||
                string.Equals(message.Text, newText, StringComparison.Ordinal))
            {
                return false;
            }

            AppendEditHistory(message, message.Text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            message.Text = newText;
            message.EditedText = newText;
            message.IsEdited = true;
            message.Status = "Отредактировано";
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Применяет правку текста, пришедшую от собеседника.</summary>
    public async Task<bool> ApplyRemoteEditAsync(string username, string messageId, string newText)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null || string.Equals(message.EditedText, newText, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.Equals(message.Text, newText, StringComparison.Ordinal))
            {
                AppendEditHistory(message, message.Text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            message.Text = newText;
            message.EditedText = newText;
            message.IsEdited = true;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetDeliveryStatusAsync(string username, string messageId, string status)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var conversation = Find(username);
            if (conversation is null)
            {
                return false;
            }

            var message = conversation.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null || !message.IsMine)
            {
                return false;
            }

            message.DeliveryStatus = status;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Сохраняет расшифрованное вложение в зашифрованном виде на диск.</summary>
    public async Task SaveMediaAsync(string messageId, byte[] plaintext)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            await SaveMediaFileAsync(messageId, plaintext);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Сохраняет уже зашифрованный файл, который нужно загрузить на сервер
    /// после восстановления связи.
    /// </summary>
    public async Task SavePendingUploadAsync(string messageId, byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            if (!Guid.TryParse(messageId, out _))
            {
                throw new ArgumentException("Некорректный идентификатор сообщения.", nameof(messageId));
            }

            Directory.CreateDirectory(MediaDirectory);
            var path = PendingUploadPath(messageId);
            var tempPath = path + ".tmp";
            await File.WriteAllBytesAsync(tempPath, ciphertext);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<byte[]?> LoadPendingUploadAsync(string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        if (!Guid.TryParse(messageId, out _))
        {
            return null;
        }

        var path = PendingUploadPath(messageId);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path) : null;
    }

    /// <summary>
    /// Открывает сохранённый шифротекст как поток только для чтения,
    /// чтобы докачивать файл чанками без загрузки всего файла в память.
    /// </summary>
    public async Task<FileStream?> OpenPendingUploadAsync(string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        if (!Guid.TryParse(messageId, out _))
        {
            return null;
        }

        var path = PendingUploadPath(messageId);
        if (!File.Exists(path))
        {
            return null;
        }

        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            useAsync: true);
    }

    public async Task DeletePendingUploadAsync(string messageId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        DeletePendingUploadFile(messageId);
    }

    private void DeletePendingUploadFile(string messageId)
    {
        if (!Guid.TryParse(messageId, out _))
        {
            return;
        }

        try
        {
            var path = PendingUploadPath(messageId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Не удалось удалить временный файл — он не влияет на историю.
        }
    }

    /// <summary>
    /// Сохраняет вложение и отмечает сообщение как готовое к просмотру.
    /// </summary>
    public async Task<bool> SaveMessageMediaAsync(
        string username,
        string messageId,
        byte[] plaintext)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var message = Find(username)?.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null)
            {
                return false;
            }

            await SaveMediaFileAsync(messageId, plaintext);
            message.MediaDownloaded = true;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SaveMessageThumbnailAsync(
        string username,
        string messageId,
        string thumbnailBase64,
        int width,
        int height)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var message = Find(username)?.Messages.FirstOrDefault(item => item.Id == messageId);
            if (message is null)
            {
                return false;
            }

            message.ThumbnailBase64 = thumbnailBase64;
            message.ThumbnailContentType = "image/jpeg";
            message.MediaWidth = width;
            message.MediaHeight = height;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Возвращает закреплённый TOFU-ключ подписи участника пространства.</summary>
    public async Task<string?> GetSpaceMemberSigningKeyAsync(string spaceId, string userId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            if (string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrWhiteSpace(userId))
            {
                return null;
            }

            return _state!.SpaceMemberSigningKeys.TryGetValue($"{spaceId}:{userId}", out var key) &&
                   !string.IsNullOrWhiteSpace(key)
                ? key
                : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Закрепляет TOFU-ключ подписи при первом валидном сообщении участника пространства.</summary>
    public async Task<bool> TryPinSpaceMemberSigningKeyAsync(
        string spaceId,
        string userId,
        string signingPublicKey)
    {
        if (string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(userId) ||
            string.IsNullOrWhiteSpace(signingPublicKey))
        {
            return false;
        }

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var storeKey = $"{spaceId}:{userId}";
            if (_state!.SpaceMemberSigningKeys.TryGetValue(storeKey, out var existing) &&
                !string.IsNullOrWhiteSpace(existing))
            {
                return string.Equals(existing, signingPublicKey, StringComparison.Ordinal);
            }

            _state.SpaceMemberSigningKeys[storeKey] = signingPublicKey;
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Потоково расшифровывает локальное вложение v2 сразу в файл (кеш плеера).
    /// Не держит в памяти весь файл — нужно для больших видео на Android.
    /// Возвращает false, если локального файла нет или это старый формат v1.
    /// </summary>
    public async Task<bool> ExportMediaFileAsync(
        string messageId,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(messageId, out _))
        {
            return false;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        var sourcePath = MediaPath(messageId);
        if (!File.Exists(sourcePath))
        {
            return false;
        }

        var tempPath = destinationPath + ".tmp";
        try
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            await using var input = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var header = new byte[MediaChunkedHeaderLength];
            var headerRead = await input.ReadAtLeastAsync(
                header,
                header.Length,
                throwOnEndOfStream: false,
                cancellationToken);
            if (headerRead < header.Length ||
                !header.AsSpan(0, MediaMagic.Length).SequenceEqual(MediaMagic))
            {
                return false;
            }

            var version = header[MediaMagic.Length];
            if (version == LegacyMediaVersion)
            {
                // Старый единый AesGcm на Android не тянет большие видео:
                // удаляем файл, чтобы вызывающий код перекачал вложение в v2.
                if (input.Length > MediaLimits.InlineVideoMaxBytes)
                {
                    input.Close();
                    try { File.Delete(sourcePath); } catch { }
                }
                return false;
            }

            if (version != MediaVersion)
            {
                return false;
            }

            var baseNonce = header.AsSpan(MediaMagic.Length + 1, 12).ToArray();
            var originalLength = BinaryPrimitives.ReadInt64LittleEndian(
                header.AsSpan(MediaMagic.Length + 1 + 12, 8));
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(
                header.AsSpan(MediaMagic.Length + 1 + 12 + 8, 4));
            if (originalLength < 0 ||
                originalLength > MediaLimits.MaxBytes ||
                chunkSize <= 0 ||
                chunkSize > 64 * 1024 * 1024)
            {
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using (var output = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var encrypted = new byte[chunkSize];
                var plain = new byte[chunkSize];
                var tag = new byte[16];
                long written = 0;
                var chunkIndex = 0;
                while (written < originalLength)
                {
                    var length = (int)Math.Min(chunkSize, originalLength - written);
                    await input.ReadExactlyAsync(
                        encrypted.AsMemory(0, length),
                        cancellationToken);
                    await input.ReadExactlyAsync(tag, cancellationToken);
                    using var aes = new AesGcm(_deviceKey, 16);
                    aes.Decrypt(
                        MediaChunkNonce(baseNonce, chunkIndex),
                        encrypted.AsSpan(0, length),
                        tag,
                        plain.AsSpan(0, length),
                        MediaChunkAad(messageId, chunkIndex));
                    await output.WriteAsync(plain.AsMemory(0, length), cancellationToken);
                    written += length;
                    chunkIndex++;
                }

                if (input.Position != input.Length)
                {
                    throw new CryptographicException("Повреждённый файл вложения.");
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            try { File.SetLastAccessTimeUtc(sourcePath, DateTime.UtcNow); } catch { }
            return true;
        }
        catch (CryptographicException)
        {
            try { File.Delete(tempPath); } catch { }
            try { File.Delete(sourcePath); } catch { }
            return false;
        }
        catch (EndOfStreamException)
        {
            try { File.Delete(tempPath); } catch { }
            return false;
        }
        catch
        {
            try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public async Task<byte[]?> LoadMediaAsync(string messageId)
    {        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        if (!Guid.TryParse(messageId, out _))
        {
            return null;
        }

        var path = MediaPath(messageId);
        if (!File.Exists(path))
        {
            return null;
        }

        var protectedBytes = await File.ReadAllBytesAsync(path);
        try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
        try
        {
            return DecryptMedia(messageId, protectedBytes);
        }
        catch (CryptographicException)
        {
            // Старый формат (v1, единый AesGcm на весь файл) на Android не
            // расшифровывает большие вложения. Удаляем файл — вызывающий код
            // перекачает его и сохранит уже в чанковом формате v2.
            try { File.Delete(path); } catch { }
            return null;
        }
    }

    // ================================================================
    // СВОИ ПАКИ (GIF и стикеры) — файлы на устройстве, шифруются ключом устройства
    // ================================================================

    /// <summary>Пакеты пользователя (метаданные) в порядке добавления.</summary>
    public async Task<IReadOnlyList<CustomPack>> GetCustomPacksAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.CustomPacks
                .Select(pack => new CustomPack
                {
                    Id = pack.Id,
                    Name = pack.Name,
                    Kind = pack.Kind,
                    Items = pack.Items
                        .Select(item => new CustomPackItem
                        {
                            Id = item.Id,
                            FileName = item.FileName,
                            ContentType = item.ContentType,
                            Size = item.Size
                        })
                        .ToList()
                })
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Создаёт или обновляет пак.</summary>
    public async Task<CustomPack> SaveCustomPackAsync(CustomPack pack)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var packs = _state!.CustomPacks;
            var index = packs.FindIndex(item =>
                string.Equals(item.Id, pack.Id, StringComparison.Ordinal));
            var stored = new CustomPack
            {
                Id = pack.Id,
                Name = pack.Name,
                Kind = pack.Kind,
                Items = pack.Items
                    .Select(item => new CustomPackItem
                    {
                        Id = item.Id,
                        FileName = item.FileName,
                        ContentType = item.ContentType,
                        Size = item.Size
                    })
                    .ToList()
            };

            if (index >= 0)
            {
                packs[index] = stored;
            }
            else
            {
                packs.Add(stored);
            }

            await SaveAsync();
            return stored;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет пак вместе с файлами.</summary>
    public async Task<bool> DeleteCustomPackAsync(string packId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var packs = _state!.CustomPacks;
            var pack = packs.FirstOrDefault(item =>
                string.Equals(item.Id, packId, StringComparison.Ordinal));
            if (pack is null)
            {
                return false;
            }

            foreach (var item in pack.Items)
            {
                await DeletePackFileAsync(item.Id);
            }

            packs.Remove(pack);
            await SaveAsync();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Сохраняет файл пака на устройстве (шифруется ключом устройства).</summary>
    public async Task SavePackFileAsync(string itemId, byte[] plaintext)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var ciphertext = new byte[plaintext.Length];
            var aad = PackAad(itemId);

            using (var aes = new AesGcm(_deviceKey, 16))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
            }

            var result = new byte[MediaMagic.Length + 1 + nonce.Length + tag.Length + ciphertext.Length];
            var offset = 0;
            MediaMagic.CopyTo(result, offset);
            offset += MediaMagic.Length;
            result[offset++] = PackVersion;
            nonce.CopyTo(result, offset);
            offset += nonce.Length;
            tag.CopyTo(result, offset);
            offset += tag.Length;
            ciphertext.CopyTo(result, offset);

            Directory.CreateDirectory(PackDirectory);
            var path = PackPath(itemId);
            var tempPath = path + ".tmp";
            await File.WriteAllBytesAsync(tempPath, result);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Читает файл пака (расшифровывает).</summary>
    public async Task<byte[]?> LoadPackFileAsync(string itemId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        var path = PackPath(itemId);
        if (!File.Exists(path))
        {
            return null;
        }

        var protectedBytes = await File.ReadAllBytesAsync(path);
        return DecryptPackFile(itemId, protectedBytes);
    }

    /// <summary>Расшифровывает файл пака (AAD пака отличается от медиа).</summary>
    private byte[] DecryptPackFile(string itemId, byte[] protectedBytes)
    {
        if (protectedBytes.Length < MediaMagic.Length + 1 + 12 + 16 ||
            !protectedBytes.AsSpan(0, MediaMagic.Length).SequenceEqual(MediaMagic))
        {
            throw new CryptographicException("Повреждённый файл пака.");
        }

        var offset = MediaMagic.Length;
        var version = protectedBytes[offset++];
        if (version != PackVersion)
        {
            throw new CryptographicException("Неподдерживаемая версия файла пака.");
        }

        var nonce = protectedBytes.AsSpan(offset, 12);
        offset += 12;
        var tag = protectedBytes.AsSpan(offset, 16);
        offset += 16;
        var ciphertext = protectedBytes.AsSpan(offset);

        var plaintext = new byte[ciphertext.Length];
        using (var aes = new AesGcm(_deviceKey, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, PackAad(itemId));
        }

        return plaintext;
    }

    /// <summary>Удаляет файл пака с диска.</summary>
    public async Task DeletePackFileAsync(string itemId)
    {
        try
        {
            var path = PackPath(itemId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Файл уже удалён или занят — не критично.
        }
    }

    private static byte[] PackAad(string itemId) =>
        Encoding.UTF8.GetBytes($"SecureChat.LocalPack.v1|{itemId}");

    /// <summary>Сколько места занимает кэш вложений: байты и число файлов.</summary>
    public async Task<(long Bytes, int Files)> GetMediaCacheInfoAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        long bytes = 0;
        var files = 0;

        try
        {
            if (Directory.Exists(MediaDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(MediaDirectory, "*.bin"))
                {
                    var info = new FileInfo(file);
                    if (!info.Exists)
                    {
                        continue;
                    }

                    bytes += info.Length;
                    files++;
                }
            }
        }
        catch
        {
            // Не удалось посчитать кэш — покажем нули.
        }

        return (bytes, files);
    }

    /// <summary>
    /// Удаляет самые старые файлы кэша, пока его размер не станет ниже лимита.
    /// Возвращает освобождённый объём в байтах.
    /// </summary>
    public async Task<long> TrimMediaCacheAsync(long maxBytes)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
        }
        finally
        {
            _lock.Release();
        }

        long removed = 0;
        var deletedIds = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(MediaDirectory)) return 0;

            var files = new DirectoryInfo(MediaDirectory)
                .EnumerateFiles("*.bin")
                .OrderBy(file => file.LastAccessTimeUtc > DateTime.MinValue
                    ? file.LastAccessTimeUtc
                    : file.LastWriteTimeUtc)
                .ToList();
            var total = files.Sum(file => file.Length);
            foreach (var file in files)
            {
                if (total <= maxBytes) break;
                try
                {
                    var length = file.Length;
                    file.Delete();
                    total -= length;
                    removed += length;
                    deletedIds.Add(Path.GetFileNameWithoutExtension(file.Name));
                }
                catch { }
            }
        }
        catch { }

        if (deletedIds.Count > 0)
        {
            await _lock.WaitAsync();
            try
            {
                EnsureInitialized();
                var changed = false;
                foreach (var conversation in _state!.Conversations)
                {
                    foreach (var message in conversation.Messages)
                    {
                        if (message.MediaDownloaded &&
                            deletedIds.Contains(message.Id))
                        {
                            message.MediaDownloaded = false;
                            changed = true;
                        }
                    }
                }

                if (changed)
                {
                    await SaveAsync();
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        return removed;
    }

    /// <summary>Группа кэшированных вложений: чат или пространство.</summary>
    public sealed record MediaCacheGroup(
        string Key,
        string Name,
        bool IsSpace,
        long Bytes,
        int Files,
        IReadOnlyList<string> Ids);

    /// <summary>Разбивка кэша вложений по чатам и пространствам.</summary>
    public async Task<List<MediaCacheGroup>> GetMediaCacheBreakdownAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            var owners = new Dictionary<string, (string Name, bool IsSpace)>(StringComparer.OrdinalIgnoreCase);
            foreach (var conversation in _state!.Conversations)
            {
                foreach (var message in conversation.Messages)
                {
                    owners[message.Id] = (conversation.Username, false);
                }
            }
            foreach (var message in _state.SpaceMessages)
            {
                owners[message.Id] = ("Пространство " + message.SpaceId[..Math.Min(8, message.SpaceId.Length)], true);
            }

            var groups = new Dictionary<string, (string Name, bool IsSpace, long Bytes, List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(MediaDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(MediaDirectory, "*.bin"))
                {
                    var id = Path.GetFileNameWithoutExtension(file);
                    if (!owners.TryGetValue(id, out var owner)) continue;
                    var info = new FileInfo(file);
                    if (!info.Exists) continue;
                    var key = (owner.IsSpace ? "space:" : "chat:") + owner.Name;
                    groups.TryGetValue(key, out var current);
                    var ids = current.Ids ?? new List<string>();
                    ids.Add(id);
                    groups[key] = (owner.Name, owner.IsSpace,
                        current.Bytes + info.Length, ids);
                }
            }

            return groups.Select(g => new MediaCacheGroup(
                    g.Key, g.Value.Name, g.Value.IsSpace, g.Value.Bytes,
                    g.Value.Ids.Count, g.Value.Ids))
                .OrderByDescending(g => g.Bytes)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Разбивка кэша вложений по типам файлов.</summary>
    public async Task<List<MediaCacheGroup>> GetMediaTypeBreakdownAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var conversation in _state!.Conversations)
            {
                foreach (var message in conversation.Messages)
                {
                    types[message.Id] = MediaTypeOf(message.Kind, message.ContentType);
                }
            }
            foreach (var message in _state.SpaceMessages)
            {
                string kind = string.Empty;
                string contentType = string.Empty;
                try
                {
                    var payload = SpacePayloadCodec.Decode(message.PayloadJson);
                    kind = payload.Kind;
                    contentType = payload.Media?.ContentType ?? string.Empty;
                }
                catch { }
                types[message.Id] = MediaTypeOf(kind, contentType);
            }

            var groups = new Dictionary<string, (string Name, long Bytes, List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(MediaDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(MediaDirectory, "*.bin"))
                {
                    var id = Path.GetFileNameWithoutExtension(file);
                    if (!types.TryGetValue(id, out var typeName)) continue;
                    var info = new FileInfo(file);
                    if (!info.Exists) continue;
                    groups.TryGetValue(typeName, out var current);
                    var ids = current.Ids ?? new List<string>();
                    ids.Add(id);
                    groups[typeName] = (typeName, current.Bytes + info.Length, ids);
                }
            }

            return groups.Select(g => new MediaCacheGroup(
                    "type:" + g.Key, g.Value.Name, false, g.Value.Bytes,
                    g.Value.Ids.Count, g.Value.Ids))
                .OrderByDescending(g => g.Bytes)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string MediaTypeOf(string kind, string contentType)
    {
        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return "Photos";
        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return "Videos";
        if (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
            kind == MessageKinds.Voice || kind == MessageKinds.VideoCircle) return "Voice";
        return "Files";
    }

    /// <summary>Удаляет локальные копии указанных вложений.</summary>
    public async Task<long> ClearMediaCacheAsync(IReadOnlyCollection<string> messageIds)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var removed = 0L;
            foreach (var id in messageIds)
            {
                var path = MediaPath(id);
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                removed += info.Length;
                File.Delete(path);

                foreach (var conversation in _state!.Conversations)
                {
                    var message = conversation.Messages.FirstOrDefault(m => m.Id == id);
                    if (message is not null) message.MediaDownloaded = false;
                }
            }
            if (removed > 0) await SaveAsync();
            return removed;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Освобождает место: удаляет локальные копии вложений. Сообщения и их
    /// шифротексты остаются, файлы снова скачаются при открытии.
    /// </summary>
    public async Task<long> ClearMediaCacheAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            var removed = 0L;
            foreach (var conversation in _state!.Conversations)
            {
                foreach (var message in conversation.Messages)
                {
                    if (message.MediaDownloaded)
                    {
                        message.MediaDownloaded = false;
                    }
                }
            }

            await SaveAsync();

            try
            {
                if (Directory.Exists(MediaDirectory))
                {
                    foreach (var file in Directory.EnumerateFiles(MediaDirectory, "*.bin"))
                    {
                        try
                        {
                            var length = new FileInfo(file).Length;
                            File.Delete(file);
                            removed += length;
                        }
                        catch
                        {
                            // Файл занят — пропускаем.
                        }
                    }
                }
            }
            catch
            {
                // Часть файлов могла остаться.
            }

            return removed;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Удаляет все сообщения локально.</summary>
    public async Task DeleteAllAsync()
    {
        await _lock.WaitAsync();
        try
        {
            _state = new LocalState();
            _storeGeneration++;
            _saveRevision++;
            Volatile.Write(ref _saveDirty, 0);
            await _saveGate.WaitAsync();
            try
            {
                foreach (var dbPath in new[] { SqlitePath, SqlitePath + "-wal", SqlitePath + "-shm" })
                {
                    try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
                }
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
                _persistedBuckets = null;
                _persistedGeneration = -1;
            }
            finally
            {
                _saveGate.Release();
            }

            if (Directory.Exists(MediaDirectory))
            {
                Directory.Delete(MediaDirectory, recursive: true);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Экспортирует всю локальную историю в зашифрованный файл.</summary>
    public async Task<byte[]> ExportHistoryAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var plain = Encoding.UTF8.GetBytes(ChatJson.Serialize(_state));
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var ciphertext = new byte[plain.Length];

            using (var aes = new AesGcm(_deviceKey, 16))
            {
                aes.Encrypt(nonce, plain, ciphertext, tag, Aad);
            }

            var result = new byte[Magic.Length + 1 + nonce.Length + tag.Length + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(result, offset);
            offset += Magic.Length;
            result[offset++] = Version;
            nonce.CopyTo(result, offset);
            offset += nonce.Length;
            tag.CopyTo(result, offset);
            offset += tag.Length;
            ciphertext.CopyTo(result, offset);

            CryptographicOperations.ZeroMemory(plain);
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Импортирует историю из зашифрованного файла (заменяет текущую).</summary>
    public async Task ImportHistoryAsync(byte[] data)
    {
        await _lock.WaitAsync();
        try
        {
            if (data.Length < Magic.Length + 1 + 12 + 16 ||
                !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            {
                throw new CryptographicException("Повреждённый файл истории.");
            }

            var offset = Magic.Length;
            var version = data[offset++];
            if (version > Version)
            {
                throw new CryptographicException("Неподдерживаемая версия файла.");
            }

            var nonce = data.AsSpan(offset, 12);
            offset += 12;
            var tag = data.AsSpan(offset, 16);
            offset += 16;
            var ciphertext = data.AsSpan(offset);

            var plaintext = new byte[ciphertext.Length];
            using (var aes = new AesGcm(_deviceKey, 16))
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad);
            }

            var imported = ChatJson.Deserialize<LocalState>(Encoding.UTF8.GetString(plaintext));
            if (imported is null || imported.Conversations is null)
            {
                throw new CryptographicException("Невозможно прочитать историю.");
            }

            NormalizeOneTimePreviews(imported);
            _state = imported;
            _searchIndexDirty = true;
            _spaceTextDirty = true;
            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    private static int DeliveryRank(string status) => status switch
    {
        "Отправка" => 0,
        "Отправлено" => 1,
        "Доставлено" => 2,
        "Прочитано" => 3,
        _ => -1
    };

    private StoredConversation? Find(string username) =>
        _state!.Conversations.FirstOrDefault(item =>
            string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase));

    /// <summary>Снимок истории для резервной копии (без медиафайлов).</summary>
    public async Task<HistoryArchive> ExportHistoryAsync(string username, string appVersion)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            // Клонирование всей истории — тяжёлая операция, уводим с UI-потока.
            return await Task.Run(() => new HistoryArchive
            {
                Username = username,
                CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                AppVersion = appVersion,
                Conversations = _state!.Conversations.Select(Clone).ToList(),
                ChatFolders = _state.ChatFolders.Select(folder => new StoredChatFolder
                {
                    Name = folder.Name,
                    Icon = folder.Icon,
                    Color = folder.Color,
                    Usernames = folder.Usernames.ToList()
                }).ToList(),
                SpaceMessages = _state.SpaceMessages.Select(CloneSpaceMessage).ToList(),
                SpaceTopicLastRead = new Dictionary<string, long>(
                    _state.SpaceTopicLastRead, StringComparer.OrdinalIgnoreCase),
                SpaceMutedIds = _state.SpaceMutedIds.ToList()
            });
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Сливает архив с локальной историей: сообщения объединяются по Id,
    /// диалоги — по логину. Ничего не удаляется, недостающее добавляется.
    /// </summary>
    public async Task<HistoryImportResult> ImportHistoryAsync(HistoryArchive archive)
    {
        var result = new HistoryImportResult();
        var localChanged = false;

        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();

            foreach (var incoming in archive.Conversations)
            {
                if (string.IsNullOrWhiteSpace(incoming.Username))
                {
                    continue;
                }

                var local = _state!.Conversations.FirstOrDefault(item =>
                    string.Equals(item.Username, incoming.Username, StringComparison.OrdinalIgnoreCase));

                if (local is null)
                {
                    incoming.Messages = incoming.Messages
                        .Select(PrepareImportedMessage)
                        .OrderBy(item => item.SentAtUnixMs)
                        .ToList();
                    _state.Conversations.Add(incoming);
                    result.AddedConversations++;
                    continue;
                }

                if (incoming.LastMessageAtUnixMs > local.LastMessageAtUnixMs)
                {
                    local.LastMessage = incoming.LastMessage;
                    local.LastMessageAtUnixMs = incoming.LastMessageAtUnixMs;
                    localChanged = true;
                }

                if (incoming.UnreadCount > local.UnreadCount)
                {
                    local.UnreadCount = incoming.UnreadCount;
                    localChanged = true;
                }
                if (incoming.IsMuted && !local.IsMuted)
                {
                    local.IsMuted = true;
                    localChanged = true;
                }
                if (local.TtlMinutes <= 0 && incoming.TtlMinutes > 0)
                {
                    local.TtlMinutes = incoming.TtlMinutes;
                    localChanged = true;
                }

                if (string.IsNullOrWhiteSpace(local.DraftText) &&
                    !string.IsNullOrWhiteSpace(incoming.DraftText))
                {
                    local.DraftText = incoming.DraftText;
                    localChanged = true;
                }

                if (string.IsNullOrWhiteSpace(local.Bio) && !string.IsNullOrWhiteSpace(incoming.Bio))
                {
                    local.Bio = incoming.Bio;
                    localChanged = true;
                }
                if (string.IsNullOrWhiteSpace(local.Nickname) && !string.IsNullOrWhiteSpace(incoming.Nickname))
                {
                    local.Nickname = incoming.Nickname;
                    localChanged = true;
                }
                if (string.IsNullOrWhiteSpace(local.Tag) && !string.IsNullOrWhiteSpace(incoming.Tag))
                {
                    local.Tag = incoming.Tag;
                    localChanged = true;
                }

                // Локальные метаданные контакта сливаются по времени изменения:
                // более новое значение перезаписывает старое (включая очистку),
                // для старых архивов без меток времени заполняем только пустое.
                var incomingAlias = NormalizeLocalAlias(incoming.LocalAlias);
                if (ShouldApplyMetaField(
                        incoming.LocalAliasUpdatedAtUnixMs,
                        local.LocalAliasUpdatedAtUnixMs,
                        string.IsNullOrEmpty(incomingAlias)))
                {
                    if (!string.Equals(local.LocalAlias ?? string.Empty, incomingAlias, StringComparison.Ordinal))
                    {
                        local.LocalAlias = incomingAlias;
                        localChanged = true;
                    }
                    if (incoming.LocalAliasUpdatedAtUnixMs > local.LocalAliasUpdatedAtUnixMs)
                    {
                        local.LocalAliasUpdatedAtUnixMs = incoming.LocalAliasUpdatedAtUnixMs;
                        localChanged = true;
                    }
                }

                var incomingNote = NormalizeLocalNote(incoming.LocalNote);
                if (ShouldApplyMetaField(
                        incoming.LocalNoteUpdatedAtUnixMs,
                        local.LocalNoteUpdatedAtUnixMs,
                        string.IsNullOrEmpty(incomingNote)))
                {
                    if (!string.Equals(local.LocalNote ?? string.Empty, incomingNote, StringComparison.Ordinal))
                    {
                        local.LocalNote = incomingNote;
                        localChanged = true;
                    }
                    if (incoming.LocalNoteUpdatedAtUnixMs > local.LocalNoteUpdatedAtUnixMs)
                    {
                        local.LocalNoteUpdatedAtUnixMs = incoming.LocalNoteUpdatedAtUnixMs;
                        localChanged = true;
                    }
                }

                if (ShouldApplyMetaField(
                        incoming.FavoriteUpdatedAtUnixMs,
                        local.FavoriteUpdatedAtUnixMs,
                        !incoming.IsFavorite))
                {
                    if (local.IsFavorite != incoming.IsFavorite)
                    {
                        local.IsFavorite = incoming.IsFavorite;
                        localChanged = true;
                    }
                    if (incoming.FavoriteUpdatedAtUnixMs > local.FavoriteUpdatedAtUnixMs)
                    {
                        local.FavoriteUpdatedAtUnixMs = incoming.FavoriteUpdatedAtUnixMs;
                        localChanged = true;
                    }
                }

                if (ShouldApplyMetaField(
                        incoming.PinnedUpdatedAtUnixMs,
                        local.PinnedUpdatedAtUnixMs,
                        !incoming.IsPinned))
                {
                    if (local.IsPinned != incoming.IsPinned)
                    {
                        local.IsPinned = incoming.IsPinned;
                        localChanged = true;
                    }
                    if (incoming.PinnedUpdatedAtUnixMs > local.PinnedUpdatedAtUnixMs)
                    {
                        local.PinnedUpdatedAtUnixMs = incoming.PinnedUpdatedAtUnixMs;
                        localChanged = true;
                    }
                }

                if (string.IsNullOrWhiteSpace(local.Fingerprint) &&
                    !string.IsNullOrWhiteSpace(incoming.Fingerprint))
                {
                    local.Fingerprint = incoming.Fingerprint;
                    localChanged = true;
                }
                if (string.IsNullOrWhiteSpace(local.EncryptionPublicKey) &&
                    !string.IsNullOrWhiteSpace(incoming.EncryptionPublicKey))
                {
                    local.EncryptionPublicKey = incoming.EncryptionPublicKey;
                    local.SigningPublicKey = incoming.SigningPublicKey;
                    localChanged = true;
                }

                result.AddedMessages += MergeMessages(local, incoming.Messages, ref localChanged);
            }

            foreach (var incoming in archive.ChatFolders)
            {
                if (string.IsNullOrWhiteSpace(incoming.Name)) continue;
                var local = _state!.ChatFolders.FirstOrDefault(item =>
                    string.Equals(item.Name, incoming.Name, StringComparison.OrdinalIgnoreCase));

                if (local is null)
                {
                    _state.ChatFolders.Add(new StoredChatFolder
                    {
                        Name = incoming.Name,
                        Icon = incoming.Icon,
                        Color = incoming.Color,
                        Usernames = incoming.Usernames.ToList()
                    });
                    result.AddedFolders++;
                    continue;
                }

                foreach (var name in incoming.Usernames)
                {
                    if (!local.Usernames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        local.Usernames.Add(name);
                        localChanged = true;
                    }
                }
            }

            var knownSpaceMessages = new HashSet<string>(
                _state!.SpaceMessages.Select(item => item.Id), StringComparer.Ordinal);
            foreach (var incoming in archive.SpaceMessages)
            {
                if (string.IsNullOrWhiteSpace(incoming.Id) ||
                    !knownSpaceMessages.Add(incoming.Id))
                {
                    continue;
                }

                _state.SpaceMessages.Add(CloneSpaceMessage(incoming));
                result.AddedSpaceMessages++;
            }

            foreach (var (key, value) in archive.SpaceTopicLastRead)
            {
                var current = _state.SpaceTopicLastRead.TryGetValue(key, out var existing)
                    ? existing
                    : 0;
                if (value > current)
                {
                    _state.SpaceTopicLastRead[key] = value;
                    localChanged = true;
                }
            }

            foreach (var spaceId in archive.SpaceMutedIds)
            {
                if (!_state.SpaceMutedIds.Contains(spaceId, StringComparer.OrdinalIgnoreCase))
                {
                    _state.SpaceMutedIds.Add(spaceId);
                    localChanged = true;
                }
            }

            result.MetadataChanged = localChanged;
            if (localChanged ||
                result.AddedConversations > 0 ||
                result.AddedMessages > 0 ||
                result.AddedFolders > 0 ||
                result.AddedSpaceMessages > 0)
            {
                await SaveAsync();
            }
        }
        finally
        {
            _lock.Release();
        }

        return result;
    }

    private static int MergeMessages(
        StoredConversation local,
        IEnumerable<StoredMessage> incoming,
        ref bool changed)
    {
        var known = new Dictionary<string, StoredMessage>(StringComparer.Ordinal);
        foreach (var message in local.Messages)
        {
            known[message.Id] = message;
        }

        var added = 0;
        foreach (var message in incoming)
        {
            if (string.IsNullOrWhiteSpace(message.Id)) continue;

            if (!known.TryGetValue(message.Id, out var existing))
            {
                local.Messages.Add(PrepareImportedMessage(message));
                known[message.Id] = message;
                added++;
                continue;
            }

            // Редактирование не имеет отдельного времени в хранилище:
            // предпочитаем вариант, где оно уже есть.
            if (message.IsEdited && !existing.IsEdited)
            {
                AppendEditHistory(existing, existing.Text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                MergeEditHistory(existing, message.EditHistoryJson);
                existing.IsEdited = true;
                existing.EditedText = message.EditedText;
                existing.Text = message.Text;
                changed = true;
            }
            else if (!string.IsNullOrWhiteSpace(message.EditHistoryJson))
            {
                var before = existing.EditHistoryJson;
                MergeEditHistory(existing, message.EditHistoryJson);
                if (!string.Equals(before, existing.EditHistoryJson, StringComparison.Ordinal))
                {
                    changed = true;
                }
            }

            if (message.IsPinned && !existing.IsPinned)
            {
                existing.IsPinned = true;
                changed = true;
            }
            if (message.IsFavorite && !existing.IsFavorite)
            {
                existing.IsFavorite = true;
                changed = true;
            }
            if (message.IsBookmarked && !existing.IsBookmarked)
            {
                existing.IsBookmarked = true;
                changed = true;
            }
        }

        if (added > 0)
        {
            local.Messages.Sort((left, right) => left.SentAtUnixMs.CompareTo(right.SentAtUnixMs));
        }

        return added;
    }

    /// <summary>Медиафайлы не переносятся, поэтому отметку «скачано» сбрасываем.</summary>
    private static StoredMessage PrepareImportedMessage(StoredMessage source)
    {
        var copy = CloneMessage(source);
        copy.MediaDownloaded = false;
        return copy;
    }

    private static StoredSpaceMessage CloneSpaceMessage(StoredSpaceMessage source) => new()
    {
        Id = source.Id,
        SpaceId = source.SpaceId,
        TopicId = source.TopicId,
        SenderId = source.SenderId,
        SenderUsername = source.SenderUsername,
        SentAtUnixMs = source.SentAtUnixMs,
        EditedAtUnixMs = source.EditedAtUnixMs,
        IsPinned = source.IsPinned,
        ViewCount = source.ViewCount,
        PayloadJson = source.PayloadJson
    };

    private void EnsureInitialized()
    {
        if (_state is null)
        {
            throw new InvalidOperationException("LocalStore не инициализирован.");
        }
    }

    private async Task SaveAsync()
    {
        EnsureInitialized();
        _saveRevision++;
        _searchIndexDirty = true;
        _spaceTextDirty = true;
        var nowTick = Environment.TickCount64;
        _lastMutationTick = nowTick;
        if (Volatile.Read(ref _saveDirty) == 0)
        {
            _firstDirtyTick = nowTick;
        }
        Volatile.Write(ref _saveDirty, 1);
        if (Interlocked.CompareExchange(ref _saveWorkerRunning, 1, 0) == 0)
        {
            Interlocked.Exchange(ref _saveTask, Task.Run(SaveWorkerAsync));
        }
        await Task.CompletedTask;
    }

    /// <summary>Принудительно сохраняет актуальное состояние (выход, сворачивание).</summary>
    public async Task FlushAsync()
    {
        await _lock.WaitAsync();
        LocalState? snapshot;
        byte[] key;
        long generation;
        long revision;
        try
        {
            if (_state is null) return;
            _saveRevision++;
            revision = _saveRevision;
            generation = _storeGeneration;
            key = _deviceKey;
            snapshot = CloneStateForSave(_state);
        }
        finally
        {
            _lock.Release();
        }

        var buckets = await Task.Run(() => SerializeBuckets(snapshot));
        await PersistSnapshotAsync(buckets, key, generation, revision);
    }

    private async Task SaveWorkerAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(120);
                if (Volatile.Read(ref _saveDirty) == 0)
                {
                    Interlocked.Exchange(ref _saveWorkerRunning, 0);
                    if (Volatile.Read(ref _saveDirty) == 0 ||
                        Interlocked.CompareExchange(ref _saveWorkerRunning, 1, 0) != 0)
                    {
                        return;
                    }
                    continue;
                }

                // Серия частых изменений (статусы, черновики, входящие сообщения):
                // ждём паузу 350 мс, но пишем не реже раза в 1.8 с.
                var nowTick = Environment.TickCount64;
                var quiet = nowTick - Volatile.Read(ref _lastMutationTick);
                var totalWait = nowTick - Volatile.Read(ref _firstDirtyTick);
                if (quiet < 350 && totalWait < 1800)
                {
                    continue;
                }

                LocalState? snapshot = null;
                byte[] key = Array.Empty<byte>();
                long generation;
                long revision;
                await _lock.WaitAsync();
                try
                {
                    if (_state is null)
                    {
                        Volatile.Write(ref _saveDirty, 0);
                        continue;
                    }

                    Volatile.Write(ref _saveDirty, 0);
                    generation = _storeGeneration;
                    revision = _saveRevision;
                    key = _deviceKey;
                    snapshot = CloneStateForSave(_state);
                }
                finally
                {
                    _lock.Release();
                }

                var buckets = SerializeBuckets(snapshot!);
                await PersistSnapshotAsync(buckets, key, generation, revision);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalStore save failed: {ex.GetType().Name}");
            Interlocked.Exchange(ref _saveWorkerRunning, 0);
            if (Volatile.Read(ref _saveDirty) != 0)
            {
                Volatile.Write(ref _saveDirty, 1);
            }
        }
    }

    private async Task PersistSnapshotAsync(
        Dictionary<string, string> buckets, byte[] key, long generation, long revision)
    {
        await _saveGate.WaitAsync();
        try
        {
            if (generation != _storeGeneration || revision < _lastPersistedRevision)
            {
                return;
            }

            var snapshotBuckets = buckets;
            await Task.Run(() => PersistBucketsCore(snapshotBuckets, key, generation));
            _lastPersistedRevision = revision;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void PersistBucketsCore(Dictionary<string, string> buckets, byte[] key, long generation)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        if (_persistedGeneration != generation || _persistedBuckets is null)
        {
            _persistedBuckets = new Dictionary<string, string>(StringComparer.Ordinal);
            _persistedGeneration = generation;
        }

        var changed = new List<KeyValuePair<string, string>>();
        foreach (var pair in buckets)
        {
            if (!_persistedBuckets.TryGetValue(pair.Key, out var previous) ||
                !string.Equals(previous, pair.Value, StringComparison.Ordinal))
            {
                changed.Add(pair);
            }
        }

        var removed = _persistedBuckets.Keys
            .Where(existingKey => !buckets.ContainsKey(existingKey))
            .ToList();
        if (changed.Count == 0 && removed.Count == 0)
        {
            return;
        }

        using var connection = OpenSqliteConnection();
        using (var init = connection.CreateCommand())
        {
            init.CommandText = "CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY NOT NULL, value BLOB NOT NULL);";
            init.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        foreach (var pair in changed)
        {
            var plain = Encoding.UTF8.GetBytes(pair.Value);
            byte[] protectedBytes;
            try
            {
                protectedBytes = EncryptSnapshot(plain, key, BucketAad(pair.Key));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }

            using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = "INSERT INTO kv (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
            upsert.Parameters.AddWithValue("$key", pair.Key);
            upsert.Parameters.AddWithValue("$value", protectedBytes);
            upsert.ExecuteNonQuery();
        }

        foreach (var keyToRemove in removed)
        {
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM kv WHERE key = $key;";
            delete.Parameters.AddWithValue("$key", keyToRemove);
            delete.ExecuteNonQuery();
        }

        transaction.Commit();
        foreach (var pair in changed)
        {
            _persistedBuckets[pair.Key] = pair.Value;
        }
        foreach (var keyToRemove in removed)
        {
            _persistedBuckets.Remove(keyToRemove);
        }

        // После успешной записи SQLite старый монолитный снапшот больше не нужен.
        try
        {
            if (File.Exists(FilePath))
            {
                File.Move(FilePath, FilePath + ".legacy", overwrite: true);
            }
        }
        catch
        {
            // Резервная копия не критична.
        }
    }

    private static readonly object SqliteInitGate = new();
    private static bool _sqliteInitialized;

    private static void EnsureSqliteInitialized()
    {
        if (_sqliteInitialized) return;
        lock (SqliteInitGate)
        {
            if (_sqliteInitialized) return;
            SQLitePCL.Batteries_V2.Init();
            _sqliteInitialized = true;
        }
    }

    private SqliteConnection OpenSqliteConnection()
    {
        EnsureSqliteInitialized();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = SqlitePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    /// <summary>
    /// Быстрый снимок состояния под _lock: копии объектов без JSON-сериализации.
    /// Тяжёлая сериализация и шифрование выполняются уже вне блокировки.
    /// </summary>
    private static LocalState CloneStateForSave(LocalState state) => new()
    {
        Conversations = state.Conversations.Select(Clone).ToList(),
        ChatFolders = state.ChatFolders.Select(folder => new StoredChatFolder
        {
            Name = folder.Name,
            Icon = folder.Icon,
            Color = folder.Color,
            Usernames = new List<string>(folder.Usernames)
        }).ToList(),
        SpaceWallpaperPaths = new Dictionary<string, string>(state.SpaceWallpaperPaths, StringComparer.OrdinalIgnoreCase),
        SpaceWallpaperDims = new Dictionary<string, bool>(state.SpaceWallpaperDims, StringComparer.OrdinalIgnoreCase),
        SpaceMutedIds = new List<string>(state.SpaceMutedIds),
        SpacePinnedIds = new List<string>(state.SpacePinnedIds),
        CustomPacks = state.CustomPacks.Select(pack => new CustomPack
        {
            Id = pack.Id,
            Name = pack.Name,
            Kind = pack.Kind,
            Items = pack.Items.Select(item => new CustomPackItem
            {
                Id = item.Id,
                FileName = item.FileName,
                ContentType = item.ContentType,
                Size = item.Size
            }).ToList()
        }).ToList(),
        ScheduledSpacePosts = state.ScheduledSpacePosts.Select(CloneScheduledPost).ToList(),
        ScheduledPrivateMessages = state.ScheduledPrivateMessages.Select(message => new ScheduledPrivateMessage
        {
            Id = message.Id,
            Username = message.Username,
            Text = message.Text,
            SendAtUnixMs = message.SendAtUnixMs
        }).ToList(),
        SpaceMessages = state.SpaceMessages.Select(CloneSpaceMessage).ToList(),
        SpaceCallLogs = state.SpaceCallLogs.Select(log => new StoredSpaceCallLog
        {
            Id = log.Id,
            SpaceId = log.SpaceId,
            TopicId = log.TopicId,
            SentAtUnixMs = log.SentAtUnixMs,
            Text = log.Text
        }).ToList(),
        SpaceMemberSigningKeys = new Dictionary<string, string>(state.SpaceMemberSigningKeys, StringComparer.OrdinalIgnoreCase),
        SpaceTopicLastRead = new Dictionary<string, long>(state.SpaceTopicLastRead, StringComparer.OrdinalIgnoreCase),
        Stories = state.Stories.Select(story => new StoredStory
        {
            Id = story.Id,
            OwnerUsername = story.OwnerUsername,
            Text = story.Text,
            ImageBase64 = story.ImageBase64,
            CreatedAtUnixMs = story.CreatedAtUnixMs,
            LifetimeHours = story.LifetimeHours
        }).ToList()
    };

    private static Dictionary<string, string> SerializeBuckets(LocalState state)
    {
        var meta = new LocalState
        {
            Conversations = state.Conversations.Select(CloneHeader).ToList(),
            ChatFolders = state.ChatFolders,
            SpaceWallpaperPaths = state.SpaceWallpaperPaths,
            SpaceWallpaperDims = state.SpaceWallpaperDims,
            SpaceMutedIds = state.SpaceMutedIds,
            SpacePinnedIds = state.SpacePinnedIds,
            CustomPacks = state.CustomPacks,
            ScheduledSpacePosts = state.ScheduledSpacePosts,
            ScheduledPrivateMessages = state.ScheduledPrivateMessages,
            SpaceMessages = new List<StoredSpaceMessage>(),
            SpaceCallLogs = state.SpaceCallLogs,
            SpaceMemberSigningKeys = state.SpaceMemberSigningKeys,
            SpaceTopicLastRead = state.SpaceTopicLastRead,
            Stories = state.Stories
        };

        var buckets = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["meta"] = ChatJson.Serialize(meta)
        };
        foreach (var conversation in state.Conversations)
        {
            var key = "conv:" + (conversation.Username ?? string.Empty).ToLowerInvariant();
            buckets[key] = ChatJson.Serialize(conversation.Messages);
        }
        foreach (var group in state.SpaceMessages.GroupBy(message => message.SpaceId ?? string.Empty))
        {
            buckets["space:" + group.Key] = ChatJson.Serialize(group.ToList());
        }
        return buckets;
    }

    private LocalState LoadSqliteState()
    {
        using var connection = OpenSqliteConnection();
        using (var init = connection.CreateCommand())
        {
            init.CommandText = "CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY NOT NULL, value BLOB NOT NULL);";
            init.ExecuteNonQuery();
        }

        var rows = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT key, value FROM kv;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows[reader.GetString(0)] = (byte[])reader[1];
            }
        }

        if (!rows.TryGetValue("meta", out var metaBytes))
        {
            return new LocalState();
        }

        LocalState state;
        var metaJson = DecryptText(metaBytes, BucketAad("meta"));
        try
        {
            state = ChatJson.Deserialize<LocalState>(metaJson);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rows["meta"]);
        }

        foreach (var conversation in state.Conversations)
        {
            var key = "conv:" + (conversation.Username ?? string.Empty).ToLowerInvariant();
            if (rows.TryGetValue(key, out var bytes))
            {
                var json = DecryptText(bytes, BucketAad(key));
                conversation.Messages = ChatJson.Deserialize<List<StoredMessage>>(json) ?? new List<StoredMessage>();
            }
        }

        var spaceMessages = new List<StoredSpaceMessage>();
        foreach (var pair in rows.Where(pair => pair.Key.StartsWith("space:", StringComparison.Ordinal)))
        {
            var json = DecryptText(pair.Value, BucketAad(pair.Key));
            var messages = ChatJson.Deserialize<List<StoredSpaceMessage>>(json);
            if (messages is { Count: > 0 })
            {
                spaceMessages.AddRange(messages);
            }
        }
        spaceMessages.Sort((left, right) => left.SentAtUnixMs.CompareTo(right.SentAtUnixMs));
        state.SpaceMessages = spaceMessages;
        return state;
    }

    private string DecryptText(byte[] protectedBytes, byte[] aad)
    {
        if (protectedBytes.Length < Magic.Length + 1 + 12 + 16 ||
            !protectedBytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("Повреждённый формат локальных данных.");
        }

        var offset = Magic.Length;
        var version = protectedBytes[offset++];
        if (version > Version)
        {
            throw new CryptographicException("Неподдерживаемая версия локальных данных.");
        }

        var nonce = protectedBytes.AsSpan(offset, 12);
        offset += 12;
        var tag = protectedBytes.AsSpan(offset, 16);
        offset += 16;
        var ciphertext = protectedBytes.AsSpan(offset);

        var plain = new byte[ciphertext.Length];
        using (var aes = new AesGcm(_deviceKey, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plain, aad);
        }

        var text = Encoding.UTF8.GetString(plain);
        CryptographicOperations.ZeroMemory(plain);
        return text;
    }

    private static byte[] BucketAad(string bucketKey) =>
        Encoding.UTF8.GetBytes("SecureChat.LocalStore.v2|" + bucketKey);

    private static byte[] EncryptSnapshot(byte[] plain, byte[] key, byte[] aad)
    {
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var ciphertext = new byte[plain.Length];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plain, ciphertext, tag, aad);
            var buffer = new byte[Magic.Length + 1 + nonce.Length + tag.Length + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(buffer, offset);
            offset += Magic.Length;
            buffer[offset++] = Version;
            nonce.CopyTo(buffer, offset);
            offset += nonce.Length;
            tag.CopyTo(buffer, offset);
            offset += tag.Length;
            ciphertext.CopyTo(buffer, offset);
            return buffer;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private async Task SaveMediaFileAsync(string messageId, byte[] plaintext)
    {
        if (!Guid.TryParse(messageId, out _))
        {
            throw new ArgumentException("Некорректный идентификатор сообщения.", nameof(messageId));
        }

        var baseNonce = RandomNumberGenerator.GetBytes(12);
        var header = new byte[MediaChunkedHeaderLength];
        MediaMagic.CopyTo(header, 0);
        header[MediaMagic.Length] = MediaVersion;
        baseNonce.CopyTo(header, MediaMagic.Length + 1);
        BinaryPrimitives.WriteInt64LittleEndian(
            header.AsSpan(MediaMagic.Length + 1 + 12, 8), plaintext.LongLength);
        BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(MediaMagic.Length + 1 + 12 + 8, 4), MediaChunkSize);

        Directory.CreateDirectory(MediaDirectory);
        var path = MediaPath(messageId);
        var tempPath = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous))
            {
                await stream.WriteAsync(header);
                if (plaintext.Length > 0)
                {
                    var ciphertext = new byte[Math.Min(MediaChunkSize, plaintext.Length)];
                    var tag = new byte[16];
                    var index = 0;
                    for (var offset = 0; offset < plaintext.Length; offset += MediaChunkSize, index++)
                    {
                        var length = Math.Min(MediaChunkSize, plaintext.Length - offset);
                        var nonce = MediaChunkNonce(baseNonce, index);
                        using var aes = new AesGcm(_deviceKey, 16);
                        aes.Encrypt(
                            nonce,
                            plaintext.AsSpan(offset, length),
                            ciphertext.AsSpan(0, length),
                            tag,
                            MediaChunkAad(messageId, index));
                        await stream.WriteAsync(ciphertext.AsMemory(0, length));
                        await stream.WriteAsync(tag.AsMemory());
                    }
                }
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private byte[] DecryptMedia(string messageId, byte[] protectedBytes)
    {
        if (protectedBytes.Length < MediaMagic.Length + 2 ||
            !protectedBytes.AsSpan(0, MediaMagic.Length).SequenceEqual(MediaMagic))
        {
            throw new CryptographicException("Повреждённый файл вложения.");
        }

        var version = protectedBytes[MediaMagic.Length];
        if (version == LegacyMediaVersion)
        {
            if (protectedBytes.Length < MediaMagic.Length + 1 + 12 + 16)
            {
                throw new CryptographicException("Повреждённый файл вложения.");
            }

            var offset = MediaMagic.Length + 1;
            var nonce = protectedBytes.AsSpan(offset, 12);
            offset += 12;
            var tag = protectedBytes.AsSpan(offset, 16);
            offset += 16;
            var ciphertext = protectedBytes.AsSpan(offset);

            var legacyPlaintext = new byte[ciphertext.Length];
            using var legacyAes = new AesGcm(_deviceKey, 16);
            legacyAes.Decrypt(nonce, ciphertext, tag, legacyPlaintext, MediaAad(messageId));
            return legacyPlaintext;
        }

        if (version != MediaVersion || protectedBytes.Length < MediaChunkedHeaderLength)
        {
            throw new CryptographicException("Неподдерживаемая версия файла вложения.");
        }

        var baseNonce = protectedBytes.AsSpan(MediaMagic.Length + 1, 12).ToArray();
        var originalLength = BinaryPrimitives.ReadInt64LittleEndian(
            protectedBytes.AsSpan(MediaMagic.Length + 1 + 12, 8));
        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(
            protectedBytes.AsSpan(MediaMagic.Length + 1 + 12 + 8, 4));
        if (originalLength < 0 || originalLength > int.MaxValue ||
            chunkSize <= 0 || chunkSize > 64 * 1024 * 1024)
        {
            throw new CryptographicException("Повреждённый файл вложения.");
        }

        var plaintext = new byte[(int)originalLength];
        var readOffset = MediaChunkedHeaderLength;
        var written = 0L;
        var chunkIndex = 0;
        while (written < originalLength)
        {
            var length = (int)Math.Min(chunkSize, originalLength - written);
            if (readOffset + length + 16 > protectedBytes.Length)
            {
                throw new CryptographicException("Повреждённый файл вложения.");
            }

            var tag = protectedBytes.AsSpan(readOffset + length, 16);
            using var aes = new AesGcm(_deviceKey, 16);
            aes.Decrypt(
                MediaChunkNonce(baseNonce, chunkIndex),
                protectedBytes.AsSpan(readOffset, length),
                tag,
                plaintext.AsSpan((int)written, length),
                MediaChunkAad(messageId, chunkIndex));
            readOffset += length + 16;
            written += length;
            chunkIndex++;
        }

        if (readOffset != protectedBytes.Length)
        {
            throw new CryptographicException("Повреждённый файл вложения.");
        }

        return plaintext;
    }

    private static byte[] MediaChunkNonce(byte[] baseNonce, int chunkIndex)
    {
        var nonce = new byte[12];
        baseNonce.AsSpan(0, 4).CopyTo(nonce);
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4, 8), chunkIndex);
        return nonce;
    }

    private static byte[] MediaChunkAad(string messageId, int chunkIndex) =>
        Encoding.UTF8.GetBytes($"SecureChat.LocalMedia.v2|{messageId}|{chunkIndex}");

    private static byte[] MediaAad(string messageId) =>
        Encoding.UTF8.GetBytes($"SecureChat.LocalMedia.v1|{messageId}");

    private LocalState Decrypt(byte[] protectedBytes)
    {
        if (protectedBytes.Length < Magic.Length + 1 + 12 + 16 ||
            !protectedBytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("Повреждённый файл локальной истории.");
        }

        var offset = Magic.Length;
        var version = protectedBytes[offset++];
        if (version > Version)
        {
            throw new CryptographicException("Неподдерживаемая версия локальной истории.");
        }

        // Версия 1 не содержит SpaceWallpapers — словарь останется пустым (инициализирован в конструкторе LocalState).

        var nonce = protectedBytes.AsSpan(offset, 12);
        offset += 12;
        var tag = protectedBytes.AsSpan(offset, 16);
        offset += 16;
        var ciphertext = protectedBytes.AsSpan(offset);

        var plain = new byte[ciphertext.Length];
        using (var aes = new AesGcm(_deviceKey, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plain, Aad);
        }

        var json = Encoding.UTF8.GetString(plain);
        CryptographicOperations.ZeroMemory(plain);

        return ChatJson.Deserialize<LocalState>(json);
    }

    private static StoredConversation Clone(StoredConversation source)
    {
        var clone = CloneHeader(source);
        clone.Messages = source.Messages.Select(CloneMessage).ToList();
        return clone;
    }

    /// <summary>
    /// Копия без переписки: списку чатов нужны только шапка, последнее
    /// сообщение и счётчики. Глубокое клонирование всей истории здесь
    /// стоило десятки миллисекунд на каждое входящее сообщение.
    /// </summary>
    private static StoredConversation CloneHeader(StoredConversation source) => new()
    {
        UserId = source.UserId,
        Username = source.Username,
        Nickname = source.Nickname,
        Tag = source.Tag,
        EncryptionPublicKey = source.EncryptionPublicKey,
        SigningPublicKey = source.SigningPublicKey,
        Fingerprint = source.Fingerprint,
        OnlineStatus = source.OnlineStatus,
        OnlineStatusColor = source.OnlineStatusColor,
        LastSeenUnixMs = source.LastSeenUnixMs,
        Bio = source.Bio,
        AvatarBase64 = source.AvatarBase64,
        DraftText = source.DraftText,
        LastMessage = source.LastMessage,
        LastMessageAtUnixMs = source.LastMessageAtUnixMs,
        UnreadCount = source.UnreadCount,
        KeysChanged = source.KeysChanged,
        KeyVerified = source.KeyVerified,
        IsArchived = source.IsArchived,
        IsHidden = source.IsHidden,
        IsProtected = source.IsProtected,
        IsMuted = source.IsMuted,
        TtlMinutes = source.TtlMinutes,
        LocalAlias = source.LocalAlias ?? string.Empty,
        LocalAliasUpdatedAtUnixMs = source.LocalAliasUpdatedAtUnixMs,
        LocalNote = source.LocalNote ?? string.Empty,
        LocalNoteUpdatedAtUnixMs = source.LocalNoteUpdatedAtUnixMs,
        IsFavorite = source.IsFavorite,
        FavoriteUpdatedAtUnixMs = source.FavoriteUpdatedAtUnixMs,
        IsPinned = source.IsPinned,
        PinnedUpdatedAtUnixMs = source.PinnedUpdatedAtUnixMs
    };

    private static StoredMessage CloneMessage(StoredMessage source) => new()
    {
        Id = source.Id,
        Text = source.Text,
        Caption = source.Caption,
        SentAtUnixMs = source.SentAtUnixMs,
        ExpireAtUnixMs = source.ExpireAtUnixMs,
        IsMine = source.IsMine,
        Status = source.Status,
        Kind = source.Kind,
        MediaId = source.MediaId,
        FileName = source.FileName,
        ContentType = source.ContentType,
        MediaSize = source.MediaSize,
        MediaKey = source.MediaKey,
        MediaNonce = source.MediaNonce,
        MediaTag = source.MediaTag,
        MediaWidth = source.MediaWidth,
        MediaHeight = source.MediaHeight,
        MediaDurationMs = source.MediaDurationMs,
        ThumbnailBase64 = source.ThumbnailBase64,
        ThumbnailContentType = source.ThumbnailContentType,
        MediaDownloaded = source.MediaDownloaded,
        IsFavorite = source.IsFavorite,
        IsForwarded = source.IsForwarded,
        ForwardedFrom = source.ForwardedFrom,
        ReplyToMessageId = source.ReplyToMessageId,
        ReplyToText = source.ReplyToText,
        ReplyToFileName = source.ReplyToFileName,
        ReplyToSender = source.ReplyToSender,
        IsEdited = source.IsEdited,
        EditedText = source.EditedText,
        EditHistoryJson = source.EditHistoryJson,
        DeliveryStatus = source.DeliveryStatus,
        SenderUsername = source.SenderUsername,
        SenderAvatarBase64 = source.SenderAvatarBase64,
        IsPinned = source.IsPinned,
        IsBookmarked = source.IsBookmarked,
        IsOnce = source.IsOnce,
        ReactionsJson = source.ReactionsJson,
        IsDraft = source.IsDraft,
        DraftText = source.DraftText,
        AlbumId = source.AlbumId,
        AlbumIndex = source.AlbumIndex,
        AlbumCount = source.AlbumCount
    };

    public async Task AddStoryAsync(string text, string imageBase64, string ownerUsername = "", long createdAtUnixMs = 0, int lifetimeHours = 24)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.Stories.RemoveAll(s => s.ExpiresAtUnixMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _state.Stories.Insert(0, new StoredStory
            {
                Id = Guid.NewGuid().ToString("N"),
                OwnerUsername = string.IsNullOrEmpty(ownerUsername) ? _owner ?? string.Empty : ownerUsername,
                Text = text.Trim(),
                ImageBase64 = imageBase64,
                CreatedAtUnixMs = createdAtUnixMs > 0 ? createdAtUnixMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                LifetimeHours = Math.Clamp(lifetimeHours, 1, 24)
            });
            await SaveAsync();
        }
        finally { _lock.Release(); }
    }

    /// <summary>Находит все сообщения с указанным префиксом текста (ответы/реакции stories).</summary>
    public async Task<IReadOnlyList<StoredMessage>> FindMessagesWithPrefixAsync(string prefix)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.Conversations
                .SelectMany(conversation => conversation.Messages)
                .Where(message => message.Text?.StartsWith(prefix, StringComparison.Ordinal) == true)
                .Select(CloneMessage)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<StoredStory>> GetActiveStoriesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return _state!.Stories.Where(s => s.ExpiresAtUnixMs > now).ToList();
        }
        finally { _lock.Release(); }
    }

    public async Task RemoveStoryAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.Stories.RemoveAll(s => s.Id == id);
            await SaveAsync();
        }
        finally { _lock.Release(); }
    }

    /// <summary>Подпись сообщения в списке чатов: для опросов — читаемый текст, не JSON.</summary>
    private static string PreviewFor(StoredMessage message)
    {
        // Одноразовое сообщение не должно раскрывать текст/подпись в списке чатов.
        if (message.IsOnce)
        {
            return Loc.T("view_once_preview", "👁 Одноразовое сообщение");
        }

        if (message.Kind == SecureChat.Core.Contracts.MessageKinds.Call)
        {
            try
            {
                var call = System.Text.Json.JsonSerializer.Deserialize<CallLogData>(
                    message.Text,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                return CallLogText.Describe(call).Preview;
            }
            catch (System.Text.Json.JsonException)
            {
                return Loc.T("call_log_title", "📞 Звонок");
            }
        }

        if (message.Kind != SecureChat.Core.Contracts.MessageKinds.Poll &&
            message.Kind != SecureChat.Core.Contracts.MessageKinds.PollVote)
        {
            return message.Kind != SecureChat.Core.Contracts.MessageKinds.Text &&
                   !string.IsNullOrWhiteSpace(message.Caption)
                ? message.Caption!
                : message.Text;
        }

        try
        {
            if (message.Kind == SecureChat.Core.Contracts.MessageKinds.Poll)
            {
                var poll = SecureChat.Core.Contracts.PollLogic.ParsePoll(message.Text);
                if (poll is null)
                {
                    return Loc.T("poll_preview", "📊 Опрос");
                }
                return (poll.IsQuiz ? "🧠 " : "📊 ") + poll.Question;
            }
            return Loc.T("poll_vote_preview", "🗳 Голос в опросе");
        }
        catch (System.Text.Json.JsonException)
        {
            return Loc.T("poll_preview", "📊 Опрос");
        }
    }

    /// <summary>
    /// Маскирует превью последнего сообщения в списке чатов, если это
    /// одноразовое сообщение (в том числе сохранённое старой версией).
    /// </summary>
    private static void NormalizeOneTimePreviews(LocalState state)
    {
        foreach (var conversation in state.Conversations)
        {
            if (conversation.Messages is not { Count: > 0 })
            {
                continue;
            }

            var last = conversation.Messages
                .Where(m => !m.IsDraft)
                .OrderByDescending(m => m.SentAtUnixMs)
                .FirstOrDefault();
            if (last is { IsOnce: true })
            {
                conversation.LastMessage = PreviewFor(last);
            }
        }
    }
    /// <summary>Сохраняет расшифрованные сообщения пространства в локальный кэш.</summary>
    public async Task CacheSpaceMessagesAsync(
        string spaceId,
        IReadOnlyList<(SpaceMessageDto Message, string PayloadJson)> items)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            // Индекс по id строится один раз: RemoveAll в цикле давал O(N²)
            // на каждую пачку входящих сообщений пространства.
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < _state!.SpaceMessages.Count; i++)
            {
                positions[_state.SpaceMessages[i].Id] = i;
            }

            foreach (var item in items)
            {
                var stored = new StoredSpaceMessage
                {
                    Id = item.Message.Id,
                    SpaceId = spaceId,
                    TopicId = item.Message.TopicId,
                    SenderId = item.Message.SenderId,
                    SenderUsername = item.Message.SenderUsername,
                    SentAtUnixMs = item.Message.SentAtUnixMs,
                    EditedAtUnixMs = item.Message.EditedAtUnixMs,
                    IsPinned = item.Message.IsPinned,
                    ViewCount = item.Message.ViewCount,
                    PayloadJson = item.PayloadJson
                };

                if (positions.TryGetValue(stored.Id, out var position))
                {
                    _state.SpaceMessages[position] = stored;
                }
                else
                {
                    positions[stored.Id] = _state.SpaceMessages.Count;
                    _state.SpaceMessages.Add(stored);
                }
            }

            // Ограничиваем кэш 1000 сообщений на пространство.
            var forSpace = _state.SpaceMessages.Where(m => m.SpaceId == spaceId).ToList();
            foreach (var old in forSpace.OrderByDescending(m => m.SentAtUnixMs).Skip(1000))
                _state.SpaceMessages.Remove(old);

            await SaveAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Создаёт или обновляет локальную запись о звонке в пространстве.</summary>
    public async Task<StoredSpaceCallLog> UpsertSpaceCallLogAsync(
        string spaceId,
        string? topicId,
        string id,
        long sentAtUnixMs,
        string text)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            _state!.SpaceCallLogs ??= new List<StoredSpaceCallLog>();
            var existing = _state.SpaceCallLogs.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.Ordinal) &&
                string.Equals(item.SpaceId, spaceId, StringComparison.Ordinal));
            if (existing is null)
            {
                existing = new StoredSpaceCallLog
                {
                    Id = id,
                    SpaceId = spaceId,
                    TopicId = topicId,
                    SentAtUnixMs = sentAtUnixMs,
                    Text = text
                };
                _state.SpaceCallLogs.Add(existing);
            }
            else
            {
                existing.TopicId = topicId;
                existing.SentAtUnixMs = sentAtUnixMs;
                existing.Text = text;
            }

            await SaveAsync();
            return new StoredSpaceCallLog
            {
                Id = existing.Id,
                SpaceId = existing.SpaceId,
                TopicId = existing.TopicId,
                SentAtUnixMs = existing.SentAtUnixMs,
                Text = existing.Text
            };
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Локальные записи о звонках пространства/темы (по времени).</summary>
    public async Task<IReadOnlyList<StoredSpaceCallLog>> GetSpaceCallLogsAsync(
        string spaceId,
        string? topicId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return (_state!.SpaceCallLogs ?? new List<StoredSpaceCallLog>())
                .Where(item => string.Equals(item.SpaceId, spaceId, StringComparison.Ordinal) &&
                               string.Equals(item.TopicId, topicId, StringComparison.Ordinal))
                .OrderBy(item => item.SentAtUnixMs)
                .Select(item => new StoredSpaceCallLog
                {
                    Id = item.Id,
                    SpaceId = item.SpaceId,
                    TopicId = item.TopicId,
                    SentAtUnixMs = item.SentAtUnixMs,
                    Text = item.Text
                })
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Возвращает кэшированные сообщения пространства (без сети и ключей).</summary>
    public async Task<IReadOnlyList<(SpaceMessageDto Message, string PayloadJson)>> GetCachedSpaceMessagesAsync(
        string spaceId,
        string? topicId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            return _state!.SpaceMessages
                .Where(m => m.SpaceId == spaceId && m.TopicId == topicId)
                .OrderBy(m => m.SentAtUnixMs)
                .Select(m => (
                    Message: new SpaceMessageDto
                    {
                        Id = m.Id,
                        SpaceId = m.SpaceId,
                        TopicId = m.TopicId,
                        SenderId = m.SenderId,
                        SenderUsername = m.SenderUsername,
                        Nonce = string.Empty,
                        Tag = string.Empty,
                        Ciphertext = string.Empty,
                        Signature = string.Empty,
                        SentAtUnixMs = m.SentAtUnixMs,
                        EditedAtUnixMs = m.EditedAtUnixMs,
                        IsPinned = m.IsPinned,
                        ViewCount = m.ViewCount
                    },
                    PayloadJson: m.PayloadJson))
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Последнее расшифрованное сообщение каждой темы форума.</summary>
    public async Task<IReadOnlyDictionary<string, (string Text, long SentAtUnixMs)>>
        GetSpaceTopicLastMessagesAsync(string spaceId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var result = new Dictionary<string, (string, long)>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in _state!.SpaceMessages
                         .Where(m => m.SpaceId == spaceId && m.TopicId is not null)
                         .GroupBy(m => m.TopicId!))
            {
                var last = group.OrderByDescending(m => m.SentAtUnixMs).First();
                string text;
                try { text = SpacePayloadCodec.Decode(last.PayloadJson).Text ?? string.Empty; }
                catch { text = string.Empty; }
                result[group.Key] = (text, last.SentAtUnixMs);
            }
            return result;
        }
        finally { _lock.Release(); }
    }

    private static string TopicReadKey(string spaceId, string? topicId) =>
        spaceId + "|" + (topicId ?? string.Empty);

    /// <summary>Отмечает тему форума прочитанной до указанного времени.</summary>
    public async Task MarkSpaceTopicReadAsync(string spaceId, string? topicId, long lastSentAtUnixMs)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var key = TopicReadKey(spaceId, topicId);
            if (!_state!.SpaceTopicLastRead.TryGetValue(key, out var current) ||
                lastSentAtUnixMs > current)
            {
                _state.SpaceTopicLastRead[key] = lastSentAtUnixMs;
                await SaveAsync();
            }
        }
        finally { _lock.Release(); }
    }

    /// <summary>Число непрочитанных сообщений всех пространств одним проходом по кэшу.</summary>
    public async Task<Dictionary<string, int>> GetSpaceUnreadCountsAsync(string myUserId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var message in _state!.SpaceMessages)
            {
                if (message.TopicId is not null ||
                    string.Equals(message.SenderId, myUserId, StringComparison.Ordinal))
                {
                    continue;
                }

                var key = TopicReadKey(message.SpaceId, null);
                var lastRead = _state.SpaceTopicLastRead.TryGetValue(key, out var value) ? value : 0;
                if (message.SentAtUnixMs <= lastRead)
                {
                    continue;
                }

                result.TryGetValue(message.SpaceId, out var current);
                result[message.SpaceId] = current + 1;
            }
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Число непрочитанных сообщений темы форума из локального кэша.</summary>
    public async Task<int> GetSpaceTopicUnreadCountAsync(
        string spaceId,
        string? topicId,
        string myUserId)
    {
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            var key = TopicReadKey(spaceId, topicId);
            var lastRead = _state!.SpaceTopicLastRead.TryGetValue(key, out var value) ? value : 0;
            return _state.SpaceMessages.Count(m =>
                m.SpaceId == spaceId &&
                m.TopicId == topicId &&
                m.SentAtUnixMs > lastRead &&
                !string.Equals(m.SenderId, myUserId, StringComparison.Ordinal));
        }
        finally { _lock.Release(); }
    }

    /// <summary>Ищет по расшифрованным сообщениям всех пространств (только локальный кэш).</summary>
    public async Task<IReadOnlyList<StoredSpaceMessageSearchResult>> SearchSpaceMessagesAsync(
        string query,
        int limit = 40)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<StoredSpaceMessageSearchResult>();
        await _lock.WaitAsync();
        try
        {
            EnsureInitialized();
            if (_spaceTextDirty)
            {
                _spaceTextDirty = false;
                _spaceTextCache.Clear();
                foreach (var message in _state!.SpaceMessages)
                {
                    string text;
                    try { text = SpacePayloadCodec.Decode(message.PayloadJson).Text ?? string.Empty; }
                    catch { text = string.Empty; }
                    _spaceTextCache[message.Id] = text;
                }
            }

            return _state!.SpaceMessages
                .Where(m => _spaceTextCache.TryGetValue(m.Id, out var text) &&
                            text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.SentAtUnixMs)
                .Take(limit)
                .Select(m =>
                {
                    var text = _spaceTextCache[m.Id];
                    return new StoredSpaceMessageSearchResult
                    {
                        SpaceId = m.SpaceId,
                        MessageId = m.Id,
                        SenderUsername = m.SenderUsername,
                        Text = text.Length > 160 ? text[..160] + "…" : text,
                        SentAtUnixMs = m.SentAtUnixMs
                    };
                })
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }
}
