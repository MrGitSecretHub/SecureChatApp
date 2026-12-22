using System.Diagnostics;
using SecureChat.Core.Notifications;

namespace SecureChat.App.Services;

/// <summary>Результат обработки действия из системного уведомления.</summary>
public enum NotificationActionResult
{
    /// <summary>Действие выполнено сразу.</summary>
    Executed,

    /// <summary>Действие сохранено в зашифрованную очередь до входа/разблокировки.</summary>
    Queued,

    /// <summary>Действие отклонено (неизвестное действие, чужой аккаунт, скрытый чат и т.п.).</summary>
    Ignored,

    /// <summary>Выполнить действие не удалось.</summary>
    Failed
}

/// <summary>
/// Выполняет действия из системных уведомлений (ответ, «прочитано», «без звука»).
/// Если приложение заблокировано или сессия ещё не готова, действие сохраняется
/// в зашифрованном SecretStore и выполняется после входа/разблокировки.
/// </summary>
public sealed class MessageNotificationActionService
{
    private readonly AppSession _session;
    private readonly SecretStore _secrets;
    private readonly NotificationService _notifications;
    private readonly ChatManager _chat;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MessageNotificationActionService(
        AppSession session,
        SecretStore secrets,
        NotificationService notifications,
        ChatManager chat)
    {
        _session = session;
        _secrets = secrets;
        _notifications = notifications;
        _chat = chat;
    }

    /// <summary>Публичный вход для платформ: обработать нажатие кнопки/ответ из уведомления.</summary>
    public async Task<NotificationActionResult> HandleAsync(
        string? action,
        string? account,
        string? username,
        string? text,
        string? nonce)
    {
        await _gate.WaitAsync();
        try
        {
            return await HandleCoreAsync(action, account, username, text, nonce);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MessageNotificationActionService.HandleAsync failed: {ex.GetType().Name}");
            return NotificationActionResult.Failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Выполняет отложенные действия после входа в аккаунт или снятия блокировки.
    /// Безопасно вызывать повторно и при отсутствии готовности — просто ничего не делает.
    /// </summary>
    public async Task FlushPendingAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var pending = await PendingNotificationActionStore.LoadAsync(_secrets, now);
            if (pending.Count == 0)
            {
                return;
            }

            var currentAccount = _session.IsAuthenticated
                ? MessageNotificationActions.NormalizeUsername(_session.Username)
                : string.Empty;
            if (currentAccount.Length == 0)
            {
                // Пользователь ещё не вошёл — оставляем очередь до входа.
                return;
            }

            // Записи другого аккаунта (например, после смены пользователя) удаляем.
            foreach (var item in pending)
            {
                if (MessageNotificationActions.PendingActionMatchesAccount(item, currentAccount))
                {
                    continue;
                }

                try
                {
                    await PendingNotificationActionStore.RemoveAsync(_secrets, item.Nonce, item.Action);
                }
                catch
                {
                    // Ошибка очистки не должна мешать остальным действиям.
                }
            }

            if (_session.Identity is null ||
                !_chat.IsStarted ||
                !await AppLockService.IsUnlockedForNotificationActionsAsync(_secrets))
            {
                return;
            }

            foreach (var item in pending)
            {
                if (!MessageNotificationActions.PendingActionMatchesAccount(item, currentAccount) ||
                    MessageNotificationActions.IsExpired(item, now))
                {
                    continue;
                }

                try
                {
                    if (!_chat.IsStarted ||
                        !await AppLockService.IsUnlockedForNotificationActionsAsync(_secrets))
                    {
                        // Приложение успели заблокировать — остальные действия ждут разблокировки.
                        return;
                    }

                    await ExecuteReadyAsync(item, currentAccount);
                    await PendingNotificationActionStore.RemoveAsync(_secrets, item.Nonce, item.Action);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"MessageNotificationActionService.Flush item failed: {ex.GetType().Name}");
                    try
                    {
                        await PendingNotificationActionStore.RemoveAsync(_secrets, item.Nonce, item.Action);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MessageNotificationActionService.FlushPendingAsync failed: {ex.GetType().Name}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<NotificationActionResult> HandleCoreAsync(
        string? action,
        string? account,
        string? username,
        string? text,
        string? nonce)
    {
        if (!MessageNotificationActions.TryNormalizeAction(action, out var normalizedAction))
        {
            return NotificationActionResult.Ignored;
        }

        var normalizedUsername = MessageNotificationActions.NormalizeUsername(username);
        if (!MessageNotificationActions.IsValidUsername(normalizedUsername) ||
            string.Equals(normalizedUsername, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return NotificationActionResult.Ignored;
        }

        var replyText = string.Empty;
        if (normalizedAction == MessageNotificationActions.ActionReply &&
            !MessageNotificationActions.TryNormalizeReplyText(text, out replyText))
        {
            return NotificationActionResult.Failed;
        }

        var now = DateTimeOffset.UtcNow;
        var currentAccount = _session.IsAuthenticated
            ? MessageNotificationActions.NormalizeUsername(_session.Username)
            : string.Empty;
        var normalizedAccount = MessageNotificationActions.NormalizeAccount(account);

        if (currentAccount.Length > 0 &&
            normalizedAccount.Length > 0 &&
            !MessageNotificationActions.AccountsMatch(currentAccount, normalizedAccount))
        {
            // Уведомление другого аккаунта: не выполняем и убираем чужие отложенные действия.
            try
            {
                await PendingNotificationActionStore.RemoveMismatchedAsync(_secrets, currentAccount);
            }
            catch
            {
                // ignore
            }

            return NotificationActionResult.Ignored;
        }

        var effectiveAccount = normalizedAccount.Length > 0 ? normalizedAccount : currentAccount;
        if (!MessageNotificationActions.IsValidUsername(effectiveAccount))
        {
            return NotificationActionResult.Ignored;
        }

        if (currentAccount.Length > 0 &&
            string.Equals(normalizedUsername, currentAccount, StringComparison.OrdinalIgnoreCase))
        {
            return NotificationActionResult.Ignored;
        }

        var sessionReady = _session.IsAuthenticated &&
                           _session.Identity is not null &&
                           currentAccount.Length > 0;
        var unlocked = await AppLockService.IsUnlockedForNotificationActionsAsync(_secrets);
        var chatReady = _chat.IsStarted;

        if (!sessionReady || !unlocked || !chatReady)
        {
            var queued = MessageNotificationActions.CreatePendingAction(
                effectiveAccount,
                normalizedUsername,
                normalizedAction,
                replyText,
                now,
                nonce);
            if (queued is null)
            {
                return normalizedAction == MessageNotificationActions.ActionReply
                    ? NotificationActionResult.Failed
                    : NotificationActionResult.Ignored;
            }

            await PendingNotificationActionStore.AddAsync(_secrets, queued, now);
            return NotificationActionResult.Queued;
        }

        var pendingAction = MessageNotificationActions.CreatePendingAction(
            currentAccount,
            normalizedUsername,
            normalizedAction,
            replyText,
            now,
            nonce);
        if (pendingAction is null)
        {
            return normalizedAction == MessageNotificationActions.ActionReply
                ? NotificationActionResult.Failed
                : NotificationActionResult.Ignored;
        }

        var result = await ExecuteReadyAsync(pendingAction, currentAccount);
        if (result == NotificationActionResult.Executed && !string.IsNullOrEmpty(nonce))
        {
            try
            {
                await PendingNotificationActionStore.RemoveAsync(_secrets, nonce, normalizedAction);
            }
            catch
            {
                // ignore
            }
        }

        return result;
    }

    /// <summary>Выполняет действие, когда сессия, чат и блокировка уже готовы.</summary>
    private async Task<NotificationActionResult> ExecuteReadyAsync(
        PendingMessageAction pending,
        string currentAccount)
    {
        var username = pending.Username;
        if (string.Equals(username, currentAccount, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase) ||
            _chat.IsConversationHidden(username))
        {
            return NotificationActionResult.Ignored;
        }

        switch (pending.Action)
        {
            case MessageNotificationActions.ActionReply:
            {
                if (!MessageNotificationActions.TryNormalizeReplyText(pending.ReplyText, out var replyText))
                {
                    return NotificationActionResult.Failed;
                }

                try
                {
                    await _chat.SendMessageAsync(username, replyText);
                }
                catch (Exception ex)
                {
                    // Не логируем текст сообщения и имя собеседника.
                    Debug.WriteLine($"Notification reply failed: {ex.GetType().Name}");
                    return NotificationActionResult.Failed;
                }

                try
                {
                    await _chat.MarkConversationReadAsync(username);
                }
                catch
                {
                    // Сообщение уже отправлено — отметку о прочтении повторит открытие чата.
                }

                TryDismiss(username);
                return NotificationActionResult.Executed;
            }
            case MessageNotificationActions.ActionMarkRead:
            {
                bool marked;
                try
                {
                    marked = await _chat.MarkConversationReadAsync(username);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Notification mark-read failed: {ex.GetType().Name}");
                    return NotificationActionResult.Failed;
                }

                if (!marked)
                {
                    return NotificationActionResult.Failed;
                }

                TryDismiss(username);
                return NotificationActionResult.Executed;
            }
            case MessageNotificationActions.ActionMute:
            {
                bool muted;
                try
                {
                    muted = await _chat.SetConversationMutedAsync(username, true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Notification mute failed: {ex.GetType().Name}");
                    return NotificationActionResult.Failed;
                }

                if (!muted)
                {
                    return NotificationActionResult.Failed;
                }

                TryDismiss(username);
                return NotificationActionResult.Executed;
            }
            default:
                return NotificationActionResult.Ignored;
        }
    }

    private void TryDismiss(string username)
    {
        try
        {
            _notifications.DismissMessageNotification(username);
        }
        catch
        {
            // Уведомление уже могло быть убрано системой.
        }
    }

    /// <summary>
    /// Вызывается после входа в аккаунт/разблокировки из LoginPage/LockPage.
    /// Не падает, если сервис ещё не зарегистрирован в DI.
    /// </summary>
    public static async Task TryFlushPendingAsync()
    {
        try
        {
            if (AppServices.Provider is null)
            {
                return;
            }

            if (AppServices.Provider.GetService(typeof(MessageNotificationActionService))
                is MessageNotificationActionService service)
            {
                await service.FlushPendingAsync();
            }
        }
        catch
        {
            // Необязательная проводка не должна ломать вход/разблокировку.
        }
    }

    /// <summary>
    /// Сохраняет действие в зашифрованную очередь без DI (холодный старт приёмника
    /// уведомлений). Используется только как безопасный запасной путь.
    /// </summary>
    public static async Task<NotificationActionResult> QueuePendingWithoutServicesAsync(
        string? action,
        string? account,
        string? username,
        string? text,
        string? nonce)
    {
        try
        {
            if (!MessageNotificationActions.TryNormalizeAction(action, out var normalizedAction))
            {
                return NotificationActionResult.Ignored;
            }

            var normalizedUsername = MessageNotificationActions.NormalizeUsername(username);
            if (!MessageNotificationActions.IsValidUsername(normalizedUsername) ||
                string.Equals(normalizedUsername, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
            {
                return NotificationActionResult.Ignored;
            }

            var normalizedAccount = MessageNotificationActions.NormalizeAccount(account);
            if (!MessageNotificationActions.IsValidUsername(normalizedAccount))
            {
                return NotificationActionResult.Ignored;
            }

            var now = DateTimeOffset.UtcNow;
            var pending = MessageNotificationActions.CreatePendingAction(
                normalizedAccount,
                normalizedUsername,
                normalizedAction,
                text,
                now,
                nonce);
            if (pending is null)
            {
                return normalizedAction == MessageNotificationActions.ActionReply
                    ? NotificationActionResult.Failed
                    : NotificationActionResult.Ignored;
            }

            await PendingNotificationActionStore.AddAsync(await ResolveSecretsAsync(), pending, now);
            return NotificationActionResult.Queued;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"QueuePendingWithoutServices failed: {ex.GetType().Name}");
            return NotificationActionResult.Failed;
        }
    }

    /// <summary>Очищает отложенные действия (например, при выходе из аккаунта).</summary>
    public static async Task ClearPendingIfAvailableAsync()
    {
        try
        {
            await PendingNotificationActionStore.ClearAsync(await ResolveSecretsAsync());
        }
        catch
        {
            // ignore
        }
    }

    private static async Task<SecretStore> ResolveSecretsAsync()
    {
        try
        {
            if (AppServices.Provider is not null)
            {
                return AppServices.Get<SecretStore>();
            }
        }
        catch
        {
            // DI ещё не готов — используем отдельный экземпляр хранилища.
        }

        return await Task.FromResult(PendingNotificationActionStore.FallbackSecrets);
    }
}

/// <summary>
/// Шифрованное хранение отложенных действий в SecretStore (никогда не в открытом
/// виде и не в Preferences). Формат — JSON-массив <see cref="PendingMessageAction"/>.
/// </summary>
internal static class PendingNotificationActionStore
{
    private const string StorageKey = "notifications.pending.actions";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static SecretStore FallbackSecrets { get; } = new();

    public static async Task<IReadOnlyList<PendingMessageAction>> LoadAsync(
        SecretStore secrets,
        DateTimeOffset now)
    {
        await Gate.WaitAsync();
        try
        {
            var raw = await secrets.GetAsync(StorageKey);
            var all = MessageNotificationActions.DeserializePendingActions(raw);
            var valid = new List<PendingMessageAction>();
            var changed = false;
            foreach (var item in all)
            {
                if (!MessageNotificationActions.IsValidPendingAction(item, now) ||
                    valid.Any(existing => IsSameOperation(existing, item.Nonce, item.Action)))
                {
                    changed = true;
                    continue;
                }

                valid.Add(item);
            }

            if (changed)
            {
                await secrets.SetAsync(StorageKey, MessageNotificationActions.SerializePendingActions(valid));
            }

            return valid;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task AddAsync(
        SecretStore secrets,
        PendingMessageAction pending,
        DateTimeOffset now)
    {
        await Gate.WaitAsync();
        try
        {
            var raw = await secrets.GetAsync(StorageKey);
            var all = MessageNotificationActions.DeserializePendingActions(raw)
                .Where(item => MessageNotificationActions.IsValidPendingAction(item, now))
                .Where(item => !IsSameOperation(item, pending.Nonce, pending.Action))
                .ToList();
            all.Add(pending);
            if (all.Count > MessageNotificationActions.MaxPendingActions)
            {
                all = all
                    .OrderByDescending(item => item.CreatedAtUnixMs)
                    .Take(MessageNotificationActions.MaxPendingActions)
                    .OrderBy(item => item.CreatedAtUnixMs)
                    .ToList();
            }

            await secrets.SetAsync(StorageKey, MessageNotificationActions.SerializePendingActions(all));
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task RemoveAsync(SecretStore secrets, string? nonce, string? action)
    {
        if (string.IsNullOrEmpty(nonce))
        {
            return;
        }

        await Gate.WaitAsync();
        try
        {
            var raw = await secrets.GetAsync(StorageKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var all = MessageNotificationActions.DeserializePendingActions(raw).ToList();
            var removed = all.RemoveAll(item => IsSameOperation(item, nonce, action));
            if (removed > 0)
            {
                await secrets.SetAsync(StorageKey, MessageNotificationActions.SerializePendingActions(all));
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static bool IsSameOperation(PendingMessageAction item, string? nonce, string? action) =>
        MessageNotificationActions.NonceEquals(item.Nonce, nonce) &&
        string.Equals(
            item.Action,
            string.IsNullOrWhiteSpace(action) ? item.Action : action.Trim().ToLowerInvariant(),
            StringComparison.Ordinal);

    public static async Task RemoveMismatchedAsync(SecretStore secrets, string account)
    {
        await Gate.WaitAsync();
        try
        {
            var raw = await secrets.GetAsync(StorageKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var all = MessageNotificationActions.DeserializePendingActions(raw).ToList();
            var removed = all.RemoveAll(
                item => !MessageNotificationActions.PendingActionMatchesAccount(item, account));
            if (removed > 0)
            {
                await secrets.SetAsync(StorageKey, MessageNotificationActions.SerializePendingActions(all));
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task ClearAsync(SecretStore secrets)
    {
        await Gate.WaitAsync();
        try
        {
            await secrets.RemoveAsync(StorageKey);
        }
        finally
        {
            Gate.Release();
        }
    }
}

/// <summary>Локализованный текст с безопасным запасным вариантом (DI может быть ещё не готов).</summary>
internal static class NotificationText
{
    public static string Get(string key, string fallback)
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
