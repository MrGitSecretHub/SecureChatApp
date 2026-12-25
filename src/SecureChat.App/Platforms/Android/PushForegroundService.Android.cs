#if ANDROID
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using SecureChat.Core.Contracts;
using SecureChat.Core.Notifications;

namespace SecureChat.App.Services;

/// <summary>
/// Foreground-служба подписки на ntfy: живёт после остановки приложения
/// и показывает системные уведомления о новых сообщениях.
/// </summary>
[Service(Exported = false)]
public sealed class PushForegroundService : Service
{
    private const int NotificationId = 9001;
    private const string ChannelId = "securechat.messages";
    private CancellationTokenSource? _cts;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        CreateChannel();

        // На Android 14+ запуск foreground-службы из фона ограничен системой.
        // Не роняем приложение при входе/загрузке чатов — если старт FGS
        // запрещён, пробуем работать без foreground (пуш в фоне может быть
        // нестабильным, но приложение не падает).
        try
        {
            if ((int)Build.VERSION.SdkInt >= 29)
            {
                ServiceCompat.StartForeground(
                    this,
                    NotificationId,
                    BuildOngoing(),
                    (int)Android.Content.PM.ForegroundService.TypeSpecialUse);
            }
            else
            {
                StartForeground(NotificationId, BuildOngoing());
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PushForegroundService startForeground failed: {ex}");
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = ListenAsync(_cts.Token);
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        base.OnDestroy();
    }

    private string TopicPath =>
        System.IO.Path.Combine(ApplicationContext!.FilesDir!.AbsolutePath, "securechat.push.topic");

    private string WsUrlPath =>
        System.IO.Path.Combine(ApplicationContext!.FilesDir!.AbsolutePath, "securechat.push.ws");

    private void CreateChannel()
    {
        if ((int)Build.VERSION.SdkInt < 26) return;
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager is null) return;
        var channel = new NotificationChannel(
            ChannelId, "Сообщения SecureChat", NotificationImportance.High)
        {
            Description = "Уведомления о новых сообщениях"
        };
        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildOngoing() =>
        new NotificationCompat.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_notification)
            .SetContentTitle("SecureChat")
            .SetContentText("Push-уведомления активны")
            .SetOngoing(true)
            .SetPriority((int)NotificationPriority.Low)
            .Build();

    private async Task ListenAsync(CancellationToken token)
    {
        var retrySeconds = 5;
        while (!token.IsCancellationRequested)
        {
            var topic = ReadTopic();
            var wsUrl = ReadWsUrl();
            if (string.IsNullOrWhiteSpace(topic) ||
                string.IsNullOrWhiteSpace(wsUrl) ||
                !Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) ||
                (!string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase)))
            {
                await Delay(30, token);
                continue;
            }

            using var socket = new ClientWebSocket();
            try
            {
                await ServerCertificatePin.ConnectWebSocketAsync(socket, uri, token);
                retrySeconds = 5;
                var buffer = new byte[16 * 1024];
                using var messageBuffer = new MemoryStream();
                while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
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
                    if (!result.EndOfMessage)
                    {
                        continue;
                    }

                    var json = Encoding.UTF8.GetString(messageBuffer.ToArray());
                    messageBuffer.SetLength(0);
                    ShowMessageNotification(json);
                }
            }
            catch { }

            await Delay(retrySeconds, token);
            retrySeconds = Math.Min(60, retrySeconds * 2);
        }
    }

    private string? ReadTopic()
    {
        try { return File.Exists(TopicPath) ? File.ReadAllText(TopicPath).Trim() : null; }
        catch { return null; }
    }

    private string? ReadWsUrl()
    {
        try { return File.Exists(WsUrlPath) ? File.ReadAllText(WsUrlPath).Trim() : null; }
        catch { return null; }
    }

    private async Task Delay(int seconds, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), token); }
        catch (System.OperationCanceledException) { }
    }

    private bool WasLocalNotificationShownRecently()
    {
        try
        {
            var path = System.IO.Path.Combine(
                ApplicationContext!.FilesDir!.AbsolutePath, "securechat.last.local.notify");
            if (!File.Exists(path)) return false;
            var raw = File.ReadAllText(path).Trim();
            if (!long.TryParse(raw, out var at))
            {
                File.Delete(path);
                return false;
            }

            var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at;
            // Не удаляем свежий маркер сразу: иначе при нескольких локальных
            // уведомлениях подряд второй push успевал показать дубль.
            if (age >= 0 && age < 10_000) return true;
            if (age >= 10_000)
            {
                File.Delete(path);
            }

            return false;
        }
        catch { return false; }
    }

    private string ReadAccount()
    {
        try
        {
            var path = System.IO.Path.Combine(
                ApplicationContext!.FilesDir!.AbsolutePath, "securechat.push.account");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
        }
        catch { return string.Empty; }
    }

    private void ShowMessageNotification(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var ev) || ev.GetString() != "message") return;
            var body = root.TryGetProperty("message", out var msg)
                ? msg.GetString() ?? string.Empty
                : string.Empty;
            if (string.IsNullOrWhiteSpace(body)) return;

            // Push входящего звонка: показывает полноэкранное уведомление и
            // рингтон через BackgroundCallNotifier, даже если сеть приложения
            // с сервером уже потеряна.
            if (body.StartsWith(CallPushCodec.Prefix, StringComparison.Ordinal))
            {
                if (CallPushCodec.TryDecode(body, out var call) && call is not null)
                {
                    BackgroundCallNotifier.HandlePush(call);
                }

                return;
            }

            if (WasLocalNotificationShownRecently()) return;

            // Push не содержит текста сообщения — только «New message from <username>».
            // Для такого отправителя показываем полноценное уведомление с действиями;
            // в холодном процессе они сохранят отложенное действие в SecretStore.
            var kind = NotificationKind.GenericPush;
            var sender = string.Empty;
            const string senderPrefix = "New message from ";
            if (body.StartsWith(senderPrefix, StringComparison.Ordinal))
            {
                var candidate = MessageNotificationActions.NormalizeUsername(body[senderPrefix.Length..]);
                if (MessageNotificationActions.IsValidUsername(candidate))
                {
                    sender = candidate;
                    kind = NotificationKind.PrivateChat;
                }
            }

            if (DndScheduleService.IsSuppressedFromMarker(sender))
            {
                return;
            }

            SecureChat.App.Services.NotificationService.ShowAndroidNotification(
                this,
                "SecureChat",
                body,
                sender,
                1,
                silent: false,
                kind,
                accountOverride: ReadAccount());
        }
        catch (JsonException) { }
    }
}

/// <summary>Поднимает службу при загрузке устройства, если сохранён topic.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter(new[] { Intent.ActionBootCompleted })]
public sealed class PushBootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (!string.Equals(intent?.Action, Intent.ActionBootCompleted, StringComparison.Ordinal)) return;

        // Android 15 запрещает запускать dataSync FGS из BOOT_COMPLETED.
        // Служба поднимется при следующем открытии приложения.
        if ((int)Build.VERSION.SdkInt >= 35)
        {
            return;
        }

        try
        {
            var path = System.IO.Path.Combine(context!.FilesDir!.AbsolutePath, "securechat.push.topic");
            if (!File.Exists(path)) return;
            var start = new Intent(context, typeof(PushForegroundService));
            if ((int)Build.VERSION.SdkInt >= 26)
                context.StartForegroundService(start);
            else
                context.StartService(start);
        }
        catch { }
    }
}
#endif
