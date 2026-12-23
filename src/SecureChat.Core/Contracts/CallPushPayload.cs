using System.Text.Json;
using System.Text.Json.Serialization;

namespace SecureChat.Core.Contracts;

/// <summary>Виды push-уведомлений о звонке.</summary>
public static class CallPushKinds
{
    public const string Invite = "invite";
    public const string Cancel = "cancel";
}

/// <summary>
/// Минимальные метаданные входящего звонка для фонового push через ntfy.
/// Не содержит SDP/ICE и медиа: только идентификатор вызова и публичные
/// данные инициатора, чтобы фоновая служба показала экран/уведомление звонка.
/// </summary>
public sealed class CallPushPayload
{
    public string Kind { get; set; } = CallPushKinds.Invite;
    public string CallId { get; set; } = string.Empty;
    public string FromUserId { get; set; } = string.Empty;
    public string FromUsername { get; set; } = string.Empty;
    public bool Video { get; set; }
    public bool Group { get; set; }
    public string GroupTitle { get; set; } = string.Empty;
    public string SpaceId { get; set; } = string.Empty;
    public string? TopicId { get; set; }
}

/// <summary>
/// Кодирование метаданных звонка в строку ntfy-сообщения. Формат ASCII-safe,
/// потому что ntfy передаёт X-Message в HTTP-заголовке.
/// </summary>
public static class CallPushCodec
{
    public const string Prefix = "SCALL1:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Encode(CallPushPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var encoded = Convert.ToBase64String(json)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return Prefix + encoded;
    }

    public static bool TryDecode(string? value, out CallPushPayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var encoded = text[Prefix.Length..]
                .Replace('-', '+')
                .Replace('_', '/');
            switch (encoded.Length % 4)
            {
                case 2:
                    encoded += "==";
                    break;
                case 3:
                    encoded += "=";
                    break;
                case 1:
                    return false;
            }

            payload = JsonSerializer.Deserialize<CallPushPayload>(
                Convert.FromBase64String(encoded),
                JsonOptions);
            return payload is not null &&
                   !string.IsNullOrWhiteSpace(payload.CallId) &&
                   payload.CallId.Length <= 128;
        }
        catch (Exception)
        {
            payload = null;
            return false;
        }
    }
}
