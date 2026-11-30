namespace SecureChat.App.Services;

/// <summary>Лог падений и ошибок, доступный из настроек без adb.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private const int MaxChars = 12000;

    private static string Path =>
        System.IO.Path.Combine(FileSystem.AppDataDirectory, "securechat.crash.log");

    public static void Write(Exception ex)
    {
        try
        {
            lock (Gate)
            {
                var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}{Environment.NewLine}";
                var existing = File.Exists(Path) ? File.ReadAllText(Path) : string.Empty;
                var combined = existing + text;
                if (combined.Length > MaxChars) combined = combined[^MaxChars..];
                File.WriteAllText(Path, combined);
            }
        }
        catch { }
    }

    public static string Read()
    {
        try { return File.Exists(Path) ? File.ReadAllText(Path) : "Лог пуст."; }
        catch { return "Не удалось прочитать лог."; }
    }

    public static void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); }
        catch { }
    }
}
