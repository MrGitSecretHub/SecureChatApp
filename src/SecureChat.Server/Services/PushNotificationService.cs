using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Services;

/// <summary>
/// Отправка push через ntfy. В уведомление не попадает текст сообщения —
/// только имя отправителя и общий заголовок, чтобы не раскрывать E2E-содержимое.
/// Для звонков передаются только метаданные вызова (без SDP/ICE).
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

    private readonly record struct PushJob(
        string Topic,
        string Title,
        string Message,
        string Tags,
        string? Priority);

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
            await SendAsync(job);
        }
    }

    /// <summary>Поставить уведомление в очередь. Возвращается сразу.</summary>
    public Task NotifyAsync(
        string topic,
        string senderName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(topic)) return Task.CompletedTask;
        _queue.Writer.TryWrite(new PushJob(
            topic,
            "SecureChat",
            $"New message from {senderName}",
            "envelope",
            null));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Уведомить о входящем звонке. Payload кодируется в ASCII-строку и
    /// декодируется фоновой службой Android; ntfy не показывает его текст.
    /// </summary>
    public Task NotifyCallAsync(
        string topic,
        CallPushPayload payload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(topic) || payload is null) return Task.CompletedTask;
        _queue.Writer.TryWrite(new PushJob(
            topic,
            "SecureChat",
            CallPushCodec.Encode(payload),
            "phone",
            "urgent"));
        return Task.CompletedTask;
    }

    private async Task SendAsync(PushJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Topic)) return;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{_baseUrl}/{Uri.EscapeDataString(job.Topic)}");
            request.Content = new StringContent(string.Empty);
            request.Headers.TryAddWithoutValidation("X-Title", job.Title);
            request.Headers.TryAddWithoutValidation("X-Message", job.Message);
            request.Headers.TryAddWithoutValidation("X-Tags", job.Tags);
            if (!string.IsNullOrWhiteSpace(job.Priority))
            {
                request.Headers.TryAddWithoutValidation("X-Priority", job.Priority);
            }

            using var response = await _http.SendAsync(request);
            // topic — это bearer-капабилити: зная его, можно слушать уведомления.
            var topicHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(job.Topic)))[..8].ToLowerInvariant();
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
                _queue.Writer.TryWrite(new PushJob(
                    topic,
                    "SecureChat",
                    $"New message from {senderName}",
                    "envelope",
                    null));
            }
        }
        return Task.CompletedTask;
    }
}
