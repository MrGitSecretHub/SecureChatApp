namespace SecureChat.App.Services;

/// <summary>
/// Резервный код восстановления в виде обычного TXT-файла:
/// сохраняем в кэш и отдаём через системное «Поделиться».
/// </summary>
public static class RecoveryCodeFile
{
    /// <summary>Показывает код и по желанию сохраняет его в TXT.</summary>
    public static async Task PresentAsync(Page page, string username, string code)
    {
        var download = await page.DisplayAlert(
            Loc.T("recovery_title", "Резервный код"),
            string.Format(
                Loc.T("recovery_body",
                    "Сохраните код. Он нужен для сброса пароля без почты:\n\n{0}\n\nКод показывается один раз."),
                code),
            Loc.T("recovery_download", "Скачать TXT"),
            Loc.T("recovery_later", "Позже"));

        if (!download) return;

        try
        {
            var path = await SaveToUserFolderAsync(username, code);
            await RevealAsync(path);
        }
        catch (Exception ex)
        {
            await page.DisplayAlert(
                Loc.T("recovery_title", "Резервный код"),
                string.Format(Loc.T("recovery_save_error", "Не удалось сохранить файл: {0}"), ex.Message),
                Loc.T("common_ok", "OK"));
        }
    }

    public static async Task<string> SaveAsync(string username, string code)
    {
        var directory = Path.Combine(FileSystem.CacheDirectory, "recovery");
        Directory.CreateDirectory(directory);

        var safeName = string.Concat(username.Where(char.IsLetterOrDigit));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "account";

        var path = Path.Combine(directory, $"SecureChat-recovery-{safeName}.txt");
        var text =
            "SecureChat — резервный код восстановления\r\n" +
            $"Аккаунт: {username}\r\n" +
            $"Код: {code}\r\n\r\n" +
            "Сохраните файл в надёжном месте. Код позволяет сбросить пароль.\r\n" +
            "Никому его не передавайте. После сброса пароля выдаётся новый код.";
        await File.WriteAllTextAsync(path, text);
        return path;
    }

    /// <summary>
    /// Сохраняет файл туда, где пользователь легко его найдёт:
    /// на Windows — в «Загрузки», на Android — во временный каталог с шарингом.
    /// </summary>
    public static async Task<string> SaveToUserFolderAsync(string username, string code)
    {
#if WINDOWS
        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(downloads))
        {
            downloads = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        Directory.CreateDirectory(downloads);
        var safeName = string.Concat(username.Where(char.IsLetterOrDigit));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "account";
        var path = Path.Combine(downloads, $"SecureChat-recovery-{safeName}.txt");

        var text =
            "SecureChat — резервный код восстановления\r\n" +
            $"Аккаунт: {username}\r\n" +
            $"Код: {code}\r\n\r\n" +
            "Сохраните файл в надёжном месте. Код позволяет сбросить пароль.\r\n" +
            "Никому его не передавайте. После сброса пароля выдаётся новый код.";
        await File.WriteAllTextAsync(path, text);
        return path;
#else
        return await SaveAsync(username, code);
#endif
    }

    /// <summary>Показывает файл пользователю: на Windows открывает Проводник с выделенным файлом.</summary>
    public static async Task RevealAsync(string path)
    {
#if WINDOWS
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true
            });
            return;
        }
        catch
        {
            // Ниже — обычный шаринг, если Проводник недоступен.
        }
#endif
        await ShareAsync(path);
    }

    public static async Task ShareAsync(string path)
    {
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Резервный код SecureChat",
            File = new ShareFile(path)
        });
    }
}
