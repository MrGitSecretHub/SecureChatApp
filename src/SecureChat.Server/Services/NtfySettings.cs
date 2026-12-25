namespace SecureChat.Server.Services;

/// <summary>
/// Настройки self-hosted ntfy. Сервер публикует уведомления только на внутренний
/// loopback-адрес, а клиентам выдаётся отдельный публичный URL через прокси с TLS.
/// </summary>
public static class NtfySettings
{
    public const string DefaultBaseUrl = "http://127.0.0.1:2586";
    public const string NewMessageText = "Новое сообщение";

    public static string BuildWsUrl(string? publicUrl, string? topic)
    {
        if (string.IsNullOrWhiteSpace(publicUrl) || string.IsNullOrWhiteSpace(topic))
        {
            return string.Empty;
        }

        var baseUrl = publicUrl.Trim().TrimEnd('/');
        string wsBase;
        if (baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "wss://" + baseUrl["https://".Length..];
        }
        else if (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "ws://" + baseUrl["http://".Length..];
        }
        else if (baseUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ||
                 baseUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = baseUrl;
        }
        else
        {
            return string.Empty;
        }

        return $"{wsBase.TrimEnd('/')}/{Uri.EscapeDataString(topic.Trim())}/ws";
    }
}
