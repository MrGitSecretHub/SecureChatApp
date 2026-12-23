using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;
using SecureChat.Server.Services;

namespace SecureChat.Server.Services;

/// <summary>
/// Прямое TCP-соединение с сервером чата. Работает как альтернатива WebSocket:
/// клиент авторизуется JWT-токеном в первом кадре и дальше обменивается
/// такими же E2E-конвертами, как через SignalR.
/// Формат кадра: 4 байта длины (big-endian) + UTF-8 JSON.
/// </summary>
public sealed class TcpChatServer : BackgroundService
{
    private const int MaxFrameBytes = 1_000_000;

    private readonly TcpListener _listener;
    private readonly TcpSessionRegistry _sessions;
    private readonly EnvelopeRouter _router;
    private readonly ChatRepository _repository;
    private readonly SpaceRepository _spaces;
    private readonly IHubContext<ChatHub> _hub;
    private readonly PresenceTracker _presence;
    private readonly PushNotificationService _push;
    private readonly JwtSettings _jwt;
    private readonly SessionValidator _sessionValidator;
    private readonly LiveConnectionRegistry? _live;
    private readonly DeviceSyncRepository _syncEvents;
    private readonly ILogger<TcpChatServer> _logger;
    private readonly X509Certificate2? _serverCertificate;

    public TcpChatServer(
        EnvelopeRouter router,
        ChatRepository repository,
        SpaceRepository spaces,
        IHubContext<ChatHub> hub,
        TcpSessionRegistry sessions,
        PresenceTracker presence,
        PushNotificationService push,
        IOptions<JwtSettings> jwtOptions,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<TcpChatServer> logger,
        DeviceSessionRepository? deviceSessions = null,
        SessionValidator? sessionValidator = null,
        LiveConnectionRegistry? liveConnections = null,
        DeviceSyncRepository? deviceSync = null)
    {
        _router = router;
        _repository = repository;
        _spaces = spaces;
        _hub = hub;
        _sessions = sessions;
        _presence = presence;
        _push = push;
        _jwt = jwtOptions.Value;
        _logger = logger;
        _live = liveConnections;
        // Fallback для прямого создания в тестах без DI.
        var sessionsRepository = deviceSessions ?? new DeviceSessionRepository(
            repository.ConnectionString,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeviceSessionRepository>.Instance);
        _sessionValidator = sessionValidator ?? new SessionValidator(repository, sessionsRepository);
        _syncEvents = deviceSync ?? new DeviceSyncRepository(
            repository.ConnectionString,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeviceSyncRepository>.Instance);

        var port = configuration.GetValue("Tcp:Port", 5444);
        var bindAddress = configuration.GetValue<string>("Tcp:BindAddress", "0.0.0.0");
        _listener = new TcpListener(
            IPAddress.Parse(bindAddress),
            port);

        if (!configuration.GetValue("Tcp:TlsDisabled", false))
        {
            var dataDirectory = ServerDataPaths.ResolveDataDirectory(environment);
            var pfxPath = configuration["Tls:PfxPath"]
                ?? Path.Combine(dataDirectory, "lan-tls.pfx");
            var passwordPath = Path.Combine(dataDirectory, "lan-tls.password.txt");
            var password = configuration["Tls:PfxPassword"]
                ?? (File.Exists(passwordPath) ? File.ReadAllText(passwordPath).Trim() : string.Empty);
            if (!File.Exists(pfxPath))
            {
                throw new InvalidOperationException(
                    $"TCP TLS-сертификат не найден: {pfxPath}. Для локальной отладки можно задать Tcp:TlsDisabled=true.");
            }

            _serverCertificate = new X509Certificate2(pfxPath, password);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _listener.Start();
            _logger.LogInformation("TCP-сервер чата слушает порт {Port}", ((IPEndPoint)_listener.LocalEndpoint).Port);
        }
        catch (SocketException ex)
        {
            _logger.LogWarning(ex, "TCP-сервер чата не запущен");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ошибка принятия TCP-соединения");
                continue;
            }

            _ = HandleClientAsync(client, stoppingToken);
        }

        _listener.Stop();
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken stoppingToken)
    {
        var userId = string.Empty;
        Stream? stream = null;
        TcpSession? session = null;

        try
        {
            stream = client.GetStream();
            if (_serverCertificate is not null)
            {
                var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                await tls.AuthenticateAsServerAsync(
                    _serverCertificate,
                    clientCertificateRequired: false,
                    SslProtocols.Tls12 | SslProtocols.Tls13,
                    checkCertificateRevocation: false);
                stream = tls;
            }

            session = new TcpSession(client, stream);
            var principal = await AuthenticateAsync(stream, stoppingToken);
            if (principal is null)
            {
                await WriteFrameAsync(stream, new TcpFrame { Type = "error", Message = "Не авторизован" }, stoppingToken);
                return;
            }

            userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
            var user = await _repository.GetUserByIdAsync(userId);
            if (user is null)
            {
                await WriteFrameAsync(stream, new TcpFrame { Type = "error", Message = "Пользователь не найден" }, stoppingToken);
                return;
            }

            var sessionId = JwtClaims.GetSessionId(principal);
            session.UserId = userId;
            session.SessionId = sessionId;
            _sessions.Add(userId, session);
            if (_live is not null && !_live.RegisterTcp(userId, sessionId, session))
            {
                // Сессия уже отозвана (гонка с revoke) — соединение закрыто.
                return;
            }

            await WriteFrameAsync(
                stream,
                new TcpFrame { Type = "auth_ok", UserId = userId, Username = user.Username },
                stoppingToken);

            // Отдаём сообщения, накопленные пока клиент был офлайн.
            var pending = await _repository.GetPendingAsync(userId, stoppingToken);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var item in pending)
            {
                try
                {
                    var envelope = ChatJson.Deserialize<EncryptedEnvelope>(item.Json);
                    if (envelope is null ||
                        (envelope.ExpireAtUnixMs.HasValue && envelope.ExpireAtUnixMs.Value <= now))
                    {
                        continue;
                    }

                    await WriteFrameAsync(
                        stream,
                        new TcpFrame { Type = "message", Envelope = envelope },
                        stoppingToken);
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Повреждённый конверт {MessageId} пропущен", item.Id);
                }
            }

            // Удаления, не доставленные, пока клиент был офлайн.
            var pendingDeletions = await _repository.GetPendingMessageDeletionsAsync(userId, stoppingToken);
            foreach (var deletedId in pendingDeletions)
            {
                await WriteFrameAsync(
                    stream,
                    new TcpFrame
                    {
                        Type = TcpEvents.PrivateMessageDeleted,
                        Message = deletedId
                    },
                    stoppingToken);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var frame = await ReadFrameAsync(stream, stoppingToken);
                if (frame is null)
                {
                    break;
                }

                await HandleFrameAsync(frame, principal, stoppingToken);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Соединение закрыто клиентом или принудительно оборвано (отзыв сессии).
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ошибка обработки TCP-соединения");
        }
        finally
        {
            if (session is not null)
            {
                _live?.UnregisterTcp(session.Id);
                if (!string.IsNullOrEmpty(userId))
                {
                    _sessions.Remove(userId, session.Id);
                }

                session.Dispose();
            }
            else
            {
                stream?.Dispose();
            }
        }
    }

    private async Task HandleFrameAsync(TcpFrame frame, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        switch (frame.Type)
        {
            case "send" when frame.Envelope is not null:
            {
                var senderId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

                // Самокопия проверяется до маршрутизации/сохранения внешнего
                // конверта, чтобы не принять сообщение частично.
                string? selfCopyPayload = null;
                if (frame.SelfCopy is not null)
                {
                    var sender = await _repository.GetUserByIdAsync(senderId, cancellationToken);
                    if (sender is null)
                    {
                        await SendToUserAsync(senderId, new TcpFrame
                        {
                            Type = "ack",
                            Id = frame.Envelope.Id,
                            Accepted = false,
                            Message = "Пользователь не найден."
                        }, cancellationToken);
                        return;
                    }

                    var validation = DeviceSyncValidator.ValidateSelfCopy(
                        frame.Envelope, frame.SelfCopy, sender);
                    if (!validation.IsValid)
                    {
                        await SendToUserAsync(senderId, new TcpFrame
                        {
                            Type = "ack",
                            Id = frame.Envelope.Id,
                            Accepted = false,
                            Message = validation.Error ?? "Некорректная самокопия сообщения."
                        }, cancellationToken);
                        return;
                    }

                    selfCopyPayload = validation.SerializedPayload;
                }

                var route = await _router.RouteAsync(frame.Envelope, principal);
                if (!route.Accepted)
                {
                    await SendToUserAsync(
                        senderId,
                        new TcpFrame { Type = "ack", Id = frame.Envelope.Id, Accepted = false, Message = route.Error },
                        cancellationToken);
                    return;
                }

                // Журнал синхронизации: ошибки записи не должны ломать доставку.
                await TryAppendSyncEventAsync(
                    route.RecipientUserId!,
                    frame.Envelope.Id,
                    SyncEventKinds.Incoming,
                    ChatJson.Serialize(frame.Envelope),
                    cancellationToken);

                var outgoingAdded = false;
                if (frame.SelfCopy is not null && selfCopyPayload is not null)
                {
                    outgoingAdded = await TryAppendSyncEventAsync(
                        senderId,
                        frame.SelfCopy.Id,
                        SyncEventKinds.Outgoing,
                        selfCopyPayload,
                        cancellationToken);
                }

                await SendToUserAsync(
                    route.RecipientUserId!,
                    new TcpFrame { Type = "message", Envelope = route.Envelope },
                    cancellationToken);

                // ACK раньше push: ntfy не должен задерживать доставку.
                await SendToUserAsync(
                    senderId,
                    new TcpFrame { Type = "ack", Id = frame.Envelope.Id, Accepted = true },
                    cancellationToken);

                if (outgoingAdded)
                {
                    await DeviceSyncNotifier.NotifyAsync(
                        _hub, _sessions, senderId, cancellationToken);
                }

                var recipient = await _repository.GetUserByIdAsync(route.RecipientUserId!, cancellationToken);
                var senderName = principal.FindFirstValue(ClaimTypes.Name) ?? "SecureChat";
                if (!string.IsNullOrEmpty(recipient?.PushTopic))
                    await _push.NotifyAsync(recipient.PushTopic, senderName, cancellationToken);
                return;
            }

            case "ack":
            {
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var ids = frame.Payload?.Deserialize<string[]>(FrameJsonOptions) ?? Array.Empty<string>();
                if (ids.Length == 0)
                {
                    return;
                }

                var delivered = await _repository.MarkDeliveredAsync(userId, ids, cancellationToken);
                foreach (var group in delivered.GroupBy(item => item.SenderId))
                {
                    await SendToUserAsync(group.Key, new TcpFrame
                    {
                        Type = "messagesDelivered",
                        Message = string.Join(",", group.Select(item => item.Id))
                    }, cancellationToken);
                }
                return;
            }

            case "read":
            {
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var ids = frame.Payload?.Deserialize<string[]>(FrameJsonOptions) ?? Array.Empty<string>();
                if (ids.Length == 0)
                {
                    return;
                }

                var messages = await _repository.GetRecipientMessagesAsync(
                    userId, ids, cancellationToken);
                foreach (var group in messages.GroupBy(item => item.SenderId))
                {
                    await SendToUserAsync(group.Key, new TcpFrame
                    {
                        Type = "messagesRead",
                        Message = string.Join(",", group.Select(item => item.Id))
                    }, cancellationToken);
                }
                return;
            }

            case "ping":
                await SendToUserAsync(
                    principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
                    new TcpFrame { Type = "pong" },
                    cancellationToken);
                return;

            case TcpMethods.ChatConsumeViewOnce:
            {
                var request = frame.Payload?.Deserialize<TcpViewOnceRequest>(FrameJsonOptions);
                if (request is null || string.IsNullOrWhiteSpace(request.MessageId))
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var message = await _repository.GetPrivateMessageAsync(request.MessageId, cancellationToken);
                if (message is null)
                {
                    await SendToCallerAsync(principal, new TcpFrame
                    {
                        Type = "chat.viewOnce.result",
                        Id = frame.Id,
                        Payload = JsonSerializer.SerializeToElement(false)
                    }, cancellationToken);
                    return;
                }

                var (senderId, recipientId) = message.Value;
                var allowed = string.Equals(senderId, userId, StringComparison.Ordinal) ||
                              string.Equals(recipientId, userId, StringComparison.Ordinal);
                var deleted = allowed && await _repository.DeletePrivateMessageByParticipantAsync(
                    request.MessageId, userId, cancellationToken);

                if (deleted)
                {
                    if (!string.IsNullOrWhiteSpace(request.MediaId))
                    {
                        try
                        {
                            var media = await _repository.GetMediaAsync(request.MediaId, cancellationToken);
                            if (media is not null &&
                                string.Equals(media.SenderId, senderId, StringComparison.Ordinal) &&
                                string.Equals(media.RecipientId, recipientId, StringComparison.Ordinal))
                            {
                                await _repository.DeleteMediaWithFileAsync(request.MediaId, cancellationToken);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Не удалось удалить медиа {MediaId} после просмотра один раз", request.MediaId);
                        }
                    }

                    var targets = new[] { senderId, recipientId }
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    await _repository.QueuePendingMessageDeletionsAsync(targets, request.MessageId, cancellationToken);

                    var deletedFrame = new TcpFrame
                    {
                        Type = TcpEvents.PrivateMessageDeleted,
                        Message = request.MessageId
                    };
                    foreach (var targetId in targets)
                    {
                        await SendToUserAsync(targetId, deletedFrame, cancellationToken);
                        try
                        {
                            await _hub.Clients.User(targetId).SendAsync("PrivateMessageDeleted", request.MessageId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Не удалось отправить удаление {MessageId} по SignalR", request.MessageId);
                        }
                    }
                }

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "chat.viewOnce.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(deleted)
                }, cancellationToken);
                return;
            }

            case TcpMethods.ChatAckDeleted:
            {
                var request = frame.Payload?.Deserialize<TcpMessageIdsRequest>(FrameJsonOptions);
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                if (request?.Ids is { Count: > 0 } ids && !string.IsNullOrEmpty(userId))
                {
                    await _repository.RemovePendingMessageDeletionsAsync(userId, ids, cancellationToken);
                }

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "chat.ackDeleted.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(true)
                }, cancellationToken);
                return;
            }

            case TcpMethods.CallSignal:
            {
                var request = frame.Payload?.Deserialize<TcpCallSignalRequest>(FrameJsonOptions);
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var sent = false;
                if (!string.IsNullOrEmpty(userId) &&
                    request is not null &&
                    !string.IsNullOrWhiteSpace(request.TargetUserId) &&
                    !string.IsNullOrEmpty(request.Signal) &&
                    request.Signal.Length <= 64 * 1024 &&
                    !string.Equals(userId, request.TargetUserId, StringComparison.Ordinal))
                {
                    var sender = await _repository.GetUserByIdAsync(userId, cancellationToken);
                    var target = await _repository.GetUserByIdAsync(request.TargetUserId, cancellationToken);
                    if (sender is not null && target is not null)
                    {
                        var payload = JsonSerializer.SerializeToElement(new
                        {
                            fromUserId = userId,
                            fromUsername = sender.Username,
                            signal = request.Signal
                        });
                        await SendToUserAsync(request.TargetUserId, new TcpFrame
                        {
                            Type = TcpEvents.CallSignal,
                            Payload = payload
                        }, cancellationToken);
                        try
                        {
                            await _hub.Clients.User(request.TargetUserId).SendAsync(
                                "CallSignal",
                                userId,
                                sender.Username,
                                request.Signal);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Не удалось доставить сигнал звонка по SignalR");
                        }

                        try
                        {
                            await CallSignalPush.NotifyIfNeededAsync(
                                _push,
                                _presence,
                                _sessions,
                                target,
                                userId,
                                sender.Username,
                                request.Signal);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Не удалось отправить push звонка пользователю {UserId}", request.TargetUserId);
                        }

                        sent = true;
                    }
                }

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "call.signal.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(sent)
                }, cancellationToken);
                return;
            }

            // ============================== ПРОСТРАНСТВА ==============================

            case "spaces.list":
            {
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var spaces = await _spaces.ListForUserAsync(userId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.list.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(spaces, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }

            case "typing":
            {
                var activity = frame.Activities ?? "typing";
                var allowed = new[] { "typing", "uploading_photo", "uploading_video", "recording_voice", "recording_video", "seen" };
                if (!allowed.Contains(activity, StringComparer.OrdinalIgnoreCase)) activity = "typing";
                var targetUsername = frame.Message ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(targetUsername))
                {
                    var target = await _repository.GetUserByUsernameAsync(targetUsername, cancellationToken);
                    if (target is not null)
                    {
                        await SendToUserAsync(target.Id, new TcpFrame
                        {
                            Type = "typing",
                            Message = principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
                            Activities = activity
                        }, cancellationToken);
                    }
                }
                await SendToCallerAsync(principal, new TcpFrame { Type = "typing.ack", Id = frame.Id }, cancellationToken);
                return;
            }

            case "spaces.messages":
            {
                var request = frame.Payload?.Deserialize<TcpSpaceMessagesRequest>(SpaceJsonOptions);
                if (request is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(request.SpaceId, userId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole))
                {
                    await SendErrorAsync(principal, frame.Id, "Пространство недоступно", cancellationToken);
                    return;
                }

                var messages = await _spaces.ListEncryptedMessagesAsync(
                    request.SpaceId,
                    request.TopicId,
                    Math.Clamp(request.Limit, 1, 1000),
                    request.TopicId is null && space.Type == SpaceTypes.Forum,
                    cancellationToken);

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.messages.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(messages, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }

            case "spaces.send":
            {
                var request = frame.Payload?.Deserialize<TcpSpaceSendRequest>(SpaceJsonOptions);
                if (request?.Cipher is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(request.SpaceId, userId, cancellationToken);
                if (space is null || !space.CanPost)
                {
                    await SendErrorAsync(principal, frame.Id, "Нет права писать", cancellationToken);
                    return;
                }

                if (await _spaces.IsMemberMutedAsync(request.SpaceId, userId, cancellationToken))
                {
                    await SendErrorAsync(principal, frame.Id, "Вам запрещено писать", cancellationToken);
                    return;
                }

                var sender = await _repository.GetUserByIdAsync(userId);
                if (sender is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Пользователь не найден", cancellationToken);
                    return;
                }

                if (request.Cipher is null ||
                    string.IsNullOrWhiteSpace(request.Cipher.Ciphertext) ||
                    request.Cipher.Ciphertext.Length > 32_000 ||
                    request.Cipher.Nonce.Length > 64 ||
                    request.Cipher.Signature.Length > 512 ||
                    !Guid.TryParse(request.Cipher.MessageId, out _))
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректное сообщение", cancellationToken);
                    return;
                }

                // Проверка подписи — та же, что в SignalR-хабе.
                if (!SpaceCrypto.VerifyMessage(
                        request.SpaceId, request.Cipher.MessageId, userId, request.Cipher,
                        sender.SigningPublicKey))
                {
                    await SendErrorAsync(principal, frame.Id, "Неверная подпись", cancellationToken);
                    return;
                }

                var message = new SpaceMessageDto
                {
                    Id = request.Cipher.MessageId,
                    SpaceId = request.SpaceId,
                    TopicId = request.TopicId ?? request.Cipher.TopicId,
                    SenderId = userId,
                    SenderUsername = sender.Username,
                    Nonce = request.Cipher.Nonce,
                    Tag = request.Cipher.Tag,
                    Ciphertext = request.Cipher.Ciphertext,
                    Signature = request.Cipher.Signature,
                    SigningPublicKey = sender.SigningPublicKey,
                    SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };

                await _spaces.SaveEncryptedMessageAsync(message, cancellationToken);

                // Рассылаем событие всем участникам с TCP-сессиями.
                var memberIds = await _spaces.GetMemberIdsAsync(request.SpaceId, cancellationToken);
                var eventFrame = new TcpFrame
                {
                    Type = "spaceMessage",
                    Payload = JsonSerializer.SerializeToElement(message, SpaceJsonOptions)
                };
                await SendToUsersAsync(memberIds, eventFrame, cancellationToken);

                // Мост Transport → SignalR: получатели на WebSocket тоже должны
                // увидеть сообщение, отправленное по TCP.
                await _hub.Clients.Group($"space:{request.SpaceId}")
                    .SendAsync("SpaceMessage", message, cancellationToken);

                var recipientIds = memberIds.Where(id => id != userId).ToList();
                var topics = await _repository.GetPushTopicsAsync(recipientIds, cancellationToken);
                await _push.NotifyManyAsync(topics, sender.Username, cancellationToken);

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.send.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(message, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }

            case "spaces.edit":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceEditRequest>(SpaceJsonOptions);
                if (req?.Cipher is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                var message = await _spaces.GetEncryptedMessageAsync(req.SpaceId, req.Cipher.MessageId);
                var sender = await _repository.GetUserByIdAsync(userId);
                if (space is null || message is null || sender is null ||
                    message.SenderId != userId ||
                    !SpaceCrypto.VerifyMessage(req.SpaceId, req.Cipher.MessageId, userId, req.Cipher, sender.SigningPublicKey))
                { await SendErrorAsync(principal, frame.Id, "Нет права на правку", cancellationToken); return; }
                message.Nonce = req.Cipher.Nonce; message.Tag = req.Cipher.Tag;
                message.Ciphertext = req.Cipher.Ciphertext; message.Signature = req.Cipher.Signature;
                message.SigningPublicKey = sender.SigningPublicKey;
                message.EditedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!await _spaces.UpdateEncryptedMessageAsync(message, cancellationToken))
                { await SendErrorAsync(principal, frame.Id, "Не удалось изменить", cancellationToken); return; }
                var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                var evt = new TcpFrame { Type = "spaceMessageUpdated", Payload = JsonSerializer.SerializeToElement(message, SpaceJsonOptions) };
                await SendToUsersAsync(ids, evt, cancellationToken);
                await _hub.Clients.Group($"space:{req.SpaceId}").SendAsync("SpaceMessageUpdated", message, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.edit.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(message, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.delete":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceDeleteRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                var message = await _spaces.GetEncryptedMessageAsync(req.SpaceId, req.MessageId);
                if (space is null || message is null ||
                    (space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin) && message.SenderId != userId))
                { await SendErrorAsync(principal, frame.Id, "Нет права на удаление", cancellationToken); return; }
                if (!await _spaces.DeleteEncryptedMessageAsync(req.SpaceId, req.MessageId, cancellationToken))
                { await SendErrorAsync(principal, frame.Id, "Не удалось удалить", cancellationToken); return; }
                var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                var evt = new TcpFrame { Type = "spaceMessageDeleted", Message = req.MessageId, Id = req.SpaceId };
                await SendToUsersAsync(ids, evt, cancellationToken);
                await _hub.Clients.Group($"space:{req.SpaceId}").SendAsync("SpaceMessageDeleted", req.SpaceId, req.MessageId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.delete.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.reaction":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceReactionRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole)) { await SendErrorAsync(principal, frame.Id, "Нет доступа", cancellationToken); return; }
                await _spaces.SetReactionAsync(req.SpaceId, req.MessageId, userId, req.Emoji, req.On, cancellationToken);
                var msg = await _spaces.GetEncryptedMessageAsync(req.SpaceId, req.MessageId, cancellationToken);
                if (msg is not null)
                {
                    var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                    var evt = new TcpFrame { Type = "spaceMessageUpdated", Payload = JsonSerializer.SerializeToElement(msg, SpaceJsonOptions) };
                    await SendToUsersAsync(ids, evt, cancellationToken);
                    await _hub.Clients.Group($"space:{req.SpaceId}").SendAsync("SpaceMessageUpdated", msg, cancellationToken);
                }
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.reaction.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.pinned":
            {
                var req = frame.Payload?.Deserialize<TcpSpacePinnedRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права закреплять", cancellationToken); return; }
                await _spaces.SetPinnedAsync(req.SpaceId, req.MessageId, req.Pinned, cancellationToken);
                var msg = await _spaces.GetEncryptedMessageAsync(req.SpaceId, req.MessageId, cancellationToken);
                if (msg is not null)
                {
                    var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                    var evt = new TcpFrame { Type = "spaceMessageUpdated", Payload = JsonSerializer.SerializeToElement(msg, SpaceJsonOptions) };
                    await SendToUsersAsync(ids, evt, cancellationToken);
                    await _hub.Clients.Group($"space:{req.SpaceId}").SendAsync("SpaceMessageUpdated", msg, cancellationToken);
                }
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.pinned.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.members":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceIdRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole)) { await SendErrorAsync(principal, frame.Id, "Нет доступа", cancellationToken); return; }
                var members = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.members.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(members, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.leave":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceIdRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var leaveSpace = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (leaveSpace?.MyRole == SpaceRoles.Owner)
                {
                    await SendErrorAsync(principal, frame.Id, "Владелец не может покинуть пространство", cancellationToken);
                    return;
                }
                await _spaces.RemoveMemberAsync(req.SpaceId, userId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.leave.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.update":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceUpdateRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                if (req.AvatarBase64 is { Length: > 512 * 1024 }) { await SendErrorAsync(principal, frame.Id, "Аватар слишком большой", cancellationToken); return; }
                await _spaces.UpdateAsync(
                    req.SpaceId,
                    req.Name,
                    req.Description,
                    req.IsPublic,
                    req.IsHidden,
                    req.SignMessages,
                    req.AvatarBase64,
                    req.CallsEnabled,
                    cancellationToken);
                var updated = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.update.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(updated, SpaceJsonOptions) }, cancellationToken);
                try
                {
                    var broadcast = await _spaces.GetAsync(req.SpaceId, string.Empty, cancellationToken) ?? updated;
                    if (broadcast is not null)
                    {
                        var memberIds = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                        var payload = JsonSerializer.SerializeToElement(broadcast, SpaceJsonOptions);
                        await SendToUsersAsync(memberIds, new TcpFrame
                        {
                            Type = "spaceUpdated",
                            Payload = payload
                        }, cancellationToken);
                        try
                        {
                            await _hub.Clients.Group($"space:{req.SpaceId}")
                                .SendAsync("SpaceUpdated", broadcast, cancellationToken);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Не удалось разослать обновление пространства {SpaceId} по SignalR", req.SpaceId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Не удалось разослать обновление пространства {SpaceId} по TCP", req.SpaceId);
                }
                return;
            }

            case "spaces.updateMember":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceMemberRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                var members = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                var target = members.FirstOrDefault(m => m.UserId == req.UserId);
                if (target is null || target.Role == SpaceRoles.Owner ||
                    (req.Role is not null && req.Role is not (SpaceRoles.Admin or SpaceRoles.Member or SpaceRoles.Guest)))
                { await SendErrorAsync(principal, frame.Id, "Недопустимая роль", cancellationToken); return; }
                await _spaces.UpdateMemberAsync(
                    req.SpaceId,
                    req.UserId,
                    string.IsNullOrWhiteSpace(req.Role) ? target.Role : req.Role,
                    req.CanPost ?? target.CanPost,
                    cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.updateMember.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.removeMember":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceRemoveMemberRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                var targetMembers = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                var targetMember = targetMembers.FirstOrDefault(m => m.UserId == req.UserId);
                if (targetMember is null || targetMember.Role == SpaceRoles.Owner)
                { await SendErrorAsync(principal, frame.Id, "Владельца удалить нельзя", cancellationToken); return; }
                await _spaces.RemoveMemberAsync(req.SpaceId, req.UserId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.removeMember.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.deleteSpace":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceDeleteSpaceRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole != SpaceRoles.Owner) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                await _spaces.DeleteAsync(req.SpaceId, userId);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.deleteSpace.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.deleteTopic":
            {
                var req = frame.Payload?.Deserialize<TcpTopicDeleteRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                await _spaces.DeleteTopicAsync(req.SpaceId, req.TopicId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.deleteTopic.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.requestJoin":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceJoinRequestMessage>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null) { await SendErrorAsync(principal, frame.Id, "Пространство недоступно", cancellationToken); return; }
                await _spaces.CreateJoinRequestAsync(req.SpaceId, userId, req.Message, cancellationToken);
                var admins = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                foreach (var admin in admins.Where(x => x.Role is SpaceRoles.Owner or SpaceRoles.Admin))
                    await SendToUserAsync(admin.UserId, new TcpFrame
                    {
                        Type = "joinRequest",
                        Payload = JsonSerializer.SerializeToElement(new { spaceId = req.SpaceId }, SpaceJsonOptions)
                    }, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.requestJoin.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.joinRequests":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceIdRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                var requests = await _spaces.ListPendingJoinRequestsAsync(req.SpaceId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.joinRequests.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(requests, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.resolveJoin":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceJoinResolveRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var existing = await _spaces.GetJoinRequestAsync(req.RequestId, cancellationToken);
                if (existing is null) { await SendErrorAsync(principal, frame.Id, "Заявка не найдена", cancellationToken); return; }
                var space = await _spaces.GetAsync(existing.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                await _spaces.ResolveJoinRequestAsync(req.RequestId, req.Approved, userId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.resolveJoin.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.invite":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceInviteRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                var target = await _repository.GetUserByUsernameAsync(req.Username, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin) || target is null)
                { await SendErrorAsync(principal, frame.Id, "Нет права или пользователь не найден", cancellationToken); return; }
                var existingMembers = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                if (existingMembers.Any(m => m.UserId == target.Id))
                { await SendErrorAsync(principal, frame.Id, "Пользователь уже состоит в пространстве", cancellationToken); return; }
                await _spaces.AddMemberAsync(req.SpaceId, target.Id, SpaceRoles.Member, space.Type == SpaceTypes.Group, cancellationToken);
                var inviteResult = new InviteSpaceMemberResult { Success = true, Username = target.Username, UserId = target.Id };
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.invite.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(inviteResult, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.keySave":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceKeySaveRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                var members = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole) ||
                    !members.Any(x => x.UserId == req.UserId))
                { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                var existing = await _spaces.GetSpaceKeyAsync(req.SpaceId, req.UserId, cancellationToken);
                if (!string.IsNullOrWhiteSpace(existing) && space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin))
                { await SendErrorAsync(principal, frame.Id, "Ключ уже выдан", cancellationToken); return; }

                // Без проверки конверта участник может навсегда записать мусор
                // вместо ключа и сломать пространство получателю (перманентный DoS).
                if (string.IsNullOrWhiteSpace(req.EnvelopeJson) || req.EnvelopeJson.Length > 16_384)
                { await SendErrorAsync(principal, frame.Id, "Некорректный ключ", cancellationToken); return; }
                try
                {
                    var parsed = ChatJson.Deserialize<SpaceKeyEnvelope>(req.EnvelopeJson);
                    if (parsed is null ||
                        string.IsNullOrWhiteSpace(parsed.EphemeralPublicKey) ||
                        string.IsNullOrWhiteSpace(parsed.Nonce) ||
                        string.IsNullOrWhiteSpace(parsed.Tag) ||
                        string.IsNullOrWhiteSpace(parsed.Ciphertext))
                    {
                        await SendErrorAsync(principal, frame.Id, "Некорректный ключ", cancellationToken);
                        return;
                    }
                }
                catch (JsonException)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный ключ", cancellationToken);
                    return;
                }

                await _spaces.SaveSpaceKeyAsync(req.SpaceId, req.UserId, req.EnvelopeJson, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.keySave.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.key":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceIdRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole)) { await SendErrorAsync(principal, frame.Id, "Нет доступа", cancellationToken); return; }
                var envelope = await _spaces.GetSpaceKeyAsync(req.SpaceId, userId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.key.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(new { envelope }, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.keyRequest":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceKeyRequestAll>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || string.IsNullOrEmpty(space.MyRole)) { await SendErrorAsync(principal, frame.Id, "Нет доступа", cancellationToken); return; }
                var keys = await _spaces.GetSpaceKeysAsync(req.SpaceId, cancellationToken);
                if (keys.ContainsKey(userId)) { await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.keyRequest.result", Id = frame.Id, Accepted = true }, cancellationToken); return; }
                var username = principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty;
                var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                await SendToUsersAsync(ids, new TcpFrame
                {
                    Type = "spaceMemberNeedKey",
                    Payload = JsonSerializer.SerializeToElement(new { spaceId = req.SpaceId, userId, username }, SpaceJsonOptions)
                }, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.keyRequest.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.keysMissing":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceKeyRequestAll>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                var keys = await _spaces.GetSpaceKeysAsync(req.SpaceId, cancellationToken);
                var members = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                var missing = members.Where(x => !keys.ContainsKey(x.UserId)).Select(x => x.UserId).ToList();
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.keysMissing.result", Id = frame.Id, Payload = JsonSerializer.SerializeToElement(missing, SpaceJsonOptions) }, cancellationToken);
                return;
            }

            case "spaces.keysSaveAll":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceKeysSaveAllRequest>(SpaceJsonOptions);
                if (req is null) { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin)) { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                foreach (var pair in req.Envelopes)
                    await _spaces.SaveSpaceKeyAsync(req.SpaceId, pair.Key, pair.Value, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.keysSaveAll.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.rotateKey":
            {
                var req = frame.Payload?.Deserialize<TcpSpaceKeyRotateRequest>(SpaceJsonOptions);
                if (req is null || !IsValidKeyEnvelope(req.Envelopes.Values.FirstOrDefault()))
                { await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken); return; }
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin))
                { await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken); return; }
                if (!req.Envelopes.TryGetValue(userId, out var own) || !IsValidKeyEnvelope(own))
                { await SendErrorAsync(principal, frame.Id, "Нет ключа для себя", cancellationToken); return; }

                // Ключ создан на клиенте: сервер хранит только готовые конверты.
                var members = await _spaces.GetMembersAsync(req.SpaceId, cancellationToken);
                var memberIds = new HashSet<string>(members.Select(m => m.UserId), StringComparer.Ordinal);
                foreach (var (targetId, envelope) in req.Envelopes)
                {
                    if (!memberIds.Contains(targetId) || !IsValidKeyEnvelope(envelope)) continue;
                    await _spaces.SaveSpaceKeyAsync(req.SpaceId, targetId, envelope, cancellationToken);
                }

                var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                await SendToUsersAsync(ids, new TcpFrame
                {
                    Type = "spaceKeyRotated",
                    Payload = JsonSerializer.SerializeToElement(req.SpaceId, SpaceJsonOptions)
                }, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame { Type = "spaces.rotateKey.result", Id = frame.Id, Accepted = true }, cancellationToken);
                return;
            }

            case "spaces.topics":
            {
                var request = frame.Payload?.Deserialize<TcpSpaceIdRequest>(SpaceJsonOptions);
                if (request is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(request.SpaceId, userId, cancellationToken);
                if (space is null || (!space.IsPublic && string.IsNullOrEmpty(space.MyRole)))
                {
                    await SendErrorAsync(principal, frame.Id, "Пространство недоступно", cancellationToken);
                    return;
                }

                var topics = await _spaces.ListTopicsAsync(request.SpaceId, cancellationToken);
                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.topics.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(topics, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }

            case "spaces.createTopic":
            {
                var request = frame.Payload?.Deserialize<TcpSpaceTopicRequest>(SpaceJsonOptions);
                if (request is null || string.IsNullOrWhiteSpace(request.Title))
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(request.SpaceId, userId, cancellationToken);
                if (space is null || !space.CanPost)
                {
                    await SendErrorAsync(principal, frame.Id, "Нет права создавать темы", cancellationToken);
                    return;
                }

                var user = await _repository.GetUserByIdAsync(userId);
                var topic = await _spaces.CreateTopicAsync(
                    request.SpaceId, request.Title, userId,
                    user?.Username ?? string.Empty, request.Text, cancellationToken);

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.createTopic.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(topic, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }

            case "spaces.pinTopic":
            {
                var req = frame.Payload?.Deserialize<TcpTopicPinRequest>(SpaceJsonOptions);
                if (req is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(req.SpaceId, userId, cancellationToken);
                if (space is null || space.MyRole is not (SpaceRoles.Owner or SpaceRoles.Admin))
                {
                    await SendErrorAsync(principal, frame.Id, "Нет права", cancellationToken);
                    return;
                }

                await _spaces.SetTopicPinnedAsync(req.SpaceId, req.TopicId, req.IsPinned, cancellationToken);
                var topic = (await _spaces.ListTopicsAsync(req.SpaceId, cancellationToken))
                    .FirstOrDefault(x => x.Id == req.TopicId);
                if (topic is not null)
                {
                    var ids = await _spaces.GetMemberIdsAsync(req.SpaceId, cancellationToken);
                    await SendToUsersAsync(ids, new TcpFrame
                    {
                        Type = "topicUpdated",
                        Payload = JsonSerializer.SerializeToElement(topic, SpaceJsonOptions)
                    }, cancellationToken);
                }

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.pinTopic.result",
                    Id = frame.Id,
                    Accepted = true
                }, cancellationToken);
                return;
            }

            case "spaces.join":
            {
                var request = frame.Payload?.Deserialize<TcpSpaceJoinRequest>(SpaceJsonOptions);
                if (request is null)
                {
                    await SendErrorAsync(principal, frame.Id, "Некорректный запрос", cancellationToken);
                    return;
                }

                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
                var space = await _spaces.GetAsync(request.SpaceId, userId, cancellationToken);
                if (space is null || !space.IsPublic)
                {
                    await SendErrorAsync(principal, frame.Id, "Пространство приватное или недоступно", cancellationToken);
                    return;
                }

                var members = await _spaces.GetMembersAsync(request.SpaceId, cancellationToken);
                if (!members.Any(item => string.Equals(item.UserId, userId, StringComparison.Ordinal)))
                {
                    var canPost = string.Equals(space.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase);
                    await _spaces.AddMemberAsync(request.SpaceId, userId, SpaceRoles.Member, canPost, cancellationToken);
                }

                await SendToCallerAsync(principal, new TcpFrame
                {
                    Type = "spaces.join.result",
                    Id = frame.Id,
                    Payload = JsonSerializer.SerializeToElement(space, SpaceJsonOptions)
                }, cancellationToken);
                return;
            }
        }
    }

    /// <summary>Настройки JSON для пространств (те же, что в SignalR-хабе).</summary>
    private static readonly JsonSerializerOptions SpaceJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Единые настройки кадров TCP: не создаём объект на каждый кадр.</summary>
    internal static readonly JsonSerializerOptions FrameJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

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

    private async Task SendToCallerAsync(
        ClaimsPrincipal principal,
        TcpFrame frame,
        CancellationToken cancellationToken)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        await SendToUserAsync(userId, frame, cancellationToken);
    }

    private async Task SendErrorAsync(
        ClaimsPrincipal principal,
        string? requestId,
        string message,
        CancellationToken cancellationToken)
    {
        await SendToCallerAsync(principal, new TcpFrame
        {
            Type = "error",
            Id = requestId,
            Message = message
        }, cancellationToken);
    }

    private async Task SendToUserAsync(string userId, TcpFrame frame, CancellationToken cancellationToken)
    {
        var sessions = _sessions.Get(userId);
        if (sessions.Count == 0)
        {
            return;
        }

        var payload = TcpSession.Serialize(frame);
        foreach (var session in sessions)
        {
            try
            {
                await session.WritePayloadAsync(payload, cancellationToken);
            }
            catch
            {
                // Соединение могло закрыться — оно будет удалено при обработке finally.
            }
        }
    }

    /// <summary>Рассылает один кадр всем участникам, сериализуя его один раз.</summary>
    private async Task SendToUsersAsync(
        IEnumerable<string> userIds,
        TcpFrame frame,
        CancellationToken cancellationToken)
    {
        var payload = TcpSession.Serialize(frame);
        foreach (var userId in userIds.Distinct(StringComparer.Ordinal))
        {
            var sessions = _sessions.Get(userId);
            if (sessions.Count == 0)
            {
                continue;
            }

            foreach (var session in sessions)
            {
                try
                {
                    await session.WritePayloadAsync(payload, cancellationToken);
                }
                catch
                {
                    // Соединение закроется и будет удалено в finally.
                }
            }
        }
    }

    private async Task<bool> TryAppendSyncEventAsync(
        string userId,
        string eventId,
        string kind,
        string payload,
        CancellationToken cancellationToken)
    {
        try
        {
            await _syncEvents.AddEventAsync(userId, eventId, kind, payload, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Не удалось записать событие синхронизации {EventId} ({Kind})", eventId, kind);
            return false;
        }
    }

    private async Task<ClaimsPrincipal?> AuthenticateAsync(Stream stream, CancellationToken cancellationToken)
    {
        var frame = await ReadFrameAsync(stream, cancellationToken);
        if (frame is null || frame.Type != "auth" || string.IsNullOrWhiteSpace(frame.Token))
        {
            return null;
        }

        try
        {
            if (_jwt.KeyBytes is null or { Length: 0 })
            {
                _logger.LogWarning("JWT-ключ не настроен, сервер не может авторизовать TCP-клиента.");
                return null;
            }

            var handler = new JwtSecurityTokenHandler();
            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _jwt.Issuer,
                ValidateAudience = true,
                ValidAudience = _jwt.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(_jwt.KeyBytes),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1)
            };

            var principal = handler.ValidateToken(frame.Token, parameters, out _);

            // HTTP-путь проверяет token_version и сессию через SessionValidator —
            // TCP должен отзывать сессии так же после смены пароля, logout и revoke-all.
            var validation = await _sessionValidator.ValidateAsync(principal, cancellationToken);
            if (!validation.IsValid)
            {
                _logger.LogWarning(
                    "TCP-токен отклонён: {Reason} ({UserId})",
                    validation.Error, validation.UserId);
                return null;
            }

            return principal;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось авторизовать TCP-клиента");
            return null;
        }
    }

    private static async Task<TcpFrame?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        var read = 0;
        while (read < header.Length)
        {
            var chunk = await stream.ReadAsync(header.AsMemory(read, header.Length - read), cancellationToken);
            if (chunk == 0)
            {
                return null;
            }

            read += chunk;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
        {
            return null;
        }

        var payload = new byte[length];
        read = 0;
        while (read < payload.Length)
        {
            var chunk = await stream.ReadAsync(payload.AsMemory(read, payload.Length - read), cancellationToken);
            if (chunk == 0)
            {
                return null;
            }

            read += chunk;
        }

        try
        {
            return JsonSerializer.Deserialize<TcpFrame>(payload, FrameJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteFrameAsync(Stream stream, TcpFrame frame, CancellationToken cancellationToken)
    {
        var payload = TcpSession.Serialize(frame);

        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }
}

/// <summary>Кадр TCP-протокола.</summary>
public sealed class TcpFrame
{
    public string Type { get; set; } = string.Empty;
    public string? Token { get; set; }
    public string? UserId { get; set; }
    public string? Username { get; set; }
    public string? Id { get; set; }
    public bool Accepted { get; set; }
    public string? Message { get; set; }
    public string? Activities { get; set; }
    public EncryptedEnvelope? Envelope { get; set; }

    /// <summary>
    /// Необязательная самокопия исходящего сообщения (JSON-объект EncryptedEnvelope)
    /// для синхронизации с другими устройствами отправителя. Передаётся только
    /// в кадре запроса "send". При null не пишется в JSON (совместимость со старыми кадрами).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EncryptedEnvelope? SelfCopy { get; set; }

    /// <summary>Произвольные данные пространств (список, сообщения, темы).</summary>
    public System.Text.Json.JsonElement? Payload { get; set; }
}

/// <summary>Одно TCP-соединение пользователя.</summary>
public sealed class TcpSession : IDisposable
{
    private readonly TcpClient _client;
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public TcpSession(TcpClient client, Stream stream)
    {
        _client = client;
        _stream = stream;
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Пользователь, авторизованный в этом TCP-соединении.</summary>
    public string? UserId { get; set; }

    /// <summary>Серверная сессия (sid) авторизованного токена, если есть.</summary>
    public string? SessionId { get; set; }

    /// <summary>Соединение было принудительно оборвано (отзыв сессии).</summary>
    public bool IsAborted { get; private set; }

    /// <summary>Немедленно закрывает сокет, чтобы read-loop завершился.</summary>
    public void Abort()
    {
        IsAborted = true;
        try
        {
            _client.Close();
        }
        catch
        {
            // Соединение могло уже закрыться.
        }
    }

    public static byte[] Serialize(TcpFrame frame) =>
        JsonSerializer.SerializeToUtf8Bytes(frame, TcpChatServer.FrameJsonOptions);

    public Task WriteAsync(TcpFrame frame, CancellationToken cancellationToken) =>
        WritePayloadAsync(Serialize(frame), cancellationToken);

    public async Task WritePayloadAsync(byte[] payload, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

            await _stream.WriteAsync(header, cancellationToken);
            await _stream.WriteAsync(payload, cancellationToken);
            await _stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        IsAborted = true;
        try
        {
            _client.Close();
        }
        catch
        {
            // Игнорируем ошибки закрытия.
        }

        try
        {
            _stream.Dispose();
        }
        catch
        {
            // Поток мог быть уже закрыт после Abort.
        }

        _client.Dispose();
        _writeLock.Dispose();
    }
}

/// <summary>
/// Активные TCP-сессии. Общий синглтон позволяет доставлять сообщения
/// между TCP и SignalR и закрывать сессии при отзыве токена.
/// </summary>
public sealed class TcpSessionRegistry
{
    /// <summary>Тип TCP-кадра уведомления о новых данных синхронизации.</summary>
    public const string SyncAvailableFrameType = "syncAvailable";

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, TcpSession>> _byUser = new();

    public void Add(string userId, TcpSession session) =>
        _byUser.GetOrAdd(userId, _ => new ConcurrentDictionary<Guid, TcpSession>())[session.Id] = session;

    public void Remove(string userId, Guid sessionId)
    {
        if (!_byUser.TryGetValue(userId, out var sessions)) return;
        sessions.TryRemove(sessionId, out _);
        if (sessions.IsEmpty)
        {
            _byUser.TryRemove(userId, out _);
        }
    }

    public IReadOnlyCollection<TcpSession> Get(string userId) =>
        _byUser.TryGetValue(userId, out var sessions)
            ? sessions.Values.ToList()
            : Array.Empty<TcpSession>();

    public IReadOnlyCollection<string> UserIds => _byUser.Keys.ToList();

    /// <summary>Рассылает один кадр всем активным TCP-сессиям (сериализуя один раз).</summary>
    public async Task BroadcastAsync(TcpFrame frame, CancellationToken cancellationToken = default)
    {
        var payload = TcpSession.Serialize(frame);
        foreach (var sessions in _byUser.Values)
        {
            foreach (var session in sessions.Values)
            {
                try
                {
                    await session.WritePayloadAsync(payload, cancellationToken);
                }
                catch
                {
                    // Сессия могла закрыться — она будет удалена при обработке finally.
                }
            }
        }
    }

    /// <summary>
    /// Best-effort уведомляет все активные TCP-сессии пользователя кадром
    /// {"type":"syncAvailable"} о появлении новых данных синхронизации.
    /// </summary>
    public async Task NotifySyncAvailableAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        var sessions = Get(userId);
        if (sessions.Count == 0)
        {
            return;
        }

        var payload = TcpSession.Serialize(new TcpFrame { Type = SyncAvailableFrameType });
        foreach (var session in sessions)
        {
            try
            {
                await session.WritePayloadAsync(payload, cancellationToken);
            }
            catch
            {
                // Соединение могло закрыться — оно будет удалено в finally.
            }
        }
    }
}
