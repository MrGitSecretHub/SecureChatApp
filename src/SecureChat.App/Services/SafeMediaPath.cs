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
