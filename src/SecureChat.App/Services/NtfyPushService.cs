using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>
/// Подписка на self-hosted ntfy через WebSocket с проверкой сертификата по пину.
/// Адрес и topic выдаёт сервер; fallback на внешний ntfy.sh отсутствует.
/// </summary>
public sealed class NtfyPushService
{
    private const string AppTitle = "SecureChat";
    private const string TopicFileName = "securechat.push.topic";
    private const string WsUrlFileName = "securechat.push.ws";
    private readonly AppSession _session;
    private readonly ApiClient _api;
    private readonly NotificationService _notifications;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public NtfyPushService(
        AppSession session,
        ApiClient api,
        NotificationService notifications)
    {
        _session = session;
        _api = api;
        _notifications = notifications;
    }

    public void Start()
    {
        if (_loop is not null && !_loop.IsCompleted) return;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
    }

    private async Task RunAsync(CancellationToken token)
    {
        PushTopicDto? info = null;
        try
        {
            info = await _api.GetPushTopicAsync(_session.ServerUrl, _session.Token!, token);
        }
        catch
        {
            // Сервер недоступен — попробуем при следующем запуске/входе.
        }

        var topic = info?.Topic;
        if (string.IsNullOrWhiteSpace(topic))
        {
            topic = _session.User?.PushTopic ?? string.Empty;
        }
        var wsUrl = info?.WsUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(wsUrl))
        {
            wsUrl = BuildWsUrl(info?.Url, topic);
        }

        if (string.IsNullOrWhiteSpace(topic))
        {
            return;
        }

        try
        {
            var appData = FileSystem.AppDataDirectory;
            Directory.CreateDirectory(appData);
            File.WriteAllText(Path.Combine(appData, TopicFileName), topic);
            File.WriteAllText(Path.Combine(appData, WsUrlFileName), wsUrl ?? string.Empty);
            var account = _session.Username;
            if (!string.IsNullOrWhiteSpace(account))
            {
                File.WriteAllText(
                    Path.Combine(appData, "securechat.push.account"),
                    account.Trim());
            }
        }
        catch
        {
            // Файлы нужны только Android foreground-службе и не критичны на других платформах.
        }

        if (string.IsNullOrWhiteSpace(wsUrl) ||
            !Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

#if ANDROID
        try
        {
            var context = Android.App.Application.Context;
            var intent = new Android.Content.Intent(context, typeof(PushForegroundService));
            if ((int)Android.OS.Build.VERSION.SdkInt >= 26)
                context.StartForegroundService(intent);
            else
                context.StartService(intent);
        }
        catch
        {
            // Android может запретить запуск FGS из фона.
        }
        return;
#endif

        var retrySeconds = 5;
        while (!token.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            try
            {
                await ServerCertificatePin.ConnectWebSocketAsync(socket, uri, token);
                retrySeconds = 5;
                var buffer = new byte[16 * 1024];
                using var messageBuffer = new MemoryStream();
                while (!token.IsCancellationRequested &&
                       socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(
                        new ArraySegment<byte>(buffer), token);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        messageBuffer.SetLength(0);
                        continue;
                    }
                    messageBuffer.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    var json = Encoding.UTF8.GetString(messageBuffer.ToArray());
                    messageBuffer.SetLength(0);
                    Handle(json);
                }
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // Обрыв соединения с ntfy — переподключимся с backoff.
            }

            if (token.IsCancellationRequested) break;
            try { await Task.Delay(TimeSpan.FromSeconds(retrySeconds), token); }
            catch (OperationCanceledException) { break; }
            retrySeconds = Math.Min(60, retrySeconds * 2);
        }
    }

    private static string BuildWsUrl(string? publicUrl, string? topic)
    {
        if (string.IsNullOrWhiteSpace(publicUrl) || string.IsNullOrWhiteSpace(topic))
        {
            return string.Empty;
        }
        var baseUrl = publicUrl.Trim().TrimEnd('/');
        string wsBase;
        if (baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "wss://" + baseUrl["https://".Length..];
        }
        else if (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "ws://" + baseUrl["http://".Length..];
        }
        else if (baseUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ||
                 baseUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = baseUrl;
        }
        else
        {
            return string.Empty;
        }
        return $"{wsBase.TrimEnd('/')}/{Uri.EscapeDataString(topic.Trim())}/ws";
    }

    private void Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var ev) ||
                ev.GetString() != "message") return;
            var body = root.TryGetProperty("message", out var msg)
                ? msg.GetString() ?? string.Empty
                : string.Empty;
            if (string.IsNullOrWhiteSpace(body)) return;

            // Служебный push для входящего звонка обрабатывается Android-службой.
            if (body.StartsWith(CallPushCodec.Prefix, StringComparison.Ordinal)) return;

            // Новый сервер присылает нейтральный текст; старый формат с именем
            // отправителя поддерживаем только для совместимости.
            var sender = string.Empty;
            const string legacyPrefix = "New message from ";
            if (body.StartsWith(legacyPrefix, StringComparison.Ordinal))
            {
                sender = body[legacyPrefix.Length..];
                body = "Новое сообщение";
            }
            if (!string.IsNullOrWhiteSpace(sender) &&
                DndScheduleService.IsSuppressedFor(sender))
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(sender) &&
                DndScheduleService.IsSuppressedFor(string.Empty))
            {
                return;
            }
            _notifications.ShowNotification(
                AppTitle, body, sender, 1, silent: false, NotificationKind.GenericPush);
        }
        catch (JsonException) { }
    }
}
