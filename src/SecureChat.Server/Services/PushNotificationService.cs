using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace SecureChat.Server.Services;

/// <summary>
/// Отправка push через ntfy. В уведомление не попадает текст сообщения —
/// только имя отправителя и общий заголовок, чтобы не раскрывать E2E-содержимое.
/// </summary>
public sealed class PushNotificationService
{
    private const int WorkerCount = 4;
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly ILogger<PushNotificationService> _logger;
    private readonly Channel<PushJob> _queue = Channel.CreateBounded<PushJob>(
        new BoundedChannelOptions(2048)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });

    private readonly record struct PushJob(string Topic, string SenderName);

    public PushNotificationService(IConfiguration configuration, ILogger<PushNotificationService> logger)
    {
        _logger = logger;
        _baseUrl = (configuration["Ntfy:BaseUrl"] ?? "https://ntfy.sh").TrimEnd('/');
        var handler = new SocketsHttpHandler { UseProxy = false };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        // Push не должен задерживать ответ отправителю: ntfy может отвечать
        // секундами или вообще не отвечать. Отправляем из фоновых воркеров.
        for (var i = 0; i < WorkerCount; i++)
        {
            _ = Task.Run(ProcessQueueAsync);
        }
    }

    private async Task ProcessQueueAsync()
    {
        await foreach (var job in _queue.Reader.ReadAllAsync())
        {
            await SendAsync(job.Topic, job.SenderName);
        }
    }

    /// <summary>Поставить уведомление в очередь. Возвращается сразу.</summary>
    public Task NotifyAsync(
        string topic,
        string senderName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(topic)) return Task.CompletedTask;
        _queue.Writer.TryWrite(new PushJob(topic, senderName));
        return Task.CompletedTask;
    }

    private async Task SendAsync(string topic, string senderName)
    {
        if (string.IsNullOrWhiteSpace(topic)) return;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{_baseUrl}/{Uri.EscapeDataString(topic)}");
            request.Content = new StringContent(string.Empty);
            request.Headers.TryAddWithoutValidation("X-Title", "SecureChat");
            request.Headers.TryAddWithoutValidation("X-Message", $"New message from {senderName}");
            request.Headers.TryAddWithoutValidation("X-Tags", "envelope");
            using var response = await _http.SendAsync(request);
            // topic — это bearer-капабилити: зная его, можно слушать уведомления.
            var topicHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(topic)))[..8].ToLowerInvariant();
            _logger.LogInformation(
                "ntfy push: recipient={Recipient}, status={Status}",
                topicHash, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            // Push не должен ломать доставку сообщения.
            _logger.LogWarning(ex, "Не удалось отправить ntfy push");
        }
    }

    /// <summary>Уведомить всех получателей, кроме отправителя.</summary>
    public Task NotifyManyAsync(
        IEnumerable<string> topics,
        string senderName,
        CancellationToken cancellationToken = default)
    {
        foreach (var topic in topics.Distinct(StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(topic))
            {
                _queue.Writer.TryWrite(new PushJob(topic, senderName));
            }
        }
        return Task.CompletedTask;
    }
}
