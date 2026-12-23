#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;

namespace SecureChat.App.Services;

/// <summary>Напоминание по действию «Ответить позже» через 15 минут.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter(new[] { ActionReminder })]
public sealed class SnoozeReminderReceiver : BroadcastReceiver
{
    public const string ActionReminder = "com.securechat.app.SNOOZE_REMINDER";
    private const string ExtraUsername = "securechat_snooze_username";
    private const string ExtraAccount = "securechat_snooze_account";
    private const int RequestCodeBase = 8820;
    private static readonly TimeSpan SnoozeDelay = TimeSpan.FromMinutes(15);

    public static void Schedule(Context context, string account, string username)
    {
        var alarm = (AlarmManager?)context.GetSystemService(Context.AlarmService);
        if (alarm is null) return;
        var intent = new Intent(context, typeof(SnoozeReminderReceiver));
        intent.SetAction(ActionReminder);
        intent.PutExtra(ExtraUsername, username);
        intent.PutExtra(ExtraAccount, account);
        var code = RequestCodeBase + Math.Abs(username.GetHashCode(StringComparison.OrdinalIgnoreCase)) % 1000;
        var pending = PendingIntent.GetBroadcast(
            context,
            code,
            intent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        alarm.SetAndAllowWhileIdle(
            AlarmType.RtcWakeup,
            DateTimeOffset.UtcNow.Add(SnoozeDelay).ToUnixTimeMilliseconds(),
            pending);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        NotificationService.ShowSnoozeReminder(
            context,
            intent.GetStringExtra(ExtraAccount) ?? string.Empty,
            intent.GetStringExtra(ExtraUsername) ?? string.Empty);
    }
}
#endif
