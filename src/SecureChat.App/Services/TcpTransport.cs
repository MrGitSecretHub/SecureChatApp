using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>
/// Прямое TCP-соединение с сервером чата. Используется как альтернатива
/// WebSocket (SignalR) и как автоматический резерв, если WebSocket недоступен.
/// Кадр: 4 байта длины (big-endian) + UTF-8 JSON.
/// </summary>
public sealed class TcpTransport : IDisposable
{
    private const int MaxFrameBytes = 1_000_000;
    private static readonly JsonSerializerOptions FrameJsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private TcpClient? _client;
    private Stream? _stream;
    private CancellationTokenSource? _readCts;
    private string _host = "localhost";
    private int _port = 5444;
    private string _token = string.Empty;
    private bool _disposed;

    public event Action<EncryptedEnvelope>? EnvelopeReceived;
    public event Action<string, bool>? AckReceived;
    public event Action<string>? EnvelopeAccepted;
    public event Action<string[]>? MessagesDelivered;
    public event Action<string[]>? MessagesRead;
    public event Action<string, string>? TypingReceived;
    public event Action<string>? PrivateMessageDeleted;
    public event Action<string, string, string>? CallSignalReceived;
    public event Action<UserProfileDto>? ProfileUpdated;
    public event Action<bool>? ConnectionStateChanged;
    public event Action<string>? Error;

    /// <summary>На сервере появились новые события журнала синхронизации устройств.</summary>
    public event Action? SyncAvailable;

    /// <summary>Событие пространства, пришедшее по TCP.</summary>
    public event Action<string, System.Text.Json.JsonElement?>? SpaceEventReceived;

    /// <summary>Ожидающие ответы на запросы: id → источник результата.</summary>
    private readonly ConcurrentDictionary<string, TaskCompletionSource<TcpFrame>> _pending =
        new(StringComparer.Ordinal);

    public bool IsConnected => _client?.Connected == true;

    public async Task ConnectAsync(
        string host,
        int port,
        string token,
        CancellationToken cancellationToken = default)
    {
        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            await DisconnectCoreAsync();

            _host = host;
            _port = port;
            _token = token;

            var client = new TcpClient
            {
                NoDelay = true,
                ReceiveTimeout = 0,
                SendTimeout = 15000
            };

            await client.ConnectAsync(host, port, cancellationToken);
            _client = client;

            // TCP-транспорт шифруется так же, как HTTPS: JWT больше не уходит
            // открытым текстом в первом кадре.
            var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false,
                ServerCertificatePin.Validate);
            await tls.AuthenticateAsClientAsync(host, clientCertificates: null,
                SslProtocols.Tls12 | SslProtocols.Tls13, checkCertificateRevocation: false);
            _stream = tls;

            await WriteFrameAsync(new TcpFrame { Type = "auth", Token = token }, cancellationToken);

            _readCts = new CancellationTokenSource();
            _ = Task.Run(() => ReadLoopAsync(_readCts.Token), CancellationToken.None);

            ConnectionStateChanged?.Invoke(true);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"TCP-подключение не удалось: {ex.Message}");
            await DisconnectCoreAsync();
            throw;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public Task SendAsync(EncryptedEnvelope envelope, CancellationToken cancellationToken = default) =>
        SendAsync(envelope, null, cancellationToken);

    public async Task SendAsync(
        EncryptedEnvelope envelope,
        EncryptedEnvelope? selfCopy,
        CancellationToken cancellationToken = default)
    {
        var stream = _stream;
        if (stream is null || !IsConnected)
        {
            throw new InvalidOperationException("Нет TCP-соединения.");
        }

        await WriteFrameAsync(
            new TcpFrame { Type = "send", Envelope = envelope, SelfCopy = selfCopy },
            cancellationToken);
    }

    /// <summary>
    /// Отправляет конверт и ждёт ACK сервера: SendEnvelopeResult больше не
    /// возвращает «принято» до реального подтверждения.
    /// </summary>
    public Task<SendEnvelopeResult> SendEnvelopeAsync(
        EncryptedEnvelope envelope,
        CancellationToken cancellationToken = default) =>
        SendEnvelopeAsync(envelope, null, cancellationToken);

    public async Task<SendEnvelopeResult> SendEnvelopeAsync(
        EncryptedEnvelope envelope,
        EncryptedEnvelope? selfCopy,
        CancellationToken cancellationToken = default)
    {
        if (_stream is null || !IsConnected)
        {
            throw new InvalidOperationException("Нет TCP-соединения.");
        }

        var source = new TaskCompletionSource<TcpFrame>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[envelope.Id] = source;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            await WriteFrameAsync(
                new TcpFrame { Type = "send", Envelope = envelope, SelfCopy = selfCopy },
                cancellationToken);
            using var registration = timeout.Token.Register(() => source.TrySetCanceled());
            var ack = await source.Task.WaitAsync(timeout.Token);
            return new SendEnvelopeResult
            {
                Accepted = ack.Accepted,
                Error = ack.Message
            };
        }
        catch (OperationCanceledException)
        {
            return new SendEnvelopeResult { Accepted = false, Error = "Сервер не подтвердил отправку." };
        }
        finally
        {
            _pending.TryRemove(envelope.Id, out _);
        }
    }

    public Task AckAsync(IEnumerable<string> messageIds, CancellationToken cancellationToken = default) =>
        WriteFrameAsync(new TcpFrame
        {
            Type = "ack",
            Payload = JsonSerializer.SerializeToElement(
                messageIds.ToArray(), FrameJsonOptions)
        }, cancellationToken);

    public Task ReadAsync(IEnumerable<string> messageIds, CancellationToken cancellationToken = default) =>
        WriteFrameAsync(new TcpFrame
        {
            Type = "read",
            Payload = JsonSerializer.SerializeToElement(
                messageIds.ToArray(), FrameJsonOptions)
        }, cancellationToken);

    /// <summary>
    /// Отправляет запрос пространств по TCP и ждёт ответ с тем же id.
    /// </summary>
    /// <summary>Отправляет индикатор активности (печатает, загрузка, запись...).</summary>
    public async Task SendTypingAsync(string recipientUsername, string activity = "typing",
        CancellationToken cancellationToken = default)
    {
        await WriteFrameAsync(new TcpFrame
        {
            Type = "typing",
            Message = recipientUsername,
            Activities = activity
        }, cancellationToken);
    }

    public async Task<System.Text.Json.JsonElement?> RequestAsync(
        string type,
        object payload,
        CancellationToken cancellationToken = default)
    {
        if (_stream is null || !IsConnected)
        {
            throw new InvalidOperationException("Нет TCP-соединения.");
        }

        var id = Guid.NewGuid().ToString("N");
        var source = new TaskCompletionSource<TcpFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = source;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            await WriteFrameAsync(new TcpFrame
            {
                Type = type,
                Id = id,
                Payload = System.Text.Json.JsonSerializer.SerializeToElement(
                    payload,
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            }, cancellationToken);

            using var registration = timeout.Token.Register(() => source.TrySetCanceled());
            var response = await source.Task.WaitAsync(timeout.Token);

            if (response.Type == "error" || !string.IsNullOrEmpty(response.Message))
            {
                throw new InvalidOperationException(response.Message ?? "Ошибка TCP-запроса.");
            }

            return response.Payload;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await ReadFrameAsync(_stream!, cancellationToken);
                if (frame is null)
                {
                    break;
                }

                switch (frame.Type)
                {
                    case "message" when frame.Envelope is not null:
                        EnvelopeReceived?.Invoke(frame.Envelope);
                        break;

                    case "envelopeAccepted" when !string.IsNullOrEmpty(frame.Id):
                        EnvelopeAccepted?.Invoke(frame.Id);
                        break;

                    case "messagesDelivered":
                        MessagesDelivered?.Invoke(
                            frame.Message?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>());
                        break;

                    case "messagesRead":
                        MessagesRead?.Invoke(
                            frame.Message?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>());
                        break;

                    case "typing":
                        TypingReceived?.Invoke(frame.Message ?? string.Empty, frame.Activities ?? "typing");
                        break;

                    case TcpEvents.PrivateMessageDeleted when !string.IsNullOrEmpty(frame.Message):
                        PrivateMessageDeleted?.Invoke(frame.Message!);
                        break;

                    case "syncAvailable":
                        SyncAvailable?.Invoke();
                        break;

                    case TcpEvents.CallSignal when frame.Payload is { } callPayload:
                        if (TryReadCallSignal(callPayload, out var callFromId, out var callFromName, out var callSignal))
                        {
                            CallSignalReceived?.Invoke(callFromId, callFromName, callSignal);
                        }

                        break;

                    case "profileUpdated" when frame.Payload is { } profilePayload:
                        try
                        {
                            var profile = profilePayload.Deserialize<UserProfileDto>(FrameJsonOptions);
                            if (profile is not null && !string.IsNullOrWhiteSpace(profile.Id))
                            {
                                ProfileUpdated?.Invoke(profile);
                            }
                        }
                        catch (JsonException)
                        {
                            // Повреждённый кадр профиля игнорируем.
                        }

                        break;

                    case "joinRequest":
                    case "spaceAdded":
                    case "spaceMemberNeedKey":
                    case "topicUpdated":
                        SpaceEventReceived?.Invoke(frame.Type, frame.Payload);
                        break;

                    case "ack" when !string.IsNullOrEmpty(frame.Id):
                        AckReceived?.Invoke(frame.Id, frame.Accepted);
                        if (_pending.TryRemove(frame.Id, out var ackSource))
                        {
                            ackSource.TrySetResult(frame);
                        }
                        if (!frame.Accepted && !string.IsNullOrEmpty(frame.Message))
                        {
                            Error?.Invoke(frame.Message);
                        }

                        break;

                    // Ответы на запросы пространств и события пространств.
                    default:
                        if (!string.IsNullOrEmpty(frame.Id) &&
                            _pending.TryRemove(frame.Id, out var source))
                        {
                            source.TrySetResult(frame);
                        }
                        else if (frame.Type.StartsWith("space", StringComparison.OrdinalIgnoreCase) ||
                                 frame.Type == "error")
                        {
                            SpaceEventReceived?.Invoke(frame.Type, frame.Payload);
                        }
                        break;

                    case "error" when !string.IsNullOrEmpty(frame.Message):
                        Error?.Invoke(frame.Message);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                Error?.Invoke($"TCP-соединение прервано: {ex.Message}");
            }
        }
        finally
        {
            ConnectionStateChanged?.Invoke(false);
        }
    }

    private async Task WriteFrameAsync(TcpFrame frame, CancellationToken cancellationToken)
    {
        var stream = _stream;
        if (stream is null)
        {
            throw new InvalidOperationException("Нет TCP-соединения.");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(frame, FrameJsonOptions);

        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await stream.WriteAsync(header, cancellationToken);
            await stream.WriteAsync(payload, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static bool TryReadCallSignal(
        JsonElement payload,
        out string fromUserId,
        out string fromUsername,
        out string signal)
    {
        fromUserId = payload.TryGetProperty("fromUserId", out var id) ? id.GetString() ?? string.Empty : string.Empty;
        fromUsername = payload.TryGetProperty("fromUsername", out var name) ? name.GetString() ?? string.Empty : string.Empty;
        signal = payload.TryGetProperty("signal", out var body) ? body.GetString() ?? string.Empty : string.Empty;
        return !string.IsNullOrEmpty(fromUserId) &&
               !string.IsNullOrEmpty(fromUsername) &&
               !string.IsNullOrEmpty(signal);
    }

    private static async Task<TcpFrame?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        var read = 0;
        while (read < header.Length)
        {
            var chunk = await stream.ReadAsync(header.AsMemory(read, header.Length - read), cancellationToken);
            if (chunk == 0)
            {
                return null;
            }

            read += chunk;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
        {
            return null;
        }

        var payload = new byte[length];
        read = 0;
        while (read < payload.Length)
        {
            var chunk = await stream.ReadAsync(payload.AsMemory(read, payload.Length - read), cancellationToken);
            if (chunk == 0)
            {
                return null;
            }

            read += chunk;
        }

        try
        {
            return JsonSerializer.Deserialize<TcpFrame>(payload, FrameJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task DisconnectCoreAsync()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;

        if (_stream is not null)
        {
            await _stream.DisposeAsync();
            _stream = null;
        }

        _client?.Dispose();
        _client = null;
    }

    public async Task DisconnectAsync()
    {
        await _connectLock.WaitAsync();
        try
        {
            await DisconnectCoreAsync();
            ConnectionStateChanged?.Invoke(false);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _readCts?.Cancel();
        _stream?.Dispose();
        _client?.Dispose();
        _writeLock.Dispose();
        _connectLock.Dispose();
    }
}

/// <summary>Кадр TCP-протокола клиента.</summary>
public sealed class TcpFrame
{
    public string Type { get; set; } = string.Empty;
    public string? Token { get; set; }
    public string? Id { get; set; }
    public bool Accepted { get; set; }
    public string? Message { get; set; }
    public string? Activities { get; set; }
    public EncryptedEnvelope? Envelope { get; set; }

    /// <summary>Копия исходящего конверта для других устройств отправителя (необязательно).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EncryptedEnvelope? SelfCopy { get; set; }

    /// <summary>Данные пространств (списки, сообщения, темы).</summary>
    public System.Text.Json.JsonElement? Payload { get; set; }
}
