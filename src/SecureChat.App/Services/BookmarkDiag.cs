namespace SecureChat.App.Services;

/// <summary>Временная диагностика закладок (только в Debug-сборках).</summary>
public static class BookmarkDiag
{
#if DEBUG
    private static readonly object Gate = new();
    private static string Path =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "securechat-bookmarks.log");
#endif

    public static void Log(string message)
    {
#if DEBUG
        try
        {
            lock (Gate)
            {
                File.AppendAllText(Path,
                    $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch { }
#else
        _ = message;
#endif
    }
}
