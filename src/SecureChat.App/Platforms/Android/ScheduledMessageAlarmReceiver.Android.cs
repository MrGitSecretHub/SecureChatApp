#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;
using SecureChat.App.Services;

namespace SecureChat.App.Services;

/// <summary>Будильник отправки отложенных сообщений и восстановление после перезагрузки.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter(new[] { Intent.ActionBootCompleted, ActionSchedule })]
public sealed class ScheduledMessageAlarmReceiver : BroadcastReceiver
{
    public const string ActionSchedule = "com.securechat.app.SCHEDULED_MESSAGE";
    private const int RequestCode = 8811;

    public static void Schedule(long? nextUnixMs, Context? context = null)
    {
        var ctx = context ?? Android.App.Application.Context;
        var alarm = (AlarmManager?)ctx.GetSystemService(Context.AlarmService);
        if (alarm is null) return;

        var intent = new Intent(ctx, typeof(ScheduledMessageAlarmReceiver));
        intent.SetAction(ActionSchedule);
        var flags = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;
        var pending = PendingIntent.GetBroadcast(ctx, RequestCode, intent, flags);
        if (nextUnixMs is null)
        {
            alarm.Cancel(pending);
            return;
        }

        var triggerAt = Math.Max(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 1000,
            nextUnixMs.Value);
        // SetAndAllowWhileIdle не требует SCHEDULE_EXACT_ALARM и работает в Doze.
        alarm.SetAndAllowWhileIdle(AlarmType.RtcWakeup, triggerAt, pending);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null) return;
        var pendingResult = GoAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                await ScheduledMessageSender.FlushInBackgroundAsync();
            }
            finally
            {
                try { pendingResult?.Finish(); } catch { }
            }
        });
    }
}

public static partial class ScheduledMessageSender
{
    private static partial void ScheduleNextPlatform(
        long? nextUnixMs, CancellationToken cancellationToken) =>
        ScheduledMessageAlarmReceiver.Schedule(nextUnixMs);
}
#endif
