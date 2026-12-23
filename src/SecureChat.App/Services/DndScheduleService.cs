using System.Globalization;
using System.Text.Json;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>Настройки режима «Не беспокоить» (локальные, не секретные).</summary>
public sealed class DndSettings
{
    public bool Enabled { get; set; }
    public int StartMinutes { get; set; } = 22 * 60;
    public int EndMinutes { get; set; } = 7 * 60;
    public bool AllowPriority { get; set; } = true;
    public bool AutoReplyEnabled { get; set; }
    public string AutoReplyText { get; set; } = string.Empty;
}

/// <summary>
/// Расписание «Не беспокоить»: подавляет звук/системные уведомления в заданном
/// интервале (в том числе с переходом через полночь) и по желанию один раз за
/// окно отправляет автоответ. Настройки пишутся также в простой файл-маркер,
/// чтобы холодная Android foreground-служба push могла их учитывать.
/// </summary>
public static class DndScheduleService
{
    private const string EnabledKey = "dnd.enabled";
    private const string StartKey = "dnd.start";
    private const string EndKey = "dnd.end";
    private const string AllowPriorityKey = "dnd.allowPriority";
    private const string AutoReplyEnabledKey = "dnd.autoReplyEnabled";
    private const string AutoReplyTextKey = "dnd.autoReplyText";
    private const string LastReplyPrefix = "dnd.lastReply.";
    private const string MarkerFileName = "securechat.dnd.json";

    public static DndSettings Load()
    {
        return new DndSettings
        {
            Enabled = Preferences.Get(EnabledKey, false),
            StartMinutes = Math.Clamp(Preferences.Get(StartKey, 22 * 60), 0, 23 * 60 + 59),
            EndMinutes = Math.Clamp(Preferences.Get(EndKey, 7 * 60), 0, 23 * 60 + 59),
            AllowPriority = Preferences.Get(AllowPriorityKey, true),
            AutoReplyEnabled = Preferences.Get(AutoReplyEnabledKey, false),
            AutoReplyText = Preferences.Get(AutoReplyTextKey, string.Empty)
        };
    }

    public static void Save(DndSettings settings)
    {
        EnsureDefaults(settings);
        Preferences.Set(EnabledKey, settings.Enabled);
        Preferences.Set(StartKey, settings.StartMinutes);
        Preferences.Set(EndKey, settings.EndMinutes);
        Preferences.Set(AllowPriorityKey, settings.AllowPriority);
        Preferences.Set(AutoReplyEnabledKey, settings.AutoReplyEnabled);
        Preferences.Set(AutoReplyTextKey, settings.AutoReplyText ?? string.Empty);
        WriteMarker(settings);
    }

    public static bool IsActiveNow(DndSettings? settings = null) =>
        IsActive(settings ?? Load(), DateTimeOffset.Now);

    public static bool IsActive(DndSettings settings, DateTimeOffset localNow)
    {
        if (!settings.Enabled)
        {
            return false;
        }

        var minutes = localNow.Hour * 60 + localNow.Minute;
        var start = Math.Clamp(settings.StartMinutes, 0, 1439);
        var end = Math.Clamp(settings.EndMinutes, 0, 1439);
        if (start == end)
        {
            return true; // окно на все сутки
        }

        return start < end
            ? minutes >= start && minutes < end
            : minutes >= start || minutes < end;
    }

    public static DateTimeOffset GetWindowStart(DndSettings settings, DateTimeOffset localNow)
    {
        var start = Math.Clamp(settings.StartMinutes, 0, 1439);
        var end = Math.Clamp(settings.EndMinutes, 0, 1439);
        var todayStart = new DateTimeOffset(
            localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, localNow.Offset)
            .AddMinutes(start);
        if (start == end)
        {
            return localNow >= todayStart ? todayStart : todayStart.AddDays(-1);
        }
        if (start < end)
        {
            return todayStart;
        }

        // Через полночь: если сейчас после start — окно началось сегодня,
        // иначе оно началось вчера.
        var minutes = localNow.Hour * 60 + localNow.Minute;
        return minutes >= start ? todayStart : todayStart.AddDays(-1);
    }

    /// <summary>Учитывает ли приоритетные чаты (только когда приложение живо).</summary>
    public static bool IsSuppressedFor(string username)
    {
        var settings = Load();
        if (!IsActive(settings, DateTimeOffset.Now))
        {
            return false;
        }

        if (settings.AllowPriority)
        {
            try
            {
                if (AppServices.Get<NotificationRulesService>().IsPriority(username))
                {
                    return false;
                }
            }
            catch
            {
                // Нет DI — считаем обычным чатом.
            }
        }

        return true;
    }

    /// <summary>Холодная служба push: подавлять ли уведомление (без приоритетов).</summary>
    public static bool IsSuppressedFromMarker(string? senderUsername = null)
    {
        try
        {
            var settings = ReadMarker() ?? Load();
            if (!IsActive(settings, DateTimeOffset.Now))
            {
                return false;
            }

            if (settings.AllowPriority && !string.IsNullOrWhiteSpace(senderUsername))
            {
                try
                {
                    var sender = senderUsername.Trim().ToLowerInvariant();
                    if (Preferences.Get("notif.priority." + sender, false))
                    {
                        return false;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool ShouldAutoReply(string username)
    {
        var settings = Load();
        return settings.Enabled &&
               settings.AutoReplyEnabled &&
               IsActive(settings, DateTimeOffset.Now) &&
               !(settings.AllowPriority &&
                 AppServices.Get<NotificationRulesService>().IsPriority(username));
    }

    /// <summary>Отправляет автоответ не чаще одного раза за окно DND для чата.</summary>
    public static async Task MaybeSendAutoReplyAsync(string username, string? incomingText)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(incomingText))
        {
            return;
        }

        try
        {
            var settings = Load();
            if (!settings.Enabled || !settings.AutoReplyEnabled)
            {
                return;
            }
            var now = DateTimeOffset.Now;
            if (!IsActive(settings, now))
            {
                return;
            }

            if (settings.AllowPriority &&
                AppServices.Get<NotificationRulesService>().IsPriority(username))
            {
                return;
            }

            var session = AppServices.Get<AppSession>();
            if (!session.IsAuthenticated || session.Identity is null)
            {
                return;
            }

            var normalized = username.Trim();
            if (string.Equals(normalized, session.Username, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var chat = AppServices.Get<ChatManager>();
            if (!chat.IsStarted ||
                chat.IsConversationHidden(normalized) ||
                chat.IsConversationMuted(normalized))
            {
                return;
            }

            if (!await AppLockService.IsUnlockedForNotificationActionsAsync(
                    AppServices.Get<SecretStore>()))
            {
                return;
            }

            var windowStartMs = GetWindowStart(settings, now).ToUnixTimeMilliseconds();
            var key = LastReplyPrefix + normalized.ToLowerInvariant();
            if (Preferences.Get(key, 0L) >= windowStartMs)
            {
                return;
            }

            var text = string.IsNullOrWhiteSpace(settings.AutoReplyText)
                ? Loc.T("dnd_auto_reply_default", "Сейчас недоступен. Отвечу позже.")
                : settings.AutoReplyText.Trim();
            if (text.Length > 500)
            {
                text = text[..500];
            }

            // Помечаем попытку заранее, чтобы лавина сообщений не вызвала шквал автоответов.
            Preferences.Set(key, now.ToUnixTimeMilliseconds());
            await chat.SendMessageAsync(normalized, text);
        }
        catch
        {
            // Автоответ не должен влиять на доставку и уведомления.
        }
    }

    private static void EnsureDefaults(DndSettings settings)
    {
        settings.StartMinutes = Math.Clamp(settings.StartMinutes, 0, 1439);
        settings.EndMinutes = Math.Clamp(settings.EndMinutes, 0, 1439);
        settings.AutoReplyText = (settings.AutoReplyText ?? string.Empty).Trim();
        if (settings.AutoReplyText.Length > 500)
        {
            settings.AutoReplyText = settings.AutoReplyText[..500];
        }
    }

    private static string? MarkerPath
    {
        get
        {
            try
            {
                return Path.Combine(FileSystem.AppDataDirectory, MarkerFileName);
            }
            catch
            {
                return null;
            }
        }
    }

    private static void WriteMarker(DndSettings settings)
    {
        var path = MarkerPath;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(settings));
        }
        catch
        {
            // Маркер нужен только холодной push-службе.
        }
    }

    private static DndSettings? ReadMarker()
    {
        var path = MarkerPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<DndSettings>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }
}
