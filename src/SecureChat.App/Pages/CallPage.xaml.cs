using System.Text.Json;
using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Pages;

/// <summary>Экран 1:1 WebRTC-звонка (аудио/видео).</summary>
public partial class CallPage : ContentPage
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> AllowedReactions = new(StringComparer.Ordinal)
    {
        "❤️", "👍", "😂", "👏", "😮", "🎉", "🙏"
    };

    private readonly CallSession _session;
    private readonly bool _isIncoming;
    private readonly CallService _callService = AppServices.Get<CallService>();
    private readonly AppSession _appSession = AppServices.Get<AppSession>();
    private readonly ApiClient _apiClient = AppServices.Get<ApiClient>();
    private readonly CallLogService _callLogs = AppServices.Get<CallLogService>();
    private readonly NotificationService _notifications = AppServices.Get<NotificationService>();
    private readonly List<CallChatEntry> _callChatEntries = new();
    private bool _chatSending;
    private sealed record CallChatEntry(string Text, bool IsMine, long SentAtUnixMs);

    internal string CallId => _session.CallId;

    /// <summary>Завершает текущий вызов при переключении на ожидающий (EndCall + закрытие страницы).</summary>
    internal Task CloseForSwitchAsync() => CloseFromUserAsync();

    internal bool IsClosedForResume => _closed || _ended;

    /// <summary>Переводит установленный звонок на удержание перед ответом на второй вызов.</summary>
    internal async Task<bool> PrepareForWaitingAsync()
    {
        if (_closed || _ended)
        {
            return false;
        }
        if (!_accepted && !_started)
        {
            // Ещё не принятый/не соединённый вызов удерживать бессмысленно —
            // для такого случая используется прежнее завершение.
            return false;
        }

        _timeoutTimer?.Stop();
        StopAcceptRetry();
        _callHold = true;
        UpdateNativeCallUi();
        try
        {
            await SendWebCommandAsync(new { type = "setHold", on = true });
        }
        catch
        {
            // WebView мог ещё не инициализироваться — удержание всё равно
            // отмечается в сигналинге и нативном UI.
        }
        try
        {
            await _callService.SendHoldSignalAsync(true);
        }
        catch
        {
            // ignore
        }
        return true;
    }

    /// <summary>Снимает удержание после завершения второго звонка.</summary>
    internal async Task ResumeFromHoldingAsync()
    {
        if (_closed || _ended)
        {
            return;
        }

        _callHold = false;
        UpdateNativeCallUi();
        try
        {
            await SendWebCommandAsync(new { type = "setHold", on = false });
        }
        catch
        {
            // ignore
        }
        try
        {
            await _callService.SendHoldSignalAsync(false);
        }
        catch
        {
            // ignore
        }
    }


    public Task DeclineFromNotificationAsync()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await DeclineOrCancelAsync();
            }
            finally
            {
                tcs.TrySetResult(true);
            }
        });
        return tcs.Task;
    }

    private readonly TaskCompletionSource<bool> _webReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _pendingLock = new();
    private readonly Queue<CallSignalMessage> _pendingSignals = new();
    private readonly Queue<object> _pendingGroupWeb = new();
    private readonly Dictionary<string, CallParticipant> _groupRoster = new(StringComparer.Ordinal);
    private readonly HashSet<string> _groupAccepted = new(StringComparer.Ordinal);

    private CallPageServer? _server;
    private WebView? _callWebView;
    private IDispatcherTimer? _timeoutTimer;
    private DateTimeOffset _openedAt;
    private DateTimeOffset _lastInviteSentAt;
    private bool _inviteSending;
    private bool _accepted;
    private bool _started;
    private bool _ended;
    private bool _closed;
    private bool _webInitialized;
    private bool _webViewPrepared;
    private bool _speakerEnabled = true;
    private bool _pipActive;
    private bool _appearedOnce;
    private bool _ringing;
    private bool _offerReceived;
    private int _acceptRetryCount;
    private IDispatcherTimer? _acceptRetryTimer;

    // Состояние нативного оверлея активного звонка (обновляется из JS uiState).
    private bool _nativeUiEnabled = true;
    private bool _callGroup;
    private bool _callVideo;
    private bool _callMuted;
    private bool _callCamOff;
    private bool _callSpeakerOn = true;
    private bool _callSpeakerAvailable;
    private bool _callScreenActive;
    private bool _callScreenPending;
    private bool _callScreenAvailable;
    private bool _callRemoteHasVideo;
    private bool _callPipActive;
    private bool _callLocalSpeaking;
    private bool _callRemoteSpeaking;
    private bool _callHold;
    private bool _callRemoteHold;
    private bool _peerOnAnotherLine;
    private bool _callRecording;
    private bool _callPeerRecording;
    private MemoryStream? _recordingBuffer;
    private string _recordingMime = "audio/webm";
    private long _callConnectedAtMs;
    private string _callConnectionState = "connecting";
    private int _callParticipantCount = 2;
    private bool _reactionPanelBuilt;
    private bool _callE2ee;
    private bool _linkCallStarting;
    private readonly TaskCompletionSource<string> _groupKeyReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, UserProfileDto> _profileCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EncryptedEnvelope> _groupKeyEnvelopes =
        new(StringComparer.Ordinal);

    internal WebView? CallWebViewControl => _callWebView;

    private void StartRinging()
    {
        if (!_isIncoming || _ringing)
        {
            return;
        }

        _ringing = true;
        try
        {
            AppServices.Get<SoundService>().StartIncomingCallRingtone();
        }
        catch
        {
            // Звук не критичен для звонка.
        }
    }

    private void StopRinging()
    {
        _ringing = false;
        try
        {
            AppServices.Get<SoundService>().StopCallRingtone();
        }
        catch
        {
            // ignore
        }
    }

    public CallPage(CallSession session, bool isIncoming)
    {
        _session = session;
        _isIncoming = isIncoming;
        InitializeComponent();

        PeerNameLabel.Text = session.PeerUsername;
        PeerInitialLabel.Text = string.IsNullOrWhiteSpace(session.PeerUsername)
            ? "?"
            : session.PeerUsername[..1].ToUpperInvariant();
        CallKindIcon.Source = session.IsGroup
            ? "icon_group_accent.png"
            : session.IsVideo ? "icon_video_accent.png" : "icon_phone_accent.png";
        CallKindLabel.Text = session.IsGroup
            ? Loc.T("call_group", "Групповой звонок")
            : session.IsVideo
                ? Loc.T("call_video", "Видеозвонок")
                : Loc.T("call_audio", "Аудиозвонок");
        CallStatusLabel.Text = isIncoming
            ? Loc.T("call_incoming", "Входящий звонок")
            : Loc.T("call_outgoing", "Вызов…");
        IncomingActions.IsVisible = isIncoming;
        CancelButtonContainer.IsVisible = !isIncoming;
        _callGroup = session.IsGroup;
        _callVideo = session.IsVideo;
        _callParticipantCount = session.IsGroup ? Math.Max(1, session.Invitees.Count + 1) : 2;
        _callScreenAvailable = DeviceInfo.Platform == DevicePlatform.Android;
        BuildNativeReactionPanel();
        InitializeNativeOverlayTexts();
        if (session.IsGroup)
        {
            var self = _appSession.User;
            if (self is not null)
            {
                _groupRoster[self.Id] = new CallParticipant
                {
                    UserId = self.Id,
                    Username = self.Username
                };
            }
        }

        _callService.ActiveCallSignal += OnActiveCallSignal;
        _callService.CallWaitingReceived += OnCallWaitingReceived;
        _callService.CallWaitingCleared += OnCallWaitingCleared;
        NativeChatButton.IsVisible = !session.IsGroup && !session.IsLinkRoom;
        NativeChatPanel.IsVisible = false;
        Unloaded += OnPageUnloaded;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        DeviceDisplay.Current.KeepScreenOn = true;
        if (_appearedOnce)
        {
            return;
        }

        _appearedOnce = true;
        _openedAt = DateTimeOffset.UtcNow;

        _timeoutTimer = Dispatcher.CreateTimer();
        _timeoutTimer.Interval = TimeSpan.FromSeconds(1);
        _timeoutTimer.Tick += OnTimeoutTick;
        _timeoutTimer.Start();

        if (_session.IsLinkRoom)
        {
            _ = StartLinkRoomAsync();
        }
        else if (_isIncoming)
        {
            StartRinging();
        }
        else
        {
            _ = _session.IsGroup ? SendGroupInvitesAsync() : SendInviteAsync();
        }

        if (_isIncoming && _session.AutoAccept)
        {
            _ = AutoAcceptAsync();
        }
    }

    private async Task StartLinkRoomAsync()
    {
        if (_started || _closed || _ended || _accepted || _linkCallStarting)
        {
            return;
        }

        _linkCallStarting = true;
        try
        {
            if (!await CallPermissions.EnsureAsync(_session.IsVideo))
            {
                await ShowEndedAsync(
                    Loc.T("call_permission_denied", "Нужен доступ к микрофону и камере."),
                    logOutcome: "failed");
                return;
            }

            if (_closed || _ended)
            {
                return;
            }

            _accepted = true;
            _timeoutTimer?.Stop();
            CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");
            await _callLogs.MarkStartedAsync(_session.CallId);
            await StartGroupWebRtcAsync(isCaller: _session.IsCaller);
        }
        finally
        {
            _linkCallStarting = false;
        }
    }

    private async Task AutoAcceptAsync()
    {
        await Task.Delay(150);
        if (_closed || _ended || !_isIncoming || _session.CallId.Length == 0)
        {
            return;
        }
        MainThread.BeginInvokeOnMainThread(() => OnAnswerClicked(this, EventArgs.Empty));
    }


    private void OnPageUnloaded(object? sender, EventArgs e)
    {
        DeviceDisplay.Current.KeepScreenOn = false;
        if (_closed)
        {
            return;
        }

        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        StopAcceptRetry();
        _timeoutTimer?.Stop();
        UnsubscribeCallService();
        if (!_ended)
        {
            _ended = true;
            var outcome = (_accepted || _started)
                ? "completed"
                : _isIncoming ? "missed" : "cancelled";
            _ = _callLogs.EndAsync(_session.CallId, outcome);
            if (_session.IsGroup)
            {
                _ = NotifyGroupLeftAsync();
            }
            else
            {
                _ = _callService.SendSignalAsync(_session.PeerUserId, new
                {
                    type = "end",
                    callId = _session.CallId
                });
            }
        }

        CloseWebResources();
        _callService.EndSession(_session.CallId);
    }

    private void UnsubscribeCallService()
    {
        _callService.ActiveCallSignal -= OnActiveCallSignal;
        _callService.CallWaitingReceived -= OnCallWaitingReceived;
        _callService.CallWaitingCleared -= OnCallWaitingCleared;
    }

    private void OnCallWaitingReceived(CallWaitingInfo info)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_closed || _ended)
            {
                return;
            }

            var name = info.IsGroup && !string.IsNullOrWhiteSpace(info.GroupTitle)
                ? info.GroupTitle
                : info.FromUsername;
            WaitingBannerLabel.Text = string.Format(
                Loc.T("call_waiting_incoming", "Входящий звонок: {0}"), name);
            WaitingAnswerButton.Text = Loc.T("call_answer", "Ответить");
            WaitingDeclineButton.Text = Loc.T("call_decline", "Отклонить");
            WaitingAnswerButton.IsEnabled = true;
            WaitingDeclineButton.IsEnabled = true;
            WaitingBanner.IsVisible = true;
            StatusBanners.IsVisible = true;
        });
    }

    private void OnCallWaitingCleared(string callId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            WaitingBanner.IsVisible = false;
            StatusBanners.IsVisible = LocalHoldBanner.IsVisible || RemoteHoldBanner.IsVisible;
        });
    }

    private async void OnAcceptWaitingClicked(object? sender, EventArgs e)
    {
        WaitingAnswerButton.IsEnabled = false;
        WaitingDeclineButton.IsEnabled = false;
        try
        {
            await _callService.AcceptWaitingCallAsync();
        }
        finally
        {
            WaitingBanner.IsVisible = false;
            StatusBanners.IsVisible = LocalHoldBanner.IsVisible || RemoteHoldBanner.IsVisible;
        }
    }

    private async void OnDeclineWaitingClicked(object? sender, EventArgs e)
    {
        WaitingAnswerButton.IsEnabled = false;
        WaitingDeclineButton.IsEnabled = false;
        try
        {
            await _callService.DeclineWaitingCallAsync();
        }
        finally
        {
            WaitingBanner.IsVisible = false;
            StatusBanners.IsVisible = LocalHoldBanner.IsVisible || RemoteHoldBanner.IsVisible;
        }
    }

    protected override bool OnBackButtonPressed()
    {
        _ = DeclineOrCancelAsync();
        return true;
    }

    private async Task SendInviteAsync(bool isRetry = false)
    {
        if (_ended)
        {
            return;
        }

        _lastInviteSentAt = DateTimeOffset.UtcNow;
        var sent = await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = "invite",
            callId = _session.CallId,
            video = _session.IsVideo
        });
        if (!sent && !isRetry)
        {
            CallStatusLabel.Text = Loc.T("call_no_connection", "Нет соединения с сервером.");
            await Task.Delay(1500);
            _ended = true;
            await _callLogs.EndAsync(_session.CallId, "failed");
            await ClosePageAsync();
        }
    }

    private async Task SendGroupInvitesAsync(bool isRetry = false)
    {
        if (_ended || _session.IsLinkRoom)
        {
            return;
        }

        _lastInviteSentAt = DateTimeOffset.UtcNow;
        var invited = 0;
        foreach (var participant in _session.Invitees)
        {
            EncryptedEnvelope? keyEnvelope = null;
            try
            {
                keyEnvelope = await GetOrCreateKeyEnvelopeAsync(participant);
            }
            catch (Exception ex)
            {
                CrashLog.Step("group key wrap failed: " + ex.GetType().Name);
            }

            var sent = await _callService.SendSignalAsync(participant.UserId, new
            {
                type = "groupInvite",
                callId = _session.CallId,
                video = _session.IsVideo,
                groupTitle = _session.GroupTitle,
                spaceId = _session.SpaceId,
                topicId = _session.TopicId,
                keyEnvelope
            });
            if (sent)
            {
                invited++;
            }
        }

        if (invited == 0 && !_ended && !isRetry)
        {
            CallStatusLabel.Text = Loc.T("call_no_connection", "Нет соединения с сервером.");
            await Task.Delay(1500);
            _ended = true;
            await _callLogs.EndAsync(_session.CallId, "failed");
            await ClosePageAsync();
        }
    }

    private async Task ResendInvitesIfNeededAsync()
    {
        if (_isIncoming || _ended || _accepted || _started || _session.IsLinkRoom)
        {
            _inviteSending = false;
            return;
        }

        try
        {
            if (_session.IsGroup)
            {
                await SendGroupInvitesAsync(isRetry: true);
            }
            else
            {
                await SendInviteAsync(isRetry: true);
            }
        }
        finally
        {
            _inviteSending = false;
        }
    }

    private void OnTimeoutTick(object? sender, EventArgs e)
    {
        UpdateNativeCallTimer();
        if (_peerOnAnotherLine)
        {
            // Собеседник на другой линии: не отваливаем по таймауту и не шлём
            // повторные приглашения, пока он не примет или не отклонит вызов.
            return;
        }

        if (_accepted || _started || _ended || _session.IsLinkRoom)
        {
            _timeoutTimer?.Stop();
            return;
        }

        if (DateTimeOffset.UtcNow - _openedAt >= TimeSpan.FromSeconds(45))
        {
            _timeoutTimer?.Stop();
            _ = DeclineOrCancelAsync(noAnswer: true);
            return;
        }

        if (!_isIncoming &&
            !_inviteSending &&
            DateTimeOffset.UtcNow - _lastInviteSentAt >= TimeSpan.FromSeconds(3))
        {
            _inviteSending = true;
            _ = ResendInvitesIfNeededAsync();
        }
    }

    private async void OnAnswerClicked(object? sender, EventArgs e)
    {
        if (_accepted || _ended || !_isIncoming)
        {
            return;
        }

        if (!await CallPermissions.EnsureAsync(_session.IsVideo))
        {
            CallStatusLabel.Text = Loc.T("call_permission_denied", "Нужен доступ к микрофону и камере.");
            return;
        }

        _accepted = true;
        _timeoutTimer?.Stop();
        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        AnswerButton.IsEnabled = false;
        DeclineButton.IsEnabled = false;
        CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");

        await _callLogs.MarkStartedAsync(_session.CallId);
        await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = _session.IsGroup ? "groupAccept" : "accept",
            callId = _session.CallId,
            video = _session.IsVideo
        });
        StartAcceptRetry();
        if (_session.IsGroup && _groupRoster.Count > 1)
        {
            _offerReceived = true;
            StopAcceptRetry();
        }

        if (_session.IsGroup)
        {
            await StartGroupWebRtcAsync(isCaller: false);
        }
        else
        {
            await StartWebRtcAsync(isCaller: false);
        }
    }

    private void StartAcceptRetry()
    {
        StopAcceptRetry();
        _offerReceived = false;
        _acceptRetryCount = 0;
        _acceptRetryTimer = Dispatcher.CreateTimer();
        _acceptRetryTimer.Interval = TimeSpan.FromSeconds(2);
        _acceptRetryTimer.Tick += OnAcceptRetryTick;
        _acceptRetryTimer.Start();
    }

    private void OnAcceptRetryTick(object? sender, EventArgs e)
    {
        if (_ended || _closed || _offerReceived)
        {
            StopAcceptRetry();
            return;
        }

        if (++_acceptRetryCount > 8)
        {
            StopAcceptRetry();
            return;
        }

        _ = _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = _session.IsGroup ? "groupAccept" : "accept",
            callId = _session.CallId,
            video = _session.IsVideo
        });
    }

    private void StopAcceptRetry()
    {
        if (_acceptRetryTimer is not null)
        {
            _acceptRetryTimer.Stop();
            _acceptRetryTimer = null;
        }
    }

    private async void OnDeclineClicked(object? sender, EventArgs e) =>
        await DeclineOrCancelAsync();

    private async Task DeclineOrCancelAsync(bool noAnswer = false)
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        _timeoutTimer?.Stop();
        StopAcceptRetry();
        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        var logOutcome = _isIncoming && !_accepted
            ? (noAnswer ? "missed" : "declined")
            : noAnswer && !_accepted && !_started
                ? "no_answer"
                : (_accepted || _started ? "completed" : "cancelled");
        await _callLogs.EndAsync(_session.CallId, logOutcome);
        if (logOutcome == "missed")
        {
            MaybeShowMissedNotification();
        }

        if (_session.IsGroup)
        {
            if (_isIncoming && !_accepted)
            {
                await _callService.SendSignalAsync(_session.PeerUserId, new
                {
                    type = "groupDecline",
                    callId = _session.CallId
                });
            }
            else if (_accepted || _started)
            {
                await NotifyGroupLeftAsync();
            }
            else
            {
                await NotifyGroupEndedAsync();
            }
        }
        else
        {
            var type = _isIncoming && !_accepted ? "decline" : noAnswer ? "end" : "end";
            await _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type,
                callId = _session.CallId
            });
        }

        await ClosePageAsync();
    }

    private void MaybeShowMissedNotification()
    {
        if (AppLifecycle.IsForeground)
        {
            return;
        }

        try
        {
            var group = _session.IsGroup;
            var kind = group
                ? Loc.T("call_log_kind_group", "Групповой звонок") +
                  (string.IsNullOrWhiteSpace(_session.GroupTitle) ? string.Empty : " · " + _session.GroupTitle)
                : (_session.IsVideo
                    ? Loc.T("call_log_kind_in_video", "Входящий видеозвонок")
                    : Loc.T("call_log_kind_in_audio", "Входящий аудиозвонок"));
            _notifications.ShowMissedCallNotification(
                Loc.T("call_log_missed", "Пропущенный звонок"),
                (_isIncoming && !string.IsNullOrWhiteSpace(_session.PeerUsername)
                    ? _session.PeerUsername + " · "
                    : string.Empty) + kind,
                group ? string.Empty : _session.PeerUsername);
        }
        catch
        {
            // Уведомление не критично.
        }
    }

    private IEnumerable<string> GetGroupSignalTargets()
    {
        var selfId = _appSession.User?.Id ?? string.Empty;
        return _groupRoster.Keys
            .Where(id => !string.IsNullOrWhiteSpace(id) &&
                         !string.Equals(id, selfId, StringComparison.Ordinal))
            .ToList();
    }

    private async Task NotifyGroupLeftAsync()
    {
        if (_session.IsLinkRoom)
        {
            return;
        }

        if (_session.IsCaller && !_accepted && _groupAccepted.Count == 0)
        {
            await NotifyGroupEndedAsync();
            return;
        }

        var selfId = _appSession.User?.Id ?? string.Empty;
        foreach (var target in _groupRoster.Keys
                     .Where(id => !string.IsNullOrWhiteSpace(id) &&
                                  !string.Equals(id, selfId, StringComparison.Ordinal))
                     .ToList())
        {
            await _callService.SendSignalAsync(target, new
            {
                type = "groupLeave",
                callId = _session.CallId
            });
        }

        if (_session.IsCaller)
        {
            foreach (var invitee in _session.Invitees)
            {
                if (string.IsNullOrWhiteSpace(invitee.UserId) ||
                    string.Equals(invitee.UserId, selfId, StringComparison.Ordinal) ||
                    _groupRoster.ContainsKey(invitee.UserId))
                {
                    continue;
                }

                await _callService.SendSignalAsync(invitee.UserId, new
                {
                    type = "groupEnd",
                    callId = _session.CallId
                });
            }
        }
    }

    private async Task NotifyGroupEndedAsync()
    {
        if (_session.IsLinkRoom)
        {
            return;
        }

        var selfId = _appSession.User?.Id ?? string.Empty;
        var targets = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(_session.PeerUserId))
        {
            targets.Add(_session.PeerUserId);
        }

        foreach (var invitee in _session.Invitees)
        {
            if (!string.IsNullOrWhiteSpace(invitee.UserId))
            {
                targets.Add(invitee.UserId);
            }
        }

        foreach (var userId in _groupRoster.Keys)
        {
            targets.Add(userId);
        }

        targets.Remove(selfId);
        targets.Remove(string.Empty);
        foreach (var target in targets)
        {
            await _callService.SendSignalAsync(target, new
            {
                type = "groupEnd",
                callId = _session.CallId
            });
        }
    }

    private void OnActiveCallSignal(CallSignalMessage signal)
    {
        if (_closed || !string.Equals(signal.CallId, _session.CallId, StringComparison.Ordinal))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() => _ = HandleSignalAsync(signal));
    }

    private async Task HandleSignalAsync(CallSignalMessage signal)
    {
        if (_closed)
        {
            return;
        }

        if (_session.IsGroup)
        {
            await HandleGroupSignalAsync(signal);
            return;
        }

        switch (signal.Type)
        {
            case "accept":
                if (_session.IsCaller && !_accepted && !_started)
                {
                    _accepted = true;
                    _timeoutTimer?.Stop();
                    CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");
                    await _callLogs.MarkStartedAsync(_session.CallId);
                    await StartWebRtcAsync(isCaller: true);
                }

                break;

            case "decline":
                await ShowEndedAsync(Loc.T("call_declined", "Звонок отклонён."), logOutcome: "declined");
                break;

            case "busy":
                await ShowEndedAsync(Loc.T("call_busy", "Собеседник занят."), logOutcome: "busy");
                break;

            case "waiting":
                ShowPeerOnOtherLineHint();
                break;

            case "hold":
                await SendWebCommandAsync(new
                {
                    type = "hold",
                    on = signal.HoldOn,
                    fromUserId = signal.FromUserId,
                    fromUsername = signal.FromUsername
                });
                break;

            case "record":
                _callPeerRecording = signal.HoldOn;
                await SendWebCommandAsync(new
                {
                    type = "record",
                    on = signal.HoldOn,
                    fromUsername = signal.FromUsername
                });
                break;

            case "screen":
                await SendWebCommandAsync(new
                {
                    type = "remoteScreen",
                    on = signal.HoldOn,
                    hasCamera = signal.Camera
                });
                break;

            case "end":
                await ShowEndedAsync(Loc.T("call_ended", "Звонок завершён."));
                break;

            case "chat":
                if (signal.Envelope is not null && !string.IsNullOrWhiteSpace(signal.FromUsername))
                {
                    var text = await DecryptCallChatEnvelopeAsync(signal.Envelope, signal.FromUsername);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        _callChatEntries.Add(new CallChatEntry(
                            text,
                            false,
                            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                        TrimCallChatEntries();
                        if (NativeChatPanel.IsVisible)
                        {
                            await RefreshNativeChatAsync();
                        }
                    }
                }
                break;

            case "reaction" when !string.IsNullOrEmpty(signal.Emoji) && AllowedReactions.Contains(signal.Emoji):
                await SendWebCommandAsync(new { type = "reaction", emoji = signal.Emoji });
                break;

            case "offer":
            case "answer":
            case "ice":
                if (signal.Type == "offer")
                {
                    _offerReceived = true;
                    StopAcceptRetry();
                }

                await DeliverToWebAsync(signal);
                break;
        }
    }

    private async Task HandleGroupSignalAsync(CallSignalMessage signal)
    {
        switch (signal.Type)
        {
            case "groupAccept":
                if (!_session.IsCaller || string.IsNullOrWhiteSpace(signal.FromUserId))
                {
                    return;
                }

                _groupAccepted.Add(signal.FromUserId);
                _groupRoster[signal.FromUserId] = new CallParticipant
                {
                    UserId = signal.FromUserId,
                    Username = signal.FromUsername
                };
                try
                {
                    await SendGroupKeyAsync(_groupRoster[signal.FromUserId]);
                }
                catch (Exception ex)
                {
                    CrashLog.Step("group key send failed: " + ex.GetType().Name);
                }

                if (!_started)
                {
                    _accepted = true;
                    _timeoutTimer?.Stop();
                    CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");
                    await _callLogs.MarkStartedAsync(_session.CallId);
                    await StartGroupWebRtcAsync(isCaller: true);
                }

                await BroadcastGroupRosterAsync();
                break;

            case "groupRoster":
                if (signal.Members is not null)
                {
                    foreach (var member in signal.Members)
                    {
                        if (!string.IsNullOrWhiteSpace(member.UserId) &&
                            !string.IsNullOrWhiteSpace(member.Username))
                        {
                            _groupRoster[member.UserId] = member;
                        }
                    }
                }

                var self = _appSession.User;
                if (self is not null)
                {
                    _groupRoster[self.Id] = new CallParticipant
                    {
                        UserId = self.Id,
                        Username = self.Username
                    };
                }

                StopAcceptRetry();
                await SendGroupWebAsync(new
                {
                    type = "groupRoster",
                    members = _groupRoster.Values.ToList()
                });
                break;

            case "groupOffer":
                if (!string.IsNullOrWhiteSpace(signal.FromUserId) && signal.Sdp is not null)
                {
                    StopAcceptRetry();
                    _offerReceived = true;
                    await SendGroupWebAsync(new
                    {
                        type = "groupOffer",
                        fromUserId = signal.FromUserId,
                        fromUsername = signal.FromUsername,
                        sdp = signal.Sdp
                    });
                }

                break;

            case "groupAnswer":
                if (!string.IsNullOrWhiteSpace(signal.FromUserId) && signal.Sdp is not null)
                {
                    _offerReceived = true;
                    StopAcceptRetry();
                    await SendGroupWebAsync(new
                    {
                        type = "groupAnswer",
                        fromUserId = signal.FromUserId,
                        fromUsername = signal.FromUsername,
                        sdp = signal.Sdp
                    });
                }

                break;

            case "groupIce":
                if (!string.IsNullOrWhiteSpace(signal.FromUserId) && signal.Candidate is not null)
                {
                    await SendGroupWebAsync(new
                    {
                        type = "groupIce",
                        fromUserId = signal.FromUserId,
                        candidate = signal.Candidate
                    });
                }

                break;

            case "groupKeyRequest":
                if (!_session.IsCaller || string.IsNullOrWhiteSpace(signal.FromUserId))
                {
                    break;
                }

                var requesterAllowed = _groupAccepted.Contains(signal.FromUserId) ||
                    _groupRoster.ContainsKey(signal.FromUserId) ||
                    _session.Invitees.Any(item => string.Equals(item.UserId, signal.FromUserId, StringComparison.Ordinal));
                if (!requesterAllowed)
                {
                    break;
                }

                CallParticipant? requester = null;
                if (_groupRoster.TryGetValue(signal.FromUserId, out var rosterMember))
                {
                    requester = rosterMember;
                }
                else
                {
                    requester = _session.Invitees.FirstOrDefault(item =>
                        string.Equals(item.UserId, signal.FromUserId, StringComparison.Ordinal));
                }

                requester ??= new CallParticipant
                {
                    UserId = signal.FromUserId,
                    Username = signal.FromUsername
                };
                if (string.IsNullOrWhiteSpace(requester.Username))
                {
                    requester = new CallParticipant
                    {
                        UserId = requester.UserId,
                        Username = signal.FromUsername
                    };
                }

                lock (_groupKeyEnvelopes)
                {
                    _groupKeyEnvelopes.Remove(requester.UserId);
                }

                try
                {
                    await SendGroupKeyAsync(requester);
                }
                catch (Exception ex)
                {
                    CrashLog.Step("group key resend failed: " + ex.GetType().Name);
                }
                break;

            case "groupKey":
                if (signal.KeyEnvelope is not null)
                {
                    await TryApplyGroupKeyEnvelopeAsync(signal.KeyEnvelope, signal.FromUserId, signal.FromUsername);
                }
                break;

            case "groupLeave":
                if (!string.IsNullOrWhiteSpace(signal.FromUserId))
                {
                    _groupRoster.Remove(signal.FromUserId);
                    _groupAccepted.Remove(signal.FromUserId);
                    await SendGroupWebAsync(new { type = "groupLeave", fromUserId = signal.FromUserId });
                }

                break;

            case "groupEnd":
                await ShowEndedAsync(Loc.T("call_ended", "Звонок завершён."));
                break;

            case "groupDecline":
            case "groupBusy":
                break;

            case "waiting":
                ShowPeerOnOtherLineHint();
                break;

            case "hold":
                await SendWebCommandAsync(new
                {
                    type = "hold",
                    on = signal.HoldOn,
                    fromUserId = signal.FromUserId,
                    fromUsername = signal.FromUsername
                });
                break;

            case "record":
                _callPeerRecording = signal.HoldOn;
                await SendWebCommandAsync(new
                {
                    type = "record",
                    on = signal.HoldOn,
                    fromUsername = signal.FromUsername
                });
                break;

            case "screen":
                await SendWebCommandAsync(new
                {
                    type = "remoteScreen",
                    on = signal.HoldOn,
                    hasCamera = signal.Camera
                });
                break;

            case "reaction" when !string.IsNullOrEmpty(signal.Emoji) && AllowedReactions.Contains(signal.Emoji):
                await SendGroupWebAsync(new { type = "reaction", emoji = signal.Emoji });
                break;
        }
    }

    private async Task SendGroupWebAsync(object payload)
    {
        lock (_pendingLock)
        {
            if (!_webInitialized)
            {
                _pendingGroupWeb.Enqueue(payload);
                return;
            }
        }

        await SendWebCommandAsync(payload);
    }

    private async Task<UserProfileDto> GetProfileCachedAsync(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ArgumentException("Пустое имя пользователя.", nameof(username));
        }

        lock (_profileCache)
        {
            if (_profileCache.TryGetValue(username, out var cached))
            {
                return cached;
            }
        }

        var profile = await _apiClient.GetUserAsync(
            _appSession.ServerUrl,
            _appSession.Token ?? string.Empty,
            username);
        lock (_profileCache)
        {
            _profileCache[username] = profile;
        }
        return profile;
    }

    private async Task<EncryptedEnvelope?> GetOrCreateKeyEnvelopeAsync(CallParticipant participant)
    {
        if (!_session.IsGroup ||
            string.IsNullOrWhiteSpace(_session.E2eeKey) ||
            string.IsNullOrWhiteSpace(participant.UserId) ||
            string.IsNullOrWhiteSpace(participant.Username))
        {
            return null;
        }

        lock (_groupKeyEnvelopes)
        {
            if (_groupKeyEnvelopes.TryGetValue(participant.UserId, out var cached))
            {
                return cached;
            }
        }

        var self = _appSession.User;
        var identity = _appSession.Identity;
        if (self is null || identity is null)
        {
            return null;
        }

        var recipient = await GetProfileCachedAsync(participant.Username);
        if (!string.Equals(recipient.Id, participant.UserId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Профиль участника не совпадает с идентификатором.");
        }

        var envelope = CallE2ee.Wrap(
            identity,
            self,
            recipient,
            _session.CallId,
            _session.E2eeKey,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        lock (_groupKeyEnvelopes)
        {
            _groupKeyEnvelopes[participant.UserId] = envelope;
        }
        return envelope;
    }

    private async Task SendGroupKeyAsync(CallParticipant participant)
    {
        if (!_session.IsCaller ||
            !_session.IsGroup ||
            _session.IsLinkRoom ||
            string.IsNullOrWhiteSpace(_session.E2eeKey) ||
            string.IsNullOrWhiteSpace(participant.UserId))
        {
            return;
        }

        var envelope = await GetOrCreateKeyEnvelopeAsync(participant);
        if (envelope is null)
        {
            return;
        }

        await _callService.SendSignalAsync(participant.UserId, new
        {
            type = "groupKey",
            callId = _session.CallId,
            keyEnvelope = envelope
        });
    }

    private async Task<bool> TryApplyGroupKeyEnvelopeAsync(
        EncryptedEnvelope envelope,
        string senderId,
        string senderUsername)
    {
        if (_session.IsLinkRoom ||
            _session.IsCaller ||
            string.IsNullOrWhiteSpace(_session.CallId) ||
            string.IsNullOrWhiteSpace(senderId) ||
            string.IsNullOrWhiteSpace(senderUsername) ||
            !string.Equals(senderId, _session.PeerUserId, StringComparison.Ordinal))
        {
            return false;
        }

        var self = _appSession.User;
        var identity = _appSession.Identity;
        if (self is null || identity is null)
        {
            return false;
        }

        try
        {
            var sender = await GetProfileCachedAsync(senderUsername);
            if (!string.Equals(sender.Id, senderId, StringComparison.Ordinal))
            {
                return false;
            }

            var key = CallE2ee.Unwrap(envelope, identity, self.Id, senderId, sender, _session.CallId);
            _session.E2eeKey = key;
            _groupKeyReady.TrySetResult(key);
            MainThread.BeginInvokeOnMainThread(UpdateNativeCallUi);
            return true;
        }
        catch (Exception ex)
        {
            CrashLog.Step("group key decrypt failed: " + ex.GetType().Name);
            return false;
        }
    }

    private async Task<string> ResolveGroupKeyAsync()
    {
        if (!string.IsNullOrWhiteSpace(_session.E2eeKey))
        {
            return _session.E2eeKey;
        }

        if (!_session.IsGroup || _session.IsLinkRoom || _session.IsCaller)
        {
            return string.Empty;
        }

        if (_session.KeyEnvelope is not null)
        {
            if (await TryApplyGroupKeyEnvelopeAsync(
                    _session.KeyEnvelope,
                    _session.PeerUserId,
                    _session.CallerUsername))
            {
                return _session.E2eeKey;
            }
        }

        for (var attempt = 0; attempt < 5 && !_closed && !_ended; attempt++)
        {
            if (!string.IsNullOrWhiteSpace(_session.PeerUserId))
            {
                await _callService.SendSignalAsync(_session.PeerUserId, new
                {
                    type = "groupKeyRequest",
                    callId = _session.CallId
                });
            }

            var completed = await Task.WhenAny(_groupKeyReady.Task, Task.Delay(1800));
            if (completed == _groupKeyReady.Task)
            {
                return await _groupKeyReady.Task;
            }
        }

        return string.Empty;
    }

    private async Task BroadcastGroupRosterAsync()
    {
        var members = _groupRoster.Values.ToList();
        await SendGroupWebAsync(new { type = "groupRoster", members });
        var selfId = _appSession.User?.Id ?? string.Empty;
        foreach (var userId in _groupAccepted.Where(id => !string.Equals(id, selfId, StringComparison.Ordinal)))
        {
            await _callService.SendSignalAsync(userId, new
            {
                type = "groupRoster",
                callId = _session.CallId,
                members
            });
        }
    }

    private async Task DeliverToWebAsync(CallSignalMessage signal)
    {
        lock (_pendingLock)
        {
            if (!_webInitialized)
            {
                _pendingSignals.Enqueue(signal);
                return;
            }
        }

        await SendSignalToWebAsync(signal);
    }

    private async Task SendSignalToWebAsync(CallSignalMessage signal)
    {
        switch (signal.Type)
        {
            case "offer" when signal.Sdp is { } sdp:
                await SendWebCommandAsync(new { type = "remoteOffer", sdp });
                break;
            case "answer" when signal.Sdp is { } sdp:
                await SendWebCommandAsync(new { type = "remoteAnswer", sdp });
                break;
            case "ice" when signal.Candidate is { } candidate:
                await SendWebCommandAsync(new { type = "remoteIce", candidate });
                break;
        }
    }

    private void ShowPeerOnOtherLineHint()
    {
        if (_ended || _closed || _accepted || _started)
        {
            return;
        }

        _peerOnAnotherLine = true;
        var hint = Loc.T("call_peer_on_other_line", "Собеседник на другой линии · может принять позже");
        CallStatusLabel.Text = hint;
        NativeStatusLabel.Text = hint;
        _ = SendWebCommandAsync(new { type = "waitingHint", text = hint });
    }

    private void InitializeNativeOverlayTexts()
    {
        var title = _session.IsGroup ? _session.GroupTitle : _session.PeerUsername;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = _session.IsGroup ? Loc.T("call_group", "Групповой звонок") : _session.PeerUsername;
        }
        var initial = string.IsNullOrWhiteSpace(title) ? "?" : title[..1].ToUpperInvariant();
        NativeNameLabel.Text = title;
        NativePlaceholderName.Text = title;
        NativeAvatarLabel.Text = initial;
        NativePlaceholderAvatar.Text = initial;
        NativePlaceholderStatus.Text = Loc.T("call_connecting", "Соединение…");
        NativeStatusLabel.Text = Loc.T("call_connecting", "Соединение…");
        NativeTimerLabel.Text = "00:00";
        NativeParticipantsLabel.IsVisible = _callGroup;
        NativeParticipantsLabel.Text = string.Format(Loc.T("call_participants", "Участники: {0}"), _callParticipantCount);
        NativeInviteButton.Text = Loc.T("call_link_share", "Ссылка");
        NativeE2eeLabel.Text = Loc.T("call_e2ee_badge", "E2EE");
    }

    private void BuildNativeReactionPanel()
    {
        if (_reactionPanelBuilt)
        {
            return;
        }
        _reactionPanelBuilt = true;
        foreach (var emoji in AllowedReactions)
        {
            var button = new Button
            {
                Text = emoji,
                FontSize = 19,
                WidthRequest = 40,
                HeightRequest = 40,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                CornerRadius = 20,
                MinimumWidthRequest = 0,
                MinimumHeightRequest = 0
            };
            button.Clicked += OnNativeReactionClicked;
            NativeReactionButtons.Children.Add(button);
        }
    }

    private void OnNativeReactionButtonClicked(object? sender, EventArgs e)
    {
        NativeChatPanel.IsVisible = false;
        NativeReactionPanel.IsVisible = !NativeReactionPanel.IsVisible;
    }

    private async void OnNativeReactionClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { Text: { Length: > 0 } emoji })
        {
            return;
        }
        NativeReactionPanel.IsVisible = false;
        await SendWebCommandAsync(new { type = "command", name = "react", emoji });
    }

    private async Task SaveRecordingAsync(JsonElement root)
    {
        var buffer = _recordingBuffer;
        _recordingBuffer = null;
        if (buffer is null || buffer.Length == 0)
        {
            buffer?.Dispose();
            return;
        }
        byte[] bytes;
        string mime = _recordingMime;
        try { bytes = buffer.ToArray(); }
        finally { buffer.Dispose(); }
        if (!string.IsNullOrWhiteSpace(mime) && root.TryGetProperty("mime", out var mimeEl) &&
            mimeEl.ValueKind == JsonValueKind.String)
        {
            mime = mimeEl.GetString() ?? mime;
        }
        var fileName = $"SecureChat-call-{DateTime.Now:yyyyMMdd-HHmmss}.webm";
        var result = await AppServices.Get<MediaSaveService>().SaveAsync(fileName, mime, bytes);
        if (string.IsNullOrWhiteSpace(result) || result.Contains("Не удалось", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            try
            {
                await DisplayAlert(
                    Loc.T("call_record_saved_title", "Запись звонка"),
                    string.Format(Loc.T("call_record_saved", "Запись сохранена: {0}"), result),
                    "OK");
            }
            catch { }
        });
    }

    private async void OnNativeCallCommandClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string command } || string.IsNullOrWhiteSpace(command))
        {
            return;
        }
        NativeReactionPanel.IsVisible = false;
        await SendWebCommandAsync(new { type = "command", name = command });
    }

    private void OnNativeChatButtonClicked(object? sender, EventArgs e)
    {
        if (_session.IsGroup || _session.IsLinkRoom)
        {
            return;
        }
        NativeReactionPanel.IsVisible = false;
        if (NativeChatPanel.IsVisible)
        {
            NativeChatPanel.IsVisible = false;
            NativeChatInput.Unfocus();
            return;
        }
        NativeChatPanel.IsVisible = true;
        NativeChatPeerLabel.Text = "@" + _session.PeerUsername;
        _ = RefreshNativeChatAsync();
    }

    private void OnNativeChatCloseClicked(object? sender, EventArgs e)
    {
        NativeChatPanel.IsVisible = false;
        NativeChatInput.Unfocus();
    }

    private async void OnNativeChatInputCompleted(object? sender, EventArgs e) =>
        await SendNativeChatAsync();

    private async void OnNativeChatSendClicked(object? sender, EventArgs e) =>
        await SendNativeChatAsync();

    private void TrimCallChatEntries()
    {
        if (_callChatEntries.Count > 200)
        {
            _callChatEntries.RemoveRange(0, _callChatEntries.Count - 200);
        }
    }

    private async Task SendNativeChatAsync()
    {
        if (_chatSending || _closed || _session.IsGroup || _session.IsLinkRoom)
        {
            return;
        }
        var text = NativeChatInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        if (text.Length > 4096)
        {
            text = text[..4096];
        }
        _chatSending = true;
        NativeChatSendButton.IsEnabled = false;
        try
        {
            var envelope = await EncryptCallChatEnvelopeAsync(text);
            var sent = await _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type = "chat",
                callId = _session.CallId,
                envelope
            });
            if (!sent)
            {
                throw new InvalidOperationException(Loc.T("call_no_connection", "Нет соединения с сервером."));
            }
            _callChatEntries.Add(new CallChatEntry(
                text,
                true,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            TrimCallChatEntries();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                NativeChatInput.Text = string.Empty;
            });
            await RefreshNativeChatAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                try
                {
                    await DisplayAlert(Loc.T("call_chat_title", "Чат звонка"), ex.Message, Loc.T("common_ok", "OK"));
                }
                catch { }
            });
        }
        finally
        {
            _chatSending = false;
            await MainThread.InvokeOnMainThreadAsync(() => { NativeChatSendButton.IsEnabled = true; });
        }
    }

    private async Task<EncryptedEnvelope> EncryptCallChatEnvelopeAsync(string text)
    {
        var self = _appSession.User ?? throw new InvalidOperationException(Loc.T("uc_052", "Нет соединения с сервером."));
        var identity = _appSession.Identity ?? throw new InvalidOperationException(Loc.T("ai_keys_missing", "Ключи устройства не загружены."));
        var recipient = await GetProfileCachedAsync(_session.PeerUsername);
        var sentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var payload = JsonSerializer.Serialize(new
        {
            text,
            kind = "callchat",
            sentAtUnixMs
        }, WebJsonOptions);
        using var signingKey = identity.CreateSigningKey();
        return MessageCrypto.Encrypt(
            Guid.NewGuid().ToString("N"),
            self.Id,
            self.Username,
            recipient.Id,
            recipient.Username,
            sentAtUnixMs,
            payload,
            recipient.EncryptionPublicKey,
            signingKey,
            expireAtUnixMs: sentAtUnixMs + (long)TimeSpan.FromHours(1).TotalMilliseconds);
    }

    private async Task<string> DecryptCallChatEnvelopeAsync(EncryptedEnvelope envelope, string fromUsername)
    {
        try
        {
            var self = _appSession.User;
            var identity = _appSession.Identity;
            if (self is null || identity is null)
            {
                return string.Empty;
            }
            var sender = await GetProfileCachedAsync(fromUsername);
            if (!string.Equals(envelope.RecipientId, self.Id, StringComparison.Ordinal) ||
                !string.Equals(envelope.SenderId, sender.Id, StringComparison.Ordinal))
            {
                return string.Empty;
            }
            var json = MessageCrypto.Decrypt(envelope, identity.EncryptionPrivateKey, sender.SigningPublicKey);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("text", out var textEl) ||
                textEl.ValueKind != JsonValueKind.String)
            {
                return string.Empty;
            }
            var text = (textEl.GetString() ?? string.Empty).Trim();
            return text.Length > 4096 ? text[..4096] : text;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            return string.Empty;
        }
    }

    private async Task RefreshNativeChatAsync()
    {
        if (_closed || !NativeChatPanel.IsVisible || _session.IsGroup || _session.IsLinkRoom)
        {
            return;
        }
        var entries = _callChatEntries.ToList();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_closed || !NativeChatPanel.IsVisible)
            {
                return;
            }
            NativeChatPeerLabel.Text = "@" + _session.PeerUsername;
            NativeChatMessages.Children.Clear();
            Element? last = null;
            foreach (var entry in entries)
            {
                var bubble = BuildNativeChatBubble(entry);
                NativeChatMessages.Children.Add(bubble);
                last = bubble;
            }
            if (entries.Count == 0)
            {
                NativeChatMessages.Children.Add(new Label
                {
                    Text = Loc.T("call_chat_empty",
                        "Сообщений пока нет. Это отдельный чат звонка: сообщения удаляются после завершения звонка."),
                    TextColor = Color.FromArgb("#94A3B8"),
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    HorizontalTextAlignment = TextAlignment.Center,
                    Margin = new Thickness(8, 18, 8, 8)
                });
                return;
            }
            if (last is not null)
            {
                _ = ScrollNativeChatToAsync(last);
            }
        });
    }

    private static Border BuildNativeChatBubble(CallChatEntry entry)
    {
        var time = entry.SentAtUnixMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(entry.SentAtUnixMs).LocalDateTime.ToString("HH:mm")
            : string.Empty;
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Children.Add(new Label
        {
            Text = entry.Text,
            TextColor = Colors.White,
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        });
        if (!string.IsNullOrWhiteSpace(time))
        {
            stack.Children.Add(new Label
            {
                Text = time,
                TextColor = Color.FromArgb("#CCFFFFFF"),
                FontSize = 10,
                HorizontalTextAlignment = TextAlignment.End
            });
        }
        return new Border
        {
            BackgroundColor = entry.IsMine ? Color.FromArgb("#2563EB") : Color.FromArgb("#1E293B"),
            StrokeThickness = 0,
            Padding = new Thickness(10, 6),
            HorizontalOptions = entry.IsMine ? LayoutOptions.End : LayoutOptions.Start,
            MaximumWidthRequest = 280,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = stack
        };
    }

    private async Task ScrollNativeChatToAsync(Element target)
    {
        try
        {
            await Task.Delay(60);
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                try { await NativeChatScroll.ScrollToAsync(target, ScrollToPosition.End, false); }
                catch { }
            });
        }
        catch { }
    }

    private async void OnNativeShareLinkClicked(object? sender, EventArgs e)
    {
        if (!_session.IsGroup || string.IsNullOrWhiteSpace(_session.E2eeKey))
        {
            return;
        }

        var link = DeepLink.BuildCallLink(_session.CallId, _session.E2eeKey, _session.IsVideo);
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Title = Loc.T("call_link_share_title", "Ссылка на звонок"),
                Text = link
            });
        }
        catch
        {
            try
            {
                await Clipboard.Default.SetTextAsync(link);
            }
            catch
            {
                // ignore
            }

            try
            {
                await DisplayAlert(
                    Loc.T("call_link_title", "Звонок по ссылке"),
                    Loc.T("call_link_copied", "Ссылка на звонок скопирована."),
                    "OK");
            }
            catch
            {
                // ignore
            }
        }
    }

    private static bool TryReadBool(JsonElement root, string name, bool fallback)
    {
        return root.TryGetProperty(name, out var element) &&
               (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False)
            ? element.GetBoolean()
            : fallback;
    }

    private static long TryReadLong(JsonElement root, string name, long fallback)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return fallback;
        }
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var number))
        {
            return number;
        }
        return fallback;
    }

    private void ApplyNativeCallState(JsonElement root)
    {
        if (!_nativeUiEnabled)
        {
            return;
        }

        _callGroup = TryReadBool(root, "group", _callGroup);
        _callVideo = TryReadBool(root, "video", _callVideo);
        _callMuted = TryReadBool(root, "muted", _callMuted);
        _callCamOff = TryReadBool(root, "camOff", _callCamOff);
        _callSpeakerOn = TryReadBool(root, "speakerOn", _callSpeakerOn);
        _callSpeakerAvailable = TryReadBool(root, "speakerAvailable", _callSpeakerAvailable);
        _callScreenActive = TryReadBool(root, "screenActive", _callScreenActive);
        _callScreenPending = TryReadBool(root, "screenPending", _callScreenPending);
        _callScreenAvailable = TryReadBool(root, "screenShareAvailable", _callScreenAvailable);
        _callRemoteHasVideo = TryReadBool(root, "remoteHasVideo", _callRemoteHasVideo);
        _callPipActive = TryReadBool(root, "pipActive", _callPipActive);
        _callLocalSpeaking = TryReadBool(root, "localSpeaking", _callLocalSpeaking);
        _callRemoteSpeaking = TryReadBool(root, "remoteSpeaking", _callRemoteSpeaking);
        _callHold = TryReadBool(root, "hold", _callHold);
        _callRemoteHold = TryReadBool(root, "remoteHold", _callRemoteHold);
        _callRecording = TryReadBool(root, "recording", _callRecording);
        _callPeerRecording = TryReadBool(root, "peerRecording", _callPeerRecording);
        _callE2ee = TryReadBool(root, "e2ee", _callE2ee);
        _callConnectedAtMs = TryReadLong(root, "connectedAt", _callConnectedAtMs);
        _callParticipantCount = (int)TryReadLong(root, "participantCount", _callParticipantCount);
        if (root.TryGetProperty("connectionState", out var connection) &&
            connection.ValueKind == JsonValueKind.String)
        {
            _callConnectionState = connection.GetString() ?? _callConnectionState;
        }

        InCallOverlay.IsVisible = !_ended && !_closed;
        UpdateNativeCallUi();
    }

    private void UpdateNativeCallUi()
    {
        if (InCallOverlay is null)
        {
            return;
        }

        var status = _callConnectionState switch
        {
            "connected" => Loc.T("call_connected", "Соединено"),
            "disconnected" => Loc.T("call_reconnecting", "Переподключение…"),
            "failed" => Loc.T("call_failed", "Ошибка звонка."),
            "closed" => Loc.T("call_end", "Звонок завершён"),
            _ => Loc.T("call_connecting", "Соединение…")
        };
        NativeStatusLabel.Text = status;
        NativePlaceholderStatus.Text = status;
        NativePlaceholder.IsVisible = !_callGroup && !_callRemoteHasVideo;
        NativeParticipantsLabel.IsVisible = _callGroup;
        NativeParticipantsLabel.Text = string.Format(Loc.T("call_participants", "Участники: {0}"), _callParticipantCount);
        NativeE2eeLabel.IsVisible = _callE2ee;
        NativeInviteButton.IsVisible = _callGroup && !string.IsNullOrWhiteSpace(_session.E2eeKey);
        NativeSpeakerButton.IsVisible = _callSpeakerAvailable;
        NativeCameraButton.IsVisible = !_callScreenActive;
        NativeFlipButton.IsVisible = _callVideo && !_callScreenActive;
        NativeScreenButton.IsVisible = _callScreenAvailable;
        NativeMuteButton.Opacity = _callMuted ? 0.55 : 1;
        NativeSpeakerButton.Opacity = _callSpeakerOn ? 1 : 0.55;
        NativeCameraButton.Opacity = _callVideo && _callCamOff ? 0.55 : 1;
        NativeScreenButton.Opacity = _callScreenPending ? 0.55 : 1;
        NativeScreenButton.BackgroundColor = _callScreenActive
            ? Color.FromArgb("#2563EB")
            : Color.FromArgb("#33FFFFFF");
        NativeHoldButton.Opacity = _callHold ? 1 : 0.85;
        NativeHoldButton.BackgroundColor = _callHold
            ? Color.FromArgb("#F59E0B")
            : Color.FromArgb("#33FFFFFF");
        NativeRecordButton.IsVisible = true;
        NativeRecordButton.Opacity = _callRecording ? 1 : 0.85;
        NativeRecordButton.BackgroundColor = _callRecording
            ? Color.FromArgb("#DC2626")
            : Color.FromArgb("#33FFFFFF");
        LocalHoldBanner.IsVisible = _callHold;
        RemoteHoldBanner.IsVisible = _callRemoteHold;
        LocalHoldBannerLabel.Text = Loc.T("call_on_hold", "На удержании");
        RemoteHoldBannerLabel.Text = Loc.T("call_peer_on_hold", "Собеседник на удержании");
        RecordingBanner.IsVisible = _callRecording || _callPeerRecording;
        RecordingBannerLabel.Text = _callRecording
            ? Loc.T("call_recording", "Идёт запись разговора")
            : Loc.T("call_peer_recording", "Собеседник записывает разговор");
        StatusBanners.IsVisible = LocalHoldBanner.IsVisible || RemoteHoldBanner.IsVisible ||
                                  RecordingBanner.IsVisible || WaitingBanner.IsVisible;
        NativePlaceholder.Opacity = _callRemoteSpeaking ? 0.88 : 1;
        UpdateNativeCallTimer();
    }

    private void UpdateNativeCallTimer()
    {
        if (NativeTimerLabel is null)
        {
            return;
        }

        if (_callConnectedAtMs <= 0)
        {
            NativeTimerLabel.Text = "00:00";
            return;
        }

        var seconds = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _callConnectedAtMs) / 1000);
        var total = (int)Math.Min(seconds, int.MaxValue);
        NativeTimerLabel.Text = total >= 3600
            ? $"{total / 3600}:{(total / 60) % 60:00}:{total % 60:00}"
            : $"{total / 60:00}:{total % 60:00}";
    }

    private async Task StartWebRtcAsync(bool isCaller)
    {
        if (_started || _closed)
        {
            return;
        }

        _started = true;
        try
        {
            TurnCredentialsDto? credentials = null;
            try
            {
                credentials = await _apiClient.GetTurnCredentialsAsync(
                    _appSession.ServerUrl,
                    _appSession.Token ?? string.Empty);
            }
            catch
            {
                // Ниже покажем ошибку соединения.
            }

            if (credentials is null || credentials.Urls.Length == 0)
            {
                await ShowEndedAsync(Loc.T("call_no_connection", "Нет соединения с сервером."), notifyPeer: true, logOutcome: "failed");
                return;
            }

            var iceServers = new List<object>();
            if (credentials.Urls.Length > 0)
            {
                iceServers.Add(new
                {
                    urls = credentials.Urls,
                    username = credentials.Username,
                    credential = credentials.Credential
                });
            }

            if (credentials.StunUrls.Length > 0)
            {
                iceServers.Add(new { urls = credentials.StunUrls });
            }

            var server = new CallPageServer(CallHtml.Page);
            server.Start();
            _server = server;

            _speakerEnabled = true;
            ApplySpeakerphone(_speakerEnabled);

            // WebView создаётся только после старта звонка: экран входящего
            // вызова и «Вызов…» открываются мгновенно и не зависят от WebView.
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _callWebView = new WebView
                {
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill,
                    IsVisible = true
                };
                RootGrid.Children.Insert(0, _callWebView);
                PreCallPanel.IsVisible = false;
                InCallOverlay.IsVisible = _nativeUiEnabled;
                InitializeNativeOverlayTexts();
                UpdateNativeCallUi();
            });

            await EnsureWebViewPreparedAsync();
            if (_callWebView is not null)
            {
                _callWebView.Source = new UrlWebViewSource { Url = server.Url };
            }

            var ready = await Task.WhenAny(_webReady.Task, Task.Delay(TimeSpan.FromSeconds(15))) == _webReady.Task;
            if (!ready || _closed)
            {
                if (!_closed)
                {
                    await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true, logOutcome: "failed");
                }

                return;
            }

            var labels = BuildCallLabels();

            await SendWebCommandAsync(new
            {
                type = "init",
                video = _session.IsVideo,
                nativeUi = _nativeUiEnabled,
                nativeScreenShare = DeviceInfo.Platform == DevicePlatform.Android || DeviceInfo.Platform == DevicePlatform.WinUI,
                isCaller,
                peerName = _session.PeerUsername,
                speakerAvailable = DeviceInfo.Platform == DevicePlatform.Android,
                speaker = _speakerEnabled,
                iceServers,
                labels
            });
            ApplySpeakerphone(_speakerEnabled);

            List<CallSignalMessage> queued;
            lock (_pendingLock)
            {
                _webInitialized = true;
                queued = _pendingSignals.ToList();
                _pendingSignals.Clear();
            }

            foreach (var signal in queued)
            {
                await SendSignalToWebAsync(signal);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true, logOutcome: "failed");
        }
    }

    private object BuildCallLabels() => new
    {
        connecting = Loc.T("call_connecting", "Соединение…"),
        connected = Loc.T("call_connected", "Соединено"),
        reconnecting = Loc.T("call_reconnecting", "Переподключение…"),
        failed = Loc.T("call_failed", "Ошибка звонка."),
        end = Loc.T("call_end", "Завершить"),
        endShort = Loc.T("call_lbl_end", "Завершить"),
        mute = Loc.T("call_mute", "Выключить микрофон"),
        unmute = Loc.T("call_unmute", "Включить микрофон"),
        cameraOff = Loc.T("call_camera_off", "Выключить камеру"),
        cameraOn = Loc.T("call_camera_on", "Включить камеру"),
        pip = Loc.T("call_pip", "В окно"),
        restore = Loc.T("call_pip_restore", "Развернуть"),
        mic = Loc.T("call_lbl_mic", "Микрофон"),
        speaker = Loc.T("call_lbl_speaker", "Динамик"),
        camera = Loc.T("call_lbl_camera", "Камера"),
        video = Loc.T("call_lbl_video", "Видео"),
        reaction = Loc.T("call_lbl_reaction", "Реакция"),
        chat = Loc.T("call_chat_title", "Чат звонка"),
        flip = Loc.T("call_lbl_flip", "Поворот"),
        speakerTitle = Loc.T("call_lbl_speaker", "Динамик"),
        screen = Loc.T("call_lbl_screen", "Экран"),
        screenStop = Loc.T("call_lbl_screen_stop", "Стоп"),
        hold = Loc.T("call_hold", "Удержание"),
        unhold = Loc.T("call_unhold", "Снять удержание"),
        onHold = Loc.T("call_on_hold", "На удержании"),
        peerOnHold = Loc.T("call_peer_on_hold", "Собеседник на удержании"),
        peerOnOtherLine = Loc.T("call_peer_on_other_line", "Собеседник на другой линии · может принять позже"),
        record = Loc.T("call_record", "Запись"),
        recordStop = Loc.T("call_record_stop", "Стоп"),
        recording = Loc.T("call_recording", "Идёт запись разговора"),
        peerRecording = Loc.T("call_peer_recording", "Собеседник записывает разговор"),
        connectionPoor = Loc.T("call_connection_poor", "Нестабильное соединение…"),
        screenSharing = Loc.T("call_screen_sharing", "Демонстрирует экран"),
        e2ee = Loc.T("call_e2ee_badge", "E2EE"),
        e2eeFailed = Loc.T("call_e2ee_failed", "Не удалось включить сквозное шифрование.")
    };

    private async Task StartGroupWebRtcAsync(bool isCaller)
    {
        if (_started || _closed)
        {
            return;
        }

        _started = true;
        try
        {
            TurnCredentialsDto? credentials = null;
            try
            {
                credentials = await _apiClient.GetTurnCredentialsAsync(
                    _appSession.ServerUrl,
                    _appSession.Token ?? string.Empty);
            }
            catch
            {
                // TURN необязателен при наличии SFU.
            }

            var e2eeKey = _session.IsGroup ? await ResolveGroupKeyAsync() : string.Empty;
            if (_session.IsLinkRoom && string.IsNullOrWhiteSpace(e2eeKey))
            {
                await ShowEndedAsync(
                    Loc.T("call_e2ee_failed", "Не удалось включить сквозное шифрование."),
                    logOutcome: "failed");
                return;
            }

            SfuTokenDto? sfu = null;
            if (!_session.IsGroup || !string.IsNullOrWhiteSpace(e2eeKey))
            {
                try
                {
                    sfu = await _apiClient.GetSfuTokenAsync(
                        _appSession.ServerUrl,
                        _appSession.Token ?? string.Empty,
                        _session.CallId,
                        _appSession.User?.Username);
                }
                catch
                {
                    // SFU необязателен: без него используется mesh-режим.
                }
            }

            var hasSfu = sfu is not null &&
                         !string.IsNullOrWhiteSpace(sfu.Url) &&
                         !string.IsNullOrWhiteSpace(sfu.Token) &&
                         (!_session.IsGroup || !string.IsNullOrWhiteSpace(e2eeKey));
            if (!hasSfu && (credentials is null || credentials.Urls.Length == 0))
            {
                await ShowEndedAsync(Loc.T("call_no_connection", "Нет подключения к серверу."), notifyPeer: true, logOutcome: "failed");
                return;
            }

            var iceServers = new List<object>();
            if (credentials is not null && credentials.Urls.Length > 0)
            {
                iceServers.Add(new
                {
                    urls = credentials.Urls,
                    username = credentials.Username,
                    credential = credentials.Credential
                });
                if (credentials.StunUrls.Length > 0)
                {
                    iceServers.Add(new { urls = credentials.StunUrls });
                }
            }

            byte[]? livekitScript = null;
            try
            {
                await using var sdkStream = await FileSystem.OpenAppPackageFileAsync("livekit-client.umd.js");
                using var sdkBuffer = new MemoryStream();
                await sdkStream.CopyToAsync(sdkBuffer);
                livekitScript = sdkBuffer.ToArray();
            }
            catch
            {
                // SDK не встроен — останется mesh-режим.
            }

            byte[]? livekitWorker = null;
            try
            {
                await using var workerStream = await FileSystem.OpenAppPackageFileAsync("livekit-client.e2ee.worker.js");
                using var workerBuffer = new MemoryStream();
                await workerStream.CopyToAsync(workerBuffer);
                livekitWorker = workerBuffer.ToArray();
            }
            catch
            {
                // Без worker E2EE недоступно: звонок уйдёт в mesh-режим.
            }

            var server = new CallPageServer(CallHtml.GroupPage, livekitScript, livekitWorker);
            server.Start();
            _server = server;

            _speakerEnabled = true;
            ApplySpeakerphone(_speakerEnabled);

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _callWebView = new WebView
                {
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill,
                    IsVisible = true
                };
                RootGrid.Children.Insert(0, _callWebView);
                PreCallPanel.IsVisible = false;
                InCallOverlay.IsVisible = _nativeUiEnabled;
                InitializeNativeOverlayTexts();
                UpdateNativeCallUi();
            });

            await EnsureWebViewPreparedAsync();
            if (_callWebView is not null)
            {
                _callWebView.Source = new UrlWebViewSource { Url = server.Url };
            }

            var ready = await Task.WhenAny(_webReady.Task, Task.Delay(TimeSpan.FromSeconds(15))) == _webReady.Task;
            if (!ready || _closed)
            {
                if (!_closed)
                {
                    await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true, logOutcome: "failed");
                }

                return;
            }

            var self = _appSession.User;
            await SendWebCommandAsync(new
            {
                type = "initGroup",
                video = _session.IsVideo,
                nativeUi = _nativeUiEnabled,
                nativeScreenShare = DeviceInfo.Platform == DevicePlatform.Android || DeviceInfo.Platform == DevicePlatform.WinUI,
                selfId = self?.Id ?? string.Empty,
                selfName = self?.Username ?? _session.PeerUsername,
                groupTitle = _session.GroupTitle,
                speakerAvailable = DeviceInfo.Platform == DevicePlatform.Android,
                speaker = _speakerEnabled,
                iceServers,
                sfuUrl = hasSfu ? sfu!.Url : null,
                sfuToken = hasSfu ? sfu!.Token : null,
                e2eeKey = string.IsNullOrWhiteSpace(e2eeKey) ? null : e2eeKey,
                e2eeRequired = _session.IsGroup,
                linkRoom = _session.IsLinkRoom,
                labels = BuildCallLabels(),
                members = _groupRoster.Values.ToList()
            });
            ApplySpeakerphone(_speakerEnabled);

            List<object> queued;
            lock (_pendingLock)
            {
                _webInitialized = true;
                queued = _pendingGroupWeb.ToList();
                _pendingGroupWeb.Clear();
            }

            foreach (var command in queued)
            {
                await SendWebCommandAsync(command);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true, logOutcome: "failed");
        }
    }

    internal async void OnJsMessage(string json)
    {
        if (_closed || string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeElement))
            {
                return;
            }

            var type = typeElement.GetString() ?? string.Empty;
            switch (type)
            {
                case "ready":
                    _webReady.TrySetResult(true);
                    break;

                case "uiState":
                    ApplyNativeCallState(root);
                    break;

                case "screenFrameAck":
                    AckNativeScreenShare();
                    break;

                case "screenShare":
                {
                    var action = root.TryGetProperty("action", out var actionElement)
                        ? actionElement.GetString()
                        : null;
                    if (string.Equals(action, "start", StringComparison.OrdinalIgnoreCase))
                    {
                        var started = await StartNativeScreenShareAsync();
                        if (!started)
                        {
                            await SendWebCommandAsync(new { type = "screenShareError" });
                        }
                    }
                    else
                    {
                        StopNativeScreenShare();
                    }
                    break;
                }

                case "localDescription":
                {
                    if (!root.TryGetProperty("description", out var description))
                    {
                        return;
                    }

                    var kind = description.TryGetProperty("type", out var kindEl)
                        ? kindEl.GetString() ?? "offer"
                        : "offer";
                    var sdp = description.Clone();
                    await _callService.SendSignalAsync(_session.PeerUserId, new
                    {
                        type = kind == "answer" ? "answer" : "offer",
                        callId = _session.CallId,
                        sdp
                    });
                    break;
                }

                case "ice":
                {
                    if (root.TryGetProperty("candidate", out var candidate))
                    {
                        await _callService.SendSignalAsync(_session.PeerUserId, new
                        {
                            type = "ice",
                            callId = _session.CallId,
                            candidate = candidate.Clone()
                        });
                    }

                    break;
                }

                case "speaker":
                {
                    if (root.TryGetProperty("enabled", out var enabledElement) &&
                        (enabledElement.ValueKind == JsonValueKind.True ||
                         enabledElement.ValueKind == JsonValueKind.False))
                    {
                        _speakerEnabled = enabledElement.GetBoolean();
                        ApplySpeakerphone(_speakerEnabled);
                    }

                    break;
                }

                case "holdChanged":
                {
                    var on = root.TryGetProperty("on", out var onElement) &&
                             (onElement.ValueKind == JsonValueKind.True || onElement.ValueKind == JsonValueKind.False)
                        ? onElement.GetBoolean()
                        : false;
                    await _callService.SendHoldSignalAsync(on);
                    break;
                }

                case "screenState":
                {
                    var on = root.TryGetProperty("on", out var onElement) &&
                             (onElement.ValueKind == JsonValueKind.True || onElement.ValueKind == JsonValueKind.False)
                        ? onElement.GetBoolean()
                        : false;
                    var camera = root.TryGetProperty("camera", out var cameraElement) &&
                                 (cameraElement.ValueKind == JsonValueKind.True || cameraElement.ValueKind == JsonValueKind.False)
                        ? cameraElement.GetBoolean()
                        : false;
                    var payload = new
                    {
                        type = "screen",
                        callId = _session.CallId,
                        on,
                        camera
                    };
                    if (_session.IsGroup)
                    {
                        foreach (var target in GetGroupSignalTargets())
                        {
                            await _callService.SendSignalAsync(target, payload);
                        }
                    }
                    else
                    {
                        await _callService.SendSignalAsync(_session.PeerUserId, payload);
                    }
                    break;
                }

                case "recordChanged":
                {
                    var on = root.TryGetProperty("on", out var onElement) &&
                             (onElement.ValueKind == JsonValueKind.True || onElement.ValueKind == JsonValueKind.False)
                        ? onElement.GetBoolean()
                        : false;
                    if (on)
                    {
                        _recordingBuffer?.Dispose();
                        _recordingBuffer = new MemoryStream();
                        _recordingMime = root.TryGetProperty("mime", out var mimeElement)
                            ? (mimeElement.GetString() ?? "audio/webm")
                            : "audio/webm";
                    }
                    _callRecording = on;
                    UpdateNativeCallUi();
                    await _callService.SendRecordingSignalAsync(on);
                    break;
                }
                case "recordChunk":
                {
                    var data = root.TryGetProperty("data", out var dataElement) ? dataElement.GetString() : null;
                    if (string.IsNullOrEmpty(data)) break;
                    try
                    {
                        var bytes = Convert.FromBase64String(data);
                        if (_recordingBuffer is null) _recordingBuffer = new MemoryStream();
                        _recordingBuffer.Write(bytes, 0, bytes.Length);
                    }
                    catch { }
                    break;
                }
                case "recordStopped":
                {
                    _callRecording = false;
                    UpdateNativeCallUi();
                    await _callService.SendRecordingSignalAsync(false);
                    await SaveRecordingAsync(root);
                    break;
                }
                case "recordError":
                {
                    _callRecording = false;
                    UpdateNativeCallUi();
                    await _callService.SendRecordingSignalAsync(false);
                    break;
                }
                case "reaction":
                {
                    var emoji = root.TryGetProperty("emoji", out var emojiElement)
                        ? emojiElement.GetString()
                        : null;
                    if (!string.IsNullOrEmpty(emoji) && AllowedReactions.Contains(emoji))
                    {
                        if (_session.IsGroup)
                        {
                            foreach (var target in GetGroupSignalTargets())
                            {
                                await _callService.SendSignalAsync(target, new
                                {
                                    type = "reaction",
                                    callId = _session.CallId,
                                    emoji
                                });
                            }
                        }
                        else
                        {
                            await _callService.SendSignalAsync(_session.PeerUserId, new
                            {
                                type = "reaction",
                                callId = _session.CallId,
                                emoji
                            });
                        }
                    }

                    break;
                }

                case "groupSignal":
                {
                    if (!_session.IsGroup)
                    {
                        break;
                    }

                    var target = root.TryGetProperty("to", out var toElement)
                        ? toElement.GetString()
                        : null;
                    var kind = root.TryGetProperty("kind", out var kindElement)
                        ? kindElement.GetString()
                        : null;
                    var signalType = kind switch
                    {
                        "offer" => "groupOffer",
                        "answer" => "groupAnswer",
                        "ice" => "groupIce",
                        _ => null
                    };
                    if (string.IsNullOrWhiteSpace(target) || signalType is null)
                    {
                        break;
                    }

                    var payload = new Dictionary<string, object?>
                    {
                        ["type"] = signalType,
                        ["callId"] = _session.CallId
                    };
                    if (root.TryGetProperty("sdp", out var sdpElement) &&
                        sdpElement.ValueKind == JsonValueKind.Object)
                    {
                        payload["sdp"] = sdpElement.Clone();
                    }

                    if (root.TryGetProperty("candidate", out var candidateElement) &&
                        candidateElement.ValueKind == JsonValueKind.Object)
                    {
                        payload["candidate"] = candidateElement.Clone();
                    }

                    await _callService.SendSignalAsync(target, payload);
                    break;
                }

                case "pip":
                {
                    var exit = root.TryGetProperty("action", out var actionElement) &&
                               string.Equals(actionElement.GetString(), "exit", StringComparison.OrdinalIgnoreCase);
                    var changed = exit ? ExitCallPip() : EnterCallPip();
                    if (changed)
                    {
                        _pipActive = !exit;
                        await SendWebCommandAsync(new { type = "pipState", active = _pipActive });
                    }

                    break;
                }

                case "hangup":
                    await CloseFromUserAsync();
                    break;

                case "state":
                {
                    var state = root.TryGetProperty("state", out var stateEl)
                        ? stateEl.GetString()
                        : null;
                    if (string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase))
                    {
                        _ = ShowEndedAsync(Loc.T("call_failed", "Ошибка звонка."), notifyPeer: true, logOutcome: "failed");
                    }

                    break;
                }

                case "error":
                {
                    var message = root.TryGetProperty("message", out var messageEl)
                        ? messageEl.GetString()
                        : null;
                    CrashLog.Step($"webrtc error: {message}");
                    _ = ShowEndedAsync(Loc.T("call_failed", "Ошибка звонка."), notifyPeer: true, logOutcome: "failed");
                    break;
                }
            }
        }
        catch
        {
            // Некорректное сообщение из WebView игнорируем.
        }
    }

    private async Task CloseFromUserAsync()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        _timeoutTimer?.Stop();
        StopAcceptRetry();
        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        var logOutcome = (_accepted || _started)
            ? "completed"
            : _isIncoming ? "missed" : "cancelled";
        await _callLogs.EndAsync(_session.CallId, logOutcome);
        if (_session.IsGroup)
        {
            await NotifyGroupLeftAsync();
        }
        else
        {
            await _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type = "end",
                callId = _session.CallId
            });
        }

        await ClosePageAsync();
    }

    private async Task ShowEndedAsync(string text, bool notifyPeer = false, string logOutcome = "")
    {
        if (_ended || _closed)
        {
            return;
        }

        _ended = true;
        _timeoutTimer?.Stop();
        StopAcceptRetry();
        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        var outcome = !string.IsNullOrWhiteSpace(logOutcome)
            ? logOutcome
            : (_accepted || _started ? "completed" : (_isIncoming ? "missed" : "cancelled"));
        await _callLogs.EndAsync(_session.CallId, outcome);
        if (outcome == "missed")
        {
            MaybeShowMissedNotification();
        }

        if (notifyPeer)
        {
            if (_session.IsGroup)
            {
                await NotifyGroupEndedAsync();
            }
            else
            {
                await _callService.SendSignalAsync(_session.PeerUserId, new
                {
                    type = "end",
                    callId = _session.CallId
                });
            }
        }

        CallStatusLabel.Text = text;
        PreCallPanel.IsVisible = true;
        IncomingActions.IsVisible = false;
        CancelButtonContainer.IsVisible = false;
        InCallOverlay.IsVisible = false;
        NativeReactionPanel.IsVisible = false;
        NativeChatPanel.IsVisible = false;
        if (_callWebView is not null)
        {
            _callWebView.IsVisible = false;
        }

        await Task.Delay(1300);
        await ClosePageAsync();
    }

    private async Task ClosePageAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _timeoutTimer?.Stop();
        StopAcceptRetry();
        StopRinging();
        _notifications.CancelIncomingCallNotification(_session.CallId);
        UnsubscribeCallService();
        try
        {
            await SendWebCommandAsync(new { type = "hangup" });
        }
        catch
        {
            // WebView уже недоступен.
        }

        CloseWebResources();
        _callService.EndSession(_session.CallId);

        try
        {
            if (Navigation.ModalStack.Count > 0)
            {
                await Navigation.PopModalAsync(animated: true);
            }
        }
        catch
        {
            // Страница уже закрыта.
        }
    }

    private async Task CleanupAndCloseAsync(bool sendEndSignal)
    {
        if (sendEndSignal)
        {
            if (_session.IsGroup)
            {
                await NotifyGroupLeftAsync();
            }
            else
            {
                await _callService.SendSignalAsync(_session.PeerUserId, new
                {
                    type = "end",
                    callId = _session.CallId
                });
            }
        }

        CloseWebResources();
        _callService.EndSession(_session.CallId);
    }

    private void CloseWebResources()
    {
        if (_pipActive)
        {
            _pipActive = false;
            ExitCallPip();
        }

        try
        {
            StopNativeScreenShare();
        }
        catch
        {
            // Проекция уже остановлена.
        }
        InCallOverlay.IsVisible = false;
        NativeReactionPanel.IsVisible = false;
        NativeChatPanel.IsVisible = false;
        _callChatEntries.Clear();
        try { NativeChatMessages.Children.Clear(); } catch { }
        try { NativeChatInput.Text = string.Empty; } catch { }
        ResetCallAudioRouting();
        if (_webViewPrepared)
        {
            _webViewPrepared = false;
            CleanupWebViewPlatform();
        }

        try
        {
            if (_callWebView is not null)
            {
                _callWebView.Source = null;
                RootGrid.Children.Remove(_callWebView);
                _callWebView.Handler?.DisconnectHandler();
            }
        }
        catch
        {
            // WebView уже уничтожен.
        }

        _callWebView = null;
        _server?.Dispose();
        _server = null;
    }

    private async Task EnsureWebViewPreparedAsync()
    {
        if (_webViewPrepared)
        {
            return;
        }

        _webViewPrepared = true;
        await PrepareWebViewPlatformAsync();
    }

    private Task SendWebCommandAsync(object payload)
    {
        var json = JsonSerializer.Serialize(payload, WebJsonOptions);
        return SendWebCommandRawAsync(json);
    }

    private partial Task PrepareWebViewPlatformAsync();
    private partial Task SendWebCommandRawAsync(string json);
    private partial void CleanupWebViewPlatform();
    private partial void ApplySpeakerphone(bool enabled);
    private partial void ResetCallAudioRouting();
    private partial bool EnterCallPip();
    private partial bool ExitCallPip();
    private partial Task<bool> StartNativeScreenShareAsync();
    private partial void StopNativeScreenShare();
    private partial void AckNativeScreenShare();

    internal void NotifyNativeScreenReady(int width, int height) =>
        MainThread.BeginInvokeOnMainThread(() =>
            _ = SendWebCommandAsync(new { type = "screenShareReady", width, height }));

    internal void NotifyNativeScreenStopped() =>
        MainThread.BeginInvokeOnMainThread(() =>
            _ = SendWebCommandAsync(new { type = "screenShareStopped" }));

    internal void NotifyNativeScreenError() =>
        MainThread.BeginInvokeOnMainThread(() =>
            _ = SendWebCommandAsync(new { type = "screenShareError" }));
}

public static class CallPermissions
{
    public static async Task<bool> EnsureAsync(bool video)
    {
#if ANDROID
        try
        {
            var microphone = await Permissions.RequestAsync<Permissions.Microphone>();
            if (microphone != PermissionStatus.Granted)
            {
                return false;
            }

            if (video)
            {
                var camera = await Permissions.RequestAsync<Permissions.Camera>();
                if (camera != PermissionStatus.Granted)
                {
                    return false;
                }
            }
        }
        catch
        {
            return false;
        }
#endif
        await Task.CompletedTask;
        return true;
    }
}
