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

/// <summary>Агрегированные метрики LiveKit SFU для диагностики и настроек.</summary>
public sealed class SfuMetricsDto
{
    public bool Configured { get; set; }
    public bool Reachable { get; set; }
    public int ActiveRooms { get; set; }
    public int ActiveParticipants { get; set; }
    public int ActivePublishers { get; set; }
    public int RecordingRooms { get; set; }
    public long LatencyMs { get; set; }
    public long CheckedAtUnixMs { get; set; }
    public string? Error { get; set; }
}
