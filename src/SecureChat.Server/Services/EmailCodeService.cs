using System.Security.Cryptography;
using System.Text;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Text;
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

        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(_settings.From));
        message.To.Add(MailboxAddress.Parse(email));
        message.Subject = "SecureChat: код подтверждения";
        message.Body = new TextPart(TextFormat.Plain)
        {
            Text = $"{text}: {code}\n\nКод действует 10 минут. Никому его не сообщайте."
        };

        try
        {
            using var client = new SmtpClient();
            await client.ConnectAsync(
                _settings.Host,
                _settings.Port,
                _settings.EnableSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
                cancellationToken);
            if (!string.IsNullOrWhiteSpace(_settings.User))
            {
                await client.AuthenticateAsync(_settings.User, _settings.Password, cancellationToken);
            }
            await client.SendAsync(new MailKit.SendRequest(message));
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось отправить код на {Email}", email);
            return false;
        }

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
