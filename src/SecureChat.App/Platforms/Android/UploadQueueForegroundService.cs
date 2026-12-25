#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;

namespace SecureChat.App.Services;

/// <summary>
/// Foreground-служба (dataSync) для фоновой загрузки медиафайлов на Android.
/// Держит процесс живым, пока в глобальной очереди есть активная отправка.
/// </summary>
[Service(Exported = false, ForegroundServiceType = Android.Content.PM.ForegroundService.TypeDataSync)]
public sealed class UploadQueueForegroundService : Service
{
    private const string ChannelId = "securechat.uploads";
    private const int NotificationId = 9103;
    private const string ExtraActive = "upload_active";
    private const string ExtraTitle = "upload_title";
    private const string ExtraText = "upload_text";
    private const string ExtraProgress = "upload_progress";

    public static void Sync(IReadOnlyList<MediaUploadItem> items)
    {
        try
        {
            var context = Android.App.Application.Context;
            if (context is null)
            {
                return;
            }

            var active = items.FirstOrDefault(item => item.IsUploading) ??
                         items.FirstOrDefault(item => !item.IsFailed && !item.IsPaused);
            if (active is null)
            {
                Send(context, active: false, title: string.Empty, text: string.Empty, progress: 0);
                return;
            }

            var title = Loc.T("upload_queue_title", "Очередь загрузок");
            var text = string.Format(
                Loc.T("upload_status_progress_fmt", "Загрузка… {0}%"),
                Math.Clamp(active.Progress, 0, 100));
            Send(
                context,
                active: true,
                title: title,
                text: $"{active.FileName} · {text}",
                progress: active.Progress);
        }
        catch
        {
            // Foreground-уведомление — best-effort.
        }
    }

    private static void Send(Context context, bool active, string title, string text, int progress)
    {
        try
        {
            var intent = new Intent(context, typeof(UploadQueueForegroundService));
            if (active)
            {
                intent.PutExtra(ExtraActive, true);
                intent.PutExtra(ExtraTitle, title ?? string.Empty);
                intent.PutExtra(ExtraText, text ?? string.Empty);
                intent.PutExtra(ExtraProgress, progress);
                if ((int)Build.VERSION.SdkInt >= 26)
                {
                    context.StartForegroundService(intent);
                }
                else
                {
                    context.StartService(intent);
                }
            }
            else
            {
                context.StopService(new Intent(context, typeof(UploadQueueForegroundService)));
            }
        }
        catch
        {
            // Android может запретить запуск FGS из фона — загрузка продолжится,
            // пока процесс приложения жив.
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent is null || !intent.GetBooleanExtra(ExtraActive, false))
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        var title = intent.GetStringExtra(ExtraTitle) ?? string.Empty;
        var text = intent.GetStringExtra(ExtraText) ?? string.Empty;
        var progress = Math.Clamp(intent.GetIntExtra(ExtraProgress, 0), 0, 100);
        CreateChannel();
        var notification = BuildNotification(title, text, progress);
        try
        {
            if ((int)Build.VERSION.SdkInt >= 29)
            {
                ServiceCompat.StartForeground(
                    this,
                    NotificationId,
                    notification,
                    (int)Android.Content.PM.ForegroundService.TypeDataSync);
            }
            else
            {
                StartForeground(NotificationId, notification);
            }
        }
        catch
        {
            // ignore
        }
        return StartCommandResult.NotSticky;
    }

    private void CreateChannel()
    {
        if ((int)Build.VERSION.SdkInt < 26)
        {
            return;
        }
        try
        {
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            if (manager is null)
            {
                return;
            }
            var channel = new NotificationChannel(
                ChannelId,
                Loc.T("upload_queue_foreground_channel", "Загрузка файлов"),
                NotificationImportance.Low)
            {
                Description = Loc.T("upload_queue_foreground_channel", "Загрузка файлов")
            };
            manager.CreateNotificationChannel(channel);
        }
        catch
        {
            // ignore
        }
    }

    private Notification BuildNotification(string title, string text, int progress)
    {
        var context = Android.App.Application.Context;
        var launch = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        PendingIntent? pending = null;
        if (launch is not null)
        {
            launch.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            pending = PendingIntent.GetActivity(
                this,
                9104,
                launch,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        }

        var builder = new NotificationCompat.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_notification)
            .SetContentTitle(string.IsNullOrWhiteSpace(title) ? "SecureChat" : title)
            .SetContentText(string.IsNullOrWhiteSpace(text) ? Loc.T("upload_queue_title", "Очередь загрузок") : text)
            .SetProgress(100, progress, false)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetPriority((int)NotificationPriority.Low)
            .SetVisibility((int)NotificationVisibility.Public);
        if (pending is not null)
        {
            builder.SetContentIntent(pending);
        }
        return builder.Build();
    }
}
#endif
