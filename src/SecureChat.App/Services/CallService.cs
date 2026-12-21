using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecureChat.App.Pages;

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
    private string _pageShownCallId = string.Empty;
    private CancellationTokenSource? _deferredTimeoutCts;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recentIncomingEnded = new(StringComparer.Ordinal);

    public CallSession? Active => _active;

    public event Action<CallSignalMessage>? ActiveCallSignal;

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
            Invitees = targets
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

    public void EndSession(string callId)
    {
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
        }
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

                _ = _callLogs.LogMissedAsync(
                    signal.CallId,
                    isGroupInvite ? null : fromUsername,
                    signal.Video,
                    isGroupInvite,
                    signal.GroupTitle,
                    isGroupInvite ? signal.SpaceId : null,
                    isGroupInvite ? signal.TopicId : null,
                    isGroupInvite ? null : fromUserId);
                _ = SendSignalAsync(fromUserId, new
                {
                    type = isGroupInvite ? "groupBusy" : "busy",
                    callId = signal.CallId
                });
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
                TopicId = isGroupInvite ? signal.TopicId : null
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
