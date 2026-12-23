using System.Security.Cryptography;
using System.Text;

namespace SecureChat.App.Services;

/// <summary>
/// Безопасные имена файлов в кэше. Идентификатор и расширение приходят
/// из сетевых данных, поэтому их нельзя подставлять в путь напрямую.
/// </summary>
public static class SafeMediaPath
{
    private const int MaxExtensionLength = 8;

    /// <summary>Путь для вложения: id нормализуется, расширение — только буквы/цифры.</summary>
    public static string ForMessage(string messageId, string? fileName)
    {
        var id = NormalizeId(messageId);
        var extension = SanitizeExtension(Path.GetExtension(fileName ?? string.Empty));
        return Path.Combine(FileSystem.CacheDirectory, id + extension);
    }

    /// <summary>Путь для воспроизведения с фиксированным расширением (например, .m4a).</summary>
    public static string ForMessageWithExtension(string messageId, string extension)
    {
        var id = NormalizeId(messageId);
        return Path.Combine(FileSystem.CacheDirectory, id + SanitizeExtension(extension));
    }

    /// <summary>Отдельная папка для расшифрованных копий одноразовых вложений.</summary>
    public static string ViewOnceDirectory =>
        Path.Combine(FileSystem.CacheDirectory, "viewonce");

    /// <summary>Путь расшифрованной копии одноразового вложения (удаляется после просмотра).</summary>
    public static string ForViewOnce(string messageId, string? fileName)
    {
        var id = NormalizeId(messageId);
        var extension = SanitizeExtension(Path.GetExtension(fileName ?? string.Empty));
        Directory.CreateDirectory(ViewOnceDirectory);
        return Path.Combine(ViewOnceDirectory, id + extension);
    }

    /// <summary>Путь расшифрованной копии одноразового вложения с фиксированным расширением.</summary>
    public static string ForViewOnceWithExtension(string messageId, string extension)
    {
        var id = NormalizeId(messageId);
        Directory.CreateDirectory(ViewOnceDirectory);
        return Path.Combine(ViewOnceDirectory, id + SanitizeExtension(extension));
    }

    /// <summary>Удаляет все временные расшифрованные файлы конкретного одноразового сообщения.</summary>
    public static void DeleteViewOnceCopies(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        try
        {
            var directory = ViewOnceDirectory;
            if (!Directory.Exists(directory))
            {
                return;
            }

            var id = NormalizeId(messageId);
            foreach (var path in Directory.EnumerateFiles(directory, id + ".*"))
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Файл ещё читает плеер/внешнее приложение — повторим позже.
                }
            }

            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                try
                {
                    Directory.Delete(directory);
                }
                catch { }
            }
        }
        catch
        {
            // Очистка кэша не должна ломать UI.
        }
    }

    /// <summary>Удаляет все расшифрованные копии одноразовых вложений при запуске.</summary>
    public static void ClearViewOnceCache()
    {
        try
        {
            var directory = ViewOnceDirectory;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // Занятый файл удалится при следующей очистке.
        }
    }

    private static string NormalizeId(string messageId)
    {
        if (Guid.TryParse(messageId, out var guid))
        {
            return guid.ToString("N");
        }

        // Не-GUID id (например, из старого сервера) превращаем в стабильный
        // hex-хэш: никаких разделителей пути и «..» в имени файла.
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(messageId ?? string.Empty)))[..32]
            .ToLowerInvariant();
    }

    private static string SanitizeExtension(string extension)
    {
        if (extension.Length < 2 || extension.Length > MaxExtensionLength || extension[0] != '.')
        {
            return ".bin";
        }

        for (var i = 1; i < extension.Length; i++)
        {
            var ch = extension[i];
            if (!char.IsLetterOrDigit(ch))
            {
                return ".bin";
            }
        }

        return extension.ToLowerInvariant();
    }
}
