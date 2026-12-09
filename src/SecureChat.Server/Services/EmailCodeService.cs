using System.Net.Http.Json;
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
    private const string BrevoSendUrl = "https://api.brevo.com/v3/smtp/email";
    private const string Subject = "SecureChat: код подтверждения";

    private static readonly HttpClient Http = new();

    private readonly SmtpSettings _settings;
    private readonly BrevoSettings _brevo;
    private readonly ChatRepository _repository;
    private readonly ILogger<EmailCodeService> _logger;

    public EmailCodeService(
        SmtpSettings settings,
        BrevoSettings brevo,
        ChatRepository repository,
        ILogger<EmailCodeService> logger)
    {
        _settings = settings;
        _brevo = brevo;
        _repository = repository;
        _logger = logger;
    }

    public bool IsConfigured => _brevo.IsConfigured || _settings.IsConfigured;

    /// <summary>Отправить код. Возвращает false, если ни один отправитель не настроен.</summary>
    public async Task<bool> SendAsync(
        string email,
        string purpose,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return false;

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

        // Основной путь — Brevo REST API: не зависит от разрешённого IP SMTP.
        var sent = _brevo.IsConfigured
            ? await SendViaBrevoAsync(email, text, code, cancellationToken)
            : await SendViaSmtpAsync(email, text, code, cancellationToken);

        if (!sent) return false;

        // Адрес почты — персональные данные, в логи попадает только его хеш.
        _logger.LogInformation(
            "Код для {Purpose} отправлен получателю {Recipient} через {Provider}",
            purpose, MaskEmail(email), _brevo.IsConfigured ? "Brevo API" : "SMTP");
        return true;
    }

    private async Task<bool> SendViaBrevoAsync(
        string email,
        string text,
        string code,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = new
            {
                sender = new { name = _brevo.FromName, email = _brevo.FromEmail },
                to = new[] { new { email, name = string.Empty } },
                subject = Subject,
                htmlContent = $"<html><body><p>{text}: <strong>{code}</strong></p>" +
                              "<p>Код действует 10 минут. Никому его не сообщайте.</p></body></html>"
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, BrevoSendUrl);
            request.Headers.Add("api-key", _brevo.ApiKey);
            request.Content = JsonContent.Create(payload);

            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning(
                    "Brevo API вернул {Status}: {Body}", response.StatusCode, body);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось отправить код через Brevo API получателю {Recipient}", MaskEmail(email));
            return false;
        }
    }

    private async Task<bool> SendViaSmtpAsync(
        string email,
        string text,
        string code,
        CancellationToken cancellationToken)
    {
        try
        {
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(_settings.From));
            message.To.Add(MailboxAddress.Parse(email));
            message.Subject = Subject;
            message.Body = new TextPart(TextFormat.Plain)
            {
                Text = $"{text}: {code}\n\nКод действует 10 минут. Никому его не сообщайте."
            };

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
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось отправить код через SMTP получателю {Recipient}", MaskEmail(email));
            return false;
        }
    }

    /// <summary>Необратимый идентификатор адреса для логов: без самого адреса.</summary>
    private static string MaskEmail(string email)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(email));
        return "sha256:" + Convert.ToHexString(hash)[..8].ToLowerInvariant();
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
