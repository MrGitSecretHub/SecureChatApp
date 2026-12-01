namespace SecureChat.App.Services;

/// <summary>Лог падений и шагов работы, доступный из настроек без adb.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private const int MaxChars = 12000;
    private const int MaxBreadcrumbs = 8000;

    /// <summary>
    /// На Android пишем во внешний каталог приложения: его видно через
    /// файловый менеджер и можно отправить, даже если приложение упало.
    /// </summary>
    private static string BaseDirectory
    {
        get
        {
#if ANDROID
            try
            {
                var dir = Android.App.Application.Context?
                    .GetExternalFilesDir(null)?.AbsolutePath;
                if (!string.IsNullOrWhiteSpace(dir)) return dir;
            }
            catch { }
#endif
            return FileSystem.AppDataDirectory;
        }
    }

    private static string Path =>
        System.IO.Path.Combine(BaseDirectory, "securechat.crash.log");

    private static string BreadcrumbsPath =>
        System.IO.Path.Combine(BaseDirectory, "securechat.steps.log");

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

    /// <summary>Короткая метка шага — по ней видно, на чём именно упало приложение.</summary>
    public static void Step(string message)
    {
        try
        {
            lock (Gate)
            {
                var line = $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}";
                var existing = File.Exists(BreadcrumbsPath)
                    ? File.ReadAllText(BreadcrumbsPath)
                    : string.Empty;
                var combined = existing + line;
                if (combined.Length > MaxBreadcrumbs) combined = combined[^MaxBreadcrumbs..];
                File.WriteAllText(BreadcrumbsPath, combined);
            }
        }
        catch { }
    }

    public static string Read()
    {
        try
        {
            var errors = File.Exists(Path) ? File.ReadAllText(Path) : "Ошибок нет.";
            var steps = File.Exists(BreadcrumbsPath) ? File.ReadAllText(BreadcrumbsPath) : "Шагов нет.";
            return errors + Environment.NewLine + "--- шаги ---" + Environment.NewLine + steps;
        }
        catch { return "Не удалось прочитать лог."; }
    }

    public static void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); } catch { }
        try { if (File.Exists(BreadcrumbsPath)) File.Delete(BreadcrumbsPath); } catch { }
    }
}
