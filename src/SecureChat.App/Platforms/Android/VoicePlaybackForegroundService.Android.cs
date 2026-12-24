#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;

namespace SecureChat.App.Services;

/// <summary>
/// Foreground-сервис воспроизведения аудио: удерживает музыкальный плеер в фоне
/// и показывает системное уведомление, пока играет музыка/голосовое сообщение.
/// </summary>
[Service(Exported = false, ForegroundServiceType = Android.Content.PM.ForegroundService.TypeMediaPlayback)]
public sealed class VoicePlaybackForegroundService : Service
{
    private const string ChannelId = "securechat.voice.playback";
    private const int NotificationId = 9101;
    private const string ExtraTitle = "audio_title";

    public static void Start(Context context, string title)
    {
        try
        {
            var intent = new Intent(context, typeof(VoicePlaybackForegroundService));
            intent.PutExtra(ExtraTitle, title ?? string.Empty);
            if ((int)Build.VERSION.SdkInt >= 26)
            {
                context.StartForegroundService(intent);
            }
            else
            {
                context.StartService(intent);
            }
        }
        catch { }
    }

    public static void Stop(Context context)
    {
        try
        {
            context.StopService(new Intent(context, typeof(VoicePlaybackForegroundService)));
        }
        catch { }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var title = intent?.GetStringExtra(ExtraTitle) ?? string.Empty;
        CreateChannel();
        var notification = BuildNotification(title);
        try
        {
            if ((int)Build.VERSION.SdkInt >= 29)
            {
                ServiceCompat.StartForeground(
                    this,
                    NotificationId,
                    notification,
                    (int)Android.Content.PM.ForegroundService.TypeMediaPlayback);
            }
            else
            {
                StartForeground(NotificationId, notification);
            }
        }
        catch { }
        return StartCommandResult.NotSticky;
    }

    private void CreateChannel()
    {
        if ((int)Build.VERSION.SdkInt < 26) return;
        try
        {
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            if (manager is null) return;
            var channel = new NotificationChannel(
                ChannelId,
                "Воспроизведение аудио",
                NotificationImportance.Low)
            {
                Description = "Фоновое воспроизведение музыки и голосовых сообщений"
            };
            manager.CreateNotificationChannel(channel);
        }
        catch { }
    }

    private Notification BuildNotification(string title)
    {
        var context = Android.App.Application.Context;
        var launch = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        PendingIntent? pending = null;
        if (launch is not null)
        {
            launch.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            pending = PendingIntent.GetActivity(
                this,
                9102,
                launch,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        }
        var builder = new NotificationCompat.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_notification)
            .SetContentTitle("SecureChat")
            .SetContentText(string.IsNullOrWhiteSpace(title) ? "Воспроизведение аудио" : title)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetPriority((int)NotificationPriority.Low)
            .SetVisibility((int)NotificationVisibility.Public);
        if (pending is not null) builder.SetContentIntent(pending);
        return builder.Build();
    }
}
#endif
