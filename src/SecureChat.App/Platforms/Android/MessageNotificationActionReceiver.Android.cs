#if ANDROID
using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Widget;
using AndroidX.Core.App;
using SecureChat.Core.Notifications;

namespace SecureChat.App.Services;

/// <summary>
/// Принимает действия из уведомлений о сообщениях: встроенный ответ (RemoteInput),
/// «Прочитано», «Без звука», а также удаление уведомления свайпом.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class MessageNotificationActionReceiver : BroadcastReceiver
{
    public const string ExtraAction = "securechat_notif_action";
    public const string ExtraUsername = "securechat_notif_username";
    public const string ExtraAccount = "securechat_notif_account";
    public const string ExtraNonce = "securechat_notif_nonce";
    public const string ActionDismissed = "dismissed";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null)
        {
            return;
        }

        try
        {
            var action = intent.GetStringExtra(ExtraAction) ?? string.Empty;
            var username = intent.GetStringExtra(ExtraUsername) ?? string.Empty;

            if (string.Equals(action, ActionDismissed, StringComparison.Ordinal))
            {
                NotificationService.HandleAndroidNotificationDismissed(context, username);
                return;
            }

            var account = intent.GetStringExtra(ExtraAccount) ?? string.Empty;
            var nonce = intent.GetStringExtra(ExtraNonce) ?? string.Empty;
            string? replyText = null;

            if (string.Equals(action, MessageNotificationActions.ActionReply, StringComparison.Ordinal))
            {
                var results = AndroidX.Core.App.RemoteInput.GetResultsFromIntent(intent);
                var charSequence = results?.GetCharSequence(NotificationService.ReplyResultKey);
                replyText = charSequence?.ToString();
            }

            var pendingResult = GoAsync();
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(context, action, account, username, replyText, nonce)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Не пишем в лог текст ответа и имена собеседников.
                    System.Diagnostics.Debug.WriteLine(
                        $"MessageNotificationActionReceiver failed: {ex.GetType().Name}");
                }
                finally
                {
                    try
                    {
                        pendingResult?.Finish();
                    }
                    catch
                    {
                        // ignore
                    }
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"MessageNotificationActionReceiver.OnReceive failed: {ex.GetType().Name}");
        }
    }

    private static async Task HandleAsync(
        Context context,
        string action,
        string account,
        string username,
        string? replyText,
        string nonce)
    {
        NotificationActionResult result;
        MessageNotificationActionService? service = null;
        try
        {
            if (AppServices.Provider is not null)
            {
                service = AppServices.Get<MessageNotificationActionService>();
            }
        }
        catch
        {
            // Сервис ещё не зарегистрирован/не готов — используем запасную очередь.
            service = null;
        }

        if (service is not null)
        {
            result = await service
                .HandleAsync(action, account, username, replyText, nonce)
                .ConfigureAwait(false);
        }
        else
        {
            result = await MessageNotificationActionService
                .QueuePendingWithoutServicesAsync(action, account, username, replyText, nonce)
                .ConfigureAwait(false);
        }

        if (string.Equals(action, MessageNotificationActions.ActionSnooze, StringComparison.Ordinal))
        {
            SnoozeReminderReceiver.Schedule(context, account, username);
            ShowToast(
                context,
                NotificationText.Get("notif_snooze_toast", "Напомним через 15 минут"));
            return;
        }

        if (result is NotificationActionResult.Executed or NotificationActionResult.Queued)
        {
            // После ответа/действия убираем уведомление; для отложенного действия
            // оно тоже больше не нужно — выполнится после входа/разблокировки.
            NotificationService.DismissAndroidNotification(context, username);
        }

        var isReply = string.Equals(action, MessageNotificationActions.ActionReply, StringComparison.Ordinal);
        if (isReply)
        {
            var message = result switch
            {
                NotificationActionResult.Executed =>
                    NotificationText.Get("notif_reply_sent", "Ответ отправлен"),
                NotificationActionResult.Queued =>
                    NotificationText.Get("notif_reply_queued", "Ответ будет отправлен после разблокировки"),
                NotificationActionResult.Failed =>
                    NotificationText.Get("notif_reply_failed", "Не удалось отправить ответ"),
                _ => null
            };
            ShowToast(context, message);
        }
        else if (result == NotificationActionResult.Queued)
        {
            ShowToast(
                context,
                $"{NotificationText.Get("notif_unlock_title", "SecureChat заблокирован")}: " +
                NotificationText.Get(
                    "notif_unlock_body",
                    "Разблокируйте приложение, чтобы выполнить действие из уведомления."));
        }
    }

    private static void ShowToast(Context context, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            var appContext = context.ApplicationContext ?? context;
            var text = message!;
            var looper = Looper.MainLooper;
            if (looper is not null)
            {
                new Handler(looper).Post(() =>
                {
                    try
                    {
                        Toast.MakeText(appContext, text, ToastLength.Short)?.Show();
                    }
                    catch
                    {
                        // ignore
                    }
                });
            }
            else
            {
                Toast.MakeText(appContext, text, ToastLength.Short)?.Show();
            }
        }
        catch
        {
            // Тост не критичен.
        }
    }
}
#endif
