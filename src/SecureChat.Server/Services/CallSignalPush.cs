using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;

namespace SecureChat.Server.Services;

/// <summary>
/// Превращает сигнал звонка в безопасный push для офлайн-получателя.
/// SDP/ICE никогда не попадают в ntfy: фоновая служба получает только
/// метаданные приглашения или отмены, а WebRTC-обмен идёт после подключения.
/// </summary>
public static class CallSignalPush
{
    public static bool IsTargetUnreachable(
        PresenceTracker presence,
        TcpSessionRegistry sessions,
        string userId) =>
        presence.GetConnections(userId).Count == 0 &&
        sessions.Get(userId).Count == 0;

    public static async Task NotifyIfNeededAsync(
        PushNotificationService push,
        PresenceTracker presence,
        TcpSessionRegistry sessions,
        UserRecord target,
        string fromUserId,
        string fromUsername,
        string signal)
    {
        if (string.IsNullOrWhiteSpace(target.PushTopic) ||
            !IsTargetUnreachable(presence, sessions, target.Id))
        {
            return;
        }

        var payload = TryBuildPayload(signal, fromUserId, fromUsername);
        if (payload is not null)
        {
            await push.NotifyCallAsync(target.PushTopic, payload);
        }
    }

    public static CallPushPayload? TryBuildPayload(
        string signal,
        string fromUserId,
        string fromUsername)
    {
        if (string.IsNullOrWhiteSpace(signal) || signal.Length > 64 * 1024)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(signal);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var type = ReadString(root, "type").ToLowerInvariant();
            var callId = ReadString(root, "callId");
            if (string.IsNullOrWhiteSpace(callId) || callId.Length > 128)
            {
                return null;
            }

            var isGroupInvite = type == "groupinvite";
            var isInvite = type == "invite" || isGroupInvite;
            var isCancel = type is "end" or "decline" or "groupend" or "groupdecline";
            if (!isInvite && !isCancel)
            {
                return null;
            }

            var payload = new CallPushPayload
            {
                Kind = isInvite ? CallPushKinds.Invite : CallPushKinds.Cancel,
                CallId = callId,
                FromUserId = fromUserId ?? string.Empty,
                FromUsername = fromUsername ?? string.Empty
            };

            if (isInvite)
            {
                payload.Video = root.TryGetProperty("video", out var video) &&
                                video.ValueKind == JsonValueKind.True;
                payload.Group = isGroupInvite;
                if (isGroupInvite)
                {
                    payload.GroupTitle = Truncate(ReadString(root, "groupTitle"), 160);
                    payload.SpaceId = Truncate(ReadString(root, "spaceId"), 128);
                    var topicId = Truncate(ReadString(root, "topicId"), 128);
                    payload.TopicId = string.IsNullOrWhiteSpace(topicId) ? null : topicId;
                }
            }

            return payload;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
