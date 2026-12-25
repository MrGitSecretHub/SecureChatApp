#if ANDROID
using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using AndroidColor = Android.Graphics.Color;
using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Services;
using SecureChat.Core.Notifications;

namespace SecureChat.App.Services;

public sealed partial class NotificationService
{
    private const string ChannelIdBase = "securechat.messages";
    private const string ChannelName = "Сообщения SecureChat";
    private const string GroupKey = "securechat.messages.group";
    private const int SummaryNotificationId = 1;
    private const int PermissionRequestCode = 4501;
    private const int ActionRequestCodeBase = 500_000;
    private const int SummaryRequestCode = 600_000;
    private const int ActionSlotReply = 1;
    private const int ActionSlotMarkRead = 2;
    private const int ActionSlotMute = 3;
    private const int ActionSlotDismiss = 4;
    private const int ActionSlotSnooze = 5;

    /// <summary>Ключ RemoteInput для текста встроенного ответа из уведомления.</summary>
    public const string ReplyResultKey = "securechat_notification_reply_text";

    private static readonly object TrackedSync = new();
    private static readonly Dictionary<string, ChatNotificationState> TrackedChats =
        new(StringComparer.OrdinalIgnoreCase);
    private static bool _permissionRequested;

    private sealed record ChatNotificationState(
        int NotificationId,
        string Username,
        string Title,
        string Body,
        int UnreadCount,
        bool Silent,
        string Account);

    /// <summary>
    /// Идентификатор канала зависит от выбранного рингтона: у Android звук
    /// канала неизменяем, поэтому смена тона создаёт новый канал. «Системный»
    /// использует базовый идентификатор.
    /// </summary>
    private static string ChannelId
    {
        get
        {
            string id;
            try
            {
                id = AppServices.Provider is not null
                    ? AppServices.Get<AppSession>().RingtoneId
                    : Ringtones.DefaultId;
            }
            catch
            {
                id = Ringtones.DefaultId;
            }

            var normalized = Ringtones.Normalize(id);
            return normalized == Ringtones.DefaultId
                ? ChannelIdBase
                : $"{ChannelIdBase}_{normalized}";
        }
    }

    public partial void Initialize()
    {
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                var context = Android.App.Application.Context;
                var channelId = ChannelId;
                var channel = new NotificationChannel(
                    channelId,
                    ChannelName,
                    NotificationImportance.High)
                {
                    Description = "Уведомления о новых сообщениях"
                };
                channel.EnableLights(true);
                channel.LightColor = AndroidColor.ParseColor("#0088CC");
                channel.EnableVibration(true);

                // Для встроенного тона назначаем его звуком канала, чтобы он
                // звучал и для фоновых системных уведомлений.
                if (channelId != ChannelIdBase)
                {
                    var builtIn = channelId.Substring(ChannelIdBase.Length + 1);
                    var uri = Android.Net.Uri.Parse(
                        $"android.resource://{context.PackageName}/raw/ringtone_{builtIn}");
                    channel.SetSound(
                        uri,
                        new Android.Media.AudioAttributes.Builder()
                            .SetUsage(Android.Media.AudioUsageKind.Notification)
                            .SetContentType(Android.Media.AudioContentType.Sonification)
                            .Build()!);
                }

                var manager = (NotificationManager)context
                    .GetSystemService(Context.NotificationService)!;
                manager.CreateNotificationChannel(channel);

                // Удаляем каналы прежней версии: звук канала нельзя изменить.
                foreach (var existing in manager.NotificationChannels ?? Enumerable.Empty<NotificationChannel>())
                {
                    var existingId = existing.Id;
                    if (existingId is not null
                        && existingId.StartsWith(ChannelIdBase, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(existingId, channelId, StringComparison.Ordinal))
                    {
                        manager.DeleteNotificationChannel(existingId);
                    }
                }
            }
        }
        catch
        {
            // Канал уведомлений не критичен, встроенный тост покажет сообщение.
        }
    }

    public partial void EnsurePermission()
    {
        try
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu)
            {
                return;
            }

            var activity = Platform.CurrentActivity;
            if (activity is null)
            {
                return;
            }

            if (ContextCompat.CheckSelfPermission(
                    activity,
                    Android.Manifest.Permission.PostNotifications) == Permission.Granted)
            {
                return;
            }

            if (_permissionRequested)
            {
                return;
            }

            _permissionRequested = true;
            ActivityCompat.RequestPermissions(
                activity,
                new[] { Android.Manifest.Permission.PostNotifications },
                PermissionRequestCode);
        }
        catch
        {
            // Отказ в разрешении не мешает работе чата.
        }
    }

    public partial bool ShowNotification(
        string title,
        string body,
        string username,
        int unreadCount,
        bool silent,
        NotificationKind kind)
        => ShowAndroidNotification(
            Android.App.Application.Context, title, body, username, unreadCount, silent, kind);

    /// <summary>
    /// Общий построитель уведомлений о сообщениях (используется и сервисом,
    /// и PushForegroundService в холодном процессе без DI).
    /// </summary>
    internal static bool ShowAndroidNotification(
        Context? context,
        string title,
        string body,
        string username,
        int unreadCount,
        bool silent,
        NotificationKind kind,
        string? accountOverride = null)
    {
        try
        {
            context ??= Android.App.Application.Context;
            var compat = NotificationManagerCompat.From(context);
            if (!compat.AreNotificationsEnabled())
            {
                return false;
            }

            var normalizedUsername = MessageNotificationActions.NormalizeUsername(username);
            var account = MessageNotificationActions.NormalizeAccount(accountOverride);
            if (account.Length == 0)
            {
                account = ResolveCurrentAccount();
            }

            var isSelf = normalizedUsername.Length > 0 &&
                (string.Equals(normalizedUsername, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase) ||
                 (account.Length > 0 &&
                  string.Equals(normalizedUsername, account, StringComparison.OrdinalIgnoreCase)));
            var privateMode = ShouldHideNotificationDetails(kind);
            var rich = !privateMode &&
                       kind == NotificationKind.PrivateChat &&
                       account.Length > 0 &&
                       MessageNotificationActions.IsValidUsername(normalizedUsername) &&
                       !isSelf;
            var shownTitle = privateMode ? PrivateNotificationText : title;
            var shownBody = privateMode ? PrivateNotificationText : body;

            var notificationId = NotificationIdFor(normalizedUsername);
            var nonce = MessageNotificationActions.CreateNonce();
            var channelId = ChannelId;

            var contentIntent = new Intent(context, typeof(MainActivity));
            contentIntent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
            // В приватном режиме не кладём имя чата в extras — тап просто открывает приложение.
            if (!privateMode && normalizedUsername.Length > 0)
            {
                contentIntent.PutExtra("open_chat", normalizedUsername);
            }

            var contentPending = PendingIntent.GetActivity(
                context,
                notificationId,
                contentIntent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            var builder = new NotificationCompat.Builder(context, channelId)
                .SetContentTitle(shownTitle)
                .SetContentText(shownBody)
                .SetSmallIcon(Resource.Drawable.ic_notification)
                .SetColor(AndroidColor.ParseColor("#0088CC"))
                .SetAutoCancel(true)
                .SetContentIntent(contentPending)
                .SetPriority((int)NotificationPriority.High)
                .SetDefaults((int)NotificationDefaults.Sound | (int)NotificationDefaults.Vibrate)
                .SetGroup(GroupKey)
                .SetNumber(unreadCount)
                .SetShowWhen(true)
                .SetWhen(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            if (privateMode)
            {
                // Скрываем содержимое на экране блокировки; rich-действия с
                // RemoteInput/extras не добавляются вовсе.
                builder.SetVisibility((int)NotificationVisibility.Private);
                builder.SetCategory(NotificationCompat.CategoryMessage);
            }
            else if (rich)
            {
                builder.SetCategory(NotificationCompat.CategoryMessage);
                AddMessageActions(context, builder, notificationId, normalizedUsername, account, nonce);
            }
            else if (normalizedUsername.Length > 0)
            {
                builder.SetCategory(NotificationCompat.CategoryMessage);
            }

            if (normalizedUsername.Length > 0)
            {
                var deleteIntent = new Intent(context, typeof(MessageNotificationActionReceiver));
                deleteIntent.PutExtra(
                    MessageNotificationActionReceiver.ExtraAction,
                    MessageNotificationActionReceiver.ActionDismissed);
                if (!privateMode)
                {
                    deleteIntent.PutExtra(
                        MessageNotificationActionReceiver.ExtraUsername,
                        normalizedUsername);
                    deleteIntent.PutExtra(
                        MessageNotificationActionReceiver.ExtraAccount,
                        account);
                }

                var deletePending = PendingIntent.GetBroadcast(
                    context,
                    ActionRequestCode(notificationId, ActionSlotDismiss),
                    deleteIntent,
                    PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
                builder.SetDeleteIntent(deletePending);
            }

            if (silent)
            {
                // Настройка «Звук уведомлений» выключена: канал High, но
                // конкретное уведомление не должно звучать и вибрировать.
                builder.SetSilent(true);
            }
            else
            {
                builder.SetDefaults(
                    (int)NotificationDefaults.Sound | (int)NotificationDefaults.Vibrate);
            }

            compat.Notify(notificationId, builder.Build());

            var showSummary = false;
            lock (TrackedSync)
            {
                // В приватном режиме в памяти не держим пары «чат → уведомление»:
                // смахивание не должно раскрывать имя чата через extras.
                if (!privateMode && normalizedUsername.Length > 0)
                {
                    TrackedChats[normalizedUsername] = new ChatNotificationState(
                        notificationId,
                        normalizedUsername,
                        shownTitle,
                        shownBody,
                        unreadCount,
                        silent,
                        account);
                }

                // Сводное уведомление нужно только когда чатов два и больше:
                // иначе Android свернул бы группу и спрятал имя собеседника.
                showSummary = TrackedChats.Count > 1;
            }

            if (showSummary)
            {
                EnsureSummaryNotification(context, compat, channelId);
            }
            else
            {
                compat.Cancel(SummaryNotificationId);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void AddMessageActions(
        Context context,
        NotificationCompat.Builder builder,
        int notificationId,
        string username,
        string account,
        string nonce)
    {
        // Встроенный ответ: на Android 12+ PendingIntent обязан быть Mutable,
        // иначе система не доставит результат RemoteInput. До Android 12
        // оставляем изменяемый по умолчанию PendingIntent (без Immutable).
        var replyFlags = PendingIntentFlags.UpdateCurrent;
        if ((int)Build.VERSION.SdkInt >= 31)
        {
            replyFlags |= PendingIntentFlags.Mutable;
        }

        var replyIntent = CreateActionIntent(
            context,
            MessageNotificationActions.ActionReply,
            username,
            account,
            nonce);
        var replyPending = PendingIntent.GetBroadcast(
            context,
            ActionRequestCode(notificationId, ActionSlotReply),
            replyIntent,
            replyFlags);

        var remoteInput = new AndroidX.Core.App.RemoteInput.Builder(ReplyResultKey)
            .SetLabel(NotificationText.Get("notif_reply_hint", "Сообщение…"))
            .Build();
        var replyAction = new NotificationCompat.Action.Builder(
                Resource.Drawable.ic_notification,
                NotificationText.Get("notif_action_reply", "Ответить"),
                replyPending)
            .AddRemoteInput(remoteInput)
            .SetAllowGeneratedReplies(true)
            .Build();
        builder.AddAction(replyAction);

        var markReadIntent = CreateActionIntent(
            context,
            MessageNotificationActions.ActionMarkRead,
            username,
            account,
            nonce);
        var markReadPending = PendingIntent.GetBroadcast(
            context,
            ActionRequestCode(notificationId, ActionSlotMarkRead),
            markReadIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        builder.AddAction(
            Resource.Drawable.ic_notification,
            NotificationText.Get("notif_action_mark_read", "Прочитано"),
            markReadPending);

        var muteIntent = CreateActionIntent(
            context,
            MessageNotificationActions.ActionMute,
            username,
            account,
            nonce);
        var mutePending = PendingIntent.GetBroadcast(
            context,
            ActionRequestCode(notificationId, ActionSlotMute),
            muteIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        builder.AddAction(
            Resource.Drawable.ic_notification,
            NotificationText.Get("notif_action_mute", "Без звука"),
            mutePending);

        var snoozeIntent = CreateActionIntent(
            context,
            MessageNotificationActions.ActionSnooze,
            username,
            account,
            nonce);
        var snoozePending = PendingIntent.GetBroadcast(
            context,
            ActionRequestCode(notificationId, ActionSlotSnooze),
            snoozeIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        builder.AddAction(
            Resource.Drawable.ic_notification,
            NotificationText.Get("notif_action_snooze", "Ответить позже"),
            snoozePending);
    }

    internal static void ShowSnoozeReminder(Context context, string account, string username)
    {
        try
        {
            var channelId = ChannelId;
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
                if (manager is not null && manager.GetNotificationChannel(channelId) is null)
                {
                    manager.CreateNotificationChannel(
                        new NotificationChannel(channelId, ChannelName, NotificationImportance.Default));
                }
            }
            var compat = NotificationManagerCompat.From(context);
            var normalized = MessageNotificationActions.NormalizeUsername(username);
            var intent = new Intent(context, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
            if (normalized.Length > 0) intent.PutExtra("open_chat", normalized);
            var pending = PendingIntent.GetActivity(
                context,
                SummaryRequestCode + 17,
                intent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
            var title = NotificationText.Get("notif_snooze_title", "Напоминание о сообщении");
            var body = string.Format(
                NotificationText.Get("notif_snooze_body", "Напомнить о сообщении от {0}?"),
                normalized);
            var notification = new NotificationCompat.Builder(context, channelId)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetSmallIcon(Resource.Drawable.ic_notification)
                .SetAutoCancel(true)
                .SetContentIntent(pending)
                .Build();
            compat.Notify(SummaryRequestCode + 17, notification);
        }
        catch
        {
            // Напоминание лучшего усилия.
        }
    }

    private static Intent CreateActionIntent(
        Context context,
        string action,
        string username,
        string account,
        string nonce)
    {
        var intent = new Intent(context, typeof(MessageNotificationActionReceiver));
        intent.PutExtra(MessageNotificationActionReceiver.ExtraAction, action);
        intent.PutExtra(MessageNotificationActionReceiver.ExtraUsername, username);
        intent.PutExtra(MessageNotificationActionReceiver.ExtraAccount, account);
        intent.PutExtra(MessageNotificationActionReceiver.ExtraNonce, nonce);
        return intent;
    }

    private static int ActionRequestCode(int notificationId, int slot) =>
        ActionRequestCodeBase + (notificationId * 8) + slot;

    private static void EnsureSummaryNotification(
        Context context,
        NotificationManagerCompat compat,
        string channelId)
    {
        // Тап по сводному уведомлению просто открывает приложение (без open_chat).
        var summaryIntent = new Intent(context, typeof(MainActivity));
        summaryIntent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
        var summaryPending = PendingIntent.GetActivity(
            context,
            SummaryRequestCode,
            summaryIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var summary = new NotificationCompat.Builder(context, channelId)
            .SetContentTitle(NotificationText.Get("notif_summary_title", "SecureChat"))
            .SetContentText(NotificationText.Get("notif_summary_text", "Новые сообщения"))
            .SetSmallIcon(Resource.Drawable.ic_notification)
            .SetColor(AndroidColor.ParseColor("#0088CC"))
            .SetAutoCancel(true)
            .SetSilent(true)
            .SetGroup(GroupKey)
            .SetGroupSummary(true)
            .SetContentIntent(summaryPending)
            .Build();

        compat.Notify(SummaryNotificationId, summary);
    }

    private static string ResolveCurrentAccount()
    {
        try
        {
            if (AppServices.Provider is null)
            {
                return string.Empty;
            }

            var session = AppServices.Get<AppSession>();
            return session.IsAuthenticated
                ? MessageNotificationActions.NormalizeAccount(session.Username)
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Убирает уведомление чата и обновляет/убирает сводное уведомление.</summary>
    public partial void DismissMessageNotification(string username) =>
        DismissAndroidNotification(Android.App.Application.Context, username);

    internal static void DismissAndroidNotification(Context? context, string? username)
    {
        if (context is null)
        {
            return;
        }

        var normalized = MessageNotificationActions.NormalizeUsername(username);
        try
        {
            var compat = NotificationManagerCompat.From(context);
            bool showSummary;
            lock (TrackedSync)
            {
                if (normalized.Length > 0)
                {
                    TrackedChats.Remove(normalized);
                }

                showSummary = TrackedChats.Count > 1;
            }

            if (normalized.Length > 0)
            {
                compat.Cancel(NotificationIdFor(normalized));
            }

            if (!showSummary)
            {
                compat.Cancel(SummaryNotificationId);
            }
            else
            {
                EnsureSummaryNotification(context, compat, ChannelId);
            }
        }
        catch
        {
            // Уведомление уже могло быть убрано системой.
        }
    }

    /// <summary>Убирает все уведомления о сообщениях (не трогает звонки).</summary>
    public partial void ClearMessageNotifications() =>
        ClearAndroidMessageNotifications(Android.App.Application.Context);

    internal static void ClearAndroidMessageNotifications(Context? context)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            List<int> ids;
            lock (TrackedSync)
            {
                ids = TrackedChats.Values.Select(state => state.NotificationId).Distinct().ToList();
                TrackedChats.Clear();
            }

            var compat = NotificationManagerCompat.From(context);
            foreach (var id in ids)
            {
                compat.Cancel(id);
            }

            compat.Cancel(SummaryNotificationId);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Пользователь смахнул уведомление: чистим трекинг и сводку.</summary>
    internal static void HandleAndroidNotificationDismissed(Context? context, string? username)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            var normalized = MessageNotificationActions.NormalizeUsername(username);
            bool showSummary;
            lock (TrackedSync)
            {
                if (normalized.Length > 0)
                {
                    TrackedChats.Remove(normalized);
                }

                showSummary = TrackedChats.Count > 1;
            }

            var compat = NotificationManagerCompat.From(context);
            if (showSummary)
            {
                EnsureSummaryNotification(context, compat, ChannelId);
            }
            else
            {
                compat.Cancel(SummaryNotificationId);
            }
        }
        catch
        {
            // ignore
        }
    }

    private const string CallChannelId = "securechat.calls";
    private const int CallNotificationIdBase = 20000;

    private static void EnsureCallChannel()
    {
        if ((int)Build.VERSION.SdkInt < 26) return;
        try
        {
            var context = Android.App.Application.Context;
            var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (manager is null) return;
            if (manager.GetNotificationChannel(CallChannelId) is not null) return;
            var channel = new NotificationChannel(
                CallChannelId,
                "Звонки SecureChat",
                NotificationImportance.High)
            {
                Description = "Входящие звонки"
            };
            // Звук и вибрацию звонка ведёт SoundService/само уведомление,
            // канал оставляем без звука, чтобы не было двойного рингтона.
            channel.SetSound(null, null);
            channel.EnableVibration(true);
            channel.EnableLights(true);
            manager.CreateNotificationChannel(channel);
        }
        catch
        {
            // Канал не критичен.
        }
    }

    private static int CallNotificationIdFor(string callId)
    {
        uint hash = 2166136261;
        foreach (var ch in (callId ?? string.Empty).ToLowerInvariant())
        {
            hash = (hash ^ ch) * 16777619;
        }

        return CallNotificationIdBase + (int)(hash % 10000);
    }

    public partial void ShowIncomingCallNotification(
        string callId,
        string title,
        string body,
        string username,
        bool video,
        bool group)
    {
        try
        {
            EnsureCallChannel();
            var context = Android.App.Application.Context;
            var compat = NotificationManagerCompat.From(context);
            if (!compat.AreNotificationsEnabled())
            {
                return;
            }

            var notificationId = CallNotificationIdFor(callId);
            var openIntent = new Intent(context, typeof(MainActivity));
            openIntent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
            openIntent.PutExtra("securechat_call_open", callId);
            if (!string.IsNullOrWhiteSpace(username))
            {
                openIntent.PutExtra("securechat_call_peer", username);
            }

            var openPending = PendingIntent.GetActivity(
                context,
                notificationId,
                openIntent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            var declineIntent = new Intent(context, typeof(CallNotificationActionReceiver));
            declineIntent.SetAction(CallNotificationActionReceiver.ActionDecline);
            declineIntent.PutExtra(CallNotificationActionReceiver.ExtraCallId, callId);
            var declinePending = PendingIntent.GetBroadcast(
                context,
                notificationId + 1,
                declineIntent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            var builder = new NotificationCompat.Builder(context, CallChannelId)
                .SetContentTitle(title)
                .SetContentText(body)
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
                    Loc.T("call_notif_decline", "Отклонить"),
                    declinePending);

            compat.Notify(notificationId, builder.Build());
        }
        catch
        {
            // Уведомление не критично для самого сигналинга.
        }
    }

    public partial void CancelIncomingCallNotification(string callId)
    {
        try
        {
            var context = Android.App.Application.Context;
            NotificationManagerCompat.From(context).Cancel(CallNotificationIdFor(callId));
        }
        catch
        {
            // ignore
        }

        try
        {
            BackgroundCallNotifier.Cancel(callId);
        }
        catch
        {
            // ignore
        }
    }

    public partial void ShowMissedCallNotification(
        string title,
        string body,
        string username)
    {
        try
        {
            EnsureCallChannel();
            var context = Android.App.Application.Context;
            var compat = NotificationManagerCompat.From(context);
            if (!compat.AreNotificationsEnabled())
            {
                return;
            }

            var notificationId = NotificationIdFor(
                "missed:" + (username ?? string.Empty) + ":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var intent = new Intent(context, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
            if (!string.IsNullOrWhiteSpace(username))
            {
                intent.PutExtra("open_chat", username);
            }

            var pendingIntent = PendingIntent.GetActivity(
                context,
                notificationId,
                intent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            var builder = new NotificationCompat.Builder(context, CallChannelId)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetSmallIcon(Resource.Drawable.ic_notification)
                .SetColor(AndroidColor.ParseColor("#ED4245"))
                .SetCategory(NotificationCompat.CategoryCall)
                .SetPriority((int)NotificationPriority.High)
                .SetAutoCancel(true)
                .SetContentIntent(pendingIntent)
                .SetShowWhen(true)
                .SetWhen(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            compat.Notify(notificationId, builder.Build());
        }
        catch
        {
            // ignore
        }
    }

    private static int NotificationIdFor(string username)
    {
        // FNV-1a: стабильный ID в пределах процесса для каждого чата.
        uint hash = 2166136261;
        foreach (var ch in username.ToLowerInvariant())
        {
            hash = (hash ^ ch) * 16777619;
        }

        return 1000 + (int)(hash % 100000);
    }

    public partial void ActivateWindow()
    {
        // На Android активация окна обрабатывается через PendingIntent в уведомлении.
    }
}

/// <summary>Кнопка «Отклонить» в системном уведомлении о входящем звонке.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class CallNotificationActionReceiver : BroadcastReceiver
{
    public const string ActionDecline = "com.securechat.app.action.CALL_DECLINE";
    public const string ExtraCallId = "call_id";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (!string.Equals(intent?.Action, ActionDecline, StringComparison.Ordinal))
        {
            return;
        }

        var callId = intent?.GetStringExtra(ExtraCallId);
        if (string.IsNullOrWhiteSpace(callId))
        {
            return;
        }

        try
        {
            BackgroundCallNotifier.Cancel(callId);
        }
        catch
        {
            // ignore
        }

        try
        {
            AppServices.Get<CallService>().HandleBackgroundDecline(callId);
        }
        catch
        {
            // Если процесс уже завершился — фоновая служба уже остановила
            // рингтон и уведомление; звонящий завершит вызов по тайм-ауту.
        }
    }
}
#endif
