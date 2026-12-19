using System.Text.Json;
using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;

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

    private readonly TaskCompletionSource<bool> _webReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _pendingLock = new();
    private readonly Queue<CallSignalMessage> _pendingSignals = new();

    private CallPageServer? _server;
    private WebView? _callWebView;
    private IDispatcherTimer? _timeoutTimer;
    private DateTimeOffset _openedAt;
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
        if (!_ringing)
        {
            return;
        }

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
        CallKindLabel.Text = session.IsVideo ? "📹" : "📞";
        CallStatusLabel.Text = isIncoming
            ? Loc.T("call_incoming", "Входящий звонок")
            : Loc.T("call_outgoing", "Вызов…");
        IncomingActions.IsVisible = isIncoming;
        CancelButton.IsVisible = !isIncoming;
        _callService.ActiveCallSignal += OnActiveCallSignal;
        Unloaded += OnPageUnloaded;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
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

        if (_isIncoming)
        {
            StartRinging();
        }
        else
        {
            _ = SendInviteAsync();
        }
    }

    private void OnPageUnloaded(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        StopRinging();
        StopAcceptRetry();
        _timeoutTimer?.Stop();
        _callService.ActiveCallSignal -= OnActiveCallSignal;
        if (!_ended)
        {
            _ended = true;
            _ = _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type = "end",
                callId = _session.CallId
            });
        }

        CloseWebResources();
        _callService.EndSession(_session.CallId);
    }

    protected override bool OnBackButtonPressed()
    {
        _ = DeclineOrCancelAsync();
        return true;
    }

    private async Task SendInviteAsync()
    {
        var sent = await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = "invite",
            callId = _session.CallId,
            video = _session.IsVideo
        });
        if (!sent)
        {
            CallStatusLabel.Text = Loc.T("call_no_connection", "Нет соединения с сервером.");
            await Task.Delay(1500);
            _ended = true;
            await ClosePageAsync();
        }
    }

    private void OnTimeoutTick(object? sender, EventArgs e)
    {
        if (_accepted || _started || _ended)
        {
            _timeoutTimer?.Stop();
            return;
        }

        if (DateTimeOffset.UtcNow - _openedAt >= TimeSpan.FromSeconds(45))
        {
            _timeoutTimer?.Stop();
            _ = DeclineOrCancelAsync(noAnswer: true);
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
        AnswerButton.IsEnabled = false;
        DeclineButton.IsEnabled = false;
        CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");

        await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = "accept",
            callId = _session.CallId,
            video = _session.IsVideo
        });
        StartAcceptRetry();
        await StartWebRtcAsync(isCaller: false);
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
            type = "accept",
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
        var type = _isIncoming && !_accepted ? "decline" : noAnswer ? "end" : "end";
        await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type,
            callId = _session.CallId
        });
        await ClosePageAsync();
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

        switch (signal.Type)
        {
            case "accept":
                if (_session.IsCaller && !_accepted && !_started)
                {
                    _accepted = true;
                    _timeoutTimer?.Stop();
                    CallStatusLabel.Text = Loc.T("call_connecting", "Соединение…");
                    await StartWebRtcAsync(isCaller: true);
                }

                break;

            case "decline":
                await ShowEndedAsync(Loc.T("call_declined", "Звонок отклонён."));
                break;

            case "busy":
                await ShowEndedAsync(Loc.T("call_busy", "Собеседник занят."));
                break;

            case "end":
                await ShowEndedAsync(Loc.T("call_ended", "Звонок завершён."));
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
                await ShowEndedAsync(Loc.T("call_no_connection", "Нет соединения с сервером."), notifyPeer: true);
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
                    await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true);
                }

                return;
            }

            var labels = new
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
                flip = Loc.T("call_lbl_flip", "Поворот"),
                speakerTitle = Loc.T("call_lbl_speaker", "Динамик")
            };

            await SendWebCommandAsync(new
            {
                type = "init",
                video = _session.IsVideo,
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
            await ShowEndedAsync(Loc.T("call_failed", "Не удалось запустить звонок."), notifyPeer: true);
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

                case "reaction":
                {
                    var emoji = root.TryGetProperty("emoji", out var emojiElement)
                        ? emojiElement.GetString()
                        : null;
                    if (!string.IsNullOrEmpty(emoji) && AllowedReactions.Contains(emoji))
                    {
                        await _callService.SendSignalAsync(_session.PeerUserId, new
                        {
                            type = "reaction",
                            callId = _session.CallId,
                            emoji
                        });
                    }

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
                        _ = ShowEndedAsync(Loc.T("call_failed", "Ошибка звонка."), notifyPeer: true);
                    }

                    break;
                }

                case "error":
                {
                    var message = root.TryGetProperty("message", out var messageEl)
                        ? messageEl.GetString()
                        : null;
                    CrashLog.Step($"webrtc error: {message}");
                    _ = ShowEndedAsync(Loc.T("call_failed", "Ошибка звонка."), notifyPeer: true);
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
        await _callService.SendSignalAsync(_session.PeerUserId, new
        {
            type = "end",
            callId = _session.CallId
        });
        await ClosePageAsync();
    }

    private async Task ShowEndedAsync(string text, bool notifyPeer = false)
    {
        if (_ended || _closed)
        {
            return;
        }

        _ended = true;
        _timeoutTimer?.Stop();
        StopAcceptRetry();
        StopRinging();
        if (notifyPeer)
        {
            await _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type = "end",
                callId = _session.CallId
            });
        }

        CallStatusLabel.Text = text;
        PreCallPanel.IsVisible = true;
        IncomingActions.IsVisible = false;
        CancelButton.IsVisible = false;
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
        _callService.ActiveCallSignal -= OnActiveCallSignal;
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
            await _callService.SendSignalAsync(_session.PeerUserId, new
            {
                type = "end",
                callId = _session.CallId
            });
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
