namespace SecureChat.App.Services;

/// <summary>
/// Проверка вложений перед открытием: предупреждает об исполняемых файлах,
/// двойных расширениях, управляющих символах в имени и опасных MIME-типах.
/// Закрывает класс атак attachment spoofing / MIME-vs-extension.
/// </summary>
public static class AttachmentSafety
{
    private static readonly HashSet<string> DangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".pif", ".cpl",
        ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".jar", ".apk", ".apks", ".xapk", ".lnk", ".reg", ".dll", ".sys",
        ".url", ".scf", ".inf", ".msc", ".gadget", ".application", ".appref-ms",
        ".py", ".pyw", ".sh", ".bash", ".command", ".desktop", ".appimage",
        ".chm", ".hlp", ".iso", ".img", ".vhd", ".vhdx", ".cab", ".cer", ".crt"
    };

    private static readonly string[] DangerousContentTypeMarkers =
    {
        "x-msdownload",
        "x-msdos-program",
        "x-executable",
        "x-ms-installer",
        "java-archive",
        "android.package",
        "x-shockwave-flash"
    };

    /// <summary>Убирает путь, управляющие символы (включая NUL) и опасные имена файлов.</summary>
    public static string SanitizeFileName(string? fileName)
    {
        var raw = Path.GetFileName((fileName ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = "file";
        }

        var builder = new System.Text.StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            builder.Append(char.IsControl(ch) || ch == '\uFFFD' ? '_' : ch);
        }

        var name = builder.ToString();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name.Length <= 200 ? name : name[..200];
    }

    /// <summary>Требует ли файл явного подтверждения перед открытием.</summary>
    public static bool IsDangerous(string? fileName, string? contentType, out string reason)
    {
        reason = string.Empty;
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return false;
        }

        if (name.Any(ch => char.IsControl(ch) || ch == '\uFFFD'))
        {
            reason = "control_characters_in_name";
            return true;
        }

        var extension = Path.GetExtension(name);
        if (DangerousExtensions.Contains(extension))
        {
            reason = $"executable_extension:{extension.ToLowerInvariant()}";
            return true;
        }

        // Двойное расширение вида photo.exe.jpg или report.pdf.exe.
        var segments = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 2)
        {
            for (var i = 1; i < segments.Length - 1; i++)
            {
                var segment = "." + segments[i].ToLowerInvariant();
                if (DangerousExtensions.Contains(segment))
                {
                    reason = $"double_extension:{segment}";
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            var normalized = contentType.ToLowerInvariant();
            foreach (var marker in DangerousContentTypeMarkers)
            {
                if (normalized.Contains(marker, StringComparison.Ordinal))
                {
                    reason = $"dangerous_content_type:{normalized}";
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Можно ли сохранять или пересылать вложение. Запрещено в защищённом чате
    /// и для одноразовых вложений (вне зависимости от отправителя).
    /// Возвращает ключ причины для локализации (пустой, если разрешено).
    /// </summary>
    public static bool CanSaveOrForward(bool isProtectedChat, bool isViewOnce, out string reasonKey)
    {
        if (isViewOnce)
        {
            reasonKey = "attach_view_once_action_blocked";
            return false;
        }

        if (isProtectedChat)
        {
            reasonKey = "attach_protected_action_blocked";
            return false;
        }

        reasonKey = string.Empty;
        return true;
    }

    public static bool CanSave(bool isProtectedChat, bool isViewOnce) =>
        CanSaveOrForward(isProtectedChat, isViewOnce, out _);

    public static bool CanForward(bool isProtectedChat, bool isViewOnce) =>
        CanSaveOrForward(isProtectedChat, isViewOnce, out _);

    /// <summary>
    /// Проверяет MIME/имя файла и ограничения защищённого/одноразового чата,
    /// показывает понятное предупреждение и возвращает true только при полном разрешении.
    /// Вызов из ChatView:
    /// if (!await AttachmentSafety.ConfirmSaveOrForwardAsync(this, IsProtectedChat, message.IsOnce))
    ///     return;
    /// </summary>
    public static async Task<bool> ConfirmSaveOrForwardAsync(
        Page page,
        bool isProtectedChat,
        bool isViewOnce,
        string? fileName = null,
        string? contentType = null)
    {
        if (!CanSaveOrForward(isProtectedChat, isViewOnce, out var reasonKey))
        {
            CrashLog.Security("attachment", isViewOnce ? "view_once_action_blocked" : "protected_action_blocked");
            await page.DisplayAlert(
                Loc.T("attach_action_blocked_title", "Действие запрещено"),
                Loc.T(reasonKey, isViewOnce
                    ? "Одноразовые вложения нельзя сохранять и пересылать."
                    : "В защищённом чате сохранение и пересылка вложений запрещены."),
                Loc.T("common_ok", "OK"));
            return false;
        }

        return await ConfirmOpenAsync(page, fileName, contentType);
    }

    /// <summary>Показывает предупреждение и возвращает true, только если пользователь подтвердил открытие.</summary>
    public static async Task<bool> ConfirmOpenAsync(
        Page page,
        string? fileName,
        string? contentType)
    {
        if (!IsDangerous(fileName, contentType, out var reason))
        {
            return true;
        }

        CrashLog.Security("attachment", $"dangerous_open_warning reason={reason}");
        var safeName = Path.GetFileName(fileName ?? string.Empty);
        if (safeName.Length > 100)
        {
            safeName = safeName[..100] + "…";
        }

        var confirmed = await page.DisplayAlert(
            Loc.T("attach_danger_title", "Опасное вложение"),
            string.Format(
                Loc.T("attach_danger_body",
                    "Файл «{0}» может быть исполняемым или иметь подменённый тип ({1}). Открывайте его только если доверяете отправителю."),
                safeName,
                reason),
            Loc.T("attach_open_anyway", "Открыть всё равно"),
            Loc.T("common_cancel", "Отмена"));
        if (confirmed)
        {
            CrashLog.Security("attachment", "dangerous_open_confirmed");
        }

        return confirmed;
    }
}
