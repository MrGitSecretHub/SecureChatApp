using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Hubs;

[Authorize]
public sealed class ChatHub : Hub
{
    private const int MaxEnvelopeBytes = 100_000;
    private readonly ChatRepository _repository;
    private readonly SpaceRepository _spaces;
    private readonly EnvelopeRouter _router;
    private readonly PresenceTracker _presence;
    private readonly PushNotificationService _push;
    private readonly TcpSessionRegistry _tcpSessions;
    private readonly ILogger<ChatHub> _logger;
    private readonly SessionValidator? _sessionValidator;
    private readonly LiveConnectionRegistry? _live;
    private readonly DeviceSyncRepository _syncEvents;

    public ChatHub(
        ChatRepository repository,
        SpaceRepository spaces,
        EnvelopeRouter router,
        PresenceTracker presence,
        PushNotificationService push,
        TcpSessionRegistry tcpSessions,
        ILogger<ChatHub> logger,
        SessionValidator? sessionValidator = null,
        LiveConnectionRegistry? liveConnections = null,
        DeviceSyncRepository? deviceSync = null)
    {
        _repository = repository;
        _spaces = spaces;
        _router = router;
        _presence = presence;
        _push = push;
        _tcpSessions = tcpSessions;
        _logger = logger;
        _sessionValidator = sessionValidator;
        _live = liveConnections;
        _syncEvents = deviceSync ?? new DeviceSyncRepository(
            repository.ConnectionString,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeviceSyncRepository>.Instance);
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId))
        {
            Context.Abort();
            return;
        }

        var user = await _repository.GetUserByIdAsync(userId);
        if (user is null)
        {
            Context.Abort();
            return;
        }

        if (await _repository.IsUserBannedAsync(userId))
        {
            _logger.LogWarning("Забаненный пользователь {UserId} попытался подключиться", userId);
            Context.Abort();
            return;
        }

        // Дополнительная проверка серверной сессии (sid) на этапе подключения:
        // отозванная сессия не должна открывать SignalR-соединение.
        var sessionId = JwtClaims.GetSessionId(Context.User);
        if (_sessionValidator is not null)
        {
            var validation = await _sessionValidator.ValidateAsync(
                Context.User, Context.ConnectionAborted);
            if (!validation.IsValid)
            {
                _logger.LogWarning(
                    "SignalR-подключение отклонено: {Reason} ({UserId})",
                    validation.Error, userId);
                Context.Abort();
                return;
            }

            sessionId = validation.SessionId;
        }

        if (_live is not null &&
            !_live.RegisterSignalR(userId, sessionId, Context.ConnectionId, () => Context.Abort()))
        {
            return;
        }

        _presence.Connect(userId, Context.ConnectionId);
        await _repository.TouchLastSeenAsync(userId);

        // Добавляем пользователя во все группы его пространств, чтобы
        // приглашённые участники получали сообщения в реальном времени.
        var mySpaces = await _spaces.ListMemberSpacesAsync(userId);
        foreach (var space in mySpaces)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"space:{space.Id}");
        }

        var pending = await _repository.GetPendingAsync(userId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var item in pending)
        {
            try
            {
                var envelope = ChatJson.Deserialize<EncryptedEnvelope>(item.Json);
                if (envelope.ExpireAtUnixMs.HasValue && envelope.ExpireAtUnixMs.Value <= now)
                {
                    continue; // просрочено — не доставляем
                }
                await Clients.Caller.SendAsync("ReceiveEnvelope", envelope);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Повреждённый конверт {MessageId} пропущен", item.Id);
            }
        }

        // Удаления, не доставленные, пока пользователь был офлайн (в том числе
        // просмотр одноразовых сообщений): отправляем и ждём подтверждения.
        var pendingDeletions = await _repository.GetPendingMessageDeletionsAsync(userId);
        foreach (var deletedId in pendingDeletions)
        {
            await Clients.Caller.SendAsync("PrivateMessageDeleted", deletedId);
        }

        _logger.LogInformation(
            "Пользователь {Username} подключён, недоставленных сообщений: {Count}, удалений: {Deletions}",
            user.Username,
            pending.Count,
            pendingDeletions.Count);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _live?.UnregisterSignalR(Context.ConnectionId);
        var userId = Context.UserIdentifier;
        if (!string.IsNullOrEmpty(userId))
        {
            _presence.Disconnect(userId, Context.ConnectionId);
            await _repository.TouchLastSeenAsync(userId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Доставляет кадр активным TCP-сессиям пользователя.</summary>
    private async Task SendTcpAsync(string userId, SecureChat.Server.Services.TcpFrame frame)
    {
        foreach (var session in _tcpSessions.Get(userId))
        {
            try
            {
                await session.WriteAsync(frame, Context.ConnectionAborted);
            }
            catch
            {
                // Сессия может закрыться — она будет удалена своим read-loop.
            }
        }
    }

    /// <summary>
    /// Сохраняет событие удаления для обоих адресатов и доставляет его сразу
    /// по SignalR и TCP. Если пользователь офлайн, событие отправится при подключении.
    /// </summary>
    private async Task QueueAndNotifyPrivateMessageDeletedAsync(string messageId, params string[] userIds)
    {
        var targets = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        try
        {
            await _repository.QueuePendingMessageDeletionsAsync(targets, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось сохранить отложенное удаление {MessageId}", messageId);
        }

        var frame = new SecureChat.Server.Services.TcpFrame
        {
            Type = TcpEvents.PrivateMessageDeleted,
            Message = messageId
        };
        foreach (var userId in targets)
        {
            try
            {
                await Clients.User(userId).SendAsync("PrivateMessageDeleted", messageId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось отправить удаление {MessageId} пользователю {UserId}", messageId, userId);
            }

            await SendTcpAsync(userId, frame);
        }
    }

    /// <summary>Устаревший вызов без самокопии: пишем только входящее событие получателю.</summary>
    public Task<SendEnvelopeResult> SendEnvelope(EncryptedEnvelope envelope) =>
        SendEnvelopeCoreAsync(envelope, null);

    /// <summary>
    /// Отправка с самокопией для остальных устройств отправителя. Самокопия
    /// проверяется до маршрутизации/сохранения внешнего конверта.
    /// </summary>
    public Task<SendEnvelopeResult> SendEnvelopeWithSync(
        EncryptedEnvelope envelope,
        EncryptedEnvelope? selfCopy) =>
        SendEnvelopeCoreAsync(envelope, selfCopy);

    private async Task<SendEnvelopeResult> SendEnvelopeCoreAsync(
        EncryptedEnvelope envelope,
        EncryptedEnvelope? selfCopy)
    {
        var principal = Context.User ?? new ClaimsPrincipal(new ClaimsIdentity());
        var senderId = Context.UserIdentifier ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

        string? selfCopyPayload = null;
        if (selfCopy is not null)
        {
            if (string.IsNullOrEmpty(senderId))
            {
                return Fail("Сессия не авторизована.");
            }

            var sender = await _repository.GetUserByIdAsync(senderId);
            if (sender is null)
            {
                return Fail("Пользователь не найден.");
            }

            // Проверяем самокопию до принятия внешнего конверта, чтобы не
            // сохранить сообщение частично.
            var validation = DeviceSyncValidator.ValidateSelfCopy(envelope, selfCopy, sender);
            if (!validation.IsValid)
            {
                return Fail(validation.Error ?? "Некорректная самокопия сообщения.");
            }

            selfCopyPayload = validation.SerializedPayload;
        }

        var route = await _router.RouteAsync(envelope, principal);

        if (!route.Accepted)
        {
            return Fail(route.Error ?? "Сообщение отклонено.");
        }

        // Журнал синхронизации пишем best-effort: сбой записи не должен
        // отменять уже принятое и сохранённое сообщение.
        try
        {
            await _syncEvents.AddEventAsync(
                route.RecipientUserId!,
                envelope.Id,
                SyncEventKinds.Incoming,
                ChatJson.Serialize(envelope));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Не удалось записать входящее событие синхронизации {EventId}", envelope.Id);
        }

        var outgoingAdded = false;
        if (selfCopy is not null && selfCopyPayload is not null && !string.IsNullOrEmpty(senderId))
        {
            try
            {
                await _syncEvents.AddEventAsync(
                    senderId,
                    selfCopy.Id,
                    SyncEventKinds.Outgoing,
                    selfCopyPayload);
                outgoingAdded = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "Не удалось записать исходящее событие синхронизации {EventId}", selfCopy.Id);
            }
        }

        await Clients.User(route.RecipientUserId!).SendAsync("ReceiveEnvelope", route.Envelope);

        // Получатель может быть в TCP-режиме: доставляем и туда.
        await SendTcpAsync(route.RecipientUserId!, new SecureChat.Server.Services.TcpFrame
        {
            Type = "message",
            Envelope = route.Envelope
        });

        // Подтверждаем отправку до push: очередь ntfy не должна влиять
        // на задержку сообщения.
        await Clients.Caller.SendAsync(
            "EnvelopeAccepted",
            envelope.Id,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        if (outgoingAdded && !string.IsNullOrEmpty(senderId))
        {
            await NotifySyncAvailableAsync(senderId);
        }

        var recipient = await _repository.GetUserByIdAsync(route.RecipientUserId!);
        var senderName = Context.User?.Identity?.Name ?? "SecureChat";
        if (!string.IsNullOrEmpty(recipient?.PushTopic))
            await _push.NotifyAsync(recipient.PushTopic, senderName);

        return new SendEnvelopeResult { Accepted = true };
    }

    /// <summary>Best-effort уведомляет все устройства отправителя о новом событии журнала.</summary>
    private async Task NotifySyncAvailableAsync(string userId)
    {
        try
        {
            await Clients.User(userId).SendAsync(
                DeviceSyncValidator.SyncAvailableSignalREvent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Не удалось отправить SyncAvailable по SignalR пользователю {UserId}", userId);
        }

        await SendTcpAsync(userId, new SecureChat.Server.Services.TcpFrame
        {
            Type = TcpSessionRegistry.SyncAvailableFrameType
        });
    }

    public async Task<int> AckMessages(string[] messageIds)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || messageIds is null || messageIds.Length == 0)
        {
            return 0;
        }

        var delivered = await _repository.MarkDeliveredAsync(userId, messageIds);
        foreach (var group in delivered.GroupBy(item => item.SenderId))
        {
            await Clients.User(group.Key).SendAsync(
                "MessagesDelivered",
                group.Select(item => item.Id).ToArray());
        }

        return delivered.Count;
    }

    public async Task ReadMessages(string[] messageIds)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || messageIds is null || messageIds.Length == 0)
        {
            return;
        }

        var messages = await _repository.GetRecipientMessagesAsync(userId, messageIds);
        foreach (var group in messages.GroupBy(item => item.SenderId))
        {
            await Clients.User(group.Key).SendAsync(
                "MessagesRead",
                group.Select(item => item.Id).ToArray());
        }
    }

    public async Task Typing(string recipientId, string activity = "typing")
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(recipientId))
        {
            return;
        }

        var sender = await _repository.GetUserByIdAsync(userId);
        if (sender is null)
        {
            return;
        }

        // Ограничиваем допустимые типы активности, чтобы клиент не мог прислать произвольный текст.
        var allowed = new[] { "typing", "uploading_photo", "uploading_video", "recording_voice", "recording_video", "seen" };
        if (!allowed.Contains(activity, StringComparer.OrdinalIgnoreCase)) activity = "typing";
        await Clients.User(recipientId).SendAsync("Typing", sender.Username, activity);
    }

    public Task SetPresenceHidden(bool hidden)
    {
        var userId = Context.UserIdentifier;
        if (!string.IsNullOrEmpty(userId))
        {
            _presence.SetHidden(userId, hidden);
        }

        return Task.CompletedTask;
    }

    // ============================================================
    // ПРОСТРАНСТВА: ГРУППЫ, КАНАЛЫ, СООБЩЕСТВА, ФОРУМЫ
    // ============================================================

    public async Task<List<SpaceDto>> ListSpaces()
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId))
        {
            return new List<SpaceDto>();
        }

        return await _spaces.ListForUserAsync(userId);
    }

    public async Task<SpaceDto?> CreateSpace(CreateSpaceRequest request)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(request.Name))
        {
            return null;
        }

        var type = request.Type is SpaceTypes.Channel or SpaceTypes.Community or SpaceTypes.Forum
            ? request.Type
            : SpaceTypes.Group;

        if (!Guid.TryParse(request.SpaceId, out _))
        {
            return null;
        }

        if (!request.KeyEnvelopes.TryGetValue(userId, out var ownerEnvelope) ||
            !IsValidKeyEnvelope(ownerEnvelope))
        {
            _logger.LogWarning("Отсутствует конверт ключа создателя {UserId}", userId);
            return null;
        }

        var owner = await _repository.GetUserByIdAsync(userId);
        if (owner is null)
        {
            return null;
        }

        var space = await _spaces.CreateAsync(
            userId,
            owner.Username,
            new CreateSpaceRequest
            {
                Name = request.Name,
                Type = type,
                Description = request.Description,
                IsPublic = request.IsPublic,
                IsHidden = request.IsHidden,
                Members = request.Members,
                SpaceId = request.SpaceId,
                KeyEnvelopes = request.KeyEnvelopes
            });

        // Сервер не создаёт и не знает ключ: только хранит уже зашифрованные
        // клиентом конверты.
        await _spaces.SaveSpaceKeyAsync(space.Id, userId, ownerEnvelope);

        // Ключ получают только реальные участники. Публичность пространства
        // не означает доступ к его шифрованию — иначе любой пользователь мог бы
        // расшифровать чужую переписку, получив конверт по GUID пространства.
        foreach (var member in request.Members.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(member) || string.Equals(member, userId, StringComparison.Ordinal))
            {
                continue;
            }

            var invited = await _repository.GetUserByUsernameAsync(member);
            if (invited is null)
            {
                continue;
            }

            // В каналах, сообществах и форумах обычные участники только читают;
            // право публиковать выдаёт владелец/админ отдельно.
            var canPost = type == SpaceTypes.Group;
            await _spaces.AddMemberAsync(space.Id, invited.Id, SpaceRoles.Member, canPost: canPost);
            if (request.KeyEnvelopes.TryGetValue(invited.Id, out var invitedEnvelope) &&
                IsValidKeyEnvelope(invitedEnvelope))
            {
                await _spaces.SaveSpaceKeyAsync(space.Id, invited.Id, invitedEnvelope);
            }
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, $"space:{space.Id}");
        return space;
    }

    private static bool IsValidKeyEnvelope(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 16_384)
        {
            return false;
        }

        try
        {
            var envelope = ChatJson.Deserialize<SpaceKeyEnvelope>(json);
            return envelope is not null &&
                !string.IsNullOrWhiteSpace(envelope.EphemeralPublicKey) &&
                !string.IsNullOrWhiteSpace(envelope.Nonce) &&
                !string.IsNullOrWhiteSpace(envelope.Tag) &&
                !string.IsNullOrWhiteSpace(envelope.Ciphertext);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public async Task<SpaceKeyEnvelope?> GetSpaceKey(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return null;
        }

        if (!await _spaces.IsMemberAsync(spaceId, userId))
        {
            return null;
        }

        var envelope = await _spaces.GetSpaceKeyAsync(spaceId, userId);
        if (envelope is null)
        {
            return null;
        }

        try
        {
            return ChatJson.Deserialize<SpaceKeyEnvelope>(envelope);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Приглашает пользователя в пространство (только владелец или админ).
    /// Добавляет участника; ключ пространства клиент передаёт отдельно
    /// через SaveSpaceMemberKey — сервер сохраняет конверт, не зная ключа.
    /// </summary>
    public async Task<InviteSpaceMemberResult> InviteSpaceMember(string spaceId, string targetUserId)
    {
        var requesterId = Context.UserIdentifier;
        var result = new InviteSpaceMemberResult();

        if (string.IsNullOrEmpty(requesterId) ||
            string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(targetUserId))
        {
            result.Error = "error";
            return result;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        if (space is null)
        {
            result.Error = "space_not_found";
            return result;
        }

        if (!IsAdmin(space.MyRole))
        {
            result.Error = "no_rights";
            return result;
        }

        var invited = await _repository.GetUserByIdAsync(targetUserId);
        if (invited is null)
        {
            result.Error = "user_not_found";
            return result;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        if (members.Any(item => string.Equals(item.UserId, invited.Id, StringComparison.Ordinal)))
        {
            result.Error = "already_member";
            return result;
        }

        // Как при создании: писать могут только в группах; в канал/форум/сообщество
        // приглашённый приходит читателем, право даёт админ.
        var added = await _spaces.AddMemberAsync(
            spaceId,
            invited.Id,
            SpaceRoles.Member,
            canPost: string.Equals(space.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase));
        if (!added)
        {
            result.Error = "error";
            return result;
        }

        foreach (var connectionId in _presence.GetConnections(invited.Id))
        {
            await Groups.AddToGroupAsync(connectionId, $"space:{spaceId}");
        }

        result.Success = true;
        result.UserId = invited.Id;
        result.Username = invited.Username;

        // В реальном времени сообщаем приглашённому о новом пространстве,
        // чтобы его клиент подтянул участие в SignalR-группе.
        try
        {
            var invitedSpace = await _spaces.GetAsync(spaceId, invited.Id) ?? space;
            await Clients.User(invited.Id).SendAsync("SpaceAdded", invitedSpace);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось уведомить {UserId} о пространстве {SpaceId}", invited.Id, spaceId);
        }

        return result;
    }

    /// <summary>Сохраняет «конверт» с ключом пространства для участника (шифрует клиент).</summary>
    /// <summary>Участник без ключа просит группу прислать его ещё раз.</summary>
    /// <summary>Список участников, которым ещё не выдан ключ пространства.</summary>
    public async Task<List<string>> GetSpaceMembersWithoutKey(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return new List<string>();
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return new List<string>();
        }

        var keys = await _spaces.GetSpaceKeysAsync(spaceId);
        var members = await _spaces.GetMembersAsync(spaceId);
        return members.Where(m => !keys.ContainsKey(m.UserId)).Select(m => m.UserId).ToList();
    }

    /// <summary>Пакетная выдача ключа (только админ/владелец).</summary>
    public async Task<bool> SaveSpaceMemberKeys(string spaceId, Dictionary<string, string> envelopes)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) || envelopes.Count == 0)
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return false;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        var valid = members.Select(m => m.UserId).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in envelopes)
        {
            if (!valid.Contains(pair.Key) || pair.Value.Length > 64 * 1024) continue;
            await _spaces.SaveSpaceKeyAsync(spaceId, pair.Key, pair.Value);
        }
        return true;
    }

    public async Task<bool> RequestSpaceKey(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || string.IsNullOrEmpty(space.MyRole))
        {
            return false;
        }

        var key = await _spaces.GetSpaceKeyAsync(spaceId, userId);
        if (!string.IsNullOrWhiteSpace(key))
        {
            return true; // ключ уже есть — повторный запрос не нужен
        }

        var profile = await _repository.GetUserByIdAsync(userId);
        await Clients.Group($"space:{spaceId}").SendAsync(
            "SpaceMemberNeedKey",
            spaceId,
            userId,
            profile?.Username ?? string.Empty);
        return true;
    }

    public async Task<bool> SaveSpaceMemberKey(string spaceId, string targetUserId, string envelopeJson)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) ||
            string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(targetUserId) ||
            string.IsNullOrWhiteSpace(envelopeJson))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        // Ключ может передать ЛЮБОЙ участник: так устроен авто-вход в публичные
        // пространства (приглашение же остаётся админской операцией).
        if (space is null || string.IsNullOrEmpty(space.MyRole))
        {
            return false;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        if (!members.Any(item => string.Equals(item.UserId, targetUserId, StringComparison.Ordinal)))
        {
            return false;
        }

        // Ключ можно выдать участнику только один раз. Перезапись уже выданного
        // ключа позволила бы подменить групповой ключ — это могут только админы.
        var existingKey = await _spaces.GetSpaceKeyAsync(spaceId, targetUserId);
        if (!string.IsNullOrWhiteSpace(existingKey) && !IsAdmin(space.MyRole))
        {
            return false;
        }

        if (envelopeJson.Length > 16_384)
        {
            return false;
        }

        try
        {
            var envelope = ChatJson.Deserialize<SpaceKeyEnvelope>(envelopeJson);
            if (envelope is null ||
                string.IsNullOrWhiteSpace(envelope.EphemeralPublicKey) ||
                string.IsNullOrWhiteSpace(envelope.Nonce) ||
                string.IsNullOrWhiteSpace(envelope.Tag) ||
                string.IsNullOrWhiteSpace(envelope.Ciphertext))
            {
                return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        await _spaces.SaveSpaceKeyAsync(spaceId, targetUserId, envelopeJson);

        // Сообщаем новому участнику: ключ есть — пространство расшифровуемо.
        try
        {
            await Clients.User(targetUserId).SendAsync("SpaceAdded", space);
        }
        catch
        {
            // Уведомление — дело второе, ключ уже сохранён.
        }

        return true;
    }

    /// <summary>Добавляет текущее подключение во все группы пространств пользователя.</summary>
    public async Task<bool> SyncSpaceGroups()
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var spaces = await _spaces.ListMemberSpacesAsync(userId);
        foreach (var space in spaces)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"space:{space.Id}");

            // Если у нас есть ключ, подскажем, кому из участников он ещё не доставлен —
            // запрос при вступлении мог никого не застать онлайн.
            var keys = await _spaces.GetSpaceKeysAsync(space.Id);
            if (!keys.ContainsKey(userId)) continue;
            var members = await _spaces.GetMembersAsync(space.Id);
            foreach (var member in members.Where(m => !keys.ContainsKey(m.UserId)))
            {
                var profile = await _repository.GetUserByIdAsync(member.UserId);
                await Clients.Caller.SendAsync(
                    "SpaceMemberNeedKey",
                    space.Id,
                    member.UserId,
                    profile?.Username ?? string.Empty);
            }
        }

        return true;
    }

    public async Task<List<SpaceMemberDto>> GetSpaceMembers(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return new List<SpaceMemberDto>();
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || (!space.IsPublic && string.IsNullOrEmpty(space.MyRole)))
        {
            return new List<SpaceMemberDto>();
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        foreach (var member in members)
        {
            member.OnlineStatus = _presence.IsOnline(member.UserId) ? "Онлайн" : "Неактивен";
        }

        return members;
    }

    // ============================== ЗАЯВКИ НА ВСТУПЛЕНИЕ ==============================

    /// <summary>Подать заявку на вступление в приватное пространство.</summary>
    public async Task<bool> RequestToJoinSpace(string spaceId, string message)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null)
        {
            return false;
        }

        if (space.IsPublic)
        {
            // Публичное пространство не требует заявки — вступаем сразу.
            return await JoinSpace(spaceId);
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        if (members.Any(item => string.Equals(item.UserId, userId, StringComparison.Ordinal)))
        {
            return true; // уже участник
        }

        var created = await _spaces.CreateJoinRequestAsync(spaceId, userId, message ?? string.Empty);

        // Уведомляем администраторов о новой заявке.
        var admins = members
            .Where(item => item.Role is SpaceRoles.Owner or SpaceRoles.Admin)
            .Select(item => item.UserId)
            .ToList();
        foreach (var adminId in admins)
        {
            await Clients.User(adminId).SendAsync("JoinRequestReceived", spaceId);
        }

        return created;
    }

    /// <summary>Список ожидающих заявок (только владелец и администраторы).</summary>
    public async Task<List<SpaceJoinRequestDto>> GetJoinRequests(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return new List<SpaceJoinRequestDto>();
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return new List<SpaceJoinRequestDto>();
        }

        return await _spaces.ListPendingJoinRequestsAsync(spaceId);
    }

    /// <summary>Принять или отклонить заявку (только владелец и администраторы).</summary>
    public async Task<bool> ResolveJoinRequest(string requestId, bool approved)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        // Одобрять заявку может только владелец или администратор пространства.
        var pending = await _spaces.GetJoinRequestAsync(requestId);
        if (pending is null)
        {
            return false;
        }
        var ownSpace = await _spaces.GetAsync(pending.SpaceId, userId);
        if (ownSpace is null || !IsAdmin(ownSpace.MyRole))
        {
            return false;
        }

        var request = await _spaces.ResolveJoinRequestAsync(requestId, approved, userId);
        if (request is null)
        {
            return false;
        }

        var space = await _spaces.GetAsync(request.SpaceId, userId);
        var applicant = await _repository.GetUserByIdAsync(request.UserId);

        if (approved)
        {
            // При одобрении добавляем в участники и в группу SignalR —
            // дальше E2E-ключ доставляется по уже работающему механизму.
            var canPost = string.Equals(space?.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase);
            await _spaces.AddMemberAsync(request.SpaceId, request.UserId, SpaceRoles.Member, canPost);
            foreach (var connectionId in _presence.GetConnections(request.UserId))
            {
                await Groups.AddToGroupAsync(connectionId, $"space:{request.SpaceId}");
            }

            if (space is not null)
            {
                var applicantSpace = await _spaces.GetAsync(request.SpaceId, request.UserId) ?? space;
                await Clients.User(request.UserId).SendAsync("SpaceAdded", applicantSpace);
            }

            await Clients.Group($"space:{request.SpaceId}").SendAsync(
                "SpaceMemberNeedKey",
                request.SpaceId,
                request.UserId,
                applicant?.Username ?? request.Username);
        }

        // Уведомляем заявителя о решении.
        await Clients.User(request.UserId).SendAsync(
            "JoinRequestResolved",
            request.SpaceId,
            approved,
            request.SpaceName);

        // Обновляем списки заявок у администраторов.
        var members = await _spaces.GetMembersAsync(request.SpaceId);
        foreach (var admin in members.Where(item => item.Role is SpaceRoles.Owner or SpaceRoles.Admin))
        {
            await Clients.User(admin.UserId).SendAsync("JoinRequestReceived", request.SpaceId);
        }

        return true;
    }

    public async Task<bool> JoinSpace(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !space.IsPublic)
        {
            return false;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        if (members.Any(item => string.Equals(item.UserId, userId, StringComparison.Ordinal)))
        {
            return true; // уже участник
        }

        // Публичное пространство: вступление без приглашения. Право писать — по типу,
        // как при приглашении (в группах пишут все, в канал/форум/сообщество — по назначению).
        var canPost = string.Equals(space.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase);
        var added = await _spaces.AddMemberAsync(spaceId, userId, SpaceRoles.Member, canPost);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"space:{spaceId}");

        // E2E-ключ新ему участнику передаёт любой онлайн-участник: просим группу.
        var joiner = await _repository.GetUserByIdAsync(userId);
        await Clients.Group($"space:{spaceId}")
            .SendAsync("SpaceMemberNeedKey", spaceId, userId, joiner?.Username ?? string.Empty);

        return added;
    }

    /// <summary>Возвращает активную ссылку-приглашение (только для участника).</summary>
    public async Task<SpaceInviteDto?> GetSpaceInvite(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !await _spaces.IsMemberAsync(spaceId, userId))
        {
            return null;
        }

        return await _spaces.GetActiveInviteAsync(spaceId);
    }

    /// <summary>Создаёт (или возвращает существующую) ссылку-приглашение.</summary>
    public async Task<SpaceInviteDto?> CreateSpaceInvite(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !await _spaces.IsMemberAsync(spaceId, userId))
        {
            return null;
        }

        return await _spaces.GetOrCreateInviteAsync(spaceId, userId);
    }

    /// <summary>Отзывает все активные ссылки пространства (владелец/админ).</summary>
    public async Task<bool> RevokeSpaceInvite(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin))
        {
            return false;
        }

        return await _spaces.RevokeInvitesAsync(spaceId);
    }

    /// <summary>Вступление в пространство по ссылке-приглашению (включая приватные).</summary>
    public async Task<JoinSpaceByInviteResult> JoinSpaceByInvite(string token)
    {
        var result = new JoinSpaceByInviteResult();
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(token))
        {
            result.Error = "invalid";
            return result;
        }

        if (await _repository.IsUserBannedAsync(userId))
        {
            result.Error = "banned";
            return result;
        }

        var invite = await _spaces.GetInviteAsync(token.Trim());
        if (invite is null || invite.RevokedAtUnixMs > 0)
        {
            result.Error = "invalid";
            return result;
        }

        var space = await _spaces.GetAsync(invite.SpaceId, userId);
        if (space is null)
        {
            result.Error = "invalid";
            return result;
        }

        var members = await _spaces.GetMembersAsync(space.Id);
        if (members.Any(item => string.Equals(item.UserId, userId, StringComparison.Ordinal)))
        {
            result.Success = true;
            result.Space = space;
            return result;
        }

        var canPost = string.Equals(space.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase);
        var added = await _spaces.AddMemberAsync(space.Id, userId, SpaceRoles.Member, canPost);
        if (!added)
        {
            result.Error = "error";
            return result;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, $"space:{space.Id}");
        var joiner = await _repository.GetUserByIdAsync(userId);
        await Clients.Group($"space:{space.Id}")
            .SendAsync("SpaceMemberNeedKey", space.Id, userId, joiner?.Username ?? string.Empty);

        var updated = await _spaces.GetAsync(space.Id, userId);
        if (updated is not null)
        {
            await Clients.User(userId).SendAsync("SpaceAdded", updated);
            result.Space = updated;
        }

        result.Success = true;
        return result;
    }

    /// <summary>Активность участника в пространстве (печатает, загрузка, запись).</summary>
    /// <summary>Сменяет общий ключ пространства и выдаёт его всем участникам.</summary>
    public async Task<bool> RotateSpaceKey(string spaceId, Dictionary<string, string>? envelopes)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            envelopes is null || envelopes.Count == 0)
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) return false;

        // Новый ключ создаёт и шифрует клиент — сервер не должен его видеть.
        if (!envelopes.TryGetValue(userId, out var ownEnvelope) ||
            !IsValidKeyEnvelope(ownEnvelope))
        {
            return false;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        var memberIds = new HashSet<string>(
            members.Select(member => member.UserId), StringComparer.Ordinal);
        if (!memberIds.Contains(userId))
        {
            return false;
        }

        foreach (var (targetId, envelope) in envelopes)
        {
            if (!memberIds.Contains(targetId) || !IsValidKeyEnvelope(envelope))
            {
                continue;
            }

            await _spaces.SaveSpaceKeyAsync(spaceId, targetId, envelope);
        }

        await Clients.Group($"space:{spaceId}").SendAsync("SpaceKeyRotated", spaceId);
        return true;
    }

    public async Task SpaceActivity(string spaceId, string activity)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId)) return;
        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || string.IsNullOrEmpty(space.MyRole)) return;
        var allowed = new[] { "typing", "uploading_photo", "uploading_video", "recording_voice", "recording_video", "seen" };
        if (!allowed.Contains(activity, StringComparer.OrdinalIgnoreCase)) activity = "typing";
        var sender = await _repository.GetUserByIdAsync(userId);
        if (sender is null) return;
        await Clients.GroupExcept($"space:{spaceId}", Context.ConnectionId)
            .SendAsync("SpaceActivity", spaceId, sender.Username, activity);
    }

    public async Task<bool> LeaveSpace(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space?.MyRole == SpaceRoles.Owner)
        {
            // Владелец не может выйти, оставив пространство без владельца.
            return false;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"space:{spaceId}");
        return await _spaces.RemoveMemberAsync(spaceId, userId);
    }

    public async Task<SpaceMessageDto?> SendSpaceMessage(SendSpaceMessageRequest request)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(request.SpaceId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(request.SpaceId, userId);
        if (space is null || !space.CanPost)
        {
            return null;
        }

        if (await _spaces.IsMemberMutedAsync(request.SpaceId, userId))
        {
            _logger.LogWarning(
                "Замученный пользователь {UserId} попытался отправить в пространство {SpaceId}",
                userId, request.SpaceId);
            return null;
        }

        var sender = await _repository.GetUserByIdAsync(userId);
        if (sender is null)
        {
            return null;
        }

        var cipher = request.Cipher;
        if (cipher is null ||
            string.IsNullOrWhiteSpace(cipher.Ciphertext) ||
            cipher.Ciphertext.Length > 32_000 ||
            cipher.Nonce.Length > 64 ||
            cipher.Signature.Length > 512 ||
            !Guid.TryParse(cipher.MessageId, out _))
        {
            return null;
        }

        // Подпись проверяется сервером: участник не может подделать чужое сообщение.
        if (!SpaceCrypto.VerifyMessage(
                request.SpaceId,
                cipher.MessageId,
                userId,
                cipher,
                sender.SigningPublicKey))
        {
            _logger.LogWarning(
                "Отклонено сообщение пространства {MessageId} с неверной подписью",
                cipher.MessageId);
            return null;
        }

        var message = new SpaceMessageDto
        {
            Id = cipher.MessageId,
            SpaceId = request.SpaceId,
            TopicId = request.TopicId ?? cipher.TopicId,
            SenderId = userId,
            SenderUsername = sender.Username,
            Nonce = cipher.Nonce,
            Tag = cipher.Tag,
            Ciphertext = cipher.Ciphertext,
            Signature = cipher.Signature,
            SigningPublicKey = sender.SigningPublicKey,
            SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        await _spaces.SaveEncryptedMessageAsync(message);
        await Clients.Group($"space:{request.SpaceId}").SendAsync("SpaceMessage", message);

        var memberIds = await _spaces.GetMemberIdsAsync(request.SpaceId);
        var recipientIds = memberIds.Where(id => id != userId).ToList();
        var topics = await _repository.GetPushTopicsAsync(recipientIds);
        await _push.NotifyManyAsync(topics, sender.Username);

        return message;
    }

    public async Task<SpaceMessageDto?> EditSpaceMessage(string spaceId, SpaceCipher cipher)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) || cipher is null)
        {
            return null;
        }

        var member = await FindMemberAsync(spaceId, userId);
        var message = await _spaces.GetEncryptedMessageAsync(spaceId, cipher.MessageId);
        var sender = await _repository.GetUserByIdAsync(userId);
        if (member is null || !member.CanPost || message is null || sender is null ||
            !string.Equals(message.SenderId, userId, StringComparison.Ordinal))
        {
            return null;
        }

        if (!SpaceCrypto.VerifyMessage(spaceId, cipher.MessageId, userId, cipher, sender.SigningPublicKey))
        {
            return null;
        }

        message.Nonce = cipher.Nonce;
        message.Tag = cipher.Tag;
        message.Ciphertext = cipher.Ciphertext;
        message.Signature = cipher.Signature;
        message.SigningPublicKey = sender.SigningPublicKey;
        message.EditedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (!await _spaces.UpdateEncryptedMessageAsync(message))
        {
            return null;
        }

        await Clients.Group($"space:{spaceId}").SendAsync("SpaceMessageUpdated", message);
        return message;
    }

    public async Task<bool> DeleteSpaceMessage(string spaceId, string messageId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var member = await FindMemberAsync(spaceId, userId);
        var message = await _spaces.GetEncryptedMessageAsync(spaceId, messageId);
        if (member is null || message is null)
        {
            return false;
        }

        var canModerate = member.Role is SpaceRoles.Owner or SpaceRoles.Admin;
        if (!canModerate && !string.Equals(message.SenderId, userId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!await _spaces.DeleteEncryptedMessageAsync(spaceId, messageId))
        {
            return false;
        }

        await Clients.Group($"space:{spaceId}").SendAsync("SpaceMessageDeleted", spaceId, messageId);
        return true;
    }

    /// <summary>Удаляет личное сообщение для всех участников чата.</summary>
    public async Task<bool> DeletePrivateMessage(string messageId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        // Получателя узнаём ДО удаления: после DELETE строка сообщения уже не найдётся,
        // и уведомить собеседника о удалении не получится.
        var message = await _repository.GetPrivateMessageAsync(messageId);
        if (message is null)
        {
            return false;
        }

        var (senderId, recipientId) = message.Value;
        if (!string.Equals(senderId, userId, StringComparison.Ordinal))
        {
            // Удалять сообщение может только его отправитель.
            return false;
        }

        if (!await _repository.DeletePrivateMessageAsync(messageId, userId))
        {
            return false;
        }

        await QueueAndNotifyPrivateMessageDeletedAsync(messageId, recipientId);
        return true;
    }

    /// <summary>
    /// Совместимый метод для старых клиентов: событие удаления без удаления
    /// медиафайла на сервере (клиент удаляет его отдельным HTTP-запросом).
    /// </summary>
    public Task<bool> ConsumeViewOnce(string messageId) =>
        ConsumeViewOnceCore(messageId, null);

    /// <summary>
    /// Просмотрено один раз: получатель сообщает, что открыл одноразовое
    /// сообщение. Сервер удаляет сообщение, медиафайл и уведомляет обе стороны.
    /// </summary>
    public Task<bool> ConsumeViewOnceWithMedia(string messageId, string? mediaId) =>
        ConsumeViewOnceCore(messageId, mediaId);

    private async Task<bool> ConsumeViewOnceCore(string messageId, string? mediaId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        var message = await _repository.GetPrivateMessageAsync(messageId);
        if (message is null)
        {
            return false;
        }

        var (senderId, recipientId) = message.Value;
        if (!string.Equals(senderId, userId, StringComparison.Ordinal) &&
            !string.Equals(recipientId, userId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!await _repository.DeletePrivateMessageByParticipantAsync(messageId, userId))
        {
            return false;
        }

        // Удаляем медиафайл на сервере, только если он принадлежит этой паре
        // отправитель→получатель: нельзя подставить чужой mediaId.
        if (!string.IsNullOrWhiteSpace(mediaId))
        {
            try
            {
                var media = await _repository.GetMediaAsync(mediaId);
                if (media is not null &&
                    string.Equals(media.SenderId, senderId, StringComparison.Ordinal) &&
                    string.Equals(media.RecipientId, recipientId, StringComparison.Ordinal))
                {
                    await _repository.DeleteMediaWithFileAsync(mediaId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось удалить медиа {MediaId} после просмотра один раз", mediaId);
            }
        }

        await QueueAndNotifyPrivateMessageDeletedAsync(messageId, senderId, recipientId);
        return true;
    }

    /// <summary>Клиент подтвердил обработку событий удаления сообщений.</summary>
    public async Task AcknowledgeMessageDeletions(string[]? messageIds)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || messageIds is null || messageIds.Length == 0)
        {
            return;
        }

        await _repository.RemovePendingMessageDeletionsAsync(userId, messageIds);
    }

    /// <summary>
    /// Релеит сигналинг WebRTC-звонка целевому пользователю по SignalR и TCP.
    /// Содержимое SDP/ICE передаётся как есть; медиа защищено DTLS-SRTP.
    /// </summary>
    public async Task<bool> SendCallSignal(string targetUserId, string signal)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) ||
            string.IsNullOrWhiteSpace(targetUserId) ||
            string.IsNullOrEmpty(signal) ||
            signal.Length > 64 * 1024 ||
            string.Equals(userId, targetUserId, StringComparison.Ordinal))
        {
            return false;
        }

        var sender = await _repository.GetUserByIdAsync(userId);
        var target = await _repository.GetUserByIdAsync(targetUserId);
        if (sender is null || target is null)
        {
            return false;
        }

        await Clients.User(targetUserId).SendAsync(
            "CallSignal",
            userId,
            sender.Username,
            signal);
        await SendTcpAsync(targetUserId, new SecureChat.Server.Services.TcpFrame
        {
            Type = TcpEvents.CallSignal,
            Payload = JsonSerializer.SerializeToElement(new
            {
                fromUserId = userId,
                fromUsername = sender.Username,
                signal
            })
        });
        try
        {
            await CallSignalPush.NotifyIfNeededAsync(
                _push,
                _presence,
                _tcpSessions,
                target,
                userId,
                sender.Username,
                signal);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось отправить push звонка пользователю {UserId}", targetUserId);
        }
        return true;
    }

    /// <summary>Удаляет всю личную переписку с пользователем для обеих сторон.</summary>
    public async Task<bool> DeletePrivateConversation(string username)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var otherUser = await _repository.GetUserByUsernameAsync(username);
        if (otherUser is null)
        {
            return false;
        }

        // Удаляем всю переписку между ними на сервере.
        var deletedCount = await _repository.DeletePrivateConversationAsync(userId, otherUser.Id);

        // Уведомляем получателя, что переписка удалена.
        await Clients.User(otherUser.Id).SendAsync("PrivateConversationDeleted", userId);

        return deletedCount > 0;
    }

    /// <summary>Очищает всю личную переписку с пользователем для обеих сторон (чат остаётся в списке).</summary>
    public async Task<bool> ClearPrivateConversation(string username)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var otherUser = await _repository.GetUserByUsernameAsync(username);
        if (otherUser is null)
        {
            return false;
        }

        var deletedCount = await _repository.DeletePrivateConversationAsync(userId, otherUser.Id);

        // Уведомляем получателя, что история очищена.
        await Clients.User(otherUser.Id).SendAsync("PrivateConversationCleared", userId);

        return deletedCount > 0;
    }

    public async Task<SpaceMessageDto?> SetSpaceReaction(string spaceId, string messageId, string emoji, bool on)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(emoji) || emoji.Length > 16)
        {
            return null;
        }

        if (await FindMemberAsync(spaceId, userId) is null)
        {
            return null;
        }

        await _spaces.SetReactionAsync(spaceId, messageId, userId, emoji, on);
        var message = await _spaces.GetEncryptedMessageAsync(spaceId, messageId);
        if (message is not null)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("SpaceMessageUpdated", message);
        }

        return message;
    }

    public async Task<bool> SetSpacePinned(string spaceId, string messageId, bool pinned)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var member = await FindMemberAsync(spaceId, userId);
        if (member is null || member.Role is not (SpaceRoles.Owner or SpaceRoles.Admin))
        {
            return false;
        }

        await _spaces.SetPinnedAsync(spaceId, messageId, pinned);
        var message = await _spaces.GetEncryptedMessageAsync(spaceId, messageId);
        if (message is null)
        {
            return false;
        }

        await Clients.Group($"space:{spaceId}").SendAsync("SpaceMessageUpdated", message);
        return true;
    }

    private async Task<SpaceMemberDto?> FindMemberAsync(string spaceId, string userId)
    {
        var members = await _spaces.GetMembersAsync(spaceId);
        return members.FirstOrDefault(item => string.Equals(item.UserId, userId, StringComparison.Ordinal));
    }

    /// <summary>Отметить посты канала как просмотренные текущим участником.</summary>
    public async Task RecordSpaceMessageViews(string spaceId, IEnumerable<string> messageIds)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId)) return;
        if (await FindMemberAsync(spaceId, userId) is null) return;
        var ids = messageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Take(200).ToList();
        if (ids.Count == 0) return;
        await _spaces.RecordViewsAsync(spaceId, ids, userId);
        await Clients.Group($"space:{spaceId}")
            .SendAsync("SpaceMessagesViewed", spaceId, userId, ids);
    }

    /// <summary>Отмечает просмотры и возвращает актуальные счётчики для Web-клиента.</summary>
    public async Task<Dictionary<string, int>> RecordSpaceMessageViewsWithCounts(string spaceId, IEnumerable<string> messageIds)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }
        if (await FindMemberAsync(spaceId, userId) is null)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }
        var ids = messageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Take(200).ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }
        await _spaces.RecordViewsAsync(spaceId, ids, userId);
        var counts = await _spaces.GetViewCountsAsync(ids);
        await Clients.Group($"space:{spaceId}")
            .SendAsync("SpaceMessagesViewed", spaceId, userId, ids);
        return counts;
    }

    /// <summary>Список логинов, просмотревших пост канала.</summary>
    public async Task<List<string>> GetSpaceMessageViewers(string spaceId, string messageId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(messageId))
        {
            return new List<string>();
        }
        if (await FindMemberAsync(spaceId, userId) is null) return new List<string>();
        var message = await _spaces.GetEncryptedMessageAsync(spaceId, messageId);
        if (message is null) return new List<string>();
        return (await _spaces.GetViewersAsync(messageId)).ToList();
    }

    public async Task<List<SpaceMessageDto>> GetSpaceMessages(string spaceId, string? topicId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrEmpty(userId))
        {
            return new List<SpaceMessageDto>();
        }

        // Шифротексты чужих пространств недоступны: сервер их не читает,
        // но логин отправителя и метаданные видны — пускаем только участников.
        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || string.IsNullOrEmpty(space.MyRole))
        {
            return new List<SpaceMessageDto>();
        }

        // Корень форума — только сообщения вне тем: иначе лента перемешана с топиками.
        var withoutTopicOnly = topicId is null && space.Type == SpaceTypes.Forum;
        return await _spaces.ListEncryptedMessagesAsync(spaceId, topicId, 1000, withoutTopicOnly);
    }

    public async Task<List<TopicDto>> GetTopics(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return new List<TopicDto>();
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || (!space.IsPublic && string.IsNullOrEmpty(space.MyRole)))
        {
            return new List<TopicDto>();
        }

        return await _spaces.ListTopicsAsync(spaceId);
    }

    public async Task<TopicDto?> CreateTopic(CreateTopicRequest request)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(request.Title))
        {
            return null;
        }

        var space = await _spaces.GetAsync(request.SpaceId ?? string.Empty, userId);
        if (space is null || !space.CanPost)
        {
            return null;
        }

        var creator = await _repository.GetUserByIdAsync(userId);
        if (creator is null)
        {
            return null;
        }

        var topic = await _spaces.CreateTopicAsync(
            request.SpaceId!,
            request.Title,
            userId,
            creator.Username,
            request.Text);

        await Clients.Group($"space:{request.SpaceId}").SendAsync("TopicCreated", topic);
        return topic;
    }

    public async Task<bool> DeleteSpace(string spaceId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        return await _spaces.DeleteAsync(spaceId, userId);
    }

    public async Task<SpaceDto?> UpdateSpace(UpdateSpaceRequest request)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(request.Name))
        {
            return null;
        }

        var space = await _spaces.GetAsync(request.SpaceId ?? string.Empty, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return null;
        }

        if (request.AvatarBase64 is { Length: > 512 * 1024 })
        {
            return null;
        }

        await _spaces.UpdateAsync(
            space.Id,
            request.Name.Trim(),
            request.Description?.Trim() ?? string.Empty,
            request.IsPublic,
            request.IsHidden,
            request.SignMessages,
            request.AvatarBase64,
            request.CallsEnabled);

        var updated = await _spaces.GetAsync(space.Id, userId);
        try
        {
            var broadcast = await _spaces.GetAsync(space.Id, string.Empty) ?? updated;
            if (broadcast is not null)
            {
                await Clients.Group($"space:{space.Id}").SendAsync("SpaceUpdated", broadcast);
                var payload = JsonSerializer.SerializeToElement(broadcast, ChatJson.Options);
                foreach (var memberId in await _spaces.GetMemberIdsAsync(space.Id))
                {
                    await SendTcpAsync(memberId, new SecureChat.Server.Services.TcpFrame
                    {
                        Type = "spaceUpdated",
                        Payload = payload
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось разослать обновление пространства {SpaceId}", space.Id);
        }

        return updated;
    }

    public async Task<bool> UpdateSpaceMember(string spaceId, string userId, string? role, bool? canPost)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return false;
        }

        var members = await _spaces.GetMembersAsync(spaceId);
        var member = members.FirstOrDefault(item => item.UserId == userId);
        if (member is null)
        {
            return false;
        }

        // Владелец неприкосновенен: сменить его роль может только он сам (передача владения),
        // понизить себя — значит запереть администрирование.
        if (member.Role == SpaceRoles.Owner ||
            string.Equals(userId, requesterId, StringComparison.Ordinal))
        {
            return false;
        }

        if (role is not null &&
            role is not (SpaceRoles.Admin or SpaceRoles.Member or SpaceRoles.Guest))
        {
            return false;
        }

        var newRole = role ?? member.Role;
        var newCanPost = canPost ?? member.CanPost;
        return await _spaces.UpdateMemberAsync(spaceId, userId, newRole, newCanPost);
    }

    public async Task<bool> RemoveSpaceMember(string spaceId, string userId)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrWhiteSpace(spaceId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        if (space is null)
        {
            return false;
        }

        var isSelf = string.Equals(requesterId, userId, StringComparison.Ordinal);
        if (!isSelf && !IsAdmin(space.MyRole))
        {
            return false;
        }

        // Владельца нельзя удалить через управление участниками:
        // пространство останется без владельца.
        var target = await FindMemberAsync(spaceId, userId);
        if (target is null || target.Role == SpaceRoles.Owner)
        {
            return false;
        }

        // Удалённый участник не должен оставаться в группе ни на одном устройстве.
        foreach (var connectionId in _presence.GetConnections(userId))
        {
            await Groups.RemoveFromGroupAsync(connectionId, $"space:{spaceId}");
        }

        return await _spaces.RemoveMemberAsync(spaceId, userId);
    }

    public async Task<bool> DeleteTopic(string spaceId, string topicId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrWhiteSpace(topicId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null)
        {
            return false;
        }

        var isAdmin = space.MyRole is SpaceRoles.Owner or SpaceRoles.Admin;
        if (!isAdmin)
        {
            return false;
        }

        var deleted = await _spaces.DeleteTopicAsync(spaceId, topicId);
        if (deleted)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("TopicDeleted", spaceId, topicId);
        }
        return deleted;
    }

    /// <summary>Переименовывает тему форума (владелец или администратор).</summary>
    public async Task<TopicDto?> RenameTopic(string spaceId, string topicId, string title)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(topicId) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return null;
        }

        var updated = await _spaces.RenameTopicAsync(spaceId, topicId, title.Trim());
        if (!updated)
        {
            return null;
        }

        var topic = (await _spaces.ListTopicsAsync(spaceId))
            .FirstOrDefault(item => item.Id == topicId);
        if (topic is not null)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("TopicUpdated", topic);
        }

        return topic;
    }

    /// <summary>Закрывает или открывает тему форума (владелец или администратор).</summary>
    public async Task<TopicDto?> SetTopicClosed(string spaceId, string topicId, bool isClosed)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(topicId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return null;
        }

        var updated = await _spaces.SetTopicClosedAsync(spaceId, topicId, isClosed);
        if (!updated)
        {
            return null;
        }

        var topic = (await _spaces.ListTopicsAsync(spaceId))
            .FirstOrDefault(item => item.Id == topicId);
        if (topic is not null)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("TopicUpdated", topic);
        }

        return topic;
    }

    /// <summary>Закрепляет или открепляет тему форума/канал сообщества.</summary>
    public async Task<TopicDto?> SetTopicPinned(string spaceId, string topicId, bool isPinned)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(topicId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return null;
        }

        if (!await _spaces.SetTopicPinnedAsync(spaceId, topicId, isPinned))
        {
            return null;
        }

        var topic = (await _spaces.ListTopicsAsync(spaceId))
            .FirstOrDefault(item => item.Id == topicId);
        if (topic is not null)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("TopicUpdated", topic);
        }

        return topic;
    }

    /// <summary>Меняет порядок темы в списке форума (владелец или администратор).</summary>
    public async Task<TopicDto?> SetTopicPosition(string spaceId, string topicId, int position)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(spaceId) ||
            string.IsNullOrWhiteSpace(topicId))
        {
            return null;
        }

        var space = await _spaces.GetAsync(spaceId, userId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return null;
        }

        var updated = await _spaces.SetTopicPositionAsync(spaceId, topicId, Math.Max(0, position));
        if (!updated)
        {
            return null;
        }

        var topic = (await _spaces.ListTopicsAsync(spaceId))
            .FirstOrDefault(item => item.Id == topicId);
        if (topic is not null)
        {
            await Clients.Group($"space:{spaceId}").SendAsync("TopicUpdated", topic);
        }

        return topic;
    }

    private static bool IsAdmin(string role) =>
        role is SpaceRoles.Owner or SpaceRoles.Admin;

    /// <summary>Забанить пользователя на сервере (только админ через клиент, пока без отдельной админки).</summary>
    public async Task<bool> BanUser(string userId, string reason)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var requester = await _repository.GetUserByIdAsync(requesterId);
        if (requester is null || !requester.IsAdmin)
        {
            return false;
        }

        return await _repository.BanUserAsync(userId, requesterId, reason);
    }

    /// <summary>Разбанить пользователя на сервере.</summary>
    public async Task<bool> UnbanUser(string userId)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var requester = await _repository.GetUserByIdAsync(requesterId);
        if (requester is null || !requester.IsAdmin)
        {
            return false;
        }

        return await _repository.UnbanUserAsync(userId);
    }

    /// <summary>Замутить участника пространства на указанное время (мс от эпохи). 0 — снять мут.</summary>
    public async Task<bool> MuteSpaceMember(string spaceId, string userId, long mutedUntilUnixMs)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return false;
        }

        return await _spaces.MuteSpaceMemberAsync(spaceId, userId, mutedUntilUnixMs);
    }

    /// <summary>Снять мут с участника пространства.</summary>
    public async Task<bool> UnmuteSpaceMember(string spaceId, string userId)
    {
        var requesterId = Context.UserIdentifier;
        if (string.IsNullOrEmpty(requesterId) || string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var space = await _spaces.GetAsync(spaceId, requesterId);
        if (space is null || !IsAdmin(space.MyRole))
        {
            return false;
        }

        return await _spaces.UnmuteSpaceMemberAsync(spaceId, userId);
    }

    private static SendEnvelopeResult Fail(string error) =>
        new() { Accepted = false, Error = error };
}
