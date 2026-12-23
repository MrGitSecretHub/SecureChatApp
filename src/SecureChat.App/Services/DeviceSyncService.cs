using System.Security.Cryptography;
using System.Text;
using Microsoft.Maui.Storage;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

/// <summary>
/// Фоновая синхронизация между устройствами одного аккаунта:
/// журнал событий (входящие/исходящие self-copy), локальные метаданные
/// контактов и автоматический архив истории. Всё шифруется ключом,
/// выведенным из ключа идентичности (DeviceSyncCrypto), сервер видит
/// только шифротекст.
/// </summary>
public sealed class DeviceSyncService : IDisposable
{
    private const int EventsPageSize = 200;
    private const int ArchiveJsonLimitBytes = 24 * 1024 * 1024;
    private const int ArchiveUploadLimitBytes = 32 * 1024 * 1024;
    private const string ImportedAtPrefix = "sync.archive.importedAt.";

    private static readonly TimeSpan ContactDebounce = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ArchiveDebounce = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    private readonly ApiClient _api;
    private readonly AppSession _session;
    private readonly SessionStore _sessionStore;
    private readonly LocalStore _localStore;
    private readonly ChatManager _chatManager;
    private readonly ChatService _chatService;

    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly object _timerGate = new();
    private readonly object _stateLock = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private System.Threading.Timer? _contactTimer;
    private System.Threading.Timer? _archiveTimer;
    private bool _started;
    private bool _chatSubscribed;
    private bool _disposed;
    private int _archiveScheduleSuppressed;

    private string _accountKey = string.Empty;
    private string? _lastMetaHash;
    private string? _lastUploadedArchiveHash;

    public DeviceSyncService(
        ApiClient api,
        AppSession session,
        SessionStore sessionStore,
        LocalStore localStore,
        ChatManager chatManager,
        ChatService chatService)
    {
        _api = api;
        _session = session;
        _sessionStore = sessionStore;
        _localStore = localStore;
        _chatManager = chatManager;
        _chatService = chatService;

        _chatService.SyncAvailable += OnSyncAvailable;
        _chatService.ConnectionStateChanged += OnConnectionStateChanged;
    }

    private bool CanSync =>
        _started &&
        _session.IsAuthenticated &&
        _session.User is not null &&
        _session.Identity is not null &&
        !string.IsNullOrWhiteSpace(_session.Token) &&
        !string.IsNullOrWhiteSpace(_session.Username);

    /// <summary>Запускает фоновую синхронизацию (идемпотентно).</summary>
    public void Start()
    {
        if (_disposed) return;
        lock (_timerGate)
        {
            if (_started) return;
            _started = true;
            if (!_chatSubscribed)
            {
                _chatManager.MessageAdded += OnMessageAdded;
                _chatManager.MessageDeleted += OnMessageDeleted;
                _chatManager.ConversationsChanged += OnConversationsChanged;
                _chatSubscribed = true;
            }

            EnsureAccountContext();
            _loopCts?.Dispose();
            _loopCts = new CancellationTokenSource();
            _loopTask = Task.Run(() => PollLoopAsync(_loopCts.Token));
        }

        _ = SafeSyncNowAsync();
    }

    /// <summary>Останавливает фоновую синхронизацию (выход из аккаунта/выключение).</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_timerGate)
        {
            _started = false;
            _contactTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _archiveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            cts = _loopCts;
            _loopCts = null;
            _loopTask = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // ignore
        }
        cts?.Dispose();

        lock (_stateLock)
        {
            _accountKey = string.Empty;
            _lastMetaHash = null;
            _lastUploadedArchiveHash = null;
        }
    }

    private void OnSyncAvailable()
    {
        if (!_started) return;
        _ = SafeSyncNowAsync();
    }

    private void OnConnectionStateChanged(bool connected)
    {
        if (!connected || !_started) return;
        _ = SafeSyncNowAsync();
    }

    private async Task SafeSyncNowAsync()
    {
        try
        {
            await SyncNowAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"sync:now {ex.GetType().Name}");
        }
    }

    private void OnMessageAdded(StoredMessage message, string username)
    {
        if (!_started) return;
        ScheduleArchiveUpload();
    }

    private void OnMessageDeleted(string messageId)
    {
        if (!_started) return;
        ScheduleArchiveUpload();
    }

    private void OnConversationsChanged()
    {
        if (!_started) return;
        ScheduleContactMetaUpload();
        if (Volatile.Read(ref _archiveScheduleSuppressed) == 0)
        {
            ScheduleArchiveUpload();
        }
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!CanSync) continue;
            try
            {
                await SyncNowAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Остановка сервиса.
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:poll {ex.GetType().Name}");
            }
        }
    }

    /// <summary>
    /// Один цикл синхронизации: события журнала → метаданные контактов →
    /// архив истории. Защищён от параллельного запуска (single-flight).
    /// </summary>
    public async Task SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSync) return;
        if (!await _syncGate.WaitAsync(0, cancellationToken)) return;

        try
        {
            if (!CanSync || !EnsureAccountContext()) return;

            var serverUrl = _session.ServerUrl;
            var token = _session.Token;
            if (string.IsNullOrWhiteSpace(token)) return;

            try
            {
                await SyncEventsAsync(serverUrl, token, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:events {ex.GetType().Name}");
            }

            if (!CanSync) return;
            try
            {
                await SyncContactMetaAsync(serverUrl, token, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:meta {ex.GetType().Name}");
            }

            if (!CanSync) return;
            try
            {
                await SyncArchiveAsync(serverUrl, token, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Остановка сервиса.
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:archive {ex.GetType().Name}");
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private bool EnsureAccountContext()
    {
        var username = _session.Username;
        if (!_session.IsAuthenticated ||
            string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(_session.Token))
        {
            return false;
        }

        var key = username.Trim().ToLowerInvariant();
        lock (_stateLock)
        {
            if (!string.Equals(_accountKey, key, StringComparison.Ordinal))
            {
                _accountKey = key;
                _lastMetaHash = null;
                _lastUploadedArchiveHash = null;
            }
        }
        return true;
    }

    // ================================================================
    // ЖУРНАЛ СОБЫТИЙ (ВХОДЯЩИЕ / ИСХОДЯЩИЕ SELF-COPY)
    // ================================================================

    private async Task SyncEventsAsync(string serverUrl, string token, CancellationToken cancellationToken)
    {
        // Ограничение на число страниц за цикл — защита от зацикливания
        // при некорректном ответе сервера.
        for (var page = 0; page < 1000; page++)
        {
            if (!CanSync) return;
            var saved = await _sessionStore.LoadSessionAsync();
            var cursor = saved?.SyncCursor ?? 0;

            var response = await _api.GetSyncEventsAsync(
                serverUrl, token, cursor, EventsPageSize, cancellationToken);
            var events = response?.Events;
            if (events is null || events.Count == 0)
            {
                return;
            }

            long maxSeq = cursor;
            foreach (var evt in events.OrderBy(item => item.Seq))
            {
                if (evt is null) continue;
                try
                {
                    await _chatManager.ProcessSyncEventAsync(evt);
                }
                catch (Exception ex)
                {
                    CrashLog.Step($"sync:event {ex.GetType().Name}");
                }

                // Курсор двигаем даже для дубликатов/ошибок обработки:
                // события идемпотентны, а зависание на одном Seq хуже повтора.
                if (evt.Seq > maxSeq)
                {
                    maxSeq = evt.Seq;
                }
            }

            if (maxSeq > cursor)
            {
                await _sessionStore.UpdateSyncCursorAsync(maxSeq);
            }

            if (response is null || !response.HasMore || maxSeq <= cursor)
            {
                return;
            }
        }
    }

    // ================================================================
    // МЕТАДАННЫЕ КОНТАКТОВ (ИМЯ / ЗАМЕТКА / ИЗБРАННОЕ)
    // ================================================================

    private void ScheduleContactMetaUpload()
    {
        if (!_started) return;
        lock (_timerGate)
        {
            if (!_started) return;
            _contactTimer ??= new System.Threading.Timer(
                _ => _ = RunContactMetaUploadAsync(),
                null,
                Timeout.Infinite,
                Timeout.Infinite);
            _contactTimer.Change(ContactDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RunContactMetaUploadAsync()
    {
        try
        {
            await UploadContactMetaIfChangedAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"sync:meta-upload {ex.GetType().Name}");
        }
    }

    private async Task UploadContactMetaIfChangedAsync()
    {
        if (!CanSync) return;
        if (!await _syncGate.WaitAsync(0)) return;

        try
        {
            if (!CanSync) return;
            var identity = _session.Identity;
            var username = _session.Username;
            var token = _session.Token;
            var serverUrl = _session.ServerUrl;
            if (identity is null || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            var payload = await _localStore.ExportContactMetaAsync();
            if (payload.Contacts.Count == 0)
            {
                return;
            }

            var hash = ComputeMetaHash(payload);
            lock (_stateLock)
            {
                if (string.Equals(_lastMetaHash, hash, StringComparison.Ordinal))
                {
                    return;
                }
            }

            var json = ChatJson.Serialize(payload);
            var encrypted = DeviceSyncCrypto.EncryptText(identity, username, json);
            await _api.PutContactMetaAsync(serverUrl, token, encrypted, identity.Fingerprint);

            lock (_stateLock)
            {
                _lastMetaHash = hash;
            }

            CrashLog.Step($"sync:meta-uploaded contacts={payload.Contacts.Count}");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private async Task SyncContactMetaAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken)
    {
        var identity = _session.Identity;
        var username = _session.Username;
        if (identity is null || string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        ContactMetaRecord? record;
        try
        {
            record = await _api.GetContactMetaAsync(serverUrl, token, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CrashLog.Step($"sync:meta-get {ex.GetType().Name}");
            return;
        }

        ContactMetaSyncPayload? remotePayload = null;
        if (record is not null && !string.IsNullOrWhiteSpace(record.Payload))
        {
            try
            {
                var remoteJson = DeviceSyncCrypto.DecryptText(identity, username, record.Payload);
                remotePayload = ChatJson.Deserialize<ContactMetaSyncPayload>(remoteJson);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CrashLog.Step($"sync:meta-decrypt {ex.GetType().Name}");
                return;
            }
        }

        if (remotePayload is not null)
        {
            var changed = await _localStore.ApplyContactMetaAsync(remotePayload);
            if (changed > 0)
            {
                Interlocked.Increment(ref _archiveScheduleSuppressed);
                try
                {
                    _chatManager.NotifyConversationsChanged();
                }
                finally
                {
                    Interlocked.Decrement(ref _archiveScheduleSuppressed);
                }
            }
        }

        var local = await _localStore.ExportContactMetaAsync();
        if (local.Contacts.Count == 0)
        {
            // Локально метаданных нет — не затираем то, что уже лежит на сервере.
            return;
        }

        var localHash = ComputeMetaHash(local);
        if (LocalMetaMatchesRemote(local, remotePayload))
        {
            lock (_stateLock)
            {
                _lastMetaHash = localHash;
            }
            return;
        }

        // Локальные метаданные новее/отличаются от серверных — отложенная выгрузка.
        ScheduleContactMetaUpload();
    }

    private static bool LocalMetaMatchesRemote(
        ContactMetaSyncPayload local,
        ContactMetaSyncPayload? remote)
    {
        if (remote is null)
        {
            return local.Contacts.Count == 0;
        }

        foreach (var (username, entry) in local.Contacts)
        {
            ContactMetaEntryDto? remoteEntry = null;
            if (!remote.Contacts.TryGetValue(username, out remoteEntry))
            {
                foreach (var pair in remote.Contacts)
                {
                    if (string.Equals(pair.Key, username, StringComparison.OrdinalIgnoreCase))
                    {
                        remoteEntry = pair.Value;
                        break;
                    }
                }
            }

            if (remoteEntry is null)
            {
                return false;
            }

            if (!string.Equals(entry.Alias ?? string.Empty, remoteEntry.Alias ?? string.Empty, StringComparison.Ordinal) ||
                !string.Equals(entry.Note ?? string.Empty, remoteEntry.Note ?? string.Empty, StringComparison.Ordinal) ||
                entry.IsFavorite != remoteEntry.IsFavorite ||
                entry.UpdatedAtUnixMs != remoteEntry.UpdatedAtUnixMs)
            {
                return false;
            }
        }

        // Все известные локально контакты совпадают; лишние записи на сервере
        // (контакты, которых нет на этом устройстве) не повод перезаписывать payload.
        return true;
    }

    private static string ComputeMetaHash(ContactMetaSyncPayload payload)
    {
        var ordered = new ContactMetaSyncPayload
        {
            Version = payload.Version,
            UpdatedAtUnixMs = 0,
            Contacts = new Dictionary<string, ContactMetaEntryDto>(StringComparer.Ordinal)
        };

        foreach (var pair in payload.Contacts
                     .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            ordered.Contacts[pair.Key.Trim().ToLowerInvariant()] = pair.Value;
        }

        var json = ChatJson.Serialize(ordered);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    // ================================================================
    // АВТОМАТИЧЕСКИЙ АРХИВ ИСТОРИИ
    // ================================================================

    private string ImportedAtKey(string username) =>
        ImportedAtPrefix + username.Trim().ToLowerInvariant();

    private long GetImportedAt(string username)
    {
        try
        {
            return Preferences.Get(ImportedAtKey(username), 0L);
        }
        catch
        {
            return 0;
        }
    }

    private void SetImportedAt(string username, long updatedAtUnixMs)
    {
        if (updatedAtUnixMs <= 0) return;
        try
        {
            Preferences.Set(ImportedAtKey(username), updatedAtUnixMs);
        }
        catch
        {
            // ignore
        }
    }

    private static bool HasLocalHistory(HistoryArchive archive) =>
        archive.Conversations.Any(conversation => conversation.Messages.Count > 0) ||
        archive.SpaceMessages.Count > 0;

    private void ScheduleArchiveUpload(TimeSpan? delay = null)
    {
        if (!_started) return;
        var due = delay ?? ArchiveDebounce;
        lock (_timerGate)
        {
            if (!_started) return;
            _archiveTimer ??= new System.Threading.Timer(
                _ => _ = RunArchiveUploadAsync(),
                null,
                Timeout.Infinite,
                Timeout.Infinite);
            _archiveTimer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RunArchiveUploadAsync()
    {
        try
        {
            await UploadArchiveIfChangedAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"sync:archive-upload {ex.GetType().Name}");
        }
    }

    private async Task SyncArchiveAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken)
    {
        var identity = _session.Identity;
        var username = _session.Username;
        if (identity is null || string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var info = await _api.GetSyncArchiveInfoAsync(serverUrl, token, cancellationToken);
        if (info is null)
        {
            return;
        }

        var importedAt = GetImportedAt(username);
        if (info.Exists && info.UpdatedAtUnixMs > importedAt)
        {
            await DownloadAndImportArchiveAsync(
                serverUrl, token, identity, username, info, cancellationToken);
        }
        else if (!info.Exists)
        {
            // Первый запуск без серверного архива: если локально есть история,
            // выгружаем её после короткой задержки (debounce).
            var archive = await _localStore.ExportHistoryAsync(username, AppVersion.Display);
            if (HasLocalHistory(archive))
            {
                ScheduleArchiveUpload();
            }
        }
    }

    private async Task<bool> DownloadAndImportArchiveAsync(
        string serverUrl,
        string token,
        IdentityKeys identity,
        string username,
        DeviceSyncArchiveInfo info,
        CancellationToken cancellationToken)
    {
        var bytes = await _api.DownloadSyncArchiveAsync(serverUrl, token, cancellationToken);
        if (bytes is null || bytes.Length == 0)
        {
            SetImportedAt(username, info.UpdatedAtUnixMs);
            return false;
        }

        if (bytes.Length > ArchiveUploadLimitBytes)
        {
            CrashLog.Step("sync:archive-download-too-big");
            return false;
        }

        string json;
        try
        {
            json = await Task.Run(
                () => DeviceSyncCrypto.DecryptText(
                    identity,
                    username,
                    Encoding.UTF8.GetString(bytes)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CrashLog.Step($"sync:archive-decrypt {ex.GetType().Name}");
            return false;
        }

        HistoryArchive? archive;
        try
        {
            archive = ChatJson.Deserialize<HistoryArchive>(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CrashLog.Step($"sync:archive-parse {ex.GetType().Name}");
            return false;
        }

        if (archive is null ||
            (!string.IsNullOrWhiteSpace(archive.Username) &&
             !string.Equals(archive.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var result = await _localStore.ImportHistoryAsync(archive);
        SetImportedAt(username, info.UpdatedAtUnixMs);

        if (result.AddedConversations > 0 ||
            result.AddedMessages > 0 ||
            result.AddedSpaceMessages > 0 ||
            result.AddedFolders > 0 ||
            result.MetadataChanged)
        {
            Interlocked.Increment(ref _archiveScheduleSuppressed);
            try
            {
                _chatManager.NotifyConversationsChanged();
            }
            finally
            {
                Interlocked.Decrement(ref _archiveScheduleSuppressed);
            }
        }

        CrashLog.Step(
            $"sync:archive-imported conv+{result.AddedConversations} msg+{result.AddedMessages}");
        return true;
    }

    private async Task UploadArchiveIfChangedAsync()
    {
        if (!CanSync) return;
        if (!await _syncGate.WaitAsync(0))
        {
            // Идёт другой цикл синхронизации — попробуем после debounce.
            ScheduleArchiveUpload(TimeSpan.FromSeconds(2));
            return;
        }

        try
        {
            if (!CanSync) return;
            var identity = _session.Identity;
            var username = _session.Username;
            var token = _session.Token;
            var serverUrl = _session.ServerUrl;
            if (identity is null || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            var archive = await _localStore.ExportHistoryAsync(username, AppVersion.Display);
            if (!HasLocalHistory(archive))
            {
                return;
            }

            var signature = ComputeArchiveSignature(archive);
            lock (_stateLock)
            {
                if (string.Equals(_lastUploadedArchiveHash, signature, StringComparison.Ordinal))
                {
                    return;
                }
            }

            // Если на сервере архив новее — сначала сливаем его, чтобы не затереть
            // изменения, сделанные на другом устройстве.
            DeviceSyncArchiveInfo? info = null;
            try
            {
                info = await _api.GetSyncArchiveInfoAsync(serverUrl, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CrashLog.Step($"sync:archive-info {ex.GetType().Name}");
                ScheduleArchiveUpload(TimeSpan.FromSeconds(5));
                return;
            }

            if (info is null)
            {
                return;
            }

            var importedAt = GetImportedAt(username);
            if (info.Exists && info.UpdatedAtUnixMs > importedAt)
            {
                await DownloadAndImportArchiveAsync(
                    serverUrl, token, identity, username, info, CancellationToken.None);
                archive = await _localStore.ExportHistoryAsync(username, AppVersion.Display);
                signature = ComputeArchiveSignature(archive);
                lock (_stateLock)
                {
                    if (string.Equals(_lastUploadedArchiveHash, signature, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
            }

            var json = ChatJson.Serialize(archive);
            var jsonBytes = Encoding.UTF8.GetByteCount(json);
            if (jsonBytes > ArchiveJsonLimitBytes)
            {
                CrashLog.Step($"sync:archive-skip-large json={jsonBytes}");
                return;
            }

            var encrypted = await Task.Run(
                () => DeviceSyncCrypto.EncryptText(identity, username, json));
            var bytes = Encoding.UTF8.GetBytes(encrypted);
            if (bytes.Length > ArchiveUploadLimitBytes)
            {
                CrashLog.Step($"sync:archive-skip-large bytes={bytes.Length}");
                return;
            }

            var uploaded = await _api.UploadSyncArchiveAsync(
                serverUrl, token, bytes, identity.Fingerprint);

            lock (_stateLock)
            {
                _lastUploadedArchiveHash = signature;
            }

            if (uploaded is not null && uploaded.UpdatedAtUnixMs > 0)
            {
                // Свой же архив не скачиваем обратно по SyncAvailable.
                SetImportedAt(username, uploaded.UpdatedAtUnixMs);
            }

            CrashLog.Step($"sync:archive-uploaded bytes={bytes.Length}");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private static string ComputeArchiveSignature(HistoryArchive archive)
    {
        var canonical = new HistoryArchive
        {
            SchemaVersion = archive.SchemaVersion,
            Username = archive.Username,
            CreatedAtUnixMs = 0,
            AppVersion = string.Empty,
            Conversations = archive.Conversations,
            ChatFolders = archive.ChatFolders,
            SpaceMessages = archive.SpaceMessages,
            SpaceTopicLastRead = new Dictionary<string, long>(
                archive.SpaceTopicLastRead
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase),
            SpaceMutedIds = archive.SpaceMutedIds
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };

        var json = ChatJson.Serialize(canonical);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();

        try
        {
            _chatService.SyncAvailable -= OnSyncAvailable;
            _chatService.ConnectionStateChanged -= OnConnectionStateChanged;
        }
        catch
        {
            // ignore
        }

        if (_chatSubscribed)
        {
            _chatManager.MessageAdded -= OnMessageAdded;
            _chatManager.MessageDeleted -= OnMessageDeleted;
            _chatManager.ConversationsChanged -= OnConversationsChanged;
            _chatSubscribed = false;
        }

        lock (_timerGate)
        {
            _contactTimer?.Dispose();
            _contactTimer = null;
            _archiveTimer?.Dispose();
            _archiveTimer = null;
        }

        _syncGate.Dispose();
    }
}
