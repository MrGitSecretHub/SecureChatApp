#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using Debug = System.Diagnostics.Debug;

namespace SecureChat.App.Services;

/// <summary>
/// Foreground-служба на время демонстрации экрана. На Android 14+ без запущенной
/// службы типа mediaProjection система запрещает вызывать GetMediaProjection().
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaProjection)]
public sealed class ScreenShareForegroundService : Service
{
    private const int NotificationId = 9010;
    private const string ChannelId = "securechat.screenshare";
    private const string ExtraGeneration = "securechat.screenshare.generation";
    private const int StartTimeoutMs = 5000;

    private static readonly object StateLock = new();
    private static TaskCompletionSource<bool>? _startTcs;
    private static int _generation;
    private static int _pendingGeneration;
    private static bool _running;

    /// <summary>Запускает FGS и ждёт, пока StartForeground реально выполнится.</summary>
    public static Task<bool> StartAsync()
    {
        var context = Android.App.Application.Context;
        TaskCompletionSource<bool> tcs;
        int generation;

        lock (StateLock)
        {
            if (_running)
            {
                return Task.FromResult(true);
            }

            if (_startTcs is { Task.IsCompleted: false })
            {
                return _startTcs.Task;
            }

            _generation++;
            generation = _generation;
            _pendingGeneration = generation;
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _startTcs = tcs;
        }

        try
        {
            var intent = new Intent(context, typeof(ScreenShareForegroundService));
            intent.PutExtra(ExtraGeneration, generation);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                context.StartForegroundService(intent);
            }
            else
            {
                context.StartService(intent);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ScreenShareForegroundService start failed: {ex}");
            lock (StateLock)
            {
                if (ReferenceEquals(_startTcs, tcs))
                {
                    _startTcs = null;
                    _pendingGeneration = 0;
                }
            }

            tcs.TrySetResult(false);
            return tcs.Task;
        }

        return WaitStartAsync(tcs, generation);
    }

    /// <summary>Останавливает службу и снимает уведомление. Безопасно вызывать повторно.</summary>
    public static void Stop()
    {
        var context = Android.App.Application.Context;
        TaskCompletionSource<bool>? pending;

        lock (StateLock)
        {
            // Инвалидируем возможный ещё не обработанный OnStartCommand.
            _generation++;
            _pendingGeneration = 0;
            pending = _startTcs;
            _startTcs = null;
            _running = false;
        }

        pending?.TrySetResult(false);
        try
        {
            context.StopService(new Intent(context, typeof(ScreenShareForegroundService)));
        }
        catch
        {
            // Служба уже остановлена.
        }
    }

    private static async Task<bool> WaitStartAsync(TaskCompletionSource<bool> tcs, int generation)
    {
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(StartTimeoutMs)).ConfigureAwait(false);
        if (completed == tcs.Task)
        {
            return tcs.Task.Status == TaskStatus.RanToCompletion && tcs.Task.Result;
        }

        lock (StateLock)
        {
            if (ReferenceEquals(_startTcs, tcs))
            {
                _startTcs = null;
                _pendingGeneration = 0;
                _generation++;
            }
        }

        tcs.TrySetResult(false);
        return false;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var generation = intent?.GetIntExtra(ExtraGeneration, -1) ?? -1;
        try
        {
            CreateChannel();
            var notification = BuildNotification();
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                ServiceCompat.StartForeground(
                    this,
                    NotificationId,
                    notification,
                    (int)Android.Content.PM.ForegroundService.TypeMediaProjection);
            }
            else
            {
                StartForeground(NotificationId, notification);
            }
        }
        catch (Exception ex)
        {
            // На Android 12+ запуск FGS из фона может быть запрещён.
            Debug.WriteLine($"ScreenShareForegroundService startForeground failed: {ex}");
            TaskCompletionSource<bool>? failed = null;
            lock (StateLock)
            {
                // Не трогаем TCS более нового запроса, если этот OnStartCommand устарел.
                if (generation >= 0 && generation == _pendingGeneration)
                {
                    _pendingGeneration = 0;
                    failed = _startTcs;
                    _startTcs = null;
                }
            }

            failed?.TrySetResult(false);
            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        bool valid;
        TaskCompletionSource<bool>? tcs = null;
        lock (StateLock)
        {
            valid = generation >= 0 && generation == _generation && _pendingGeneration == generation;
            if (valid)
            {
                tcs = _startTcs;
                _running = true;
                _pendingGeneration = 0;
                _startTcs = null;
            }
        }

        if (!valid)
        {
            // Пока служба стартовала, запрос уже отменили: снимаем FGS и выходим.
            try
            {
                StopForeground(StopForegroundFlags.Remove);
            }
            catch
            {
                // ignore
            }

            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        tcs?.TrySetResult(true);
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        bool wasRunning;
        TaskCompletionSource<bool>? pending;
        lock (StateLock)
        {
            wasRunning = _running;
            _running = false;
            _generation++;
            _pendingGeneration = 0;
            pending = _startTcs;
            _startTcs = null;
        }

        pending?.TrySetResult(false);

        try
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        catch
        {
            // ignore
        }

        base.OnDestroy();

        if (wasRunning)
        {
            // Службу остановила система, а не наш teardown: гасим захват и сообщаем странице.
            AndroidScreenShare.HandleForegroundServiceDestroyed();
        }
    }

    private void CreateChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            return;
        }

        if (GetSystemService(NotificationService) is not NotificationManager manager)
        {
            return;
        }

        var channel = new NotificationChannel(
            ChannelId,
            "Демонстрация экрана",
            NotificationImportance.Low)
        {
            Description = "Трансляция экрана во время звонка"
        };
        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification()
    {
        var builder = new NotificationCompat.Builder(this, ChannelId);
        builder.SetSmallIcon(Resource.Drawable.ic_notification);
        builder.SetContentTitle("SecureChat");
        builder.SetContentText("Демонстрация экрана");
        builder.SetOngoing(true);
        builder.SetPriority((int)NotificationPriority.Low);
        return builder.Build()!;
    }
}
#endif
