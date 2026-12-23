#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Media;
using Android.OS;
using AndroidX.Core.App;
using SecureChat.Core.Contracts;
using AndroidColor = Android.Graphics.Color;

namespace SecureChat.App.Services;

/// <summary>
/// Фоновая обработка push-приглашения на звонок в foreground-службе:
/// показывает полноэкранное уведомление и проигрывает рингтон, даже если
/// процесс приложения был остановлен, а соединение с сервером потеряно.
/// </summary>
public static class BackgroundCallNotifier
{
    private const string CallChannelId = "securechat.calls";
    private const int CallNotificationIdBase = 20000;
    private const int RingTimeoutMs = 46_000;

    private static readonly object Sync = new();
    private static string _activeCallId = string.Empty;
    private static int _activeNotificationId;
    private static MediaPlayer? _player;
    private static System.Threading.Timer? _timeout;

    public static void HandlePush(CallPushPayload payload)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.CallId))
        {
            return;
        }

        RunOnMain(() =>
        {
            if (string.Equals(payload.Kind, CallPushKinds.Cancel, StringComparison.OrdinalIgnoreCase))
            {
                CancelOnMain(payload.CallId);
                return;
            }

            if (string.Equals(payload.Kind, CallPushKinds.Invite, StringComparison.OrdinalIgnoreCase))
            {
                ShowIncomingOnMain(payload);
            }
        });
    }

    private static void ShowIncomingOnMain(CallPushPayload payload)
    {
        try
        {
            var context = Android.App.Application.Context;
            var notificationId = NotificationIdFor(payload.CallId);

            lock (Sync)
            {
                if (string.Equals(_activeCallId, payload.CallId, StringComparison.Ordinal))
                {
                    return;
                }

                StopLocked(cancelNotification: true);
                _activeCallId = payload.CallId;
                _activeNotificationId = notificationId;

                EnsureChannel(context);
                ShowNotification(context, payload, notificationId);
                StartRingtoneLocked(context);
                _timeout = new System.Threading.Timer(
                    _ => Cancel(payload.CallId),
                    null,
                    RingTimeoutMs,
                    System.Threading.Timeout.Infinite);
            }
        }
        catch
        {
            // Фоновый звонок не должен ронять службу push.
        }
    }

    public static void Cancel(string? callId = null) =>
        RunOnMain(() => CancelOnMain(callId));

    private static void CancelOnMain(string? callId)
    {
        lock (Sync)
        {
            if (!string.IsNullOrEmpty(callId) &&
                !string.Equals(_activeCallId, callId, StringComparison.Ordinal))
            {
                return;
            }

            if (string.IsNullOrEmpty(_activeCallId))
            {
                return;
            }

            StopLocked(cancelNotification: true);
        }
    }

    private static void RunOnMain(Action action)
    {
        try
        {
            var mainLooper = Looper.MainLooper;
            if (Looper.MyLooper() == mainLooper)
            {
                action();
                return;
            }

            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(action);
        }
        catch
        {
            // Если главный поток недоступен, операцию можно безопасно пропустить.
        }
    }

    private static void StopLocked(bool cancelNotification)
    {
        _activeCallId = string.Empty;

        try
        {
            _timeout?.Dispose();
        }
        catch
        {
            // ignore
        }

        _timeout = null;

        try
        {
            _player?.Stop();
        }
        catch
        {
            // ignore
        }

        try
        {
            _player?.Release();
        }
        catch
        {
            // ignore
        }

        _player = null;

        if (cancelNotification && _activeNotificationId != 0)
        {
            try
            {
                NotificationManagerCompat
                    .From(Android.App.Application.Context)
                    .Cancel(_activeNotificationId);
            }
            catch
            {
                // ignore
            }
        }

        _activeNotificationId = 0;
    }

    private static void EnsureChannel(Context context)
    {
        if ((int)Build.VERSION.SdkInt < 26) return;
        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        if (manager is null || manager.GetNotificationChannel(CallChannelId) is not null) return;

        var channel = new NotificationChannel(
            CallChannelId,
            "Звонки SecureChat",
            NotificationImportance.High)
        {
            Description = "Входящие звонки"
        };
        // Звук и вибрацию звонка ведёт BackgroundCallNotifier/SoundService,
        // канал оставляем без звука, чтобы не было двойного рингтона.
        channel.SetSound(null, null);
        channel.EnableVibration(true);
        channel.EnableLights(true);
        manager.CreateNotificationChannel(channel);
    }

    private static void ShowNotification(Context context, CallPushPayload payload, int notificationId)
    {
        var compat = NotificationManagerCompat.From(context);
        if (!compat.AreNotificationsEnabled())
        {
            return;
        }

        var openIntent = new Intent(context, typeof(MainActivity));
        openIntent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
        openIntent.PutExtra("securechat_call_open", payload.CallId);
        if (!string.IsNullOrWhiteSpace(payload.FromUsername))
        {
            openIntent.PutExtra("securechat_call_peer", payload.FromUsername);
        }

        var openPending = PendingIntent.GetActivity(
            context,
            notificationId,
            openIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var declineIntent = new Intent(context, typeof(CallNotificationActionReceiver));
        declineIntent.SetAction(CallNotificationActionReceiver.ActionDecline);
        declineIntent.PutExtra(CallNotificationActionReceiver.ExtraCallId, payload.CallId);
        var declinePending = PendingIntent.GetBroadcast(
            context,
            notificationId + 1,
            declineIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var builder = new NotificationCompat.Builder(context, CallChannelId)
            .SetContentTitle(SafeT("call_incoming", "Входящий звонок"))
            .SetContentText(BuildBody(payload))
            .SetSmallIcon(Resource.Drawable.ic_notification)
            .SetColor(AndroidColor.ParseColor("#0088CC"))
            .SetCategory(NotificationCompat.CategoryCall)
            .SetPriority((int)NotificationPriority.High)
            .SetOngoing(true)
            .SetAutoCancel(false)
            .SetVisibility((int)NotificationVisibility.Public)
            .SetShowWhen(true)
            .SetWhen(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            .SetContentIntent(openPending)
            .SetFullScreenIntent(openPending, true)
            .AddAction(
                Resource.Drawable.ic_notification,
                SafeT("call_notif_decline", "Отклонить"),
                declinePending);

        compat.Notify(notificationId, builder.Build());
    }

    private static string BuildBody(CallPushPayload payload)
    {
        var from = string.IsNullOrWhiteSpace(payload.FromUsername)
            ? "SecureChat"
            : payload.FromUsername;
        if (payload.Group)
        {
            var kind = SafeT("call_group", "Групповой звонок");
            var title = payload.GroupTitle?.Trim() ?? string.Empty;
            return string.IsNullOrWhiteSpace(title)
                ? $"{from} · {kind}"
                : $"{from} · {kind} · {title}";
        }

        var callKind = payload.Video
            ? SafeT("call_log_video", "Видеозвонок")
            : SafeT("call_log_audio", "Аудиозвонок");
        return $"{from} · {callKind}";
    }

    private static void StartRingtoneLocked(Context context)
    {
        try
        {
            string ringtoneId = CallRingtones.DefaultId;
            try
            {
                ringtoneId = CallRingtones.EffectiveId;
            }
            catch
            {
                // Служба может работать до полной инициализации MAUI.
            }

            if (TryStartAsset(context, ringtoneId))
            {
                return;
            }

            StartSystemRingtone(context);
        }
        catch
        {
            // Рингтон недоступен на устройстве.
        }
    }

    private static bool TryStartAsset(Context context, string ringtoneId)
    {
        var resourceId = context.Resources?.GetIdentifier(
            $"ringtone_{ringtoneId}", "raw", context.PackageName) ?? 0;
        if (resourceId == 0)
        {
            return false;
        }

        AssetFileDescriptor? descriptor = null;
        MediaPlayer? player = null;
        try
        {
            descriptor = context.Resources!.OpenRawResourceFd(resourceId);
            if (descriptor is null)
            {
                return false;
            }

            player = new MediaPlayer();
            player.SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage((AudioUsageKind)6)
                .SetContentType(AudioContentType.Sonification)
                .Build()!);
            player.SetDataSource(
                descriptor.FileDescriptor!,
                descriptor.StartOffset,
                descriptor.Length);
            descriptor.Close();
            descriptor = null;
            player.Looping = true;
            player.Prepare();
            player.Start();
            _player = player;
            return true;
        }
        catch
        {
            try
            {
                descriptor?.Close();
            }
            catch
            {
                // ignore
            }

            try
            {
                player?.Release();
            }
            catch
            {
                // ignore
            }

            return false;
        }
    }

    private static void StartSystemRingtone(Context context)
    {
        try
        {
            var uri = RingtoneManager.GetDefaultUri(RingtoneType.Ringtone)
                ?? RingtoneManager.GetDefaultUri(RingtoneType.Notification);
            if (uri is null)
            {
                return;
            }

            var player = new MediaPlayer();
            player.SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage((AudioUsageKind)6)
                .SetContentType(AudioContentType.Sonification)
                .Build()!);
            player.SetDataSource(context, uri);
            player.Looping = true;
            player.Prepare();
            player.Start();
            _player = player;
        }
        catch
        {
            // Системный рингтон тоже может быть недоступен.
        }
    }

    private static int NotificationIdFor(string callId)
    {
        uint hash = 2166136261;
        foreach (var ch in (callId ?? string.Empty).ToLowerInvariant())
        {
            hash = (hash ^ ch) * 16777619;
        }

        return CallNotificationIdBase + (int)(hash % 10000);
    }

    private static string SafeT(string key, string fallback)
    {
        try
        {
            return Loc.T(key, fallback);
        }
        catch
        {
            return fallback;
        }
    }
}
#endif
