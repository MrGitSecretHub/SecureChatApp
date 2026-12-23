using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>Стабильные метаданные установки приложения для списка устройств/сессий.</summary>
public static class DeviceIdentity
{
    private const string DeviceIdKey = "device.id";

    public static string GetDeviceId()
    {
        var existing = Preferences.Get(DeviceIdKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        var created = Guid.NewGuid().ToString("N");
        Preferences.Set(DeviceIdKey, created);
        return created;
    }

    public static DeviceInfoDto GetInfo()
    {
        var platform = DeviceInfo.Current.Platform == DevicePlatform.Android
            ? "Android"
            : "Windows";
        var name = DeviceInfo.Current.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = platform;
        }

        return new DeviceInfoDto
        {
            DeviceId = GetDeviceId(),
            DeviceName = Trim(name, 64),
            Platform = Trim(platform, 32),
            AppVersion = Trim(AppVersion.Display, 32)
        };
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
