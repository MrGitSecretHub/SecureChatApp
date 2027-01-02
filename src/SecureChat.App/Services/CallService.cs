using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecureChat.App.Pages;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

public sealed class CallParticipant
{
    public string UserId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
}

public sealed class CallSession
{
    public required string CallId { get; init; }
    public required string PeerUserId { get; init; }
    public required string PeerUsername { get; init; }
    public bool IsVideo { get; init; }
    public bool IsCaller { get; init; }
    public bool IsGroup { get; init; }
    public string GroupTitle { get; init; } = string.Empty;
    public string SpaceId { get; init; } = string.Empty;
    public string? TopicId { get; init; }
    public List<CallParticipant> Invitees { get; init; } = new();

    /// <summary>Групповой звонок по ссылке (комната LiveKit без списка приглашённых).</summary>
    public bool IsLinkRoom { get; init; }

    /// <summary>Ключ E2EE группового звонка (SFrame). Сервер его не видит.</summary>
    public string E2eeKey { get; set; } = string.Empty;

    /// <summary>Имя пригласившего участника (для расшифровки конверта ключа).</summary>
    public string CallerUsername { get; init; } = string.Empty;

    /// <summary>Зашифрованный для этого устройства ключ из приглашения.</summary>
    public EncryptedEnvelope? KeyEnvelope { get; init; }

    /// <summary>Автоматически принять входящий вызов (переключение с удержанного).</summary>
    public bool AutoAccept { get; init; }
}

public sealed class CallSignalMessage
{
    public string Type { get; set; } = string.Empty;
    public string CallId { get; set; } = string.Empty;
    public bool Video { get; set; }
    public JsonElement? Sdp { get; set; }
    public JsonElement? Candidate { get; set; }
    public string Emoji { get; set; } = string.Empty;
    public string GroupTitle { get; set; } = string.Empty;
    public string SpaceId { get; set; } = string.Empty;
    public string? TopicId { get; set; }
    public string ToUserId { get; set; } = string.Empty;
    public List<CallParticipant>? Members { get; set; }
    public string FromUserId { get; set; } = string.Empty;
    public string FromUsername { get; set; } = string.Empty;
    [JsonPropertyName("on")]
    public bool HoldOn { get; set; }
    public bool Camera { get; set; }
    public EncryptedEnvelope? KeyEnvelope { get; set; }
    public EncryptedEnvelope? Envelope { get; set; }
}

/// <summary>Ожидающий входящий вызов, поступивший во время другого активного звонка.</summary>
public sealed class CallWaitingInfo
{
    public required string CallId { get; init; }
    public required string FromUserId { get; init; }
    public required string FromUsername { get; init; }
    public bool Video { get; init; }
    public bool IsGroup { get; init; }
    public string GroupTitle { get; init; } = string.Empty;
    public string SpaceId { get; init; } = string.Empty;
    public string? TopicId { get; init; }
}

/// <summary>
/// Сигналинг 1:1 WebRTC-звонков через ChatService (SignalR/TCP) и показ экрана звонка.
/// </summary>
public sealed class CallService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ChatService _chatService = AppServices.Get<ChatService>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly CallLogService _callLogs = AppServices.Get<CallLogService>();
    private readonly NotificationService _notifications = AppServices.Get<NotificationService>();
    private readonly SoundService _sound = AppServices.Get<SoundService>();
    private bool _initialized;
    private CallSession? _active;
    private CallPage? _activePage;
    private CallWaitingInfo? _waiting;
    private bool _switchingToWaiting;
    private readonly object _heldSync = new();
    private HeldCall? _held;

    private sealed record HeldCall(CallSession Session, CallPage Page);
    private string _pageShownCallId = string.Empty;
    private CancellationTokenSource? _deferredTimeoutCts;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recentIncomingEnded = new(StringComparer.Ordinal);

    public CallSession? Active => _active;

    public CallWaitingInfo? Waiting => _waiting;

    public event Action<CallSignalMessage>? ActiveCallSignal;

    public event Action<CallWaitingInfo>? CallWaitingReceived;

    public event Action<string>? CallWaitingCleared;

    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _chatService.CallSignalReceived += OnCallSignalReceived;
        AppLifecycle.EnteredForeground += OnEnteredForeground;
    }

    private void OnEnteredForeground()
    {
        if (_active is { IsCaller: false } session &&
            !(_activePage is not null &&
              string.Equals(_pageShownCallId, session.CallId, StringComparison.Ordinal)))
        {
            _ = EnsurePendingIncomingPageAsync();
        }
    }

    public async Task<bool> StartCallAsync(string peerUsername, string peerUserId, bool video)
    {
        if (_active is not null ||
            string.IsNullOrWhiteSpace(peerUserId) ||
            string.IsNullOrWhiteSpace(peerUsername) ||
            !_chatService.IsConnected)
        {
            return false;
        }

        var session = new CallSession
        {
            CallId = Guid.NewGuid().ToString("N"),
            PeerUserId = peerUserId,
            PeerUsername = peerUsername,
            IsVideo = video,
            IsCaller = true
        };
        _active = session;

        try
        {
            await _callLogs.BeginOutgoingAsync(
                session.CallId,
                peerUsername,
                video,
                peerUserId: peerUserId);
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
            _activePage = null;
            _pageShownCallId = string.Empty;
            await _callLogs.EndAsync(session.CallId, "failed");
            return false;
        }
    }

    public async Task<bool> StartGroupCallAsync(
        string groupTitle,
        IReadOnlyList<CallParticipant> invitees,
        bool video,
        string spaceId = "",
        string? topicId = null)
    {
        if (_active is not null ||
            string.IsNullOrWhiteSpace(groupTitle) ||
            invitees.Count == 0 ||
            !_chatService.IsConnected)
        {
            return false;
        }

        var selfId = _session.User?.Id ?? string.Empty;
        var targets = invitees
            .Where(item => !string.IsNullOrWhiteSpace(item.UserId) &&
                           !string.Equals(item.UserId, selfId, StringComparison.Ordinal))
            .GroupBy(item => item.UserId, StringComparer.Ordinal)
            .Select(group => group.First())
            .Take(7)
            .ToList();
        if (targets.Count == 0)
        {
            return false;
        }

        var session = new CallSession
        {
            CallId = Guid.NewGuid().ToString("N"),
            PeerUserId = string.Empty,
            PeerUsername = groupTitle,
            IsVideo = video,
            IsCaller = true,
            IsGroup = true,
            GroupTitle = groupTitle,
            SpaceId = spaceId,
            TopicId = topicId,
            Invitees = targets,
            E2eeKey = CallE2ee.CreateKey()
        };
        _active = session;
        try
        {
            await _callLogs.BeginOutgoingAsync(
                session.CallId,
                null,
                video,
                group: true,
                groupTitle: groupTitle,
                spaceId: spaceId,
                topicId: topicId);
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
            _activePage = null;
            _pageShownCallId = string.Empty;
            await _callLogs.EndAsync(session.CallId, "failed");
            return false;
        }
    }

    /// <summary>Создаёт групповой E2EE-звонок по ссылке (комната без приглашений).</summary>
    public async Task<bool> StartLinkCallAsync(
        string title,
        bool video,
        string spaceId = "",
        string? topicId = null)
    {
        if (_active is not null || !_session.IsAuthenticated)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = Loc.T("call_link_title", "Звонок по ссылке");
        }

        var session = new CallSession
        {
            CallId = Guid.NewGuid().ToString("N"),
            PeerUserId = string.Empty,
            PeerUsername = title,
            IsVideo = video,
            IsCaller = true,
            IsGroup = true,
            IsLinkRoom = true,
            GroupTitle = title,
            SpaceId = spaceId,
            TopicId = topicId,
            E2eeKey = CallE2ee.CreateKey()
        };
        _active = session;
        try
        {
            await _callLogs.BeginOutgoingAsync(
                session.CallId,
                null,
                video,
                group: true,
                groupTitle: title,
                spaceId: spaceId,
                topicId: topicId);
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
            _activePage = null;
            _pageShownCallId = string.Empty;
            await _callLogs.EndAsync(session.CallId, "failed");
            return false;
        }
    }

    /// <summary>Присоединение к групповому E2EE-звонку по ссылке (ключ берётся из fragment).</summary>
    public async Task<bool> JoinLinkCallAsync(CallLinkInfo? link)
    {
        if (link is null ||
            _active is not null ||
            !_session.IsAuthenticated ||
            !CallE2ee.IsValidKey(link.Key))
        {
            return false;
        }

        var title = Loc.T("call_link_title", "Звонок по ссылке");
        var session = new CallSession
        {
            CallId = link.CallId,
            PeerUserId = string.Empty,
            PeerUsername = title,
            IsVideo = link.Video,
            IsCaller = false,
            IsGroup = true,
            IsLinkRoom = true,
            GroupTitle = title,
            E2eeKey = link.Key
        };
        _active = session;
        try
        {
            await _callLogs.BeginOutgoingAsync(
                session.CallId,
                null,
                link.Video,
                group: true,
                groupTitle: title);
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
            _activePage = null;
            _pageShownCallId = string.Empty;
            await _callLogs.EndAsync(session.CallId, "failed");
            return false;
        }
    }

    public async Task<bool> SendSignalAsync(string peerUserId, object payload)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            return await _chatService.SendCallSignalAsync(peerUserId, json);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Отправляет сигнал удержания активного звонка: 1:1 — звонящему,
    /// групповой — каждому известному участнику (как остальная групповая сигнализация).
    /// </summary>
    public async Task SendHoldSignalAsync(bool on)
    {
        var session = _active;
        if (session is null)
        {
            return;
        }

        var payload = new
        {
            type = "hold",
            callId = session.CallId,
            on
        };

        if (!session.IsGroup)
        {
            await SendSignalAsync(session.PeerUserId, payload);
            return;
        }

        var targets = session.Invitees.Select(item => item.UserId)
            .Concat(string.IsNullOrWhiteSpace(session.PeerUserId)
                ? Array.Empty<string>()
                : new[] { session.PeerUserId })
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var target in targets)
        {
            await SendSignalAsync(target, payload);
        }
    }

    public async Task SendRecordingSignalAsync(bool on)
    {
        var session = _active;
        if (session is null) return;
        var payload = new
        {
            type = "record",
            callId = session.CallId,
            on
        };
        if (!session.IsGroup)
        {
            await SendSignalAsync(session.PeerUserId, payload);
            return;
        }
        var targets = session.Invitees.Select(item => item.UserId)
            .Concat(string.IsNullOrWhiteSpace(session.PeerUserId)
                ? Array.Empty<string>()
                : new[] { session.PeerUserId })
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var target in targets)
        {
            await SendSignalAsync(target, payload);
        }
    }

    public void EndSession(string callId)
    {
        var endedActive = false;
        if (_active is not null && string.Equals(_active.CallId, callId, StringComparison.Ordinal))
        {
            if (!_active.IsCaller)
            {
                RememberRecentIncomingEnded(callId);
            }

            _active = null;
            _activePage = null;
            _pageShownCallId = string.Empty;
            _deferredTimeoutCts?.Cancel();
            _deferredTimeoutCts?.Dispose();
            _deferredTimeoutCts = null;
            endedActive = true;

            // Если до этого был входящий вызов в ожидании, а активный завершился
            // не из-за переключения на ожидающий, отклоняем ожидающий.
            if (!_switchingToWaiting && _waiting is { } stale)
            {
                ClearWaitingState(stale.CallId);
                _ = SendSignalAsync(stale.FromUserId, new
                {
                    type = stale.IsGroup ? "groupDecline" : "decline",
                    callId = stale.CallId
                });
                _ = _callLogs.LogMissedAsync(
                    stale.CallId,
                    stale.IsGroup ? null : stale.FromUsername,
                    stale.Video,
                    stale.IsGroup,
                    stale.GroupTitle,
                    stale.IsGroup ? stale.SpaceId : null,
                    stale.IsGroup ? stale.TopicId : null,
                    stale.IsGroup ? null : stale.FromUserId);
            }
        }

        if (endedActive && !_switchingToWaiting)
        {
            ResumeHeldAfterDelay();
        }
    }

    /// <summary>Возвращает ранее удержанный звонок после завершения второго звонка.</summary>
    private void ResumeHeldAfterDelay()
    {
        HeldCall? held;
        lock (_heldSync)
        {
            held = _held;
            _held = null;
        }

        if (held is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(180);
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (_active is not null)
                {
                    lock (_heldSync)
                    {
                        _held ??= held;
                    }
                    return;
                }

                if (held.Page.IsClosedForResume)
                {
                    await _callLogs.EndAsync(held.Session.CallId, "completed");
                    return;
                }

                _active = held.Session;
                _activePage = held.Page;
                _pageShownCallId = held.Session.CallId;
                try
                {
                    await held.Page.ResumeFromHoldingAsync();
                }
                catch
                {
                    // Если страница уже не может продолжить звонок, завершаем сессию.
                    EndSession(held.Session.CallId);
                }
            });
        });
    }

    private void RememberRecentIncomingEnded(string callId)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _recentIncomingEnded)
        {
            if (now - pair.Value > TimeSpan.FromSeconds(90))
            {
                _recentIncomingEnded.TryRemove(pair.Key, out _);
            }
        }

        _recentIncomingEnded[callId] = now;
    }

    public void OnCallNotificationOpened(string callId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _notifications.CancelIncomingCallNotification(callId);
            if (_active is { IsCaller: false } session &&
                string.Equals(session.CallId, callId, StringComparison.Ordinal))
            {
                _ = EnsurePendingIncomingPageAsync();
            }
        });
    }

    /// <summary>Кнопка «Отклонить» в системном уведомлении о входящем звонке.</summary>
    public void HandleBackgroundDecline(string callId)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var session = _active;
                if (session is null ||
                    session.IsCaller ||
                    !string.Equals(session.CallId, callId, StringComparison.Ordinal))
                {
                    return;
                }

                if (_activePage is not null &&
                    string.Equals(_activePage.CallId, callId, StringComparison.Ordinal))
                {
                    await _activePage.DeclineFromNotificationAsync();
                    return;
                }

                try { _sound.StopCallRingtone(); } catch { }
                _notifications.CancelIncomingCallNotification(callId);
                await _callLogs.EndAsync(callId, "declined");
                await SendSignalAsync(session.PeerUserId, new
                {
                    type = session.IsGroup ? "groupDecline" : "decline",
                    callId
                });
                EndSession(callId);
            }
            catch
            {
                // Отклонение из уведомления не должно ронять процесс.
            }
        });
    }

    private async Task<bool> EnsurePendingIncomingPageAsync()
    {
        var session = _active;
        if (session is null || session.IsCaller)
        {
            return false;
        }

        if (_activePage is not null &&
            string.Equals(_pageShownCallId, session.CallId, StringComparison.Ordinal))
        {
            return true;
        }

        var shown = false;
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            try
            {
                if (_active is null ||
                    !string.Equals(_active.CallId, session.CallId, StringComparison.Ordinal))
                {
                    return;
                }

                if (_activePage is not null &&
                    string.Equals(_pageShownCallId, session.CallId, StringComparison.Ordinal))
                {
                    shown = true;
                    return;
                }

                var page = new CallPage(session, isIncoming: true);
                await PushCallPageAsync(page);
                _activePage = page;
                _pageShownCallId = session.CallId;
                CrashLog.Step("call page pushed");
                shown = true;
            }
            catch (Exception ex)
            {
                CrashLog.Write(ex);
                CrashLog.Step("incoming call page push failed");
                shown = false;
            }
        });

        if (!shown && AppLifecycle.IsForeground)
        {
            await CleanupFailedIncomingAsync(session);
        }
        else if (!shown)
        {
            StartDeferredIncomingTimeout(session);
        }

        return shown;
    }

    private async Task CleanupFailedIncomingAsync(CallSession session)
    {
        if (_active is null ||
            !string.Equals(_active.CallId, session.CallId, StringComparison.Ordinal))
        {
            return;
        }

        var fromUserId = session.PeerUserId;
        var group = session.IsGroup;
        try { _sound.StopCallRingtone(); } catch { }
        _notifications.CancelIncomingCallNotification(session.CallId);
        if (!AppLifecycle.IsForeground)
        {
            var kind = group
                ? Loc.T("call_log_kind_group", "Групповой звонок")
                : (session.IsVideo
                    ? Loc.T("call_log_kind_in_video", "Входящий видеозвонок")
                    : Loc.T("call_log_kind_in_audio", "Входящий аудиозвонок"));
            _notifications.ShowMissedCallNotification(
                Loc.T("call_log_missed", "Пропущенный звонок"),
                session.PeerUsername + " · " + kind,
                group ? string.Empty : session.PeerUsername);
        }

        EndSession(session.CallId);
        await _callLogs.EndAsync(session.CallId, "missed");
        await SendSignalAsync(fromUserId, new
        {
            type = group ? "groupDecline" : "decline",
            callId = session.CallId
        });
    }

    private void StartDeferredIncomingTimeout(CallSession session)
    {
        _deferredTimeoutCts?.Cancel();
        _deferredTimeoutCts?.Dispose();
        var cts = new CancellationTokenSource();
        _deferredTimeoutCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(45), cts.Token);
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    if (_active is null ||
                        !string.Equals(_active.CallId, session.CallId, StringComparison.Ordinal) ||
                        (_activePage is not null &&
                         string.Equals(_pageShownCallId, session.CallId, StringComparison.Ordinal)))
                    {
                        return;
                    }

                    await CleanupFailedIncomingAsync(session);
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private async Task PushCallPageAsync(CallPage page)
    {
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Page is null)
        {
            throw new InvalidOperationException("Окно приложения недоступно.");
        }

        if (window.Page is Shell && Shell.Current is not null)
        {
            await Shell.Current.Navigation.PushModalAsync(page, animated: true);
            return;
        }

        await window.Page.Navigation.PushModalAsync(page, animated: true);
    }

    private async void OnCallSignalReceived(string fromUserId, string fromUsername, string signalJson)
    {
        CallSignalMessage? signal;
        try
        {
            signal = JsonSerializer.Deserialize<CallSignalMessage>(signalJson, JsonOptions);
        }
        catch
        {
            return;
        }

        if (signal is null || string.IsNullOrWhiteSpace(signal.Type) || string.IsNullOrWhiteSpace(signal.CallId))
        {
            return;
        }

        signal.FromUserId = fromUserId;
        signal.FromUsername = fromUsername;

        var isGroupInvite = string.Equals(signal.Type, "groupInvite", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(signal.Type, "invite", StringComparison.OrdinalIgnoreCase) || isGroupInvite)
        {
            CrashLog.Step($"{(isGroupInvite ? "group " : string.Empty)}call invite received from={fromUsername} video={signal.Video}");
            if (_active is not null)
            {
                if (string.Equals(_active.CallId, signal.CallId, StringComparison.Ordinal))
                {
                    // Повтор приглашения от звонящего (например, после краткого
                    // обрыва связи): этот вызов уже обрабатывается.
                    return;
                }

                // Вместо busy ставим вызов в очередь ожидания и уведомляем звонящего,
                // что абонент сейчас на другой линии и может принять позже.
                var info = new CallWaitingInfo
                {
                    CallId = signal.CallId,
                    FromUserId = fromUserId,
                    FromUsername = fromUsername,
                    Video = signal.Video,
                    IsGroup = isGroupInvite,
                    GroupTitle = isGroupInvite ? signal.GroupTitle : string.Empty,
                    SpaceId = isGroupInvite ? signal.SpaceId : string.Empty,
                    TopicId = isGroupInvite ? signal.TopicId : null
                };
                SetWaiting(info);
                return;
            }

            if (_recentIncomingEnded.ContainsKey(signal.CallId))
            {
                // Приглашение на уже отклонённый/завершённый вызов не заводим
                // заново — ещё раз сообщаем звонящему отказ.
                _ = SendSignalAsync(fromUserId, new
                {
                    type = isGroupInvite ? "groupDecline" : "decline",
                    callId = signal.CallId
                });
                return;
            }

            if (!_session.IsAuthenticated || AppLockService.IsLocked)
            {
                if (_session.IsAuthenticated)
                {
                    _ = _callLogs.LogMissedAsync(
                        signal.CallId,
                        isGroupInvite ? null : fromUsername,
                        signal.Video,
                        isGroupInvite,
                        signal.GroupTitle,
                        isGroupInvite ? signal.SpaceId : null,
                        isGroupInvite ? signal.TopicId : null,
                        isGroupInvite ? null : fromUserId);
                }

                _ = SendSignalAsync(fromUserId, new
                {
                    type = isGroupInvite ? "groupDecline" : "decline",
                    callId = signal.CallId
                });
                return;
            }

            await StartIncomingAsync(signal, fromUserId, fromUsername, isGroupInvite);
            return;
        }

        if (!string.Equals(signal.Type, "ice", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(signal.Type, "groupIce", StringComparison.OrdinalIgnoreCase))
        {
            CrashLog.Step($"call signal received type={signal.Type} from={fromUsername} active={_active is not null}");
        }

        if (_active is null ||
            !string.Equals(_active.CallId, signal.CallId, StringComparison.Ordinal) ||
            (!_active.IsGroup && !string.Equals(_active.PeerUserId, fromUserId, StringComparison.Ordinal)))
        {
            return;
        }

        if (!_active.IsCaller &&
            _activePage is null &&
            (string.Equals(signal.Type, "end", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(signal.Type, "groupEnd", StringComparison.OrdinalIgnoreCase)))
        {
            _ = CleanupRemoteEndedIncomingAsync(_active);
            return;
        }

        ActiveCallSignal?.Invoke(signal);
    }

    private async Task StartIncomingAsync(
        CallSignalMessage signal,
        string fromUserId,
        string fromUsername,
        bool isGroupInvite,
        bool autoAccept = false)
    {
        var session = new CallSession
        {
            CallId = signal.CallId,
            PeerUserId = fromUserId,
            PeerUsername = isGroupInvite
                ? (string.IsNullOrWhiteSpace(signal.GroupTitle) ? fromUsername : signal.GroupTitle)
                : fromUsername,
            IsVideo = signal.Video,
            IsCaller = false,
            IsGroup = isGroupInvite,
            GroupTitle = isGroupInvite ? signal.GroupTitle : string.Empty,
            SpaceId = isGroupInvite ? signal.SpaceId : string.Empty,
            TopicId = isGroupInvite ? signal.TopicId : null,
            CallerUsername = isGroupInvite ? fromUsername : string.Empty,
            KeyEnvelope = isGroupInvite ? signal.KeyEnvelope : null,
            AutoAccept = autoAccept
        };
        _active = session;
        await _callLogs.BeginIncomingAsync(
            session.CallId,
            isGroupInvite ? null : fromUsername,
            signal.Video,
            isGroupInvite,
            signal.GroupTitle,
            isGroupInvite ? signal.SpaceId : null,
            isGroupInvite ? signal.TopicId : null,
            isGroupInvite ? null : fromUserId);
        if (_active is null ||
            !string.Equals(_active.CallId, session.CallId, StringComparison.Ordinal))
        {
            return;
        }

        // Останавливаем фоновый рингтон/push-уведомление (если звонок
        // пришёл через ntfy до восстановления связи), чтобы не было
        // двойного звука при переходе на живой сигналинг.
        _notifications.CancelIncomingCallNotification(session.CallId);

        if (!AppLifecycle.IsForeground)
        {
            var kind = isGroupInvite
                ? Loc.T("call_log_kind_group", "Групповой звонок") +
                  (string.IsNullOrWhiteSpace(signal.GroupTitle) ? string.Empty : " · " + signal.GroupTitle)
                : (signal.Video
                    ? Loc.T("call_log_kind_in_video", "Входящий видеозвонок")
                    : Loc.T("call_log_kind_in_audio", "Входящий аудиозвонок"));
            var body = isGroupInvite
                ? fromUsername + " · " + kind
                : fromUsername + " · " + (signal.Video
                    ? Loc.T("call_log_video", "Видеозвонок")
                    : Loc.T("call_log_audio", "Аудиозвонок"));
            _notifications.ShowIncomingCallNotification(
                session.CallId,
                Loc.T("call_incoming", "Входящий звонок"),
                body,
                isGroupInvite ? string.Empty : fromUsername,
                signal.Video,
                isGroupInvite);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try { _sound.StartIncomingCallRingtone(); } catch { }
            });
        }

        _ = EnsurePendingIncomingPageAsync();
    }

    private void SetWaiting(CallWaitingInfo info)
    {
        if (_waiting is { } previous &&
            !string.Equals(previous.CallId, info.CallId, StringComparison.Ordinal))
        {
            // Пришло новое приглашение: отказываем предыдущему ожидающему звонящему.
            _ = SendSignalAsync(previous.FromUserId, new
            {
                type = previous.IsGroup ? "groupDecline" : "decline",
                callId = previous.CallId
            });
            _ = _callLogs.LogMissedAsync(
                previous.CallId,
                previous.IsGroup ? null : previous.FromUsername,
                previous.Video,
                previous.IsGroup,
                previous.GroupTitle,
                previous.IsGroup ? previous.SpaceId : null,
                previous.IsGroup ? previous.TopicId : null,
                previous.IsGroup ? null : previous.FromUserId);
            CallWaitingCleared?.Invoke(previous.CallId);
        }

        _waiting = info;
        _ = SendSignalAsync(info.FromUserId, new
        {
            type = "waiting",
            callId = info.CallId
        });
        CallWaitingReceived?.Invoke(info);
    }

    private void ClearWaitingState(string callId)
    {
        if (_waiting is null ||
            !string.Equals(_waiting.CallId, callId, StringComparison.Ordinal))
        {
            return;
        }

        _waiting = null;
        CallWaitingCleared?.Invoke(callId);
    }

    /// <summary>
    /// Переводит текущий активный звонок на удержание и сохраняет его страницу,
    /// чтобы после завершения второго звонка вернуться к разговору.
    /// </summary>
    public async Task AcceptWaitingCallAsync()
    {
        var waiting = _waiting;
        if (waiting is null)
        {
            return;
        }

        try
        {
            _switchingToWaiting = true;
            if (_active is not null)
            {
                var current = _active;
                var currentPage = _activePage;
                var heldOk = false;
                if (currentPage is not null)
                {
                    try
                    {
                        heldOk = await MainThread.InvokeOnMainThreadAsync(
                            () => currentPage.PrepareForWaitingAsync());
                    }
                    catch
                    {
                        heldOk = false;
                    }
                }

                if (heldOk && currentPage is not null)
                {
                    lock (_heldSync)
                    {
                        _held = new HeldCall(current, currentPage);
                    }
                    _active = null;
                    _activePage = null;
                    _pageShownCallId = string.Empty;
                    _deferredTimeoutCts?.Cancel();
                    _deferredTimeoutCts?.Dispose();
                    _deferredTimeoutCts = null;
                }
                else if (currentPage is not null)
                {
                    await MainThread.InvokeOnMainThreadAsync(() => currentPage.CloseForSwitchAsync());
                }
                else
                {
                    EndSession(current.CallId);
                }
            }
        }
        finally
        {
            _switchingToWaiting = false;
        }

        ClearWaitingState(waiting.CallId);
        if (_active is not null)
        {
            return;
        }

        var signal = new CallSignalMessage
        {
            Type = waiting.IsGroup ? "groupInvite" : "invite",
            CallId = waiting.CallId,
            Video = waiting.Video,
            GroupTitle = waiting.GroupTitle,
            SpaceId = waiting.SpaceId,
            TopicId = waiting.TopicId
        };
        await MainThread.InvokeOnMainThreadAsync(() =>
            StartIncomingAsync(signal, waiting.FromUserId, waiting.FromUsername, waiting.IsGroup, autoAccept: true));
    }

    /// <summary>Отклоняет ожидающий входящий вызов, не затрагивая активный.</summary>
    public async Task DeclineWaitingCallAsync()
    {
        var waiting = _waiting;
        if (waiting is null)
        {
            return;
        }

        ClearWaitingState(waiting.CallId);
        _ = _callLogs.LogMissedAsync(
            waiting.CallId,
            waiting.IsGroup ? null : waiting.FromUsername,
            waiting.Video,
            waiting.IsGroup,
            waiting.GroupTitle,
            waiting.IsGroup ? waiting.SpaceId : null,
            waiting.IsGroup ? waiting.TopicId : null,
            waiting.IsGroup ? null : waiting.FromUserId);
        await SendSignalAsync(waiting.FromUserId, new
        {
            type = waiting.IsGroup ? "groupDecline" : "decline",
            callId = waiting.CallId
        });
    }

    private async Task CleanupRemoteEndedIncomingAsync(CallSession session)
    {
        if (_active is null ||
            !string.Equals(_active.CallId, session.CallId, StringComparison.Ordinal))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            try { _sound.StopCallRingtone(); } catch { }
        });
        _notifications.CancelIncomingCallNotification(session.CallId);
        if (!AppLifecycle.IsForeground)
        {
            var group = session.IsGroup;
            var kind = group
                ? Loc.T("call_log_kind_group", "Групповой звонок") +
                  (string.IsNullOrWhiteSpace(session.GroupTitle) ? string.Empty : " · " + session.GroupTitle)
                : (session.IsVideo
                    ? Loc.T("call_log_kind_in_video", "Входящий видеозвонок")
                    : Loc.T("call_log_kind_in_audio", "Входящий аудиозвонок"));
            _notifications.ShowMissedCallNotification(
                Loc.T("call_log_missed", "Пропущенный звонок"),
                session.PeerUsername + " · " + kind,
                group ? string.Empty : session.PeerUsername);
        }

        EndSession(session.CallId);
        await _callLogs.EndAsync(session.CallId, "missed");
    }
}
