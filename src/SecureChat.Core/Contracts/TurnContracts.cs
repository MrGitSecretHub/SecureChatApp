namespace SecureChat.Core.Contracts;

/// <summary>Временные данные для подключения к STUN/TURN серверу.</summary>
public sealed class TurnCredentialsDto
{
    public string[] Urls { get; set; } = Array.Empty<string>();
    public string[] StunUrls { get; set; } = Array.Empty<string>();
    public string Username { get; set; } = string.Empty;
    public string Credential { get; set; } = string.Empty;
    public int TtlSeconds { get; set; }
    public long ExpiresAtUnixMs { get; set; }
}
