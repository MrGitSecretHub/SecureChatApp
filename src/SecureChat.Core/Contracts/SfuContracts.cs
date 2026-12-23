namespace SecureChat.Core.Contracts;

/// <summary>Запрос токена SFU для группового звонка.</summary>
public sealed class SfuTokenRequest
{
    public string CallId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>Параметры подключения к комнате SFU (LiveKit).</summary>
public sealed class SfuTokenDto
{
    public string Url { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string Room { get; set; } = string.Empty;
    public int TtlSeconds { get; set; }
}
