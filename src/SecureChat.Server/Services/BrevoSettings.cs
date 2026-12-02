namespace SecureChat.Server.Services;

/// <summary>Настройки Brevo REST API (секрет лежит в appsettings.Local.json).</summary>
public sealed class BrevoSettings
{
    public string ApiKey { get; set; } = string.Empty;
    public string FromEmail { get; set; } = string.Empty;
    public string FromName { get; set; } = "SecureChat";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(FromEmail);
}
