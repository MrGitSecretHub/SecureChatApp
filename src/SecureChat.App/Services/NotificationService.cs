namespace SecureChat.App.Services;

/// <summary>Тип системного уведомления: от него зависит набор доступных действий.</summary>
public enum NotificationKind
{
    PrivateChat,
    SpaceMention,
    GenericPush,
    Call
}

/// <summary>
/// Системные уведомления о новых сообщениях. На Windows используются
/// AppNotification (Windows App SDK), на Android — NotificationCompat,
/// на остальных платформах — заглушка.
/// </summary>
public sealed partial class NotificationService
{
    /// <summary>Ключ настройки приватного режима уведомлений.</summary>
    public const string PrivateModePreferenceKey = "notif.privateMode";

    private string? _pendingUsername;

    /// <summary>Изменение приватного режима (для мгновенного обновления UI).</summary>
    public event Action<bool>? PrivateModeChanged;

    public event Action<string>? Activated;

    /// <summary>
    /// Приватный режим: в системных уведомлениях не показываются имя отправителя
    /// и текст сообщения, а также не передаются они в extras/RemoteInput.
    /// Статическое свойство доступно и в холодном процессе (Android FGS).
    /// </summary>
    public static bool IsPrivateNotificationMode
    {
        get
        {
            try
            {
                return Preferences.Get(PrivateModePreferenceKey, false);
            }
            catch
            {
                return false;
            }
        }
        set
        {
            try
            {
                Preferences.Set(PrivateModePreferenceKey, value);
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>Экземплярный доступ к настройке для привязки из SettingsPage.</summary>
    public bool PrivateNotificationMode
    {
        get => IsPrivateNotificationMode;
        set => SetPrivateNotificationMode(value);
    }

    public void SetPrivateNotificationMode(bool enabled)
    {
        if (IsPrivateNotificationMode == enabled)
        {
            return;
        }

        IsPrivateNotificationMode = enabled;
        try
        {
            PrivateModeChanged?.Invoke(enabled);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Общий текст-заглушка для приватного режима (RU/EN через локализацию).</summary>
    internal static string PrivateNotificationText =>
        NotificationText.Get("notif_private_message", "Новое сообщение");

    /// <summary>
    /// Скрывать ли детали сообщения. Звонки не затрагиваются: пользователю
    /// нужен идентификатор звонящего, чтобы решить, отвечать ли.
    /// </summary>
    internal static bool ShouldHideNotificationDetails(NotificationKind kind) =>
        kind != NotificationKind.Call && IsPrivateNotificationMode;

    public partial void Initialize();

    /// <summary>Запрашивает разрешение на уведомления (Android 13+).</summary>
    public partial void EnsurePermission();

    /// <returns>true, если системное уведомление удалось показать.</returns>
    public partial bool ShowNotification(
        string title,
        string body,
        string username,
        int unreadCount,
        bool silent,
        NotificationKind kind = NotificationKind.PrivateChat);

    /// <summary>Убирает уведомление конкретного чата (например, после действия из него).</summary>
    public partial void DismissMessageNotification(string username);

    /// <summary>Убирает все уведомления о сообщениях (при выходе из аккаунта/очистке).</summary>
    public partial void ClearMessageNotifications();

    public partial void ActivateWindow();

    /// <summary>Системное уведомление о входящем звонке (фон/свёрнутое приложение).</summary>
    public partial void ShowIncomingCallNotification(
        string callId,
        string title,
        string body,
        string username,
        bool video,
        bool group);

    /// <summary>Убирает уведомление входящего звонка после ответа/отклонения/завершения.</summary>
    public partial void CancelIncomingCallNotification(string callId);

    /// <summary>Уведомление о пропущенном звонке.</summary>
    public partial void ShowMissedCallNotification(
        string title,
        string body,
        string username);

    /// <summary>Уведомление нажато: запоминаем чат и сообщаем подписчикам.</summary>
    public void ActivateFromNotification(string username) => RaiseActivated(username);

    /// <summary>Забирает чат из уведомления, которое пришло до готовности UI.</summary>
    public string? ConsumePendingUsername()
    {
        var username = _pendingUsername;
        _pendingUsername = null;
        return username;
    }

    public void RememberPendingUsername(string username) => _pendingUsername = username;

    private void RaiseActivated(string username)
    {
        if (Activated is null)
        {
            // Приложение ещё не построило экран (холодный старт) — откроем чат позже.
            _pendingUsername = username;
            return;
        }

        Activated.Invoke(username);
    }
}
