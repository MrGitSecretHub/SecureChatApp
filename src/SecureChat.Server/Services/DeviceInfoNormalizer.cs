using SecureChat.Core.Contracts;

namespace SecureChat.Server.Services;

/// <summary>
/// Нормализация метаданных устройства из запросов клиента: обрезает пробелы
/// и ограничивает длины, чтобы нельзя было раздуть БД или сломать UI.
/// </summary>
public static class DeviceInfoNormalizer
{
    public const int DeviceIdMaxLength = 96;
    public const int DeviceNameMaxLength = 64;
    public const int PlatformMaxLength = 32;
    public const int AppVersionMaxLength = 32;

    /// <summary>Возвращает безопасную копию метаданных; отсутствующие поля — пустые строки.</summary>
    public static DeviceInfoDto Normalize(DeviceInfoDto? device) => new()
    {
        DeviceId = Clamp(device?.DeviceId, DeviceIdMaxLength),
        DeviceName = Clamp(device?.DeviceName, DeviceNameMaxLength),
        Platform = Clamp(device?.Platform, PlatformMaxLength),
        AppVersion = Clamp(device?.AppVersion, AppVersionMaxLength)
    };

    public static DeviceInfoDto FromSession(SecureChat.Server.Data.UserSessionRecord? session) =>
        Normalize(session is null
            ? null
            : new DeviceInfoDto
            {
                DeviceId = session.DeviceId,
                DeviceName = session.DeviceName,
                Platform = session.Platform,
                AppVersion = session.AppVersion
            });

    private static string Clamp(string? value, int maxLength)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        return trimmed[..maxLength].TrimEnd();
    }
}
