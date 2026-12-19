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
    private bool _initialized;
    private CallSession? _active;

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
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
            return false;
        }
    }

    public async Task<bool> StartGroupCallAsync(
        string groupTitle,
        IReadOnlyList<CallParticipant> invitees,
        bool video)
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
            Invitees = targets
        };
        _active = session;
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() => PushCallPageAsync(new CallPage(session, isIncoming: false)));
            return true;
        }
        catch
        {
            _active = null;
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
            _active = null;
        }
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

    private void OnCallSignalReceived(string fromUserId, string fromUsername, string signalJson)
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
                _ = SendSignalAsync(fromUserId, new
                {
                    type = isGroupInvite ? "groupBusy" : "busy",
                    callId = signal.CallId
                });
                return;
            }

            if (!_session.IsAuthenticated || AppLockService.IsLocked)
            {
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
                GroupTitle = isGroupInvite ? signal.GroupTitle : string.Empty
            };
            _active = session;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    await PushCallPageAsync(new CallPage(session, isIncoming: true));
                    CrashLog.Step("call page pushed");
                }
                catch (Exception ex)
                {
                    CrashLog.Write(ex);
                    EndSession(session.CallId);
                    _ = SendSignalAsync(fromUserId, new
                    {
                        type = isGroupInvite ? "groupDecline" : "decline",
                        callId = signal.CallId
                    });
                }
            });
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

        ActiveCallSignal?.Invoke(signal);
    }
}
