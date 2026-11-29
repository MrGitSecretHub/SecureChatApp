using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using SecureChat.Server.Data;

namespace SecureChat.Server.Services;

/// <summary>Генерация, отправка и проверка одноразовых кодов по e-mail.</summary>
public sealed class EmailCodeService
{
    private readonly SmtpSettings _settings;
    private readonly ChatRepository _repository;
    private readonly ILogger<EmailCodeService> _logger;

    public EmailCodeService(
        SmtpSettings settings,
        ChatRepository repository,
        ILogger<EmailCodeService> logger)
    {
        _settings = settings;
        _repository = repository;
        _logger = logger;
    }

    public bool IsConfigured => _settings.IsConfigured;

    /// <summary>Отправить код. Возвращает false, если SMTP не настроен.</summary>
    public async Task<bool> SendAsync(
        string email,
        string purpose,
        CancellationToken cancellationToken = default)
    {
        if (!_settings.IsConfigured) return false;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var hash = Hash(code);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();
        await _repository.SaveAuthCodeAsync(email, purpose, hash, expires, cancellationToken);

        var text = purpose switch
        {
            "register" => "Код для подтверждения регистрации в SecureChat",
            "reset" => "Код для сброса пароля SecureChat",
            _ => "Код для входа в SecureChat"
        };

        using var client = new SmtpClient(_settings.Host, _settings.Port)
        {
            EnableSsl = _settings.EnableSsl,
            Credentials = string.IsNullOrWhiteSpace(_settings.User)
                ? null
                : new System.Net.NetworkCredential(_settings.User, _settings.Password),
            Timeout = 10_000
        };
        using var message = new MailMessage(
            _settings.From,
            email,
            "SecureChat: код подтверждения",
            $"{text}: {code}\n\nКод действует 10 минут. Никому его не сообщайте.")
        {
            IsBodyHtml = false
        };
        await client.SendMailAsync(message, cancellationToken);
        _logger.LogInformation("Код для {Purpose} отправлен на {Email}", purpose, email);
        return true;
    }

    public Task<bool> VerifyAsync(
        string email,
        string purpose,
        string code,
        CancellationToken cancellationToken = default) =>
        _repository.VerifyAuthCodeAsync(email, purpose, Hash(code), cancellationToken);

    private static byte[] Hash(string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim()));
}
