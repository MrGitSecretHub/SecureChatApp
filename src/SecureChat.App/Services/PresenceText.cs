namespace SecureChat.App.Services;

/// <summary>
/// Реальная активность собеседника по времени последнего входа,
/// а не ручной статус «неактивен/занят».
/// </summary>
public static class PresenceText
{
    public static string Format(long lastSeenUnixMs)
    {
        if (lastSeenUnixMs <= 0)
        {
            return Loc.T("presence_long_ago", "Был в сети");
        }

        var seen = DateTimeOffset.FromUnixTimeMilliseconds(lastSeenUnixMs).ToLocalTime();
        var now = DateTimeOffset.Now;
        var elapsed = now - seen;

        if (elapsed < TimeSpan.FromMinutes(5))
        {
            return Loc.T("presence_online", "Онлайн");
        }

        var clock = seen.ToString("HH:mm");
        if (seen.Date == now.Date)
        {
            return string.Format(Loc.T("presence_today", "Был в сети в {0}"), clock);
        }

        if (seen.Date == now.Date.AddDays(-1))
        {
            return string.Format(Loc.T("presence_yesterday", "Был в сети вчера в {0}"), clock);
        }

        return string.Format(
            Loc.T("presence_date", "Был в сети {0}"),
            seen.ToString("dd.MM"));
    }
}
