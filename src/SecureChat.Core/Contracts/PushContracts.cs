namespace SecureChat.Core.Contracts;

/// <summary>Параметры push-канала, которые сервер выдаёт авторизованному клиенту.</summary>
public sealed class PushTopicDto
{
    public string Topic { get; set; } = string.Empty;

    /// <summary>Публичный базовый URL self-hosted ntfy (например https://host:8443).</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Полный WSS/WS URL подписки на topic устройства.</summary>
    public string WsUrl { get; set; } = string.Empty;
}
