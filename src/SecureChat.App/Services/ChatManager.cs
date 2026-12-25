using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Microsoft.Maui.ApplicationModel;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

/// <summary>
/// Высокоуровневая логика чата: контакты, отправка, приём, расшифровка и
/// обновление локальной истории.
/// </summary>
public sealed class ChatManager
{
    private readonly AppSession _session;
    private readonly LocalStore _localStore;
    private readonly ChatService _chatService;
    private readonly ApiClient _apiClient;
    private readonly ConcurrentDictionary<string, Task> _mediaDownloads = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _mediaDownloadCts = new();
    private readonly ConcurrentDictionary<string, bool> _mutedChats = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _hiddenChats = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _protectedChats = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _queueFlushGate = new(1, 1);
    private readonly object _reconnectSync = new();
    private string? _activeChat;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;
    private bool _started;
    private volatile bool _silentConnect;
    private bool _presenceApplied;

    public ChatManager(
        AppSession session,
        LocalStore localStore,
        ChatService chatService,
        ApiClient apiClient)
    {
        _session = session;
        _localStore = localStore;
        _chatService = chatService;
        _apiClient = apiClient;

        _chatService.EnvelopeReceived += envelope =>
            _ = ProcessEnvelopeAsync(envelope);
        _chatService.EnvelopeAccepted += id =>
            _ = UpdateStatusAsync(new[] { id }, "Отправлено");
        _chatService.MessagesDelivered += ids =>
            _ = UpdateStatusAsync(ids, "Доставлено");
        _chatService.MessagesRead += ids =>
            _ = UpdateStatusAsync(ids, "Прочитано");
        _chatService.TypingReceived += (username, activity) =>
            TypingReceived?.Invoke(username, activity);
        _chatService.ConnectionStateChanged += state =>
        {
            IsOffline = !state;

            if (!state)
            {
                _presenceApplied = false;
            }
            else
            {
                _session.RestoredOffline = false;
            }

            ConnectionStateChanged?.Invoke(state);

            if (state)
            {
                _ = FlushPendingAsync();
            }
        };
        _chatService.ConnectionError += message =>
        {
            // Ошибки фоновых попыток подключения не показываем: для них
            // есть постоянный индикатор офлайн-режима.
            if (!_silentConnect && _chatService.IsConnected)
            {
                Error?.Invoke(message);
            }
        };
        _chatService.PrivateMessageDeleted += messageId =>
            _ = OnPrivateMessageDeletedAsync(messageId);
        _chatService.PrivateConversationDeleted += userId =>
            _ = OnPrivateConversationDeletedAsync(userId);
        _chatService.PrivateConversationCleared += userId =>
            _ = OnPrivateConversationClearedAsync(userId);
        _chatService.ProfileUpdated += profile =>
            _ = ApplyProfileUpdatedAsync(profile);
    }

    public event Action? ConversationsChanged;
    public event Action<UserProfileDto>? ProfileUpdated;
    public event Action<StoredMessage, string>? MessageAdded;
    public event Action<StoredMessage, string>? IncomingMessage;
    public event Action<string>? MessageDeleted;
    public event Action<string, string>? MessageStatusChanged;
    public ObservableCollection<MediaTransferVm> ActiveTransfers { get; } = new();
    public event Action? TransfersChanged;

    public event Action<string, string>? MessageMediaChanged;

    /// <summary>Прогресс загрузки вложения: идентификатор, чат, скачано байт, всего байт.</summary>
    public event Action<string, string, long, long>? MessageMediaProgress;
    public event Action<string, string>? TypingReceived;
    public event Action<string>? Error;
    public event Action<bool>? ConnectionStateChanged;

    /// <summary>Началась попытка переподключения к серверу.</summary>
    public event Action? ReconnectStarted;

    public event Action<string>? ConversationDeleted;
    public event Action<string>? ConversationCleared;

    /// <summary>Есть ли сейчас соединение с сервером. В офлайн-режиме false.</summary>
    public bool IsOnline => _chatService.IsConnected;

    /// <summary>Локальное хранилище и подписки чата уже запущены (StartAsync выполнен).</summary>
    public bool IsStarted => _started;

    /// <summary>Приложение работает без сервера: показана локальная история.</summary>
    public bool IsOffline { get; private set; }

    /// <summary>Идёт попытка восстановить соединение.</summary>
    public bool IsReconnecting => _chatService.IsReconnecting;
    /// <summary>
    /// Живое обновление публичного профиля (имя, @тег, аватар, био): обновляем
    /// локальный профиль контакта и уведомляем открытые экраны без перезахода.
    /// </summary>
    private async Task ApplyProfileUpdatedAsync(UserProfileDto profile)
    {
        try
        {
            if (profile is null ||
                string.IsNullOrWhiteSpace(profile.Id) ||
                string.IsNullOrWhiteSpace(profile.Username))
            {
                return;
            }

            var self = _session.User;
            if (self is not null && string.Equals(self.Id, profile.Id, StringComparison.Ordinal))
            {
                _session.ApplyProfileFromServer(profile);
                ProfileUpdated?.Invoke(profile);
                ConversationsChanged?.Invoke();
                return;
            }

            // Создаём новый контакт только при входящем сообщении/поиске;
            // событие профиля обновляет уже существующую переписку.
            var existing = await _localStore.GetConversationAsync(profile.Username);
            if (existing is null)
            {
                return;
            }

            // В событии неизменившийся аватар не передаётся (null) — сохраняем локальный.
            if (profile.AvatarBase64 is null)
            {
                profile.AvatarBase64 = existing.AvatarBase64;
            }

            await _localStore.AddOrUpdateContactAsync(profile);
            ProfileUpdated?.Invoke(profile);
            ConversationsChanged?.Invoke();
        }
        catch
        {
            // Живое обновление профиля не должно ломать чат.
        }
    }

    /// <summary>Пользователь сверил отпечаток: принимаем новые ключи и снимаем флаг.</summary>
    public async Task AcceptNewKeysAsync(string username)
    {
        var profile = await _apiClient.GetUserAsync(
            _session.ServerUrl,
            _session.Token!,
            username);
        await _localStore.AddOrUpdateContactAsync(profile);
        await _localStore.ClearKeysChangedAsync(username);
        await _localStore.SetKeyVerifiedAsync(username, true);
    }


    public Task SetKeyVerifiedAsync(string username, bool verified) =>
        _localStore.SetKeyVerifiedAsync(username, verified);

    public async Task<bool> IsKeyVerifiedAsync(string username) =>
        await _localStore.IsKeyVerifiedAsync(username);

    public async Task StartAsync()
    {
        await _localStore.InitializeAsync(_session.Username);
        // Если процесс убили посреди отправки, возвращаем такие сообщения
        // в очередь, иначе они навсегда останутся со статусом «Отправка».
        await _localStore.RequeueStaleSendingAsync(TimeSpan.FromMinutes(2));
        _ = PurgeExpiredMessagesAsync();
        // Не позволяем кэшу вложений расти бесконечно (лимит 500 МБ).
        _ = _localStore.TrimMediaCacheAsync(500L * 1024 * 1024);
        // Внешние push-сервисы в РТЧ не используются.
        try
        {
            AppServices.Get<NtfyPushService>().Start();
        }
        catch
        {
            // Push-подписка не критична для запуска чата.
        }
        _ = AppServices.Get<CallLogService>().MigrateLegacyGroupLogsAsync();
        await RefreshMuteCacheAsync();

        IsOffline = _session.RestoredOffline;
        _started = true;
#if ANDROID
        try
        {
            HomeWidgetUpdater.Attach(this);
        }
        catch
        {
            // Виджет не критичен для запуска чата.
        }
#endif
        try
        {
            AppServices.Get<DeviceSyncService>().Start();
        }
        catch
        {
            // Синхронизация устройств не должна мешать запуску чата.
        }
        try
        {
            AppServices.Get<MediaUploadQueueService>().Start();
        }
        catch
        {
            // Очередь загрузок запустится при первом использовании.
        }
        EnsureReconnectLoop();
        EnsureForegroundReconnect();
    }

    /// <summary>Уведомить экраны об изменении списка чатов (например, после слияния метаданных).</summary>
    public void NotifyConversationsChanged() => ConversationsChanged?.Invoke();

    public async Task SetPresenceHiddenAsync(bool hidden)
    {
        try
        {
            await _chatService.SetPresenceHiddenAsync(hidden);
            _presenceApplied = true;
        }
        catch
        {
            // Статус присутствия не критичен для доставки сообщений.
            _presenceApplied = false;
        }
    }

    private async Task ApplyPresenceAsync()
    {
        if (_presenceApplied || !_chatService.IsConnected)
        {
            return;
        }

        try
        {
            await _chatService.SetPresenceHiddenAsync(_session.HideOnlineStatus);
            _presenceApplied = true;
        }
        catch
        {
            // Старый сервер может не знать метод — статус просто останется видимым.
        }
    }

    private void EnsureReconnectLoop()
    {
        lock (_reconnectSync)
        {
            if (!_started || _reconnectTask is { IsCompleted: false })
            {
                return;
            }

            _reconnectCts?.Dispose();
            _reconnectCts = new CancellationTokenSource();
            _reconnectTask = Task.Run(() => ReconnectLoopAsync(_reconnectCts.Token));
        }
    }

    private bool _foregroundHooked;

    /// <summary>Возврат на передний план после простоя: если соединение
    /// умерло, пока Android приостанавливал сеть, перезапускаем цикл, чтобы
    /// попытка соединения произошла сразу, а не после паузы.</summary>
    private void EnsureForegroundReconnect()
    {
        if (_foregroundHooked)
        {
            return;
        }

        _foregroundHooked = true;
        AppLifecycle.EnteredForeground += OnEnteredForeground;
    }

    private void OnEnteredForeground()
    {
        if (!_started || _chatService.IsConnected)
        {
            return;
        }

        EnsureReconnectLoop();
    }

    /// <summary>
    /// Поддерживает соединение в фоне: при недоступности сервера повторяет
    /// попытки, а после восстановления связи отправляет очередь сообщений.
    /// </summary>
    private async Task ReconnectLoopAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(3);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (_chatService.IsConnected)
                {
                    await ApplyPresenceAsync();
                    await FlushPendingAsync();
                    delay = TimeSpan.FromSeconds(10);
                }
                else if (!_chatService.IsReconnecting)
                {
                    if (await TryConnectAsync(cancellationToken))
                    {
                        delay = TimeSpan.FromSeconds(5);
                        await ApplyPresenceAsync();
                        await FlushPendingAsync();
                    }
                    else
                    {
                        delay = TimeSpan.FromSeconds(
                            Math.Min(delay.TotalSeconds * 2, 30));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Повторим попытку после паузы.
            }

            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            catch
            {
                break;
            }
        }
    }

    private async Task<bool> TryConnectAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        _silentConnect = true;
        ReconnectStarted?.Invoke();
        try
        {
            await _chatService.ConnectAsync(timeout.Token);
            return _chatService.IsConnected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            IsOffline = true;
            ConnectionStateChanged?.Invoke(false);
            return false;
        }
        finally
        {
            _silentConnect = false;
        }
    }

    /// <summary>
    /// Отправляет накопленные офлайн-сообщения. Выполняется в фоне после
    /// подключения и не блокирует интерфейс.
    /// </summary>
    private async Task FlushPendingAsync()
    {
        if (!_chatService.IsConnected || !_session.IsAuthenticated)
        {
            return;
        }

        if (!_queueFlushGate.Wait(0))
        {
            return;
        }

        try
        {
            var user = _session.User;
            var identity = _session.Identity;
            if (user is null || identity is null)
            {
                return;
            }

            var pending = await _localStore.GetPendingOutgoingAsync();
            foreach (var item in pending)
            {
                if (!_chatService.IsConnected)
                {
                    break;
                }

                var conversation = await _localStore.GetConversationAsync(item.Username);
                if (conversation is null || IsSelfUser(conversation.UserId))
                {
                    continue;
                }

                var message = item.Message;
                if (!IsTextLike(message.Kind))
                {
                    try
                    {
                        if (!await TryUploadPendingMediaAsync(message, conversation))
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        // Связь снова пропала — очередь останется на месте.
                        break;
                    }
                }

                await SetStatusAsync(new[] { message.Id }, "Отправка");

                try
                {
                    using var signingKey = identity.CreateSigningKey();
                    var payload = CreatePayload(message);
                    var envelope = MessageCrypto.EncryptPayload(
                        message.Id,
                        user.Id,
                        user.Username,
                        conversation.UserId,
                        conversation.Username,
                        message.SentAtUnixMs,
                        payload,
                        conversation.EncryptionPublicKey,
                        signingKey);
                    var selfCopy = TryCreateSelfCopyEnvelope(
                        user,
                        signingKey,
                        message.Id,
                        message.SentAtUnixMs,
                        payload,
                        conversation.Username,
                        conversation.UserId);

                    var result = await _chatService.SendEnvelopeAsync(envelope, selfCopy);
                    if (result.Accepted)
                    {
                        await SetStatusAsync(new[] { message.Id }, "Отправлено");
                    }
                    else
                    {
                        await SetStatusAsync(new[] { message.Id }, "Ошибка");
                        Error?.Invoke(result.Error ?? "Сервер отклонил сообщение.");
                    }
                }
                catch
                {
                    await SetStatusAsync(new[] { message.Id }, LocalStore.QueuedStatus);
                    break;
                }
            }
        }
        catch
        {
            // Следующая попытка произойдёт в фоновом цикле.
        }
        finally
        {
            _queueFlushGate.Release();
        }
    }

    /// <summary>Повторно отправляет уже сохранённое исходящее сообщение с ошибкой.</summary>
    public async Task RetryMessageAsync(string username, string messageId)
    {
        var message = await _localStore.GetMessageAsync(username, messageId);
        if (message is null || !message.IsMine)
        {
            return;
        }

        if (message.DeliveryStatus is "Отправлено" or "Доставлено" or "Прочитано")
        {
            return;
        }

        if (IsSelfUser((await _localStore.GetConversationAsync(username))?.UserId ?? string.Empty))
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            Error?.Invoke("Нет авторизации: сообщение останется в очереди.");
            await SetStatusAsync(new[] { messageId }, LocalStore.QueuedStatus);
            return;
        }

        var user = _session.User;
        var identity = _session.Identity;
        if (user is null || identity is null)
        {
            Error?.Invoke("Ключи устройства не загружены, повторите после входа.");
            return;
        }

        var conversation = await _localStore.GetConversationAsync(username)
            ?? throw new InvalidOperationException("Контакт не найден.");
        EnsureKeysTrusted(conversation);

        if (!_chatService.IsConnected)
        {
            await SetStatusAsync(new[] { messageId }, LocalStore.QueuedStatus);
            return;
        }

        if (!IsTextLike(message.Kind) &&
            !await TryUploadPendingMediaAsync(message, conversation))
        {
            return;
        }

        using var signingKey = identity.CreateSigningKey();
        var payload = CreatePayload(message);
        var expireAt = message.ExpireAtUnixMs > 0 ? message.ExpireAtUnixMs : (long?)null;
        var envelope = MessageCrypto.EncryptPayload(
            message.Id,
            user.Id,
            user.Username,
            conversation.UserId,
            conversation.Username,
            message.SentAtUnixMs,
            payload,
            conversation.EncryptionPublicKey,
            signingKey,
            expireAt);
        var selfCopy = TryCreateSelfCopyEnvelope(
            user,
            signingKey,
            message.Id,
            message.SentAtUnixMs,
            payload,
            conversation.Username,
            conversation.UserId,
            expireAt);

        await SendEnvelopeAndUpdateStatusAsync(messageId, envelope, selfCopy);
    }

    private async Task<bool> TryUploadPendingMediaAsync(
        StoredMessage message,
        StoredConversation conversation)
    {
        var ciphertextStream = await _localStore.OpenPendingUploadAsync(message.Id);
        if (ciphertextStream is null)
        {
            // Файл уже был загружен ранее, осталось отправить конверт.
            return true;
        }

        if (string.IsNullOrWhiteSpace(message.MediaId))
        {
            ciphertextStream.Dispose();
            await SetStatusAsync(new[] { message.Id }, "Ошибка");
            Error?.Invoke("Не удалось отправить вложение: потеряны параметры файла.");
            return false;
        }

        string? permanentError = null;
        try
        {
            // Поток закрываем до удаления .pending (важно на Windows).
            using (ciphertextStream)
            {
                try
                {
                    var digest = Convert.ToHexString(
                        await SHA256.HashDataAsync(ciphertextStream, CancellationToken.None));
                    var chunked = await _apiClient.UploadMediaChunkedFromStreamAsync(
                        _session.ServerUrl,
                        _session.Token!,
                        message.MediaId,
                        conversation.UserId,
                        ciphertextStream,
                        ciphertextStream.Length,
                        digest,
                        progress: null,
                        cancellationToken: default);
                    if (!chunked)
                    {
                        ciphertextStream.Position = 0;
                        await _apiClient.UploadMediaFromStreamAsync(
                            _session.ServerUrl,
                            _session.Token!,
                            message.MediaId,
                            conversation.UserId,
                            ciphertextStream,
                            ciphertextStream.Length);
                    }
                }
                catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    // Файл уже на сервере (например, предыдущая попытка прервалась).
                }
                catch (ApiException ex) when ((int)ex.StatusCode < 500 &&
                                              ex.StatusCode != HttpStatusCode.RequestTimeout)
                {
                    permanentError = ex.Message;
                }
                catch
                {
                    // Сеть/5xx: сохраняем .pending для следующей попытки.
                    return false;
                }
            }
        }
        finally
        {
            ciphertextStream.Dispose();
        }

        if (permanentError is not null)
        {
            await _localStore.DeletePendingUploadAsync(message.Id);
            await SetStatusAsync(new[] { message.Id }, "Ошибка");
            Error?.Invoke($"Не удалось отправить вложение: {permanentError}");
            return false;
        }

        await _localStore.DeletePendingUploadAsync(message.Id);
        return true;
    }

    private static MessagePayload CreatePayload(StoredMessage message)
    {
        var payload = new MessagePayload
        {
            Text = message.Text,
            Caption = message.Caption ?? string.Empty,
            Kind = message.Kind,
            IsPinned = message.IsPinned,
            IsForwarded = message.IsForwarded,
            ForwardedFrom = message.ForwardedFrom,
            Reactions = LocalStore.ReadReactions(message.ReactionsJson),
            AlbumId = message.AlbumId,
            AlbumIndex = message.AlbumIndex,
            AlbumCount = message.AlbumCount,
            ReplyToMessageId = message.ReplyToMessageId,
            ReplyToText = message.ReplyToText,
            ReplyToFileName = message.ReplyToFileName,
            ReplyToSender = message.ReplyToSender,
            IsOnce = message.IsOnce
        };

        if (!IsTextLike(message.Kind))
        {
            payload.Media = new MediaAttachment
            {
                Id = message.MediaId,
                FileName = message.FileName,
                ContentType = message.ContentType,
                Size = message.MediaSize,
                Key = message.MediaKey,
                Nonce = message.MediaNonce,
                Tag = message.MediaTag,
                Width = message.MediaWidth,
                Height = message.MediaHeight,
                DurationMs = message.MediaDurationMs,
                ThumbnailBase64 = message.IsOnce ? null : message.ThumbnailBase64,
                ThumbnailContentType = message.IsOnce ? null : message.ThumbnailContentType
            };
        }

        return payload;
    }

    private static MessagePayload CreateSelfCopyPayload(
        MessagePayload payload,
        string peerUsername,
        string peerUserId)
    {
        var copy = ChatJson.Deserialize<MessagePayload>(ChatJson.Serialize(payload));
        copy.SyncPeerUsername = peerUsername;
        copy.SyncPeerUserId = peerUserId;
        return copy;
    }

    /// <summary>
    /// Собирает зашифрованную копию исходящего конверта для других устройств
    /// отправителя. Та же подпись/заголовок id и время, но получатель — сам
    /// отправитель, а внутри payload указан реальный собеседник.
    /// </summary>
    private EncryptedEnvelope? TryCreateSelfCopyEnvelope(
        UserProfileDto user,
        ECDsa signingKey,
        string id,
        long sentAtUnixMs,
        MessagePayload payload,
        string peerUsername,
        string peerUserId,
        long? expireAtUnixMs = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(user.EncryptionPublicKey) ||
                string.IsNullOrWhiteSpace(peerUsername) ||
                string.IsNullOrWhiteSpace(peerUserId))
            {
                return null;
            }

            var selfPayload = CreateSelfCopyPayload(payload, peerUsername, peerUserId);
            return MessageCrypto.EncryptPayload(
                id,
                user.Id,
                user.Username,
                user.Id,
                user.Username,
                sentAtUnixMs,
                selfPayload,
                user.EncryptionPublicKey,
                signingKey,
                expireAtUnixMs);
        }
        catch
        {
            // Копия для других устройств не должна ломать основную отправку.
            return null;
        }
    }

    public Task<IReadOnlyList<StoredConversation>> GetConversationsAsync() =>
        _localStore.GetConversationsAsync();

    public Task<IReadOnlyList<StoredConversation>> GetArchivedConversationsAsync() =>
        _localStore.GetArchivedConversationsAsync();

    public Task<StoredConversation?> GetConversationAsync(string username) =>
        _localStore.GetConversationAsync(username);

    /// <summary>Локальное имя контакта (только на этом устройстве); пустая строка очищает.</summary>
    public async Task<bool> SetContactAliasAsync(string username, string? alias)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var updated = await _localStore.SetConversationAliasAsync(username, alias);
        if (updated)
        {
            ConversationsChanged?.Invoke();
        }
        return updated;
    }

    /// <summary>Локальная заметка о контакте (только на этом устройстве); пустая строка очищает.</summary>
    public async Task<bool> SetContactNoteAsync(string username, string? note)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var updated = await _localStore.SetConversationNoteAsync(username, note);
        if (updated)
        {
            ConversationsChanged?.Invoke();
        }
        return updated;
    }

    /// <summary>Отметка контакта «в избранном» в локальном списке контактов.</summary>
    public async Task<bool> SetContactFavoriteAsync(string username, bool favorite)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var updated = await _localStore.SetConversationFavoriteAsync(username, favorite);
        if (updated)
        {
            ConversationsChanged?.Invoke();
        }
        return updated;
    }

    /// <summary>Глобальный поиск по локальной истории сообщений.</summary>
    public Task<IReadOnlyList<StoredMessageSearchResult>> SearchMessagesAsync(
        string query,
        int limit = 100) =>
        _localStore.SearchMessagesAsync(query, limit);

    public Task<bool> ArchiveConversationAsync(string username, bool archived = true)
    {
        // «Избранное» (хранилище) нельзя архивировать — оно всегда в основном списке.
        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        return _localStore.SetConversationArchivedAsync(username, archived);
    }

    // ================================================================
    // ПАПКИ ЧАТОВ (вкладки в списке) — только локальные данные
    // ================================================================

    /// <summary>Пользовательские папки в порядке панели вкладок.</summary>
    public Task<IReadOnlyList<StoredChatFolder>> GetChatFoldersAsync() =>
        _localStore.GetChatFoldersAsync();

    /// <summary>Создать (originalName = null) или обновить папку; false — имя занято или папка не найдена.</summary>
    public Task<bool> SaveChatFolderAsync(
        string? originalName,
        string name,
        List<string> usernames,
        string icon = "📁",
        string color = "") =>
        _localStore.SaveChatFolderAsync(originalName, name, usernames, icon, color);

    public Task<bool> DeleteChatFolderAsync(string name) =>
        _localStore.DeleteChatFolderAsync(name);

    // ================================================================
    // ЗВУК ПРОСТРАНСТВ — локальная настройка устройства
    // ================================================================

    /// <summary>Звук и уведомления об упоминаниях в этом пространстве отключены.</summary>
    public async Task<bool> IsSpaceMutedAsync(string spaceId)
    {
        var ids = await _localStore.GetMutedSpaceIdsAsync();
        return ids.Any(id => string.Equals(id, spaceId, StringComparison.Ordinal));
    }

    public Task SetSpaceMutedAsync(string spaceId, bool muted) =>
        _localStore.SetSpaceMutedAsync(spaceId, muted);

    /// <summary>Уведомления и звук для чата отключены.</summary>
    public bool IsConversationMuted(string username) =>
        _mutedChats.ContainsKey(username);

    /// <summary>Чат скрыт под PIN-кодом.</summary>
    public bool IsConversationHidden(string username) =>
        _hiddenChats.ContainsKey(username);

    /// <summary>Защищённый чат: запрет скриншотов, копирования, пересылки и превью в уведомлениях.</summary>
    public bool IsConversationProtected(string username) =>
        _protectedChats.ContainsKey(username);

    public Task<IReadOnlyList<StoredConversation>> GetHiddenConversationsAsync() =>
        _localStore.GetHiddenConversationsAsync();

    public async Task<bool> SetConversationHiddenAsync(string username, bool hidden)
    {
        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!await _localStore.SetConversationHiddenAsync(username, hidden))
        {
            return false;
        }

        if (hidden)
        {
            _hiddenChats[username] = true;
        }
        else
        {
            _hiddenChats.TryRemove(username, out _);
        }

        ConversationsChanged?.Invoke();
        return true;
    }

    public async Task<bool> SetConversationProtectedAsync(string username, bool isProtected)
    {
        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!await _localStore.SetConversationProtectedAsync(username, isProtected))
        {
            return false;
        }

        if (isProtected)
        {
            _protectedChats[username] = true;
        }
        else
        {
            _protectedChats.TryRemove(username, out _);
        }

        ConversationsChanged?.Invoke();
        return true;
    }

    /// <summary>Снять скрытие со всех чатов (например, при выключении PIN-кода).</summary>
    public async Task UnhideAllConversationsAsync()
    {
        var hidden = await _localStore.GetHiddenConversationsAsync();
        foreach (var conversation in hidden)
        {
            await _localStore.SetConversationHiddenAsync(conversation.Username, false);
            _hiddenChats.TryRemove(conversation.Username, out _);
        }

        if (hidden.Count > 0)
        {
            ConversationsChanged?.Invoke();
        }
    }

    public async Task<bool> SetConversationPinnedAsync(string username, bool pinned)
    {
        var result = await _localStore.SetConversationPinnedAsync(username, pinned);
        if (result) ConversationsChanged?.Invoke();
        return result;
    }

    public Task<IReadOnlyList<string>> GetPinnedSpaceIdsAsync() =>
        _localStore.GetPinnedSpaceIdsAsync();

    public Task SetSpacePinnedAsync(string spaceId, bool pinned) =>
        _localStore.SetSpacePinnedAsync(spaceId, pinned);

    public async Task<bool> SetConversationMutedAsync(string username, bool muted)
    {
        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!await _localStore.SetConversationMutedAsync(username, muted))
        {
            return false;
        }

        if (muted)
        {
            _mutedChats[username] = true;
        }
        else
        {
            _mutedChats.TryRemove(username, out _);
            _hiddenChats.TryRemove(username, out _);
            _protectedChats.TryRemove(username, out _);
        }

        ConversationsChanged?.Invoke();
        return true;
    }

    private async Task RefreshMuteCacheAsync()
    {
        _mutedChats.Clear();
        _hiddenChats.Clear();
        _protectedChats.Clear();

        var conversations = new List<StoredConversation>();
        conversations.AddRange(await _localStore.GetConversationsAsync());
        conversations.AddRange(await _localStore.GetArchivedConversationsAsync());
        conversations.AddRange(await _localStore.GetHiddenConversationsAsync());

        foreach (var conversation in conversations)
        {
            if (conversation.IsMuted)
            {
                _mutedChats[conversation.Username] = true;
            }

            if (conversation.IsHidden)
            {
                _hiddenChats[conversation.Username] = true;
            }

            if (conversation.IsProtected)
            {
                _protectedChats[conversation.Username] = true;
            }
        }
    }

    public async Task<bool> DeleteConversationAsync(string username)
    {
        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var deleted = await _localStore.DeleteConversationAsync(username);
        if (deleted)
        {
            _mutedChats.TryRemove(username, out _);
            _hiddenChats.TryRemove(username, out _);
            _protectedChats.TryRemove(username, out _);
        }

        return deleted;
    }

    /// <summary>Имя пользователя для чата с самим собой (избранное/хранилище).</summary>
    public const string SelfChatUsername = "Избранное";

    public async Task<StoredConversation> GetOrCreateSelfConversationAsync()
    {
        var user = RequireUser();
        var conversation = await _localStore.AddOrUpdateContactAsync(new UserProfileDto
        {
            Id = user.Id,
            Username = SelfChatUsername,
            Tag = user.Tag,
            Nickname = user.Nickname,
            EncryptionPublicKey = user.EncryptionPublicKey,
            SigningPublicKey = user.SigningPublicKey,
            Fingerprint = user.Fingerprint,
            CreatedAt = user.CreatedAt
        });

        // «Избранное» не может быть в архиве — чиним состояние, если успели заархивировать.
        if (conversation.IsArchived)
        {
            await _localStore.SetConversationArchivedAsync(SelfChatUsername, false);
            conversation.IsArchived = false;
        }

        return conversation;
    }

    private bool IsSelfUser(string userId) =>
        string.Equals(userId, RequireUser().Id, StringComparison.Ordinal);

    /// <summary>
    /// Блокирует отправку, пока пользователь не подтвердил смену ключей:
    /// иначе подменённый encryption key молча прочитает исходящие сообщения.
    /// </summary>
    private void EnsureKeysTrusted(StoredConversation conversation)
    {
        if (conversation.KeysChanged &&
            !conversation.KeyVerified &&
            !IsSelfUser(conversation.UserId))
        {
            throw new InvalidOperationException(Loc.T(
                "keys_changed_block",
                "Ключи собеседника изменились. Откройте профиль, сверьте отпечаток и подтвердите ключ, чтобы продолжить отправку."));
        }
    }

    /// <summary>
    /// Создаёт или обновляет локальную запись о звонке в переписке с
    /// собеседником. Для групповых звонков (peerUsername = null) запись
    /// сохраняется в «Избранном». На сервер ничего не отправляется.
    /// </summary>
    public async Task<(StoredMessage Message, string Username)?> UpsertCallLogAsync(
        string? peerUsername,
        string text,
        string? existingMessageId = null,
        string? peerUserId = null)
    {
        try
        {
            var user = RequireUser();
            string? username = null;
            if (!string.IsNullOrWhiteSpace(peerUsername))
            {
                var conversation = await _localStore.GetConversationAsync(peerUsername);
                if (conversation is null)
                {
                    try
                    {
                        var profile = await _apiClient.GetUserAsync(
                            _session.ServerUrl,
                            _session.Token!,
                            peerUsername);
                        conversation = await _localStore.AddOrUpdateContactAsync(profile);
                    }
                    catch
                    {
                        conversation = null;
                    }
                }

                // Если профиль не получен (например, нет сети), всё равно
                // заводим личный чат с вызывающим, чтобы история звонка не
                // оказалась в «Избранном». Ключи подтянутся при открытии чата.
                if (conversation is null &&
                    !string.IsNullOrWhiteSpace(peerUserId))
                {
                    try
                    {
                        conversation = await _localStore.AddOrUpdateContactAsync(new UserProfileDto
                        {
                            Id = peerUserId!,
                            Username = peerUsername,
                            EncryptionPublicKey = string.Empty,
                            SigningPublicKey = string.Empty,
                            Fingerprint = string.Empty,
                            CreatedAt = DateTimeOffset.UtcNow
                        });
                    }
                    catch
                    {
                        conversation = null;
                    }
                }

                username = conversation?.Username;
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                var self = await GetOrCreateSelfConversationAsync();
                username = self.Username;
            }

            if (!string.IsNullOrWhiteSpace(existingMessageId))
            {
                var existing = await _localStore.GetMessageAsync(username, existingMessageId);
                if (existing is not null)
                {
                    await _localStore.UpdateMessageTextAsync(username, existingMessageId, text);
                    var updated = await _localStore.GetMessageAsync(username, existingMessageId) ?? existing;
                    MessageAdded?.Invoke(updated, username);
                    ConversationsChanged?.Invoke();
                    return (updated, username);
                }
            }

            var message = new StoredMessage
            {
                Id = string.IsNullOrWhiteSpace(existingMessageId)
                    ? Guid.NewGuid().ToString("N")
                    : existingMessageId,
                Text = text,
                SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                IsMine = true,
                Kind = MessageKinds.Call,
                Status = string.Empty,
                DeliveryStatus = string.Empty,
                SenderUsername = user.Username
            };
            if (await _localStore.AddMessageAsync(username, message, incrementUnread: false))
            {
                MessageAdded?.Invoke(message, username);
                ConversationsChanged?.Invoke();
                return (message, username);
            }
        }
        catch
        {
            // История звонков не должна влиять на работу звонка.
        }

        return null;
    }

    /// <summary>Локальные записи о звонках в переписке (для миграции старых записей).</summary>
    public Task<IReadOnlyList<StoredMessage>> GetLocalCallLogsAsync(string username) =>
        _localStore.GetCallLogMessagesAsync(username);

    /// <summary>Удаляет перенесённые записи о звонках и уведомляет список чатов.</summary>
    public async Task RemoveLocalCallLogsAsync(string username, IReadOnlyCollection<string> messageIds)
    {
        if (await _localStore.RemoveCallLogMessagesAsync(username, messageIds))
        {
            ConversationsChanged?.Invoke();
        }
    }

    /// <summary>Сообщения в «Избранном» хранятся только на устройстве и на сервер не уходят.</summary>
    private async Task SaveSelfMessageAsync(
        string text,
        string kind = MessageKinds.Text,
        bool isForwarded = false,
        string? forwardedFrom = null,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToFileName = null,
        string? replyToSender = null)
    {
        var self = await GetOrCreateSelfConversationAsync();
        var message = new StoredMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            Text = text,
            SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsMine = true,
            Status = "Сохранено",
            DeliveryStatus = "Доставлено",
            Kind = kind,
            SenderUsername = self.Username,
            IsForwarded = isForwarded,
            ForwardedFrom = isForwarded ? forwardedFrom : null,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToSender
        };

        if (await _localStore.AddMessageAsync(self.Username, message, incrementUnread: false))
        {
            MessageAdded?.Invoke(message, self.Username);
            ConversationsChanged?.Invoke();
        }
    }

    private async Task SaveSelfMediaAsync(
        string fileName,
        string contentType,
        string kind,
        byte[] data,
        bool isForwarded = false,
        string? forwardedFrom = null,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToFileName = null,
        string? replyToSender = null,
        string? caption = null,
        long durationMs = 0)
    {
        var self = await GetOrCreateSelfConversationAsync();
        var messageId = Guid.NewGuid().ToString("N");
        await _localStore.SaveMediaAsync(messageId, data);

        var message = new StoredMessage
        {
            Id = messageId,
            Text = BuildMediaPreview(kind, fileName),
            Caption = NormalizeCaption(caption),
            SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsMine = true,
            Status = "Сохранено",
            DeliveryStatus = "Доставлено",
            Kind = kind,
            MediaId = messageId,
            FileName = fileName,
            ContentType = contentType,
            MediaSize = data.LongLength,
            MediaDurationMs = durationMs,
            MediaDownloaded = true,
            SenderUsername = self.Username,
            IsForwarded = isForwarded,
            ForwardedFrom = isForwarded ? forwardedFrom : null,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToSender
        };

        if (await _localStore.AddMessageAsync(self.Username, message, incrementUnread: false))
        {
            MessageAdded?.Invoke(message, self.Username);
            ConversationsChanged?.Invoke();
        }
    }

    public async Task<StoredConversation> AddContactAsync(string username)
    {
        var user = RequireUser();
        var profile = await _apiClient.GetUserAsync(_session.ServerUrl, _session.Token!, username.Trim());

        if (string.Equals(profile.Id, user.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Нельзя добавить в контакты самого себя.");
        }

        var conversation = await _localStore.AddOrUpdateContactAsync(profile);
        ConversationsChanged?.Invoke();
        return conversation;
    }

    public async Task OpenChatAsync(string username)
    {
        _activeChat = username;
        await _localStore.MarkReadAsync(username);
        ConversationsChanged?.Invoke();
        await SendReadReceiptsAsync(username);
        await PublishReadCursorSafeAsync(username);
    }

    /// <summary>
    /// Отмечает переписку прочитанной по действию из уведомления: локальный
    /// счётчик непрочитанных, квитанции отправителю и обновление списка чатов
    /// без изменения активного (_activeChat) чата.
    /// </summary>
    public async Task<bool> MarkConversationReadAsync(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var normalized = username.Trim();
        if (string.Equals(normalized, SelfChatUsername, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, _session.Username, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var conversation = await _localStore.GetConversationAsync(normalized);
        if (conversation is null)
        {
            return false;
        }

        await _localStore.MarkReadAsync(conversation.Username);
        ConversationsChanged?.Invoke();
        await SendReadReceiptsAsync(conversation.Username);
        await PublishReadCursorSafeAsync(conversation.Username);
        return true;
    }

    public void CloseChat(string username)
    {
        if (string.Equals(_activeChat, username, StringComparison.OrdinalIgnoreCase))
        {
            _activeChat = null;
        }
    }

    public Task<byte[]?> GetLocalMediaAsync(string messageId) =>
        _localStore.LoadMediaAsync(messageId);

    /// <summary>Потоково расшифровывает локальное вложение v2 в файл кеша.</summary>
    public Task<bool> ExportLocalMediaAsync(string messageId, string destinationPath, CancellationToken cancellationToken = default) =>
        _localStore.ExportMediaFileAsync(messageId, destinationPath, cancellationToken);

    /// <summary>Сохраняет сгенерированное превью видео в локальную историю.</summary>
    public Task<bool> SaveMessageThumbnailAsync(
        string username,
        string messageId,
        string thumbnailBase64,
        int width,
        int height) =>
        _localStore.SaveMessageThumbnailAsync(username, messageId, thumbnailBase64, width, height);

    /// <summary>
    /// Загружает вложение с сервера, если его ещё нет локально. Повторный
    /// вызов для того же сообщения переиспользует уже идущую загрузку.
    /// </summary>
    public Task EnsureMediaAsync(string username, string messageId, bool manual = false, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(messageId))
        {
            return Task.CompletedTask;
        }

        // Автозагрузка может быть отключена («Никогда» или «По Wi-Fi» вне Wi-Fi):
        // тогда файл скачает сам пользователь по кнопке «Загрузить».
        if (!manual && !_session.IsAutoDownloadAllowed)
        {
            return Task.CompletedTask;
        }

        return _mediaDownloads.GetOrAdd(
            messageId,
            _ => DownloadMediaCoreAsync(username, messageId, force));
    }

    /// <summary>Обновляет аватар/ник контакта с сервера (после смены профиля другим устройством).</summary>
    public async Task RefreshContactProfileAsync(string username)
    {
        if (string.IsNullOrWhiteSpace(username) || _session.Token is null) return;
        try
        {
            var profile = await _apiClient.GetUserAsync(
                _session.ServerUrl, _session.Token, username);
            await _localStore.AddOrUpdateContactAsync(profile);
            ConversationsChanged?.Invoke();
        }
        catch { }
    }

    public async Task SendMessageAsync(
        string username,
        string text,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToFileName = null,
        string kind = MessageKinds.Text,
        string? replyToSender = null,
        bool isOnce = false,
        long? expireAtUnixMs = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var user = RequireUser();
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");

        var conversation = await _localStore.GetConversationAsync(username)
            ?? throw new InvalidOperationException("Контакт не найден.");
        EnsureKeysTrusted(conversation);

        await SendMessageToUserAsync(
            conversation.UserId,
            conversation.Username,
            text,
            conversation.EncryptionPublicKey,
            replyToMessageId: replyToMessageId,
            replyToText: replyToText,
            replyToFileName: replyToFileName,
            kind: kind,
            replyToSender: replyToSender,
            isOnce: isOnce,
            expireAtUnixMs: expireAtUnixMs);
    }

    /// <summary>Предыдущие версии текста сообщения (пусто для старых записей).</summary>
    public Task<IReadOnlyList<MessageEditVersion>> GetMessageEditHistoryAsync(
        string username,
        string messageId) =>
        _localStore.GetMessageEditHistoryAsync(username, messageId);

    /// <summary>
    /// Отправляет общий контент (файлы и/или текст) в несколько выбранных чатов.
    /// Используется системным «Поделиться» для массовой отправки.
    /// </summary>
    public async Task<ShareSendResult> SendSharedContentAsync(
        IReadOnlyList<string> usernames,
        IReadOnlyList<SharedIncomingFile> sharedItems,
        MediaUploadQuality quality,
        IProgress<ShareSendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(usernames);
        ArgumentNullException.ThrowIfNull(sharedItems);

        var targets = usernames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var textParts = sharedItems
            .Where(item => !string.IsNullOrWhiteSpace(item.SharedText))
            .Select(item => item.SharedText!.Trim())
            .Where(text => text.Length > 0)
            .ToList();
        var files = sharedItems
            .Where(item => item.Bytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(item.FileName))
            .ToList();
        var caption = files
            .Select(item => item.Caption?.Trim())
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        if (string.IsNullOrWhiteSpace(caption) && textParts.Count > 0)
        {
            caption = string.Join("\n", textParts);
        }

        if (targets.Count == 0 || (files.Count == 0 && textParts.Count == 0))
        {
            return new ShareSendResult(0, 0, 0, 0, null);
        }

        var itemsPerChat = files.Count > 0 ? files.Count : 1;
        var totalSteps = Math.Max(1, targets.Count * itemsPerChat);
        var completed = 0;
        var sentChats = 0;
        var failedChats = 0;
        var sentItems = 0;
        var failedItems = 0;
        string? lastError = null;

        void Report(string label, double fraction = 0) =>
            progress?.Report(new ShareSendProgress(completed, totalSteps, fraction, label));

        for (var chatIndex = 0; chatIndex < targets.Count; chatIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = targets[chatIndex];
            try
            {
                if (files.Count == 0)
                {
                    var text = string.Join("\n", textParts);
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        failedChats++;
                        continue;
                    }

                    var textLabel = $"{target} · {Loc.T("share_item_text", "Текст")}";
                    Report(textLabel);
                    await SendMessageAsync(target, text);
                    cancellationToken.ThrowIfCancellationRequested();
                    sentItems++;
                    completed = Math.Min(totalSteps, chatIndex * itemsPerChat + 1);
                    Report(textLabel, 1);
                    sentChats++;
                    continue;
                }

                var albumId = files.Count > 1 ? Guid.NewGuid().ToString("N") : null;
                var itemsDoneForChat = 0;
                var sentForChat = 0;
                for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = files[fileIndex];
                    var label = $"{target} · {file.FileName}";
                    Report(label, 0);
                    var (data, contentType) = await PrepareSharedFileAsync(file, quality);
                    if (data.Length == 0 || data.LongLength > MediaLimits.MaxBytes)
                    {
                        failedItems++;
                        lastError = Loc.T("share_file_skipped", "Файл пропущен: превышен допустимый размер.");
                        completed = Math.Min(totalSteps, chatIndex * itemsPerChat + itemsDoneForChat + 1);
                        itemsDoneForChat++;
                        continue;
                    }

                    var kind = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                        ? (string?)null
                        : MessageKinds.File;
                    var fileProgress = new Progress<int>(percent =>
                        Report(label, Math.Clamp(percent, 0, 100) / 100.0));
                    await SendMediaAsync(
                        target,
                        file.FileName,
                        contentType,
                        data,
                        messageKind: kind,
                        progress: fileProgress,
                        cancellationToken: cancellationToken,
                        albumId: albumId,
                        albumIndex: albumId is null ? 0 : fileIndex,
                        albumCount: albumId is null ? 0 : files.Count,
                        caption: fileIndex == 0 ? caption : null);
                    sentItems++;
                    sentForChat++;
                    itemsDoneForChat++;
                    completed = Math.Min(totalSteps, chatIndex * itemsPerChat + itemsDoneForChat);
                    Report(label, 1);
                }

                if (sentForChat > 0)
                {
                    sentChats++;
                }
                else
                {
                    failedChats++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failedChats++;
                lastError = ex.Message;
                completed = Math.Min(totalSteps, (chatIndex + 1) * itemsPerChat);
                Report(target, 0);
            }
        }

        if (completed < totalSteps)
        {
            completed = totalSteps;
        }

        return new ShareSendResult(sentChats, failedChats, sentItems, failedItems, lastError);
    }

    private static async Task<(byte[] Data, string ContentType)> PrepareSharedFileAsync(
        SharedIncomingFile file,
        MediaUploadQuality quality)
    {
        var data = file.Bytes ?? Array.Empty<byte>();
        var contentType = string.IsNullOrWhiteSpace(file.ContentType)
            ? "application/octet-stream"
            : file.ContentType.Trim();
        if (data.Length == 0 || quality == MediaUploadQuality.Original)
        {
            return (data, contentType);
        }

        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            var (maxSide, jpegQuality) = MediaQualitySettings.ImageParameters(quality);
            return await Task.Run(() => MediaCompression.CompressImage(data, contentType, maxSide, jpegQuality));
        }

        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            var maxHeight = MediaQualitySettings.VideoMaxHeight(quality);
            return await MediaCompression.CompressVideoAsync(data, contentType, maxHeight);
        }

        return (data, contentType);
    }


    /// <summary>
    /// Редактирует отправленное сообщение. Перешифровывает новый текст и отправляет
    /// на сервер как обычное сообщение с тем же id — получатель увидит отметку
    /// «отредактировано» и актуальный текст.
    /// </summary>
    public async Task EditMessageAsync(string username, string messageId, string newText)
    {
        if (string.IsNullOrWhiteSpace(newText))
        {
            return;
        }

        var user = RequireUser();
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");

        var conversation = await _localStore.GetConversationAsync(username)
            ?? throw new InvalidOperationException("Контакт не найден.");
        EnsureKeysTrusted(conversation);

        var message = await _localStore.GetMessageAsync(username, messageId);
        if (message is null || !message.IsMine)
        {
            return;
        }

        if (IsSelfUser(conversation.UserId))
        {
            if (await _localStore.EditMessageAsync(username, messageId, newText))
            {
                var edited = await _localStore.GetMessageAsync(username, messageId);
                if (edited is not null)
                {
                    MessageAdded?.Invoke(edited, username);
                }
                ConversationsChanged?.Invoke();
            }
            return;
        }

        var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var signingKey = identity.CreateSigningKey();
        var payload = new MessagePayload
        {
            Text = newText,
            Kind = MessageKinds.Text,
            SentAtUnixMs = sentAt
        };
        var envelope = MessageCrypto.EncryptPayload(
            messageId,
            user.Id,
            user.Username,
            conversation.UserId,
            conversation.Username,
            sentAt,
            payload,
            conversation.EncryptionPublicKey,
            signingKey);
        var selfCopy = TryCreateSelfCopyEnvelope(
            user,
            signingKey,
            messageId,
            sentAt,
            payload,
            conversation.Username,
            conversation.UserId);

        var saved = await _localStore.EditMessageAsync(username, messageId, newText);
        if (saved)
        {
            var updated = await _localStore.GetMessageAsync(username, messageId);
            if (updated is not null)
            {
                MessageAdded?.Invoke(updated, username);
            }
            ConversationsChanged?.Invoke();
        }

        await SendEnvelopeAndUpdateStatusAsync(messageId, envelope, selfCopy);
    }

    /// <summary>
    /// Отправляет текстовое сообщение конкретному пользователю по его идентификатору.
    /// Гарантирует, что сообщение уйдёт именно тому аккаунту, чей UserId указан,
    /// независимо от отображаемого имени (например, «Избранное»).
    /// </summary>
    public async Task SendMessageToUserAsync(
        string recipientUserId,
        string recipientUsername,
        string text,
        string recipientEncryptionPublicKey,
        bool isForwarded = false,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToFileName = null,
        string kind = MessageKinds.Text,
        string? forwardedFrom = null,
        string? replyToSender = null,
        bool isOnce = false,
        long? expireAtUnixMs = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (IsSelfUser(recipientUserId))
        {
            await SaveSelfMessageAsync(
                text,
                kind,
                isForwarded,
                forwardedFrom,
                replyToMessageId,
                replyToText,
                replyToFileName,
                replyToSender);
            return;
        }

        var user = RequireUser();
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");

        var messageId = Guid.NewGuid().ToString("N");
        var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var signingKey = identity.CreateSigningKey();
        var payload = new MessagePayload
        {
            Text = text,
            Kind = kind,
            SentAtUnixMs = sentAt,
            IsForwarded = isForwarded,
            ForwardedFrom = isForwarded ? forwardedFrom : null,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToSender,
            IsOnce = isOnce
        };
        var envelope = MessageCrypto.EncryptPayload(
            messageId,
            user.Id,
            user.Username,
            recipientUserId,
            recipientUsername,
            sentAt,
            payload,
            recipientEncryptionPublicKey,
            signingKey,
            expireAtUnixMs);
        var selfCopy = TryCreateSelfCopyEnvelope(
            user,
            signingKey,
            messageId,
            sentAt,
            payload,
            recipientUsername,
            recipientUserId,
            expireAtUnixMs);

        var conversation = await _localStore.GetConversationAsync(recipientUsername)
            ?? await _localStore.AddOrUpdateContactAsync(new UserProfileDto
            {
                Id = recipientUserId,
                Username = recipientUsername,
                EncryptionPublicKey = recipientEncryptionPublicKey,
                SigningPublicKey = string.Empty,
                Fingerprint = string.Empty,
                CreatedAt = DateTimeOffset.UtcNow
            });

        EnsureKeysTrusted(conversation);

        var localMessage = new StoredMessage
        {
            Id = messageId,
            Text = text,
            SentAtUnixMs = sentAt,
            ExpireAtUnixMs = expireAtUnixMs ?? 0,
            IsMine = true,
            Status = LocalStore.QueuedStatus,
            DeliveryStatus = LocalStore.QueuedStatus,
            IsForwarded = isForwarded,
            ForwardedFrom = isForwarded ? forwardedFrom : null,
            Kind = kind,
            SenderUsername = user.Username,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToSender
        };

        if (await _localStore.AddMessageAsync(conversation.Username, localMessage, incrementUnread: false))
        {
            MessageAdded?.Invoke(localMessage, conversation.Username);
            ConversationsChanged?.Invoke();
        }

        if (!_chatService.IsConnected)
        {
            return;
        }

        await SendEnvelopeAndUpdateStatusAsync(messageId, envelope, selfCopy);
    }

    /// <summary>
    /// Удаляет сообщение локально (только свои сообщения).
    /// </summary>
    public async Task DeleteMessageAsync(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var removed = await _localStore.DeleteMessageAsync(username, messageId);
        if (removed)
        {
            ConversationsChanged?.Invoke();
            MessageDeleted?.Invoke(messageId);
        }
    }

    /// <summary>Удаляет локальную копию в конкретном чате (для отмены очереди).</summary>
    public async Task DeleteMessageAsync(string messageId, string username)
    {
        if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var removed = await _localStore.DeleteMessageAsync(username, messageId);
        if (removed)
        {
            ConversationsChanged?.Invoke();
            MessageDeleted?.Invoke(messageId);
        }
    }

    /// <summary>Отмечает одноразовое сообщение как просмотренное: оно исчезает
    /// у обеих сторон. Локальная копия удаляется в любом случае,
    /// независимо от push-события сервера.</summary>
    public async Task ConsumeViewOnceAsync(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        var username = _activeChat;
        var message = string.IsNullOrWhiteSpace(username)
            ? null
            : await _localStore.GetMessageAsync(username, messageId);
        if (message is null)
        {
            foreach (var conversation in await _localStore.GetConversationsAsync())
            {
                message = await _localStore.GetMessageAsync(conversation.Username, messageId);
                if (message is not null)
                {
                    username = conversation.Username;
                    break;
                }
            }
        }

        var mediaId = message?.MediaId;

        // Сначала убираем локальную копию: push-событие сервера может прийти
        // раньше ответа RPC, и тогда обработчик удаления не должен трогать
        // временный файл ещё открытого просмотрщика.
        var removed = await _localStore.DeleteMessageEverywhereAsync(messageId);
        if (removed)
        {
            MessageDeleted?.Invoke(messageId);
            ConversationsChanged?.Invoke();
        }

        try
        {
            await _chatService.ConsumeViewOnceAsync(messageId, mediaId);
        }
        catch
        {
            // Нет связи — локальная копия уже удалена.
        }

        if (!string.IsNullOrWhiteSpace(mediaId))
        {
            // Fallback для старого сервера: иначе получатель сможет скачать
            // файл по старому ID после просмотра. Новый сервер удаляет файл сам.
            try
            {
                await _apiClient.DeleteMediaAsync(
                    _session.ServerUrl, _session.Token!, mediaId);
            }
            catch
            {
                // Файл уже удалён сервером или нет сети.
            }
        }
    }

    /// <summary>
    /// Удаляет сообщение. Если deleteForEveryone = true и есть соединение,
    /// удаляет также на сервере и уведомляет собеседника.
    /// </summary>
    public async Task DeleteMessageAsync(string messageId, bool deleteForEveryone)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        if (deleteForEveryone)
        {
            var deleted = await _chatService.DeletePrivateMessageAsync(messageId);
            if (!deleted)
            {
                // Сервер не смог удалить (например, не отправитель или нет связи)
                // — fallback: только локально.
            }
        }

        var removed = await _localStore.DeleteMessageAsync(username, messageId);
        if (removed)
        {
            ConversationsChanged?.Invoke();
            MessageDeleted?.Invoke(messageId);
        }
    }

    /// <summary>
    /// Удаляет чат (контакт) локально. Если deleteForEveryone = true и есть соединение,
    /// удаляет всю переписку на сервере и уведомляет собеседника.
    /// </summary>
    public async Task<bool> DeleteConversationAsync(string username, bool deleteForEveryone = false)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (deleteForEveryone)
        {
            var deleted = await _chatService.DeletePrivateConversationAsync(username);
            if (!deleted)
            {
                // Сервер не смог удалить — fallback: только локально.
            }
        }

        var removed = await _localStore.DeleteConversationAsync(username);
        if (removed)
        {
            _mutedChats.TryRemove(username, out _);
            _hiddenChats.TryRemove(username, out _);
            _protectedChats.TryRemove(username, out _);
            ConversationsChanged?.Invoke();
            ConversationDeleted?.Invoke(username);
        }

        return removed;
    }

    /// <summary>
    /// Очищает историю чата (сообщения), но оставляет сам чат в списке.
    /// Если clearForEveryone = true и есть соединение, очищает также на сервере и уведомляет собеседника.
    /// </summary>
    public async Task<bool> ClearConversationAsync(string username, bool clearForEveryone = false)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        if (string.Equals(username, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (clearForEveryone)
        {
            var cleared = await _chatService.ClearPrivateConversationAsync(username);
            if (!cleared)
            {
                // Сервер не смог очистить — fallback: только локально.
            }
        }

        var clearedLocally = await _localStore.ClearConversationMessagesAsync(username);
        if (clearedLocally)
        {
            ConversationsChanged?.Invoke();
            ConversationCleared?.Invoke(username);
        }

        return clearedLocally;
    }

    private async Task OnPrivateMessageDeletedAsync(string messageId)
    {
        // Собеседник удалил сообщение для всех — убираем его локально
        // (в том числе если этот чат сейчас не открыт).
        var removed = await _localStore.DeleteMessageEverywhereAsync(messageId);
        if (removed)
        {
            // Одноразовое медиа не должно оставаться расшифрованной копией в кэше.
            SafeMediaPath.DeleteViewOnceCopies(messageId);
            ConversationsChanged?.Invoke();
            MessageDeleted?.Invoke(messageId);
        }

        await _chatService.AcknowledgeMessageDeletionsAsync(new[] { messageId });
    }

    private async Task OnPrivateConversationDeletedAsync(string userId)
    {
        // Собеседник удалил всю переписку с нами — убираем чат локально.
        // Сервер присылает UserId собеседника, локальные чаты ищем по логину.
        var username = await _localStore.FindUsernameByUserIdAsync(userId);
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var removed = await _localStore.DeleteConversationAsync(username);
        if (removed)
        {
            ConversationsChanged?.Invoke();
            ConversationDeleted?.Invoke(username);
        }
    }

    private async Task OnPrivateConversationClearedAsync(string userId)
    {
        // Собеседник очистил всю историю переписки с нами — убираем сообщения локально,
        // но чат остаётся в списке.
        var username = await _localStore.FindUsernameByUserIdAsync(userId);
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var cleared = await _localStore.ClearConversationMessagesAsync(username);
        if (cleared)
        {
            ConversationsChanged?.Invoke();
            ConversationCleared?.Invoke(username);
        }
    }

    public async Task ToggleFavoriteAsync(string messageId, bool favorite)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var changed = await _localStore.SetFavoriteAsync(username, messageId, favorite);
        if (changed)
        {
            ConversationsChanged?.Invoke();
        }
    }

    public async Task<bool> ToggleReactionAsync(string messageId, string reaction)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var changed = await _localStore.ToggleReactionAsync(
            username,
            messageId,
            reaction,
            _session.Username);

        if (changed)
        {
            ConversationsChanged?.Invoke();
        }

        var message = await _localStore.GetMessageAsync(username, messageId);
        if (message is not null)
        {
            MessageAdded?.Invoke(message, username);

            var reactions = LocalStore.ReadReactions(message.ReactionsJson);
            await SendMessageStateAsync(username, messageId, null, reactions);
            try
            {
                var added = reactions.Any(item =>
                    string.Equals(item.Emoji, reaction, StringComparison.Ordinal) &&
                    string.Equals(item.UserId, _session.Username, StringComparison.Ordinal));
                _ = AppServices.Get<DeviceSyncService>()
                    .PublishReactionAsync(username, messageId, reaction, added);
            }
            catch
            {
                // Синхронизация состояния устройства не должна ломать реакции.
            }
        }

        return changed;
    }

    public Task SetChatTtlAsync(string username, int minutes) =>
        _localStore.SetChatTtlAsync(username, minutes);

    public Task<int> GetChatTtlAsync(string username) =>
        _localStore.GetChatTtlAsync(username);

    public Task<int> PurgeExpiredMessagesAsync() =>
        _localStore.PurgeExpiredMessagesAsync();

    public async Task<bool> ToggleBookmarkAsync(string messageId)
    {
        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(messageId))
            return false;
        var saved = await _localStore.ToggleBookmarkAsync(username, messageId);
        BookmarkDiag.Log($"TOGGLE user={username} id={messageId} saved={saved}");
        ConversationsChanged?.Invoke();
        return saved;
    }

    public Task<IReadOnlyList<StoredMessageSearchResult>> GetBookmarkedMessagesAsync() =>
        _localStore.GetBookmarkedMessagesAsync();

    public async Task TogglePinnedAsync(string messageId, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        var username = _activeChat;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var changed = await _localStore.SetPinnedAsync(username, messageId, pinned);
        if (changed)
        {
            ConversationsChanged?.Invoke();
        }

        var updated = await _localStore.GetMessageAsync(username, messageId);
        if (updated is not null)
        {
            MessageAdded?.Invoke(updated, username);
        }

        await SendMessageStateAsync(username, messageId, pinned, null);
    }

    /// <summary>
    /// Отправляет собеседнику обновление состояния сообщения (закрепление, реакции)
    /// тем же зашифрованным конвертом, что и при редактировании текста.
    /// </summary>
    private async Task SendMessageStateAsync(
        string username,
        string messageId,
        bool? pinned,
        IReadOnlyList<Reaction>? reactions)
    {
        try
        {
            if (!_chatService.IsConnected)
            {
                return;
            }

            var user = RequireUser();
            var identity = _session.Identity
                ?? throw new InvalidOperationException("Ключи устройства не загружены.");

            var conversation = await _localStore.GetConversationAsync(username);
            if (conversation is null || IsSelfUser(conversation.UserId))
            {
                return;
            }

            var message = await _localStore.GetMessageAsync(username, messageId);
            if (message is null)
            {
                return;
            }

            var payload = new MessagePayload
            {
                Text = message.Text,
                Kind = message.Kind,
                IsPinned = pinned ?? message.IsPinned,
                IsForwarded = message.IsForwarded,
                ForwardedFrom = message.ForwardedFrom,
                ReplyToMessageId = message.ReplyToMessageId,
                ReplyToText = message.ReplyToText,
                ReplyToFileName = message.ReplyToFileName,
                ReplyToSender = message.ReplyToSender,
                Reactions = reactions?.ToList()
                    ?? LocalStore.ReadReactions(message.ReactionsJson)
            };

            if (!IsTextLike(message.Kind))
            {
                payload.Media = new MediaAttachment
                {
                    Id = message.MediaId,
                    FileName = message.FileName,
                    ContentType = message.ContentType,
                    Size = message.MediaSize,
                    Key = message.MediaKey,
                    Nonce = message.MediaNonce,
                    Tag = message.MediaTag
                };
            }

            using var signingKey = identity.CreateSigningKey();
            var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var envelope = MessageCrypto.EncryptPayload(
                messageId,
                user.Id,
                user.Username,
                conversation.UserId,
                conversation.Username,
                sentAt,
                payload,
                conversation.EncryptionPublicKey,
                signingKey);
            var selfCopy = TryCreateSelfCopyEnvelope(
                user,
                signingKey,
                messageId,
                sentAt,
                payload,
                conversation.Username,
                conversation.UserId);

            await _chatService.SendEnvelopeAsync(envelope, selfCopy);
        }
        catch
        {
            // Синхронизация состояния не критична: локально изменение уже применено.
        }
    }

    public async Task SaveDraftAsync(string username, string text)
    {
        await _localStore.SaveDraftAsync(username, text);
        try
        {
            _ = AppServices.Get<DeviceSyncService>().PublishDraftAsync(username, text ?? string.Empty);
        }
        catch { }
    }

    public Task<string> GetDraftAsync(string username) =>
        _localStore.GetDraftAsync(username);

    /// <summary>
    /// Шифрует файл, загружает шифротекст на сервер и отправляет E2E-конверт
    /// с ключом и метаданными вложения. Поддерживает отмену (CTS) и отчёт о
    /// прогрессе загрузки (<paramref name="progress"/> в процентах).
    /// </summary>
    public async Task SendMediaAsync(
        string username,
        string fileName,
        string contentType,
        byte[] data,
        bool isForwarded = false,
        string? messageKind = null,
        string? clientMessageId = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        string? albumId = null,
        int albumIndex = 0,
        int albumCount = 0,
        string? forwardedFrom = null,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToFileName = null,
        string? replyToSender = null,
        bool isOnce = false,
        string? caption = null,
        long durationMs = 0,
        Func<Task>? uploadPauseGate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentNullException.ThrowIfNull(data);

        if (data.Length == 0)
        {
            throw new InvalidOperationException("Нельзя отправить пустой файл.");
        }

        if (data.Length > MediaLimits.MaxBytes)
        {
            throw new InvalidOperationException(
                $"Файл слишком большой. Максимум — {MediaLimits.MaxBytes / (1024 * 1024)} МБ.");
        }

        var user = RequireUser();
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");

        var conversation = await _localStore.GetConversationAsync(username)
            ?? throw new InvalidOperationException("Контакт не найден.");
        EnsureKeysTrusted(conversation);

        var safeName = SanitizeFileName(fileName);
        var normalizedContentType = string.IsNullOrWhiteSpace(contentType)
            ? "application/octet-stream"
            : contentType.Trim();
        var kind = messageKind
            ?? (normalizedContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                ? MessageKinds.Image
                // Остальное (видео, аудио, документы из проводника) — файл:
                // голосовые и видеокружки пишутся камерой и передают вид явно.
                : MessageKinds.File);

        var messageId = clientMessageId ?? Guid.NewGuid().ToString("N");

        if (IsSelfUser(conversation.UserId))
        {
            await SaveSelfMediaAsync(
                safeName,
                normalizedContentType,
                kind,
                data,
                isForwarded,
                forwardedFrom,
                replyToMessageId,
                replyToText,
                replyToFileName,
                replyToSender,
                caption,
                durationMs);
            return;
        }

        var mediaId = Guid.NewGuid().ToString("N");
        var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var (thumbBytes, thumbWidth, thumbHeight) = isOnce
            ? (Array.Empty<byte>(), 0, 0)
            : await Task.Run(
                () => MediaCompression.MakeAttachmentThumbnail(data, normalizedContentType),
                cancellationToken);
        var thumbBase64 = thumbBytes.Length > 0 && thumbBytes.Length <= 48 * 1024
            ? Convert.ToBase64String(thumbBytes)
            : null;

        var encryptedMedia = await Task.Run(() => PlatformMediaCrypto.Encrypt(data, mediaId), cancellationToken);

        // Сохраняем и расшифрованный файл для просмотра, и шифротекст для
        // отправки. Если связи нет, шифротекст останется на устройстве
        // до восстановления соединения.
        await _localStore.SaveMediaAsync(messageId, data);
        await _localStore.SavePendingUploadAsync(messageId, encryptedMedia.Ciphertext);

        var localMessage = new StoredMessage
        {
            Id = messageId,
            Text = BuildMediaPreview(kind, safeName),
            Caption = NormalizeCaption(caption),
            SentAtUnixMs = sentAt,
            IsMine = true,
            Status = LocalStore.QueuedStatus,
            DeliveryStatus = LocalStore.QueuedStatus,
            Kind = kind,
            MediaId = mediaId,
            FileName = safeName,
            ContentType = normalizedContentType,
            MediaSize = data.LongLength,
            MediaDurationMs = durationMs,
            MediaKey = encryptedMedia.Key,
            MediaNonce = encryptedMedia.Nonce,
            MediaTag = encryptedMedia.Tag,
            MediaWidth = thumbWidth,
            MediaHeight = thumbHeight,
            ThumbnailBase64 = thumbBase64,
            ThumbnailContentType = thumbBase64 is null ? null : "image/jpeg",
            MediaDownloaded = true,
            IsForwarded = isForwarded,
            ForwardedFrom = isForwarded ? forwardedFrom : null,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToSender,
            SenderUsername = user.Username,
            AlbumId = albumCount > 1 ? albumId : null,
            AlbumIndex = albumCount > 1 ? albumIndex : 0,
            AlbumCount = albumCount > 1 ? albumCount : 0,
            IsOnce = isOnce
        };

        if (await _localStore.AddMessageAsync(username, localMessage, incrementUnread: false))
        {
            MessageAdded?.Invoke(localMessage, username);
            ConversationsChanged?.Invoke();
        }

        if (!_chatService.IsConnected)
        {
            return;
        }

        try
        {
            var cipherLength = encryptedMedia.Ciphertext.LongLength;
            var uploadProgress = new Progress<long>(bytes =>
            {
                if (cipherLength > 0)
                {
                    progress?.Report((int)Math.Min(100, bytes * 100 / cipherLength));
                }
            });
            var digest = Convert.ToHexString(SHA256.HashData(encryptedMedia.Ciphertext));
            var chunked = await _apiClient.UploadMediaChunkedAsync(
                _session.ServerUrl,
                _session.Token!,
                mediaId,
                conversation.UserId,
                encryptedMedia.Ciphertext,
                digest,
                uploadProgress,
                cancellationToken,
                pauseGate: uploadPauseGate);
            if (!chunked)
            {
                // Старый сервер без чанков — обычная загрузка целиком.
                await _apiClient.UploadMediaAsync(
                    _session.ServerUrl,
                    _session.Token!,
                    mediaId,
                    conversation.UserId,
                    encryptedMedia.Ciphertext,
                    uploadProgress,
                    cancellationToken);
            }
            await _localStore.DeletePendingUploadAsync(messageId);
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            // Вложение уже было загружено предыдущей попыткой.
            await _localStore.DeletePendingUploadAsync(messageId);
        }
        catch (OperationCanceledException)
        {
            // Пользователь отменил отправку — чистим отложенную загрузку.
            await _localStore.DeletePendingUploadAsync(messageId);
            throw;
        }
        catch (ApiException ex) when ((int)ex.StatusCode < 500 &&
                                      ex.StatusCode != HttpStatusCode.RequestTimeout)
        {
            // Неверные параметры файла — повтор с тем же медиа не поможет.
            await _localStore.DeletePendingUploadAsync(messageId);
            await SetStatusAsync(new[] { messageId }, "Ошибка");
            Error?.Invoke($"Не удалось отправить вложение: {ex.Message}");
            throw;
        }
        catch (Exception ex)
        {
            // Сеть/5xx: шифротекст остаётся в .pending, докачка продолжится
            // с уже принятых сервером чанков при повторе.
            await SetStatusAsync(new[] { messageId }, LocalStore.QueuedStatus);
            Error?.Invoke($"Не удалось отправить вложение: {ex.Message}");
            throw;
        }

        using var signingKey = identity.CreateSigningKey();
        var payload = CreatePayload(localMessage);
        var envelope = MessageCrypto.EncryptPayload(
            messageId,
            user.Id,
            user.Username,
            conversation.UserId,
            conversation.Username,
            sentAt,
            payload,
            conversation.EncryptionPublicKey,
            signingKey);
        var selfCopy = TryCreateSelfCopyEnvelope(
            user,
            signingKey,
            messageId,
            sentAt,
            payload,
            conversation.Username,
            conversation.UserId);

        await SendEnvelopeAndUpdateStatusAsync(messageId, envelope, selfCopy);
    }

    /// <summary>
    /// Повторяет загрузку вложения из сохранённого шифротекста: сервер возвращает
    /// список уже принятых чанков, поэтому передаются только недостающие.
    /// После успешной загрузки отправляется E2E-конверт. Возвращает false, если
    /// отложенного шифротекста нет (тогда вызывающий делает полную повторную отправку).
    /// </summary>
    public async Task<bool> RetryPendingMediaUploadAsync(
        string username,
        string messageId,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        Func<Task>? uploadPauseGate = null)
    {
        var user = RequireUser();
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");
        var conversation = await _localStore.GetConversationAsync(username)
            ?? throw new InvalidOperationException("Контакт не найден.");
        EnsureKeysTrusted(conversation);

        var message = await _localStore.GetMessageAsync(username, messageId);
        if (message is null || !message.IsMine || string.IsNullOrWhiteSpace(message.MediaId))
        {
            return false;
        }

        var ciphertextStream = await _localStore.OpenPendingUploadAsync(messageId);
        if (ciphertextStream is null)
        {
            return false;
        }

        string? permanentError = null;
        try
        {
            using (ciphertextStream)
            {
                try
                {
                    var length = ciphertextStream.Length;
                    var uploadProgress = new Progress<long>(bytes =>
                    {
                        if (length > 0)
                        {
                            progress?.Report((int)Math.Min(100, bytes * 100 / length));
                        }
                    });
                    var digest = Convert.ToHexString(
                        await SHA256.HashDataAsync(ciphertextStream, cancellationToken));
                    var chunked = await _apiClient.UploadMediaChunkedFromStreamAsync(
                        _session.ServerUrl,
                        _session.Token!,
                        message.MediaId,
                        conversation.UserId,
                        ciphertextStream,
                        length,
                        digest,
                        uploadProgress,
                        cancellationToken,
                        pauseGate: uploadPauseGate);
                    if (!chunked)
                    {
                        ciphertextStream.Position = 0;
                        await _apiClient.UploadMediaFromStreamAsync(
                            _session.ServerUrl,
                            _session.Token!,
                            message.MediaId,
                            conversation.UserId,
                            ciphertextStream,
                            length,
                            uploadProgress,
                            cancellationToken);
                    }
                }
                catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    // Вложение уже принято сервером.
                }
                catch (ApiException ex) when ((int)ex.StatusCode < 500 &&
                                              ex.StatusCode != HttpStatusCode.RequestTimeout)
                {
                    permanentError = ex.Message;
                }
                catch
                {
                    // Сеть/5xx или отмена: .pending оставляем для следующей попытки.
                    throw;
                }
            }
        }
        finally
        {
            ciphertextStream.Dispose();
        }

        if (permanentError is not null)
        {
            await _localStore.DeletePendingUploadAsync(messageId);
            await SetStatusAsync(new[] { messageId }, "Ошибка");
            Error?.Invoke($"Не удалось отправить вложение: {permanentError}");
            throw new InvalidOperationException(permanentError);
        }

        await _localStore.DeletePendingUploadAsync(messageId);

        using var signingKey = identity.CreateSigningKey();
        var payload = CreatePayload(message);
        var envelope = MessageCrypto.EncryptPayload(
            messageId,
            user.Id,
            user.Username,
            conversation.UserId,
            conversation.Username,
            message.SentAtUnixMs,
            payload,
            conversation.EncryptionPublicKey,
            signingKey,
            message.ExpireAtUnixMs > 0 ? message.ExpireAtUnixMs : (long?)null);
        var selfCopy = TryCreateSelfCopyEnvelope(
            user,
            signingKey,
            messageId,
            message.SentAtUnixMs,
            payload,
            conversation.Username,
            conversation.UserId,
            message.ExpireAtUnixMs > 0 ? message.ExpireAtUnixMs : (long?)null);

        await SendEnvelopeAndUpdateStatusAsync(messageId, envelope, selfCopy);
        return true;
    }

    private async Task DownloadMediaCoreAsync(string username, string messageId, bool force = false)
    {
        var cts = new CancellationTokenSource();
        _mediaDownloadCts[messageId] = cts;
        MediaTransferVm? transfer = null;

        try
        {
            var message = await _localStore.GetMessageAsync(username, messageId);
            if (message is null ||
                (message.MediaDownloaded && !force) ||
                string.IsNullOrWhiteSpace(message.MediaId) ||
                !_session.IsAuthenticated ||
                !_chatService.IsConnected)
            {
                return;
            }

            CrashLog.Step(
                $"media:dl start id={messageId} size={message.MediaSize} ct={message.ContentType}");

            transfer = new MediaTransferVm(
                messageId,
                username,
                message.FileName ?? string.Empty,
                message.MediaSize);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ActiveTransfers.Add(transfer);
                TransfersChanged?.Invoke();
            });

            var progress = new Progress<long>(downloaded =>
            {
                MainThread.BeginInvokeOnMainThread(() => transfer.Update(downloaded));
                MessageMediaProgress?.Invoke(
                    messageId,
                    username,
                    downloaded,
                    message.MediaSize > 0 ? message.MediaSize : 0);
            });

            var partPath = Path.Combine(
                FileSystem.CacheDirectory,
                "media-download",
                message.MediaId + ".part");
            byte[]? ciphertext = await _apiClient.DownloadMediaResumableAsync(
                _session.ServerUrl,
                _session.Token!,
                message.MediaId,
                partPath,
                progress,
                cts.Token);
            CrashLog.Step($"media:dl downloaded len={ciphertext?.Length}");

            var plaintext = await Task.Run(() => PlatformMediaCrypto.Decrypt(
                message.MediaId,
                ciphertext!,
                message.MediaKey,
                message.MediaNonce,
                message.MediaTag));
            ciphertext = null;
            CrashLog.Step($"media:dl decrypted len={plaintext.Length}");

            if (message.MediaSize > 0 && plaintext.LongLength != message.MediaSize)
            {
                throw new CryptographicException("Размер вложения не совпадает с заявленным.");
            }

            if (await _localStore.SaveMessageMediaAsync(username, messageId, plaintext))
            {
                CrashLog.Step("media:dl saved");
                MessageMediaChanged?.Invoke(messageId, username);
                _ = _localStore.TrimMediaCacheAsync(500L * 1024 * 1024);
            }
        }
        catch (OperationCanceledException)
        {
            // Загрузку отменил пользователь — молча прерываем.
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Файл удалён на сервере или ссылка из старой истории больше недействительна.
            // Повторные попытки бесполезны — показываем понятную причину один раз.
            if (_chatService.IsConnected)
            {
                Error?.Invoke(Loc.T("bug_media_missing", "Вложение больше недоступно на сервере."));
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            if (_chatService.IsConnected)
            {
                Error?.Invoke(string.Format(
                    Loc.T("bug_media_failed", "Не удалось загрузить вложение: {0}"),
                    ex.Message));
            }
        }
        finally
        {
            if (transfer is not null)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    ActiveTransfers.Remove(transfer);
                    TransfersChanged?.Invoke();
                });
            }

            _mediaDownloads.TryRemove(messageId, out _);
            _mediaDownloadCts.TryRemove(messageId, out var source);
            source?.Dispose();
            MessageMediaProgress?.Invoke(messageId, username, -1, 0);
        }
    }

    /// <summary>Отменяет загрузку вложения (вызвано кнопкой ✕ в пузыре).</summary>
    public void CancelMediaDownload(string messageId)
    {
        if (_mediaDownloadCts.TryGetValue(messageId, out var source))
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Загрузка уже завершилась.
            }
        }
    }

    private async Task SendEnvelopeAndUpdateStatusAsync(
        string messageId,
        EncryptedEnvelope envelope,
        EncryptedEnvelope? selfCopy = null)
    {
        await SetStatusAsync(new[] { messageId }, "Отправка");

        if (!_chatService.IsConnected)
        {
            await SetStatusAsync(new[] { messageId }, LocalStore.QueuedStatus);
            return;
        }

        try
        {
            var result = await _chatService.SendEnvelopeAsync(envelope, selfCopy);
            if (result.Accepted)
            {
                await SetStatusAsync(new[] { messageId }, "Отправлено");
            }
            else
            {
                await SetStatusAsync(new[] { messageId }, "Ошибка");
                Error?.Invoke(result.Error ?? "Сервер отклонил сообщение.");
            }
        }
        catch
        {
            // Связь пропала во время отправки — сообщение уйдёт после
            // восстановления соединения.
            await SetStatusAsync(new[] { messageId }, LocalStore.QueuedStatus);
        }
    }

    /// <summary>Виды сообщений без медиа-вложения.</summary>
    private static bool IsTextLike(string kind) =>
        kind is MessageKinds.Text or MessageKinds.Sticker or
               MessageKinds.Poll or MessageKinds.PollVote;

    private static bool IsValidMedia(MediaAttachment media)
    {
        if (!Guid.TryParse(media.Id, out _) ||
            string.IsNullOrWhiteSpace(media.FileName) ||
            string.IsNullOrWhiteSpace(media.ContentType) ||
            media.Size <= 0 ||
            media.Size > MediaLimits.MaxBytes)
        {
            return false;
        }

        try
        {
            return Convert.FromBase64String(media.Key).Length == 32 &&
                   Convert.FromBase64String(media.Nonce).Length == 12 &&
                   Convert.FromBase64String(media.Tag).Length == 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string SanitizeFileName(string fileName) =>
        AttachmentSafety.SanitizeFileName(fileName);

    /// <summary>Нормализует подпись к медиа: обрезает пробелы и ограничивает длину.</summary>
    private static string? NormalizeCaption(string? caption)
    {
        if (string.IsNullOrWhiteSpace(caption))
        {
            return null;
        }

        var text = caption.Trim();
        const int maxLength = 4096;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string BuildMediaPreview(string kind, string fileName) =>
        kind switch
        {
            MessageKinds.Image => Loc.T("rs_208", "Фото"),
            MessageKinds.Voice => Loc.T("rs_197", "Голосовое сообщение"),
            MessageKinds.VideoCircle => Loc.T("rs_209", "Видеокружок"),
            _ => fileName
        };

    public async Task NotifyActivityAsync(string recipientId, string activity, string recipientUsername = "")
    {
        if (!_session.ShowTypingStatus)
        {
            return;
        }

        try
        {
            await _chatService.SendTypingAsync(recipientId, activity, recipientUsername);
        }
        catch
        {
            // Индикатор набора текста не критичен для доставки сообщений.
        }
    }

    public async Task ShutdownAsync()
    {
        _activeChat = null;
        _started = false;
#if ANDROID
        try
        {
            HomeWidgetUpdater.Clear();
        }
        catch
        {
            // ignore
        }
#endif
        try
        {
            await _localStore.FlushAsync();
        }
        catch
        {
            // Ошибка сброса кэша не должна мешать выходу.
        }
        try
        {
            AppServices.Get<DeviceSyncService>().Stop();
        }
        catch
        {
            // Сервис синхронизации мог не успеть зарегистрироваться.
        }
        try
        {
            AppServices.Get<MediaUploadQueueService>().Stop();
        }
        catch
        {
            // ignore
        }
        try
        {
            AppServices.Get<NtfyPushService>().Stop();
        }
        catch
        {
            // ignore
        }
        try
        {
            // При выходе из аккаунта отложенные действия из уведомлений больше не нужны.
            await MessageNotificationActionService.ClearPendingIfAvailableAsync();
        }
        catch
        {
            // ignore
        }

        CancellationTokenSource? cts;
        lock (_reconnectSync)
        {
            cts = _reconnectCts;
            _reconnectCts = null;
            _reconnectTask = null;
        }

        cts?.Cancel();
        cts?.Dispose();

        await _chatService.DisconnectAsync();
    }

    /// <summary>
    /// Обрабатывает одно событие журнала синхронизации устройств:
    /// входящее (чужое сообщение/обновление) или исходящее (self-copy).
    /// Ошибки отдельного события не прерывают синхронизацию.
    /// </summary>
    internal async Task ProcessSyncEventAsync(SyncEventDto evt)
    {
        if (evt is null || string.IsNullOrWhiteSpace(evt.Payload))
        {
            return;
        }

        try
        {
            if (string.Equals(evt.Kind, SyncEventKinds.Incoming, StringComparison.OrdinalIgnoreCase))
            {
                var envelope = ChatJson.Deserialize<EncryptedEnvelope>(evt.Payload);
                if (envelope is null)
                {
                    return;
                }

                await ProcessEnvelopeAsync(envelope);
                return;
            }

            if (string.Equals(evt.Kind, SyncEventKinds.Outgoing, StringComparison.OrdinalIgnoreCase))
            {
                await ProcessOutgoingSyncEventAsync(evt);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Step($"chat:sync-event {ex.GetType().Name}");
        }
    }

    private async Task ProcessOutgoingSyncEventAsync(SyncEventDto evt)
    {
        var user = _session.User;
        var identity = _session.Identity;
        if (user is null || identity is null || !_session.IsAuthenticated)
        {
            return;
        }

        var selfCopy = ChatJson.Deserialize<EncryptedEnvelope>(evt.Payload);
        if (selfCopy is null)
        {
            return;
        }

        // Self-copy всегда адресована самому отправителю на всех его устройствах.
        if (!string.Equals(selfCopy.SenderId, user.Id, StringComparison.Ordinal) ||
            !string.Equals(selfCopy.RecipientId, user.Id, StringComparison.Ordinal) ||
            !string.Equals(selfCopy.SenderUsername, user.Username, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(selfCopy.RecipientUsername, user.Username, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        MessagePayload payload;
        try
        {
            payload = MessageCrypto.DecryptPayload(
                selfCopy,
                identity.EncryptionPrivateKey,
                identity.SigningPublicKey);
        }
        catch (CryptographicException)
        {
            CrashLog.Security("sync", "self_copy_decrypt_failed");
            return;
        }

        var peerUsername = (payload.SyncPeerUsername ?? string.Empty).Trim();
        var peerUserId = (payload.SyncPeerUserId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(peerUsername) || string.IsNullOrWhiteSpace(peerUserId))
        {
            return;
        }

        if (string.Equals(peerUserId, user.Id, StringComparison.Ordinal) ||
            string.Equals(peerUsername, user.Username, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(peerUsername, SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var kind = payload.Kind switch
        {
            MessageKinds.Image => MessageKinds.Image,
            MessageKinds.File => MessageKinds.File,
            MessageKinds.Voice => MessageKinds.Voice,
            MessageKinds.VideoCircle => MessageKinds.VideoCircle,
            MessageKinds.Sticker => MessageKinds.Sticker,
            MessageKinds.Poll => MessageKinds.Poll,
            MessageKinds.PollVote => MessageKinds.PollVote,
            _ => MessageKinds.Text
        };

        MediaAttachment? media = null;
        if (!IsTextLike(kind))
        {
            media = payload.Media;
            if (media is null || !IsValidMedia(media))
            {
                CrashLog.Security("sync", "self_copy_media_validation_rejected");
                return;
            }

            media.FileName = SanitizeFileName(media.FileName);
        }

        var conversation = await _localStore.GetConversationAsync(peerUsername);
        if (conversation is null)
        {
            try
            {
                var profile = await _apiClient.GetUserAsync(
                    _session.ServerUrl,
                    _session.Token!,
                    peerUsername);
                if (profile is not null &&
                    string.Equals(profile.Id, peerUserId, StringComparison.Ordinal))
                {
                    conversation = await _localStore.AddOrUpdateContactAsync(profile);
                    ConversationsChanged?.Invoke();
                }
            }
            catch
            {
                // Профиль не получен — создадим минимальную запись ниже.
            }

            if (conversation is null)
            {
                conversation = await _localStore.AddOrUpdateContactAsync(new UserProfileDto
                {
                    Id = peerUserId,
                    Username = peerUsername,
                    EncryptionPublicKey = string.Empty,
                    SigningPublicKey = string.Empty,
                    Fingerprint = string.Empty,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                ConversationsChanged?.Invoke();
            }
        }

        var message = new StoredMessage
        {
            Id = selfCopy.Id,
            Text = IsTextLike(kind)
                ? payload.Text
                : BuildMediaPreview(kind, media!.FileName),
            Caption = IsTextLike(kind) ? null : NormalizeCaption(payload.Caption),
            SentAtUnixMs = selfCopy.SentAtUnixMs,
            ExpireAtUnixMs = selfCopy.ExpireAtUnixMs ?? 0,
            IsMine = true,
            Status = "Отправлено",
            DeliveryStatus = "Отправлено",
            Kind = kind,
            MediaId = media?.Id ?? string.Empty,
            FileName = media?.FileName ?? string.Empty,
            ContentType = media?.ContentType ?? string.Empty,
            MediaSize = media?.Size ?? 0,
            MediaKey = media?.Key ?? string.Empty,
            MediaNonce = media?.Nonce ?? string.Empty,
            MediaTag = media?.Tag ?? string.Empty,
            MediaWidth = media?.Width ?? 0,
            MediaHeight = media?.Height ?? 0,
            MediaDurationMs = media?.DurationMs ?? 0,
            ThumbnailBase64 = payload.IsOnce ? null : media?.ThumbnailBase64,
            ThumbnailContentType = payload.IsOnce ? null : media?.ThumbnailContentType,
            MediaDownloaded = false,
            SenderUsername = user.Username,
            SenderAvatarBase64 = _session.AvatarBase64,
            IsPinned = payload.IsPinned,
            IsForwarded = payload.IsForwarded,
            ForwardedFrom = string.IsNullOrWhiteSpace(payload.ForwardedFrom) ? null : payload.ForwardedFrom,
            ReplyToMessageId = payload.ReplyToMessageId,
            ReplyToText = payload.ReplyToText,
            ReplyToFileName = payload.ReplyToFileName,
            ReplyToSender = string.IsNullOrWhiteSpace(payload.ReplyToMessageId) ? null : payload.ReplyToSender,
            AlbumId = string.IsNullOrWhiteSpace(payload.AlbumId) ? null : payload.AlbumId,
            AlbumIndex = payload.AlbumIndex,
            AlbumCount = payload.AlbumCount,
            IsOnce = payload.IsOnce,
            ReactionsJson = payload.Reactions is null or { Count: 0 }
                ? string.Empty
                : JsonSerializer.Serialize(payload.Reactions)
        };

        var existing = await _localStore.GetMessageAsync(conversation.Username, selfCopy.Id);
        if (existing is not null)
        {
            // Сообщение уже есть на этом устройстве — применяем только изменения
            // состояния/текста, без повторного добавления и уведомления.
            var stateChanged = await _localStore.UpdateMessageStateAsync(
                conversation.Username,
                selfCopy.Id,
                payload.IsPinned,
                payload.Reactions);
            var textChanged = !string.Equals(existing.Text, message.Text, StringComparison.Ordinal);
            if (textChanged)
            {
                await _localStore.ApplyRemoteEditAsync(
                    conversation.Username,
                    selfCopy.Id,
                    message.Text);
            }

            if (stateChanged || textChanged)
            {
                var updated = await _localStore.GetMessageAsync(conversation.Username, selfCopy.Id);
                if (updated is not null)
                {
                    MessageAdded?.Invoke(updated, conversation.Username);
                    ConversationsChanged?.Invoke();
                }
            }
            return;
        }

        if (await _localStore.AddMessageAsync(
                conversation.Username,
                message,
                incrementUnread: false))
        {
            MessageAdded?.Invoke(message, conversation.Username);
            ConversationsChanged?.Invoke();

            if (!IsTextLike(kind) && !string.IsNullOrWhiteSpace(message.MediaId))
            {
                _ = EnsureMediaAsync(conversation.Username, message.Id);
            }
        }
    }

    private async Task ProcessEnvelopeAsync(EncryptedEnvelope envelope)
    {
        try
        {
            var user = _session.User;
            var identity = _session.Identity;
            if (user is null || identity is null || !_session.IsAuthenticated)
            {
                return;
            }

            if (!string.Equals(envelope.RecipientId, user.Id, StringComparison.Ordinal) ||
                !string.Equals(envelope.RecipientUsername, user.Username, StringComparison.Ordinal))
            {
                return;
            }

            var conversation = await _localStore.GetConversationAsync(envelope.SenderUsername);
            if (_session.IsBlocked(envelope.SenderUsername) ||
                (_session.AcceptOnlyFromContacts && conversation is null))
            {
                try
                {
                    await _chatService.AckAsync(new[] { envelope.Id });
                }
                catch
                {
                    // Конверт сбросится при следующем подключении.
                }

                return;
            }

            UserProfileDto? fetchedProfile = null;

            // Всегда загружаем актуальный профиль отправителя — иначе аватар,
            // ник и статус собеседника не обновится после первого контакта.
            var profile = await _apiClient.GetUserAsync(
                _session.ServerUrl,
                _session.Token!,
                envelope.SenderUsername);

            if (!string.Equals(profile.Id, envelope.SenderId, StringComparison.Ordinal))
            {
                Error?.Invoke("Сервер вернул неверный профиль отправителя.");
                return;
            }

            fetchedProfile = profile;

            // TOFU: подпись проверяется ЗАКРЕПЛЁННЫМ локально ключом.
            // Ключ из свежего профиля сервера не имеет права заменять его молча.
            var pinnedKey = conversation?.SigningPublicKey ?? string.Empty;
            MessagePayload payload;
            try
            {
                payload = MessageCrypto.DecryptPayload(
                    envelope,
                    identity.EncryptionPrivateKey,
                    pinnedKey);
            }
            catch (CryptographicException)
            {
                var newKey = fetchedProfile.SigningPublicKey;

                // Первый контакт: закреплённого ключа ещё нет — принимаем ключ сервера.
                if (string.IsNullOrEmpty(pinnedKey))
                {
                    try
                    {
                        payload = MessageCrypto.DecryptPayload(
                            envelope,
                            identity.EncryptionPrivateKey,
                            newKey);
                    }
                    catch (CryptographicException)
                    {
                        CrashLog.Security("e2e", "signature_or_decrypt_failed");
                        Error?.Invoke(
                            "Не удалось проверить подпись входящего сообщения. Сообщение отклонено.");
                        return;
                    }
                }
                else
                {
                    // Сообщение должно быть подписано НОВЫМ ключом, иначе это подмена.
                    var signedByNewKey = true;
                    try
                    {
                        MessageCrypto.DecryptPayload(
                            envelope,
                            identity.EncryptionPrivateKey,
                            newKey);
                    }
                    catch (CryptographicException)
                    {
                        signedByNewKey = false;
                    }

                    if (!signedByNewKey)
                    {
                        CrashLog.Security("e2e", "signature_invalid_after_key_change");
                        Error?.Invoke(
                            "Не удалось проверить подпись входящего сообщения. Сообщение отклонено.");
                        return;
                    }

                    // Ключ действительно сменился. Помечаем и НЕ сохраняем сообщение,
                    // НЕ шлём ACK — конверт останется на сервере до подтверждения.
                    await _localStore.MarkKeysChangedAsync(envelope.SenderUsername);
                    CrashLog.Security("e2e", "contact_key_changed");
                    Error?.Invoke(
                        "Ключ контакта изменился. Сверьте отпечаток с собеседником, " +
                        "затем подтвердите его в чате. Сообщение пока не показывается.");
                    return;
                }
            }

            var kind = payload.Kind switch
            {
                MessageKinds.Image => MessageKinds.Image,
                MessageKinds.File => MessageKinds.File,
                MessageKinds.Voice => MessageKinds.Voice,
                MessageKinds.VideoCircle => MessageKinds.VideoCircle,
                MessageKinds.Sticker => MessageKinds.Sticker,
                MessageKinds.Poll => MessageKinds.Poll,
                MessageKinds.PollVote => MessageKinds.PollVote,
                _ => MessageKinds.Text
            };

            MediaAttachment? media = null;
            if (!IsTextLike(kind))
            {
                media = payload.Media;
                if (media is null || !IsValidMedia(media))
                {
                    CrashLog.Security("media", "incoming_media_validation_rejected");
                    Error?.Invoke("Получено сообщение с некорректным вложением. Оно отклонено.");
                    return;
                }

                media.FileName = SanitizeFileName(media.FileName);
                if (AttachmentSafety.IsDangerous(media.FileName, media.ContentType, out var dangerReason))
                {
                    CrashLog.Security("media", $"incoming_dangerous_attachment reason={dangerReason}");
                }
            }

            conversation = fetchedProfile is null
                ? conversation!
                : await _localStore.AddOrUpdateContactAsync(fetchedProfile);
            if (fetchedProfile is not null)
            {
                ConversationsChanged?.Invoke();
            }

            var message = new StoredMessage
            {
                Id = envelope.Id,
                Text = IsTextLike(kind)
                    ? payload.Text
                    : BuildMediaPreview(kind, media!.FileName),
                Caption = IsTextLike(kind) ? null : NormalizeCaption(payload.Caption),
                SentAtUnixMs = envelope.SentAtUnixMs,
                ExpireAtUnixMs = envelope.ExpireAtUnixMs ?? 0,
                IsMine = false,
                Status = "Получено",
                Kind = kind,
                MediaId = media?.Id ?? string.Empty,
                FileName = media?.FileName ?? string.Empty,
                ContentType = media?.ContentType ?? string.Empty,
                MediaSize = media?.Size ?? 0,
                MediaKey = media?.Key ?? string.Empty,
                MediaNonce = media?.Nonce ?? string.Empty,
                MediaTag = media?.Tag ?? string.Empty,
                MediaWidth = media?.Width ?? 0,
                MediaHeight = media?.Height ?? 0,
                MediaDurationMs = media?.DurationMs ?? 0,
                ThumbnailBase64 = payload.IsOnce ? null : media?.ThumbnailBase64,
                ThumbnailContentType = payload.IsOnce ? null : media?.ThumbnailContentType,
                MediaDownloaded = false,
                SenderUsername = envelope.SenderUsername,
                SenderAvatarBase64 = fetchedProfile?.AvatarBase64,
                IsPinned = payload.IsPinned,
                IsForwarded = payload.IsForwarded,
                ForwardedFrom = string.IsNullOrWhiteSpace(payload.ForwardedFrom) ? null : payload.ForwardedFrom,
                ReplyToMessageId = payload.ReplyToMessageId,
                ReplyToText = payload.ReplyToText,
                ReplyToFileName = payload.ReplyToFileName,
                ReplyToSender = string.IsNullOrWhiteSpace(payload.ReplyToMessageId) ? null : payload.ReplyToSender,
                AlbumId = string.IsNullOrWhiteSpace(payload.AlbumId) ? null : payload.AlbumId,
                AlbumIndex = payload.AlbumIndex,
                AlbumCount = payload.AlbumCount,
                IsOnce = payload.IsOnce,
                ReactionsJson = payload.Reactions is null or { Count: 0 }
                    ? string.Empty
                    : JsonSerializer.Serialize(payload.Reactions)
            };

            var shouldIncrement =
                !string.Equals(_activeChat, conversation.Username, StringComparison.OrdinalIgnoreCase);

            var existing = await _localStore.GetMessageAsync(conversation.Username, envelope.Id);
            if (existing is not null)
            {
                // Сообщение уже есть — это обновление состояния (закрепление/реакции/правка).
                var stateChanged = await _localStore.UpdateMessageStateAsync(
                    conversation.Username,
                    envelope.Id,
                    payload.IsPinned,
                    payload.Reactions);
                var textChanged = !string.Equals(existing.Text, message.Text, StringComparison.Ordinal);
                if (textChanged)
                {
                    await _localStore.ApplyRemoteEditAsync(
                        conversation.Username,
                        envelope.Id,
                        message.Text);
                }

                if (stateChanged || textChanged)
                {
                    var updated = await _localStore.GetMessageAsync(conversation.Username, envelope.Id);
                    if (updated is not null)
                    {
                        MessageAdded?.Invoke(updated, conversation.Username);
                        ConversationsChanged?.Invoke();
                    }
                }

                try
                {
                    await _chatService.AckAsync(new[] { envelope.Id });
                }
                catch
                {
                    // Повторная доставка будет обработана при следующем подключении.
                }

                return;
            }

            if (await _localStore.AddMessageAsync(
                    conversation.Username,
                    message,
                    shouldIncrement))
            {
                MessageAdded?.Invoke(message, conversation.Username);
                ConversationsChanged?.Invoke();

                if (!message.IsMine)
                {
                    IncomingMessage?.Invoke(message, conversation.Username);
                }
            }

            try
            {
                await _chatService.AckAsync(new[] { envelope.Id });
            }
            catch
            {
                // Повторная доставка будет обработана при следующем подключении.
            }

            if (!shouldIncrement)
            {
                await _localStore.MarkReadAsync(conversation.Username);
                await SendReadReceiptsAsync(conversation.Username);
                await PublishReadCursorSafeAsync(conversation.Username);
            }

            if (!IsTextLike(kind))
            {
                _ = EnsureMediaAsync(conversation.Username, message.Id);
            }
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Ошибка обработки входящего сообщения: {ex.Message}");
        }
    }

    private async Task PublishReadCursorSafeAsync(string username)
    {
        try
        {
            var lastMessageId = await _localStore.GetLastMessageIdAsync(username);
            if (!string.IsNullOrWhiteSpace(lastMessageId))
            {
                _ = AppServices.Get<DeviceSyncService>()
                    .PublishReadCursorAsync(username, lastMessageId);
            }
        }
        catch
        {
            // Синхронизация курсора не должна ломать открытие чата.
        }
    }

    private async Task SendReadReceiptsAsync(string username)
    {
        var ids = await _localStore.MarkIncomingReadAsync(username);
        if (ids.Count == 0 || _session.HideReadReceipts)
        {
            return;
        }

        try
        {
            await _chatService.ReadMessagesAsync(ids);
        }
        catch
        {
            // Отметка о прочтении не критична: статус отправителя просто не обновится.
        }
    }

    private async Task UpdateStatusAsync(IEnumerable<string> ids, string status)
    {
        var idArray = ids as string[] ?? ids.ToArray();
        var changed = await _localStore.UpdateStatusAsync(idArray, status);
        foreach (var id in idArray)
        {
            MessageStatusChanged?.Invoke(id, status);
        }

        if (changed.Count > 0)
        {
            ConversationsChanged?.Invoke();
        }
    }

    private async Task SetStatusAsync(IEnumerable<string> ids, string status)
    {
        var idArray = ids as string[] ?? ids.ToArray();
        await _localStore.UpdateStatusAsync(idArray, status);
        foreach (var id in idArray)
        {
            MessageStatusChanged?.Invoke(id, status);
        }
    }

    private UserProfileDto RequireUser()
    {
        if (!_session.IsAuthenticated || _session.User is null)
        {
            throw new InvalidOperationException("Нет активной сессии.");
        }

        return _session.User;
    }
}
