namespace SecureChat.App.Services;

/// <summary>Правила уведомлений по чатам: ключевые слова и приоритетность.</summary>
public sealed class NotificationRulesService
{
    private const string KeywordsPrefix = "notif.keywords.";
    private const string PriorityPrefix = "notif.priority.";

    /// <summary>Приватный режим уведомлений (скрывать отправителя и текст).</summary>
    public bool IsPrivateMode
    {
        get => NotificationService.IsPrivateNotificationMode;
        set => NotificationService.IsPrivateNotificationMode = value;
    }

    /// <summary>Включает/выключает приватный режим уведомлений.</summary>
    public void SetPrivateMode(bool enabled) =>
        NotificationService.IsPrivateNotificationMode = enabled;

    public string GetKeywords(string username) =>
        Preferences.Get(KeywordsPrefix + username.ToLowerInvariant(), string.Empty);

    public void SetKeywords(string username, string keywords) =>
        Preferences.Set(KeywordsPrefix + username.ToLowerInvariant(), keywords?.Trim() ?? string.Empty);

    public bool IsPriority(string username) =>
        Preferences.Get(PriorityPrefix + username.ToLowerInvariant(), false);

    public void SetPriority(string username, bool value) =>
        Preferences.Set(PriorityPrefix + username.ToLowerInvariant(), value);

    /// <summary>Если в чате заданы ключевые слова, уведомляем только по ним.</summary>
    public bool ShouldNotify(string username, string? text)
    {
        var keywords = GetKeywords(username);
        if (string.IsNullOrWhiteSpace(keywords)) return true;
        if (string.IsNullOrWhiteSpace(text)) return false;

        return keywords
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }
}
