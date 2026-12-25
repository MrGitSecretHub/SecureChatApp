using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    private const int DeviceStatePageSize = 200;
    private const int MaxReactionHistory = 400;
    private const int MaxDeviceStateChars = 262_144;
    private const int ArchiveJsonLimitBytes = 24 * 1024 * 1024;
    private const int ArchiveUploadLimitBytes = 32 * 1024 * 1024;
    private const string ImportedAtPrefix = "sync.archive.importedAt.";
    private const string DeviceStateAfterPrefix = "sync.deviceState.after.";
    private const string DeviceStateKind = "state";
    private const string DeviceStateType = "device-state-v1";
    private const string PayloadPrefix = "SCSYNC1:";

    private static readonly TimeSpan ContactDebounce = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ArchiveDebounce = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DeviceStateDebounce = TimeSpan.FromMilliseconds(800);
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
    private System.Threading.Timer? _deviceStateTimer;
    private HttpClient? _fallbackHttp;
    private bool _started;
    private bool _chatSubscribed;
    private bool _disposed;
    private int _archiveScheduleSuppressed;

    private string _accountKey = string.Empty;
    private string? _lastMetaHash;
    private string? _lastUploadedArchiveHash;
    private DeviceStateEnvelope _ownState = new();
    private long _lastPublishedOwnStateUnixMs;
    private readonly Dictionary<string, DeviceStateSnapshot> _remoteStates =
        new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>
    /// Возникает при получении зашифрованного состояния других устройств
    /// аккаунта (после расшифровки ключом идентичности).
    /// </summary>
    public event Action<DeviceStateSnapshot>? DeviceStateReceived;

    /// <summary>Последнее известное состояние устройств аккаунта (объединено по времени).</summary>
    public DeviceStateSnapshot CurrentDeviceState
    {
        get
        {
            lock (_stateLock)
            {
                return MergeSnapshots(_remoteStates.Values);
            }
        }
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
            _deviceStateTimer?.Change(Timeout.Infinite, Timeout.Infinite);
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
            _ownState = new DeviceStateEnvelope();
            _lastPublishedOwnStateUnixMs = 0;
            _remoteStates.Clear();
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
                await SyncDeviceStateAsync(serverUrl, token, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:device-state {ex.GetType().Name}");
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
                _ownState = new DeviceStateEnvelope();
                _lastPublishedOwnStateUnixMs = 0;
                _remoteStates.Clear();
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

    // ================================================================
    // СОСТОЯНИЕ УСТРОЙСТВА: КУРСОРЫ ЧТЕНИЯ / ЧЕРНОВИКИ / РЕАКЦИИ
    // ================================================================

    /// <summary>Публикует курсор последнего прочитанного сообщения чата.</summary>
    public Task PublishReadCursorAsync(
        string chatUsername,
        string lastReadMessageId,
        long? lastReadAtUnixMs = null,
        CancellationToken cancellationToken = default)
    {
        var chat = NormalizeChat(chatUsername);
        var messageId = lastReadMessageId?.Trim() ?? string.Empty;
        if (chat.Length == 0 || messageId.Length == 0)
        {
            return Task.CompletedTask;
        }

        lock (_stateLock)
        {
            var now = NextOwnTimestamp();
            var existing = _ownState.ReadCursors.FirstOrDefault(
                c => string.Equals(c.Chat, chat, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (string.Equals(existing.LastReadMessageId, messageId, StringComparison.Ordinal))
                {
                    return Task.CompletedTask;
                }
                _ownState.ReadCursors.Remove(existing);
            }

            _ownState.ReadCursors.Add(new DeviceReadCursor
            {
                Chat = chat,
                LastReadMessageId = messageId,
                LastReadAtUnixMs = lastReadAtUnixMs ?? now,
                UpdatedAtUnixMs = now
            });
            _ownState.UpdatedAtUnixMs = now;
        }

        return UploadOwnDeviceStateAsync(cancellationToken);
    }

    /// <summary>Публикует текст черновика чата (пустая строка — очистка черновика).</summary>
    public Task PublishDraftAsync(
        string chatUsername,
        string draftText,
        CancellationToken cancellationToken = default)
    {
        var chat = NormalizeChat(chatUsername);
        if (chat.Length == 0)
        {
            return Task.CompletedTask;
        }

        var text = draftText ?? string.Empty;
        lock (_stateLock)
        {
            var now = NextOwnTimestamp();
            var existing = _ownState.Drafts.FirstOrDefault(
                d => string.Equals(d.Chat, chat, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (string.Equals(existing.Text, text, StringComparison.Ordinal))
                {
                    return Task.CompletedTask;
                }
                _ownState.Drafts.Remove(existing);
            }

            if (text.Length > 0)
            {
                _ownState.Drafts.Add(new DeviceDraftState
                {
                    Chat = chat,
                    Text = text,
                    UpdatedAtUnixMs = now
                });
            }

            _ownState.UpdatedAtUnixMs = now;
        }

        return UploadOwnDeviceStateAsync(cancellationToken);
    }

    /// <summary>Публикует изменение реакции на сообщение для других устройств аккаунта.</summary>
    public Task PublishReactionAsync(
        string chatUsername,
        string messageId,
        string emoji,
        bool added,
        CancellationToken cancellationToken = default)
    {
        var chat = NormalizeChat(chatUsername);
        var id = messageId?.Trim() ?? string.Empty;
        var reaction = emoji?.Trim() ?? string.Empty;
        if (chat.Length == 0 || id.Length == 0 || reaction.Length == 0)
        {
            return Task.CompletedTask;
        }

        lock (_stateLock)
        {
            var now = NextOwnTimestamp();
            _ownState.Reactions.Add(new DeviceReactionChange
            {
                Chat = chat,
                MessageId = id,
                Emoji = reaction,
                Added = added,
                UpdatedAtUnixMs = now
            });
            if (_ownState.Reactions.Count > MaxReactionHistory)
            {
                _ownState.Reactions.RemoveRange(0, _ownState.Reactions.Count - MaxReactionHistory);
            }

            _ownState.UpdatedAtUnixMs = now;
        }

        return UploadOwnDeviceStateAsync(cancellationToken);
    }

    /// <summary>
    /// Принудительно загружает состояния всех устройств аккаунта и возвращает
    /// объединённый снимок (без ожидания следующего фонового цикла).
    /// </summary>
    public async Task<DeviceStateSnapshot> PullDeviceStateAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanSync)
        {
            return CurrentDeviceState;
        }

        var serverUrl = _session.ServerUrl;
        var token = _session.Token;
        var username = _session.Username;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(username))
        {
            return CurrentDeviceState;
        }

        if (!await _syncGate.WaitAsync(0, cancellationToken))
        {
            return CurrentDeviceState;
        }

        try
        {
            await SyncDeviceStateAsync(serverUrl, token, cancellationToken);
            return CurrentDeviceState;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>Сбрасывает отложенную публикацию состояния устройства немедленно.</summary>
    public Task FlushDeviceStateAsync(CancellationToken cancellationToken = default) =>
        UploadOwnDeviceStateAsync(cancellationToken);

    private static string NormalizeChat(string? chatUsername) =>
        (chatUsername ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>Строго возрастающая метка изменений собственного состояния.</summary>
    private long NextOwnTimestamp()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Math.Max(
            now,
            Math.Max(_ownState.UpdatedAtUnixMs, _lastPublishedOwnStateUnixMs) + 1);
    }

    private string DeviceStateAfterKey(string username) =>
        DeviceStateAfterPrefix + username.Trim().ToLowerInvariant();

    private long GetDeviceStateAfter(string username)
    {
        try
        {
            return Preferences.Get(DeviceStateAfterKey(username), 0L);
        }
        catch
        {
            return 0;
        }
    }

    private void SetDeviceStateAfter(string username, long updatedAtUnixMs)
    {
        if (updatedAtUnixMs <= 0) return;
        try
        {
            Preferences.Set(DeviceStateAfterKey(username), updatedAtUnixMs);
        }
        catch
        {
            // ignore
        }
    }

    private async Task UploadOwnDeviceStateAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSync) return;
        if (!await _syncGate.WaitAsync(0, cancellationToken))
        {
            ScheduleDeviceStateUpload();
            return;
        }

        try
        {
            if (!CanSync) return;
            var identity = _session.Identity;
            var username = _session.Username;
            var token = _session.Token;
            var serverUrl = _session.ServerUrl;
            if (identity is null ||
                string.IsNullOrWhiteSpace(username) ||
                string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            string encrypted;
            string deviceId;
            lock (_stateLock)
            {
                if (_ownState.UpdatedAtUnixMs <= _lastPublishedOwnStateUnixMs)
                {
                    return;
                }

                deviceId = DeviceIdentity.GetDeviceId();
                var snapshot = _ownState;
                snapshot.DeviceId = deviceId;
                encrypted = DeviceSyncCrypto.EncryptText(
                    identity, username, ChatJson.Serialize(snapshot));
            }

            if (encrypted.Length > MaxDeviceStateChars)
            {
                CrashLog.Step("sync:device-state-too-large");
                return;
            }

            await SendDeviceStateAsync(serverUrl, token, deviceId, encrypted, cancellationToken);

            lock (_stateLock)
            {
                _lastPublishedOwnStateUnixMs = _ownState.UpdatedAtUnixMs;
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private void ScheduleDeviceStateUpload()
    {
        if (!_started) return;
        lock (_timerGate)
        {
            if (!_started) return;
            _deviceStateTimer ??= new System.Threading.Timer(
                _ => _ = SafeUploadOwnStateAsync(),
                null,
                Timeout.Infinite,
                Timeout.Infinite);
            _deviceStateTimer.Change(DeviceStateDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task SafeUploadOwnStateAsync()
    {
        try
        {
            await UploadOwnDeviceStateAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"sync:device-state-upload {ex.GetType().Name}");
        }
    }

    private async Task SyncDeviceStateAsync(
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

        // Небольшое окно перекрытия защищает от потери правки в той же мс.
        var after = Math.Max(0, GetDeviceStateAfter(username) - 1000);
        var response = await FetchDeviceStatesAsync(serverUrl, token, after, cancellationToken);
        if (response is null || response.States.Count == 0)
        {
            return;
        }

        var ownDeviceId = DeviceIdentity.GetDeviceId();
        var snapshots = new List<DeviceStateSnapshot>();
        long maxUpdated = after;

        foreach (var record in response.States)
        {
            if (record is null ||
                !string.Equals(record.Kind, DeviceStateKind, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(record.Payload) ||
                !record.Payload.StartsWith(PayloadPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (record.UpdatedAtUnixMs > maxUpdated)
            {
                maxUpdated = record.UpdatedAtUnixMs;
            }

            DeviceStateEnvelope? envelope;
            try
            {
                var json = DeviceSyncCrypto.DecryptText(identity, username, record.Payload);
                envelope = ChatJson.Deserialize<DeviceStateEnvelope>(json);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CrashLog.Step($"sync:device-state-decrypt {ex.GetType().Name}");
                continue;
            }

            if (envelope is null ||
                !string.Equals(envelope.Type, DeviceStateType, StringComparison.Ordinal))
            {
                continue;
            }

            var deviceId = string.IsNullOrWhiteSpace(record.DeviceId)
                ? envelope.DeviceId
                : record.DeviceId;
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                continue;
            }

            var snapshot = new DeviceStateSnapshot
            {
                DeviceId = deviceId,
                UpdatedAtUnixMs = envelope.UpdatedAtUnixMs > 0
                    ? envelope.UpdatedAtUnixMs
                    : record.UpdatedAtUnixMs,
                ReadCursors = envelope.ReadCursors ?? new List<DeviceReadCursor>(),
                Drafts = envelope.Drafts ?? new List<DeviceDraftState>(),
                Reactions = envelope.Reactions ?? new List<DeviceReactionChange>()
            };

            if (string.Equals(deviceId, ownDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                MergeOwnState(envelope, record.UpdatedAtUnixMs);
            }

            lock (_stateLock)
            {
                if (_remoteStates.TryGetValue(deviceId, out var prev) &&
                    prev.UpdatedAtUnixMs >= snapshot.UpdatedAtUnixMs)
                {
                    continue;
                }
                _remoteStates[deviceId] = snapshot;
            }

            snapshots.Add(snapshot);
        }

        if (maxUpdated > after)
        {
            SetDeviceStateAfter(username, maxUpdated);
        }

        if (snapshots.Count > 0)
        {
            var merged = MergeSnapshots(snapshots);
            try
            {
                DeviceStateReceived?.Invoke(merged);
            }
            catch (Exception ex)
            {
                CrashLog.Step($"sync:device-state-handler {ex.GetType().Name}");
            }
        }
    }

    private void MergeOwnState(DeviceStateEnvelope remote, long serverUpdatedAtUnixMs)
    {
        lock (_stateLock)
        {
            var ownUpdated = _ownState.UpdatedAtUnixMs;
            foreach (var cursor in remote.ReadCursors)
            {
                var local = _ownState.ReadCursors.FirstOrDefault(
                    c => string.Equals(c.Chat, cursor.Chat, StringComparison.OrdinalIgnoreCase));
                if (local is null)
                {
                    _ownState.ReadCursors.Add(cursor);
                }
                else if (cursor.UpdatedAtUnixMs > local.UpdatedAtUnixMs)
                {
                    _ownState.ReadCursors.Remove(local);
                    _ownState.ReadCursors.Add(cursor);
                }
            }

            foreach (var draft in remote.Drafts)
            {
                var local = _ownState.Drafts.FirstOrDefault(
                    d => string.Equals(d.Chat, draft.Chat, StringComparison.OrdinalIgnoreCase));
                if (local is null)
                {
                    _ownState.Drafts.Add(draft);
                }
                else if (draft.UpdatedAtUnixMs > local.UpdatedAtUnixMs)
                {
                    _ownState.Drafts.Remove(local);
                    _ownState.Drafts.Add(draft);
                }
            }

            foreach (var reaction in remote.Reactions)
            {
                if (_ownState.Reactions.Any(r =>
                        r.UpdatedAtUnixMs == reaction.UpdatedAtUnixMs &&
                        string.Equals(r.MessageId, reaction.MessageId, StringComparison.Ordinal) &&
                        string.Equals(r.Emoji, reaction.Emoji, StringComparison.Ordinal)))
                {
                    continue;
                }
                _ownState.Reactions.Add(reaction);
            }

            if (_ownState.Reactions.Count > MaxReactionHistory)
            {
                _ownState.Reactions = _ownState.Reactions
                    .OrderBy(r => r.UpdatedAtUnixMs)
                    .TakeLast(MaxReactionHistory)
                    .ToList();
            }

            _ownState.UpdatedAtUnixMs = Math.Max(ownUpdated, serverUpdatedAtUnixMs);
            _lastPublishedOwnStateUnixMs = Math.Max(
                _lastPublishedOwnStateUnixMs, serverUpdatedAtUnixMs);
        }
    }

    private static DeviceStateSnapshot MergeSnapshots(IEnumerable<DeviceStateSnapshot> states)
    {
        var read = new Dictionary<string, DeviceReadCursor>(StringComparer.OrdinalIgnoreCase);
        var drafts = new Dictionary<string, DeviceDraftState>(StringComparer.OrdinalIgnoreCase);
        var reactions = new List<DeviceReactionChange>();
        long latest = 0;

        foreach (var state in states)
        {
            if (state.UpdatedAtUnixMs > latest)
            {
                latest = state.UpdatedAtUnixMs;
            }

            foreach (var cursor in state.ReadCursors)
            {
                if (!read.TryGetValue(cursor.Chat, out var prev) ||
                    cursor.UpdatedAtUnixMs > prev.UpdatedAtUnixMs)
                {
                    read[cursor.Chat] = cursor;
                }
            }

            foreach (var draft in state.Drafts)
            {
                if (!drafts.TryGetValue(draft.Chat, out var prev) ||
                    draft.UpdatedAtUnixMs > prev.UpdatedAtUnixMs)
                {
                    drafts[draft.Chat] = draft;
                }
            }

            reactions.AddRange(state.Reactions);
        }

        return new DeviceStateSnapshot
        {
            DeviceId = DeviceIdentity.GetDeviceId(),
            UpdatedAtUnixMs = latest,
            ReadCursors = read.Values.OrderBy(c => c.Chat, StringComparer.OrdinalIgnoreCase).ToList(),
            Drafts = drafts.Values.OrderBy(d => d.Chat, StringComparer.OrdinalIgnoreCase).ToList(),
            Reactions = reactions
                .GroupBy(r => (r.Chat, r.MessageId, r.Emoji, r.UpdatedAtUnixMs))
                .Select(g => g.First())
                .OrderBy(r => r.UpdatedAtUnixMs)
                .TakeLast(MaxReactionHistory)
                .ToList()
        };
    }

    // --- HTTP: используем тот же HttpClient ApiClient (прокси + pinning) ---

    private HttpClient ResolveHttpClient()
    {
        var field = typeof(ApiClient).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(_api) is HttpClient http)
        {
            return http;
        }

        return _fallbackHttp ??= new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = ServerCertificatePin.Validate
            }
        })
        { Timeout = TimeSpan.FromSeconds(90) };
    }

    private static Uri BuildDeviceStateUri(string serverUrl)
    {
        var normalized = AppSession.NormalizeServerUrl(serverUrl);
        if (!Uri.TryCreate(normalized + "/", UriKind.Absolute, out var baseUri))
        {
            throw new ArgumentException("Некорректный адрес сервера.");
        }

        return new Uri(baseUri, "api/sync/device-state");
    }

    private async Task SendDeviceStateAsync(
        string serverUrl,
        string token,
        string deviceId,
        string encryptedPayload,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put, BuildDeviceStateUri(serverUrl))
        {
            Content = JsonContent.Create(new DeviceStatePutDto
            {
                DeviceId = deviceId,
                Kind = DeviceStateKind,
                Payload = encryptedPayload
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(
            "X-Identity-Fingerprint", _session.Identity?.Fingerprint ?? string.Empty);

        using var response = await ResolveHttpClient().SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<DeviceStateResponseDto?> FetchDeviceStatesAsync(
        string serverUrl,
        string token,
        long afterUnixMs,
        CancellationToken cancellationToken)
    {
        var builder = new UriBuilder(BuildDeviceStateUri(serverUrl))
        {
            Query = "afterUnixMs=" +
                    afterUnixMs.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    "&limit=" +
                    DeviceStatePageSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, builder.Uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await ResolveHttpClient().SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<DeviceStateResponseDto>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new ApiException(response.StatusCode,
            body.Length > 200 ? body[..200] : body);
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
            _deviceStateTimer?.Dispose();
            _deviceStateTimer = null;
        }

        _fallbackHttp?.Dispose();
        _syncGate.Dispose();
    }
}

/// <summary>Курсор последнего прочитанного сообщения в чате (для синхронизации устройств).</summary>
public sealed class DeviceReadCursor
{
    public string Chat { get; set; } = string.Empty;
    public string LastReadMessageId { get; set; } = string.Empty;
    public long LastReadAtUnixMs { get; set; }
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>Текст черновика чата для синхронизации между устройствами.</summary>
public sealed class DeviceDraftState
{
    public string Chat { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>Запись об изменении реакции на сообщение между своими устройствами.</summary>
public sealed class DeviceReactionChange
{
    public string Chat { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string Emoji { get; set; } = string.Empty;
    public bool Added { get; set; }
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>Расшифрованный снимок состояния устройств аккаунта.</summary>
public sealed class DeviceStateSnapshot
{
    public string DeviceId { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
    public List<DeviceReadCursor> ReadCursors { get; set; } = new();
    public List<DeviceDraftState> Drafts { get; set; } = new();
    public List<DeviceReactionChange> Reactions { get; set; } = new();
}

internal sealed class DeviceStateEnvelope
{
    public string Type { get; set; } = "device-state-v1";
    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
    public List<DeviceReadCursor> ReadCursors { get; set; } = new();
    public List<DeviceDraftState> Drafts { get; set; } = new();
    public List<DeviceReactionChange> Reactions { get; set; } = new();
}

internal sealed class DeviceStatePutDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string Kind { get; set; } = "state";
    public string Payload { get; set; } = string.Empty;
}

internal sealed class DeviceStateRecordDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
}

internal sealed class DeviceStateResponseDto
{
    public List<DeviceStateRecordDto> States { get; set; } = new();
    public long LatestUpdatedAtUnixMs { get; set; }
}
