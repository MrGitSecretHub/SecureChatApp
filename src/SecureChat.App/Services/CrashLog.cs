using System.Globalization;
using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

/// <summary>Лог падений и шагов работы, доступный из настроек без adb.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private const int MaxChars = 12000;
    private const int MaxBreadcrumbs = 8000;
    private const int MaxSecurityChars = 8000;
    private const int RetentionDays = 14;

    private static readonly Regex JwtRegex = new(
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b",
        RegexOptions.Compiled);

    private static readonly Regex SecretRegex = new(
        @"(?i)\b(token|authorization|password|passcode|secret|authsecret|key|nonce|tag|signature)\s*[=:]\s*[^\s&,;]+",
        RegexOptions.Compiled);

    private static readonly Regex UserRegex = new(
        @"(?i)\buser=[A-Za-z0-9_@.-]+",
        RegexOptions.Compiled);

    private static readonly Regex UrlRegex = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.Compiled);

    private static readonly Regex PathRegex = new(
        @"(?:[A-Za-z]:\\|/(?:data|storage|sdcard|home|Users)/)[^\s""']+",
        RegexOptions.Compiled);

    private static readonly Regex LongBase64Regex = new(
        @"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{32,}={0,2}(?![A-Za-z0-9+/=])",
        RegexOptions.Compiled);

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

    private static string SecurityPath =>
        System.IO.Path.Combine(BaseDirectory, "securechat.security.log");

    public static void Write(Exception ex)
    {
        try
        {
            lock (Gate)
            {
                PruneByAge(Path);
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
                PruneByAge(BreadcrumbsPath);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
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
            var security = File.Exists(SecurityPath) ? File.ReadAllText(SecurityPath) : "Событий безопасности нет.";
            return errors + Environment.NewLine +
                   "--- шаги ---" + Environment.NewLine + steps + Environment.NewLine +
                   "--- безопасность ---" + Environment.NewLine + security;
        }
        catch { return "Не удалось прочитать лог."; }
    }

    /// <summary>
    /// Запись события безопасности (без секретов и содержимого сообщений).
    /// Используется для диагностики отказов TLS-пина, подписей, TOFU и опасных вложений.
    /// </summary>
    public static void Security(string category, string detail)
    {
        try
        {
            var safeCategory = string.IsNullOrWhiteSpace(category) ? "security" : category.Trim();
            var safeDetail = (detail ?? string.Empty)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (safeDetail.Length > 300)
            {
                safeDetail = safeDetail[..300];
            }

            lock (Gate)
            {
                PruneByAge(SecurityPath);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{safeCategory}] {safeDetail}{Environment.NewLine}";
                var existing = File.Exists(SecurityPath)
                    ? File.ReadAllText(SecurityPath)
                    : string.Empty;
                var combined = existing + line;
                if (combined.Length > MaxSecurityChars)
                {
                    combined = combined[^MaxSecurityChars..];
                }

                File.WriteAllText(SecurityPath, combined);
            }
        }
        catch { }
    }

    public static string ReadSecurity() =>
        File.Exists(SecurityPath) ? File.ReadAllText(SecurityPath) : "Событий безопасности нет.";

    /// <summary>Лог с редактированием приватных данных — для шаринга и баг-репортов.</summary>
    public static string ReadRedacted() => Redact(Read());

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var result = JwtRegex.Replace(text, "<jwt>");
        result = SecretRegex.Replace(result, "$1=***");
        result = UserRegex.Replace(result, "user=***");
        result = UrlRegex.Replace(result, match =>
        {
            return Uri.TryCreate(match.Value, UriKind.Absolute, out var uri)
                ? $"{uri.Scheme}://{uri.Host}/…"
                : "<url>";
        });
        result = PathRegex.Replace(result, "<path>");
        result = LongBase64Regex.Replace(result, "<data>");
        return result;
    }

    private static void PruneByAge(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var lines = File.ReadAllLines(path);
            var cutoff = DateTime.Now.AddDays(-RetentionDays);
            var kept = lines.Where(line =>
            {
                if (line.Length >= 19 &&
                    DateTime.TryParseExact(
                        line[..19],
                        "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var time))
                {
                    return time >= cutoff;
                }

                // Записи старого формата без даты удаляем при первой же записи.
                return false;
            }).ToList();

            if (kept.Count == lines.Length)
            {
                return;
            }

            File.WriteAllText(
                path,
                kept.Count == 0 ? string.Empty : string.Join(Environment.NewLine, kept) + Environment.NewLine);
        }
        catch { }
    }

    public static void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); } catch { }
        try { if (File.Exists(BreadcrumbsPath)) File.Delete(BreadcrumbsPath); } catch { }
        try { if (File.Exists(SecurityPath)) File.Delete(SecurityPath); } catch { }
    }
}
