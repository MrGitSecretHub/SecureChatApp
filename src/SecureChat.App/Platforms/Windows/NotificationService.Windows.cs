using System.Security.Principal;
using Microsoft.Maui;
using Microsoft.UI.Windowing;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using SecureChat.Core.Notifications;

namespace SecureChat.App.Services;

public sealed partial class NotificationService
{
    private const string GroupName = "scmsg";
    private const string ReplyInputId = "replyText";

    private bool _initialized;
    private bool _available;

    private sealed record ParsedActivation(
        string Action,
        string Account,
        string Username,
        string Text,
        string Nonce);

    private sealed record BufferedActivation(ParsedActivation Parsed, bool BringToFront);

    private static readonly object ActivationGate = new();
    private static readonly Queue<BufferedActivation> BufferedActivations = new();
    private static readonly Dictionary<string, DateTimeOffset> RecentBackgroundActions =
        new(StringComparer.Ordinal);

    public partial void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            // Windows не показывает toast-уведомления приложениям, запущенным
            // от имени администратора. В этом случае клиент покажет уведомление
            // внутри окна.
            if (IsElevated())
            {
                return;
            }

            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            AppNotificationManager.Default.Register();
            _available = true;
        }
        catch
        {
            _available = false;
        }
        finally
        {
            // Активация из уведомления могла прийти до регистрации (холодный старт
            // или второй экземпляр) — обрабатываем накопленную очередь.
            DrainBufferedActivations();
        }
    }

    public partial void EnsurePermission()
    {
        // Windows не запрашивает разрешение на уведомления.
    }

    public partial bool ShowNotification(
        string title,
        string body,
        string username,
        int unreadCount,
        bool silent,
        NotificationKind kind)
    {
        if (!_available)
        {
            return false;
        }

        try
        {
            var builder = new AppNotificationBuilder();
            var normalizedUsername = MessageNotificationActions.NormalizeUsername(username);
            var account = ResolveCurrentAccount();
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

            if (privateMode)
            {
                // Общее уведомление без имени отправителя, текста, аргументов и
                // поля ввода ответа: не раскрываем данные даже в activation-arguments.
                builder
                    .AddArgument("action", MessageNotificationActions.ActionOpenChat)
                    .AddText(PrivateNotificationText)
                    .SetTag("sc-private")
                    .SetGroup(GroupName)
                    .MuteAudio(); // звук проигрывает SoundService — без двойного сигнала
            }
            else if (rich)
            {
                var nonce = MessageNotificationActions.CreateNonce();
                var tag = MessageNotificationActions.BuildNotificationTag(normalizedUsername);
                builder
                    .AddArgument("action", MessageNotificationActions.ActionOpenChat)
                    .AddArgument("username", normalizedUsername)
                    .AddArgument("account", account)
                    .AddArgument("nonce", nonce)
                    .AddText(title)
                    .AddText(body)
                    .AddTextBox(
                        ReplyInputId,
                        NotificationText.Get("notif_reply_hint", "Сообщение…"),
                        string.Empty)
                    .AddButton(BuildActionButton(
                        NotificationText.Get("notif_action_reply", "Ответить"),
                        MessageNotificationActions.ActionReply,
                        normalizedUsername,
                        account,
                        nonce,
                        ReplyInputId))
                    .AddButton(BuildActionButton(
                        NotificationText.Get("notif_action_mark_read", "Прочитано"),
                        MessageNotificationActions.ActionMarkRead,
                        normalizedUsername,
                        account,
                        nonce,
                        null))
                    .AddButton(BuildActionButton(
                        NotificationText.Get("notif_action_mute", "Без звука"),
                        MessageNotificationActions.ActionMute,
                        normalizedUsername,
                        account,
                        nonce,
                        null))
                    .AddButton(BuildActionButton(
                        NotificationText.Get("notif_action_snooze", "Ответить позже"),
                        MessageNotificationActions.ActionSnooze,
                        normalizedUsername,
                        account,
                        nonce,
                        null))
                    .SetTag(tag)
                    .SetGroup(GroupName)
                    .MuteAudio(); // звук проигрывает SoundService — без двойного сигнала
            }
            else
            {
                // Звонки, упоминания и общий push: без приватных действий.
                builder
                    .AddArgument("action", MessageNotificationActions.ActionOpenChat);
                if (normalizedUsername.Length > 0)
                {
                    builder.AddArgument("username", normalizedUsername);
                }

                if (account.Length > 0)
                {
                    builder.AddArgument("account", account);
                }

                builder
                    .AddText(title)
                    .AddText(body)
                    .MuteAudio(); // звук проигрывает SoundService — без двойного сигнала
            }

            var notification = builder.BuildNotification();
            AppNotificationManager.Default.Show(notification);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AppNotificationButton BuildActionButton(
        string label,
        string action,
        string username,
        string account,
        string nonce,
        string? inputId)
    {
        var button = new AppNotificationButton(label)
            .AddArgument("action", action)
            .AddArgument("username", username)
            .AddArgument("account", account)
            .AddArgument("nonce", nonce);
        if (!string.IsNullOrEmpty(inputId))
        {
            button.SetInputId(inputId);
        }

        return button;
    }

    public partial void DismissMessageNotification(string username)
    {
        if (!_available)
        {
            return;
        }

        try
        {
            var normalized = MessageNotificationActions.NormalizeUsername(username);
            if (normalized.Length == 0)
            {
                return;
            }

            var tag = MessageNotificationActions.BuildNotificationTag(normalized);
            _ = AppNotificationManager.Default.RemoveByTagAsync(tag);
        }
        catch
        {
            // Уведомление уже могло быть убрано системой.
        }
    }

    public partial void ClearMessageNotifications()
    {
        if (!_available)
        {
            return;
        }

        try
        {
            _ = AppNotificationManager.Default.RemoveByGroupAsync(GroupName);
        }
        catch
        {
            // ignore
        }
    }

    public partial void ShowIncomingCallNotification(
        string callId,
        string title,
        string body,
        string username,
        bool video,
        bool group)
    {
        _ = ShowNotification(
            title,
            body,
            string.IsNullOrWhiteSpace(username) ? "SecureChat" : username,
            1,
            silent: false,
            NotificationKind.Call);
    }

    public partial void CancelIncomingCallNotification(string callId)
    {
        // Windows App SDK сам убирает toast после взаимодействия.
    }

    public partial void ShowMissedCallNotification(
        string title,
        string body,
        string username)
    {
        _ = ShowNotification(
            title,
            body,
            string.IsNullOrWhiteSpace(username) ? "SecureChat" : username,
            1,
            silent: true,
            NotificationKind.Call);
    }

    public partial void ActivateWindow()
    {
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView
            is not MauiWinUIWindow nativeWindow)
        {
            return;
        }

        nativeWindow.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (nativeWindow.AppWindow.Presenter is OverlappedPresenter presenter &&
                    presenter.State == OverlappedPresenterState.Minimized)
                {
                    presenter.Restore();
                }
            }
            catch
            {
                // Восстановление окна не критично для открытия чата.
            }

            nativeWindow.Activate();
        });
    }

    /// <summary>
    /// Точка входа для холодной/второэкземплярной активации из Platforms/Windows/App.xaml.cs:
    /// разбирает аргументы уведомления сейчас и либо обрабатывает, либо кладёт в буфер
    /// до завершения Initialize/регистрации.
    /// </summary>
    public static void BufferActivation(AppNotificationActivatedEventArgs args, bool bringToFront)
    {
        try
        {
            var parsed = ParseActivation(args);
            if (parsed is null)
            {
                return;
            }

            var item = new BufferedActivation(parsed, bringToFront);

            NotificationService? instance = null;
            try
            {
                if (AppServices.Provider is not null)
                {
                    instance = AppServices.Provider.GetService(typeof(NotificationService))
                        as NotificationService;
                }
            }
            catch
            {
                instance = null;
            }

            if (instance is not null && instance._initialized)
            {
                instance.DispatchActivation(item);
                return;
            }

            lock (ActivationGate)
            {
                BufferedActivations.Enqueue(item);
            }
        }
        catch
        {
            // Некорректная активация не должна ронять приложение.
        }
    }

    private void DrainBufferedActivations()
    {
        while (true)
        {
            BufferedActivation? next = null;
            lock (ActivationGate)
            {
                if (BufferedActivations.Count > 0)
                {
                    next = BufferedActivations.Dequeue();
                }
            }

            if (next is null)
            {
                break;
            }

            DispatchActivation(next);
        }
    }

    private static async Task RemindLaterAsync(string username)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(15));
            var title = NotificationText.Get("notif_snooze_title", "Напоминание о сообщении");
            var body = string.Format(
                NotificationText.Get("notif_snooze_body", "Напомнить о сообщении от {0}?"),
                username);
            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddArgument("action", MessageNotificationActions.ActionOpenChat)
                .AddArgument("username", username)
                .AddText(title)
                .AddText(body)
                .BuildNotification());
        }
        catch
        {
            // Напоминание доступно, пока приложение запущено.
        }
    }

    private void DispatchActivation(BufferedActivation item)
    {
        var parsed = item.Parsed;
        var action = (parsed.Action ?? string.Empty).Trim();

        if (action.Length == 0 ||
            string.Equals(action, MessageNotificationActions.ActionOpenChat, StringComparison.OrdinalIgnoreCase))
        {
            var username = MessageNotificationActions.NormalizeUsername(parsed.Username);
            if (username.Length == 0)
            {
                return;
            }

            // Запоминаем чат на случай холодного старта: DesktopMainPage заберёт его
            // в OnAppearing, а при уже открытом окне — в обработчике Activated.
            RememberPendingUsername(username);
            ActivateWindow();
            MainThread.BeginInvokeOnMainThread(() => RaiseActivated(username));
            return;
        }

        if (string.Equals(action, MessageNotificationActions.ActionSnooze, StringComparison.OrdinalIgnoreCase))
        {
            var target = MessageNotificationActions.NormalizeUsername(parsed.Username);
            if (target.Length > 0)
            {
                _ = RemindLaterAsync(target);
            }
            try { _ = AppNotificationManager.Default.RemoveByTagAsync(
                MessageNotificationActions.BuildNotificationTag(target)); } catch { }
            return;
        }

        if (!MessageNotificationActions.TryNormalizeAction(action, out var normalizedAction))
        {
            return;
        }

        if (IsDuplicateBackgroundAction(normalizedAction, parsed.Nonce, parsed.Username))
        {
            return;
        }

        var account = parsed.Account;
        var targetUsername = parsed.Username;
        var text = parsed.Text;
        var nonce = parsed.Nonce;

        _ = Task.Run(async () =>
        {
            try
            {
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
                    service = null;
                }

                if (service is not null)
                {
                    await service.HandleAsync(normalizedAction, account, targetUsername, text, nonce);
                }
                else
                {
                    await MessageNotificationActionService.QueuePendingWithoutServicesAsync(
                        normalizedAction, account, targetUsername, text, nonce);
                }
            }
            catch (Exception ex)
            {
                // Не логируем текст ответа/имена.
                System.Diagnostics.Debug.WriteLine($"Notification activation failed: {ex.GetType().Name}");
            }
        });
    }

    private static bool IsDuplicateBackgroundAction(string action, string? nonce, string? username)
    {
        if (string.IsNullOrWhiteSpace(nonce))
        {
            return false;
        }

        var key = $"{action}|{nonce}|{username}";
        var now = DateTimeOffset.UtcNow;
        lock (ActivationGate)
        {
            var stale = RecentBackgroundActions
                .Where(pair => now - pair.Value > TimeSpan.FromMinutes(2))
                .Select(pair => pair.Key)
                .ToList();
            foreach (var staleKey in stale)
            {
                RecentBackgroundActions.Remove(staleKey);
            }

            if (RecentBackgroundActions.ContainsKey(key))
            {
                return true;
            }

            RecentBackgroundActions[key] = now;
            return false;
        }
    }

    private void OnNotificationInvoked(
        AppNotificationManager sender,
        AppNotificationActivatedEventArgs args)
    {
        try
        {
            var parsed = ParseActivation(args);
            if (parsed is null)
            {
                return;
            }

            DispatchActivation(new BufferedActivation(parsed, true));
        }
        catch
        {
            // Некорректная активация не должна ронять приложение.
        }
    }

    private static ParsedActivation? ParseActivation(AppNotificationActivatedEventArgs args)
    {
        if (args is null)
        {
            return null;
        }

        var action = string.Empty;
        var username = string.Empty;
        var account = string.Empty;
        var nonce = string.Empty;
        var text = string.Empty;

        try
        {
            var arguments = args.Arguments;
            if (arguments is not null)
            {
                if (arguments.TryGetValue("action", out var actionValue))
                {
                    action = actionValue ?? string.Empty;
                }

                if (arguments.TryGetValue("username", out var usernameValue))
                {
                    username = usernameValue ?? string.Empty;
                }

                if (arguments.TryGetValue("account", out var accountValue))
                {
                    account = accountValue ?? string.Empty;
                }

                if (arguments.TryGetValue("nonce", out var nonceValue))
                {
                    nonce = nonceValue ?? string.Empty;
                }
            }

            var input = args.UserInput;
            if (input is not null && input.TryGetValue(ReplyInputId, out var inputValue))
            {
                text = inputValue ?? string.Empty;
            }
        }
        catch
        {
            // ignore
        }

        if (action.Length == 0 && username.Length > 0)
        {
            // Старые тосты без action открывают чат.
            action = MessageNotificationActions.ActionOpenChat;
        }

        if (action.Length == 0)
        {
            return null;
        }

        return new ParsedActivation(action, account, username, text, nonce);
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

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
