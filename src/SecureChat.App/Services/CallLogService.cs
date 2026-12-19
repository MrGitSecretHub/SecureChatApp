using System.Text.Json;

namespace SecureChat.App.Services;

/// <summary>Структурированное содержимое локальной записи о звонке (Kind = call).</summary>
public sealed class CallLogData
{
    /// <summary>
    /// outgoing_ringing / incoming_ringing / started / completed / missed /
    /// declined / cancelled / no_answer / busy / failed.
    /// </summary>
    public string Outcome { get; set; } = "outgoing_ringing";
    public bool Video { get; set; }
    public bool Outgoing { get; set; }
    public long DurationMs { get; set; }
    public long StartedAtUnixMs { get; set; }
    public bool Group { get; set; }
    public string GroupTitle { get; set; } = string.Empty;
}

public readonly record struct CallLogDisplay(
    string Icon,
    string Title,
    string Subtitle,
    string Preview);

/// <summary>Локализованное отображение записи о звонке.</summary>
public static class CallLogText
{
    public static CallLogDisplay Describe(CallLogData? data)
    {
        data ??= new CallLogData();
        var kind = KindText(data);
        var waiting = Loc.T("call_log_waiting", "вызов…");
        string title;
        string subtitle = kind;

        switch (data.Outcome)
        {
            case "outgoing_ringing":
                title = Loc.T("call_log_outgoing", "Исходящий звонок");
                subtitle = kind + " · " + waiting;
                break;
            case "incoming_ringing":
                title = Loc.T("call_log_incoming", "Входящий звонок");
                break;
            case "started":
                title = Loc.T("call_log_started", "Звонок начат");
                break;
            case "completed":
                title = Loc.T("call_log_ended", "Звонок завершён");
                if (data.DurationMs > 0)
                {
                    subtitle = kind + " · " + FormatDuration(data.DurationMs);
                }

                break;
            case "missed":
                title = Loc.T("call_log_missed", "Пропущенный звонок");
                break;
            case "declined":
                title = Loc.T("call_log_declined", "Звонок отклонён");
                break;
            case "cancelled":
                title = Loc.T("call_log_cancelled", "Звонок отменён");
                break;
            case "no_answer":
                title = Loc.T("call_log_no_answer", "Нет ответа");
                break;
            case "busy":
                title = Loc.T("call_log_busy", "Собеседник занят");
                break;
            case "failed":
                title = Loc.T("call_log_failed", "Не удалось соединиться");
                break;
            default:
                title = Loc.T("call_log_title", "Звонок");
                break;
        }

        var icon = data.Group ? "👥" : data.Video ? "📹" : "📞";
        return new CallLogDisplay(icon, title, subtitle, icon + " " + title);
    }

    public static string FormatDuration(long durationMs)
    {
        var total = (long)Math.Floor(Math.Max(0, durationMs) / 1000.0);
        var time = TimeSpan.FromSeconds(total);
        return total >= 3600
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private static string KindText(CallLogData data)
    {
        if (data.Group)
        {
            var label = Loc.T("call_log_kind_group", "Групповой звонок");
            return string.IsNullOrWhiteSpace(data.GroupTitle)
                ? label
                : label + " · " + data.GroupTitle;
        }

        if (data.Outgoing)
        {
            return data.Video
                ? Loc.T("call_log_kind_out_video", "Исходящий видеозвонок")
                : Loc.T("call_log_kind_out_audio", "Исходящий аудиозвонок");
        }

        return data.Video
            ? Loc.T("call_log_kind_in_video", "Входящий видеозвонок")
            : Loc.T("call_log_kind_in_audio", "Входящий аудиозвонок");
    }
}

/// <summary>
/// Ведёт локальную историю звонков: создаёт запись в переписке при начале
/// вызова и обновляет её при ответе/завершении/пропуске. Записи хранятся
/// только на устройстве (Kind = call) и не уходят на сервер.
/// </summary>
public sealed class CallLogService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class CallState
    {
        public string? PeerUsername { get; init; }
        public string? StoredUsername { get; set; }
        public string? SpaceId { get; init; }
        public string? TopicId { get; init; }
        public string MessageId { get; set; } = string.Empty;
        public CallLogData Data { get; set; } = new();
        public long ConnectedAtMs { get; set; }
        public bool Ended { get; set; }
    }

    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CallState> _calls = new(StringComparer.Ordinal);

    /// <summary>Локальная запись о групповом звонке создана/обновлена в пространстве.</summary>
    public event Action<string, StoredSpaceCallLog>? SpaceCallLogChanged;

    public Task BeginOutgoingAsync(
        string callId,
        string? peerUsername,
        bool video,
        bool group = false,
        string groupTitle = "",
        string? spaceId = null,
        string? topicId = null) =>
        BeginAsync(callId, peerUsername, video, group, groupTitle, outgoing: true, spaceId, topicId);

    public Task BeginIncomingAsync(
        string callId,
        string? peerUsername,
        bool video,
        bool group = false,
        string groupTitle = "",
        string? spaceId = null,
        string? topicId = null) =>
        BeginAsync(callId, peerUsername, video, group, groupTitle, outgoing: false, spaceId, topicId);

    private async Task BeginAsync(
        string callId,
        string? peerUsername,
        bool video,
        bool group,
        string groupTitle,
        bool outgoing,
        string? spaceId,
        string? topicId)
    {
        if (string.IsNullOrWhiteSpace(callId))
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (_calls.ContainsKey(callId))
            {
                return;
            }

            var state = new CallState
            {
                PeerUsername = group ? null : peerUsername,
                SpaceId = group && !string.IsNullOrWhiteSpace(spaceId) ? spaceId : null,
                TopicId = group ? topicId : null,
                Data = new CallLogData
                {
                    Outcome = outgoing ? "outgoing_ringing" : "incoming_ringing",
                    Outgoing = outgoing,
                    Video = video,
                    Group = group,
                    GroupTitle = group ? groupTitle : string.Empty,
                    StartedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }
            };
            _calls[callId] = state;
            await PersistAsync(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сразу сохраняет пропущенный входящий звонок (занято/заблокировано).</summary>
    public async Task LogMissedAsync(
        string callId,
        string? peerUsername,
        bool video,
        bool group = false,
        string groupTitle = "",
        string? spaceId = null,
        string? topicId = null)
    {
        await _gate.WaitAsync();
        try
        {
            if (_calls.TryGetValue(callId, out var existing))
            {
                await EndLockedAsync(existing, "missed");
                _calls.Remove(callId);
                return;
            }

            var state = new CallState
            {
                PeerUsername = group ? null : peerUsername,
                SpaceId = group && !string.IsNullOrWhiteSpace(spaceId) ? spaceId : null,
                TopicId = group ? topicId : null,
                Data = new CallLogData
                {
                    Outcome = "missed",
                    Outgoing = false,
                    Video = video,
                    Group = group,
                    GroupTitle = group ? groupTitle : string.Empty,
                    StartedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }
            };
            await PersistAsync(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MarkStartedAsync(string callId)
    {
        if (string.IsNullOrWhiteSpace(callId))
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (!_calls.TryGetValue(callId, out var state) ||
                state.Ended ||
                state.ConnectedAtMs > 0)
            {
                return;
            }

            state.ConnectedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            state.Data.Outcome = "started";
            await PersistAsync(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task EndAsync(string callId, string outcome)
    {
        if (string.IsNullOrWhiteSpace(callId))
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (!_calls.TryGetValue(callId, out var state) || state.Ended)
            {
                return;
            }

            await EndLockedAsync(state, outcome);
            _calls.Remove(callId);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EndLockedAsync(CallState state, string outcome)
    {
        if (state.Ended)
        {
            return;
        }

        state.Ended = true;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (state.ConnectedAtMs > 0)
        {
            state.Data.DurationMs = Math.Max(0, now - state.ConnectedAtMs);
            state.Data.Outcome = string.Equals(outcome, "failed", StringComparison.Ordinal)
                ? "failed"
                : "completed";
        }
        else
        {
            state.Data.Outcome = string.Equals(outcome, "started", StringComparison.Ordinal)
                ? "cancelled"
                : outcome;
        }

        await PersistAsync(state);
    }

    private async Task PersistAsync(CallState state)
    {
        try
        {
            var text = JsonSerializer.Serialize(state.Data, JsonOptions);
            if (state.Data.Group && !string.IsNullOrWhiteSpace(state.SpaceId))
            {
                if (string.IsNullOrWhiteSpace(state.MessageId))
                {
                    state.MessageId = "call-" + Guid.NewGuid().ToString("N");
                }

                var stored = await _localStore.UpsertSpaceCallLogAsync(
                    state.SpaceId!,
                    state.TopicId,
                    state.MessageId,
                    state.Data.StartedAtUnixMs,
                    text);
                SpaceCallLogChanged?.Invoke(state.SpaceId!, stored);
                return;
            }

            var result = await _chatManager.UpsertCallLogAsync(
                string.IsNullOrWhiteSpace(state.StoredUsername) ? state.PeerUsername : state.StoredUsername,
                text,
                string.IsNullOrWhiteSpace(state.MessageId) ? null : state.MessageId);
            if (result is not null)
            {
                state.MessageId = result.Value.Message.Id;
                state.StoredUsername = result.Value.Username;
            }
        }
        catch
        {
            // Запись звонка не должна ломать сам звонок.
        }
    }
}
